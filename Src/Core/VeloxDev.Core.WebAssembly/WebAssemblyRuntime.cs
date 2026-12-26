using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.JSInterop;
using VeloxDev.Timing;

namespace VeloxDev.WebAssembly
{
    /// <summary>
    /// The bridge object shared between the C# host and the TypeScript SDK: dispatches commands from TS, forwards
    /// browser frame/visibility callbacks into the frame clock, and raises events back into TS.
    /// </summary>
    public sealed class WebAssemblyRuntime : IDisposable
    {
        internal static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
        };

        private readonly IJSObjectReference? _module;
        private readonly BrowserFrameDriver _driver;
        private readonly DotNetObjectReference<WebAssemblyRuntime>? _bridge;
        private readonly Dictionary<string, Func<string?, string>> _commands = new(StringComparer.Ordinal);
        private readonly WebAssemblySurfaceService _surface;
        private readonly WebAssemblyOptions _options;
        private readonly ConcurrentQueue<(string Name, string Payload)> _pendingEvents = new();
        private int _disposed;

        internal WebAssemblyRuntime(IJSObjectReference? module, BrowserFrameDriver driver, WebAssemblyOptions options)
        {
            _module = module;
            _driver = driver;
            _options = options;
            _bridge = module is null ? null : DotNetObjectReference.Create(this);
            _surface = new WebAssemblySurfaceService(this);
            RegisterBuiltins();
        }

        // 无互操作模块的宿主直接调用命令，由 JS 驱动 OnBrowserFrame。
        internal WebAssemblyRuntime(BrowserFrameDriver driver, WebAssemblyOptions options)
            : this(null, driver, options)
        {
        }

        /// <summary>The bridge handle passed to the TypeScript module.</summary>
        public DotNetObjectReference<WebAssemblyRuntime> Bridge
            => _bridge ?? throw new InvalidOperationException("This runtime is attached in JSExport mode and has no DotNetObjectReference bridge.");

        /// <summary>The surface geometry backend exposed to the TypeScript SDK.</summary>
        public WebAssemblySurfaceService Surface => _surface;

        internal BrowserFrameDriver Driver => _driver;

        internal IJSObjectReference? Module => _module;

        internal bool EventsEnabled => _options.EnableEvents;

        /// <summary>Registers or replaces a command handler callable from TypeScript.</summary>
        /// <param name="name">The command name.</param>
        /// <param name="handler">Receives the optional JSON payload and returns a JSON result.</param>
        /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="handler"/> is null.</exception>
        public void RegisterCommand(string name, Func<string?, string> handler)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("A command name is required.", nameof(name));
            }

            _commands[name] = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        /// <summary>Removes a command handler.</summary>
        /// <param name="name">The command name.</param>
        /// <returns><see langword="true"/> when a handler was removed.</returns>
        public bool UnregisterCommand(string name) => _commands.Remove(name);

        /// <summary>Invokes one command from TypeScript and returns its JSON result.</summary>
        /// <param name="command">The command name.</param>
        /// <param name="payloadJson">The JSON payload, or <see langword="null"/>.</param>
        /// <returns>A JSON result, or an object carrying <c>error</c> when the command failed.</returns>
        [JSInvokable]
        public string Invoke(string command, string? payloadJson)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return Error("runtime.disposed", "The WebAssembly runtime has been disposed.");
            }

            if (!_commands.TryGetValue(command, out var handler))
            {
                return Error("command.unknown", $"Unknown command '{command}'.");
            }

            try
            {
                return handler(payloadJson) ?? "null";
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Error("command.failed", exception.Message, exception.GetType().Name);
            }
        }

        /// <summary>Receives one animation frame timestamp from the browser loop.</summary>
        /// <param name="timestampMs">The frame timestamp in milliseconds.</param>
        [JSInvokable]
        public void OnBrowserFrame(double timestampMs)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _driver.OnFrame(timestampMs);
        }

        /// <summary>Receives a page visibility change from the browser.</summary>
        /// <param name="hidden"><see langword="true"/> when the page entered the background.</param>
        [JSInvokable]
        public void OnVisibilityChanged(bool hidden)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _driver.OnVisibilityChanged(hidden);
        }

        /// <summary>Raises a named event to TypeScript listeners.</summary>
        /// <param name="name">The event name.</param>
        /// <param name="payloadJson">The JSON payload.</param>
        public void DispatchEvent(string name, string payloadJson)
        {
            if (Volatile.Read(ref _disposed) != 0 || !_options.EnableEvents) return;
            if (_module is null)
            {
                _pendingEvents.Enqueue((name, payloadJson));
                return;
            }
            _ = InvokeEventAsync(name, payloadJson);
        }

        /// <summary>
        /// Drains events queued for a JSExport host (which has no interop module bridge to call directly).
        /// Returns a JSON array of <c>{name, payload}</c> entries, or an empty string when none are pending.
        /// </summary>
        /// <returns>The queued events as JSON, or an empty string.</returns>
        public string PollEvents()
        {
            if (_pendingEvents.IsEmpty) return string.Empty;
            var events = new List<object>();
            while (_pendingEvents.TryDequeue(out var pending))
            {
                events.Add(new { name = pending.Name, payload = pending.Payload });
            }
            return JsonSerializer.Serialize(events, JsonOptions);
        }

        /// <summary>Raises a named event whose payload is serialized with the runtime options.</summary>
        /// <typeparam name="T">The payload type.</typeparam>
        /// <param name="name">The event name.</param>
        /// <param name="payload">The payload object.</param>
        public void DispatchEvent<T>(string name, T payload)
            => DispatchEvent(name, JsonSerializer.Serialize(payload, JsonOptions));

        internal WebAssemblySurfaceService GetSurfaceService() => _surface;

        internal VeloxDev.TransitionSystem.FramePacerCore CreatePacer() => new BrowserFramePacer(_driver);

        private async Task InvokeEventAsync(string name, string payloadJson)
        {
            var module = _module;
            if (module is null) return;
            try
            {
                await module.InvokeVoidAsync("dispatchToTs", name, payloadJson).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 页面或互操作模块已不存在，事件没有接收方。
            }
        }

        internal void SetVisibilityForTests(bool hidden) => _driver.OnVisibilityChanged(hidden);

        internal string TimingInfo()
        {
            var info = new
            {
                ticksPerSecond = TimeConversion.DefaultTicksPerSecond,
                nowTicks = System.Diagnostics.Stopwatch.GetTimestamp(),
                attached = WebAssemblyCore.IsAttached,
                events = _options.EnableEvents,
            };
            return JsonSerializer.Serialize(info, JsonOptions);
        }

        private void RegisterBuiltins()
        {
            RegisterCommand("runtime.info", _ => JsonSerializer.Serialize(new
            {
                name = "VeloxDev.Core.WebAssembly",
                version = typeof(WebAssemblyRuntime).Assembly.GetName().Version?.ToString() ?? "16.0.1",
                events = _options.EnableEvents,
            }, JsonOptions));
            RegisterCommand("timing.info", _ => TimingInfo());
            _surface.RegisterCommands();
        }

        private static string Error(string code, string message, string? detail = null)
            => JsonSerializer.Serialize(new { error = code, message, detail }, JsonOptions);

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _bridge?.Dispose();
        }
    }
}
