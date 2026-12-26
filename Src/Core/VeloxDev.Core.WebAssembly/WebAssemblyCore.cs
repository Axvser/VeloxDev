using System.Text.Json;
using Microsoft.JSInterop;
using VeloxDev.Timing;

namespace VeloxDev.WebAssembly
{

    /// <summary>
    /// Attaches the browser/WebAssembly substrate: the shared animation-frame clock, visibility-aware time source,
    /// wait scheduler and the TypeScript bridge.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One runtime is attached per process. Web hosts call <see cref="AttachAsync"/> during startup; the package
    /// exports a single ES module from <c>_content/VeloxDev.Core.WebAssembly/veloxdev.webassembly.js</c> that carries
    /// the frame loop, the TypeScript model/bridge API and the event channel to this runtime.
    /// </para>
    /// <para>
    /// Outside a browser (server hosts, tests) the call completes without attaching anything.
    /// </para>
    /// </remarks>
    public static class WebAssemblyCore
    {
        private static readonly object Gate = new();
        private static WebAssemblyRuntime? _current;
        private static Task<WebAssemblyRuntime?>? _attachTask;

        /// <summary>The installed options; a null value means the module defaults.</summary>
        public static WebAssemblyOptions CurrentOptions { get; private set; } = new();

        /// <summary><see langword="true"/> once the browser substrate is attached in this process.</summary>
        public static bool IsAttached => Volatile.Read(ref _current) is not null;

        /// <summary>The attached runtime, or <see langword="null"/> before attaching or outside a browser.</summary>
        public static WebAssemblyRuntime? Current => Volatile.Read(ref _current);

        /// <summary>
        /// Attaches the browser substrate to <paramref name="runtime"/>.
        /// </summary>
        /// <param name="runtime">The app's JS interop runtime.</param>
        /// <param name="options">Optional runtime options.</param>
        /// <returns>The attached runtime, or <see langword="null"/> outside a browser.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="runtime"/> is null.</exception>
        public static Task<WebAssemblyRuntime?> AttachAsync(IJSRuntime runtime, WebAssemblyOptions? options = null)
        {
            if (runtime is null)
            {
                throw new ArgumentNullException(nameof(runtime));
            }

            if (!OperatingSystem.IsBrowser())
            {
                return Task.FromResult<WebAssemblyRuntime?>(null);
            }

            lock (Gate)
            {
                if (_attachTask is not null)
                {
                    return _attachTask;
                }

                CurrentOptions = options ?? new WebAssemblyOptions();
                _attachTask = AttachCoreAsync(runtime, CurrentOptions);
                return _attachTask;
            }
        }

        /// <summary>
        /// Attaches the browser substrate for JS hosts that call this runtime through JSExport.
        /// </summary>
        /// <param name="options">Optional runtime options.</param>
        /// <returns>The attached runtime, or <see langword="null"/> outside a browser.</returns>
        /// <remarks>
        /// Unlike <see cref="AttachAsync"/>, no <c>IJSRuntime</c> module is imported: the JavaScript host calls
        /// <see cref="WebAssemblyRuntime.Invoke"/>, <see cref="WebAssemblyRuntime.OnBrowserFrame"/> and
        /// <see cref="WebAssemblyRuntime.OnVisibilityChanged"/> directly from its exported functions.
        /// </remarks>
        public static WebAssemblyRuntime? AttachHeadless(WebAssemblyOptions? options = null)
        {
            if (!OperatingSystem.IsBrowser())
            {
                return null;
            }

            lock (Gate)
            {
                var existing = Volatile.Read(ref _current);
                if (existing is not null)
                {
                    return existing;
                }

                CurrentOptions = options ?? new WebAssemblyOptions();
                var driver = new BrowserFrameDriver();
                var attached = new WebAssemblyRuntime(driver, CurrentOptions);
                TimerCore.RegisterTimeSource<ITimeSourceControl>(() => new BrowserFrameTimeSource(driver.Clock));
                TimerCore.RegisterTimerWaitScheduler(driver);
                Volatile.Write(ref _current, attached);
                _attachTask = Task.FromResult<WebAssemblyRuntime?>(attached);
                return attached;
            }
        }

        private static async Task<WebAssemblyRuntime?> AttachCoreAsync(IJSRuntime runtime, WebAssemblyOptions options)
        {
            var module = await runtime.InvokeAsync<IJSObjectReference>(
                "import", "./_content/VeloxDev.Core.WebAssembly/veloxdev.webassembly.js").ConfigureAwait(false);

            var driver = new BrowserFrameDriver();
            driver.BindModule(module);
            var attached = new WebAssemblyRuntime(module, driver, options);

            var hidden = await module.InvokeAsync<bool>("attachCore", attached.Bridge).ConfigureAwait(false);
            driver.OnVisibilityChanged(hidden);

            TimerCore.RegisterTimeSource<ITimeSourceControl>(() => new BrowserFrameTimeSource(driver.Clock));
            TimerCore.RegisterTimerWaitScheduler(driver);

            Volatile.Write(ref _current, attached);
            return attached;
        }
    }
}
