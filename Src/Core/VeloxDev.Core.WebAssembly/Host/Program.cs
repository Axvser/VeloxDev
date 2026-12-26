#pragma warning disable CA1416
using System.Runtime.InteropServices.JavaScript;
using VeloxDev.WebAssembly;

/// <summary>
/// Exports the Core.WebAssembly command surface to a JavaScript host without an interop module. The host loads
/// <c>_framework/dotnet.js</c>, calls <c>getAssemblyExports</c> and routes the SDK transport here.
/// </summary>
public static partial class HostExports
{
    private static WebAssemblyRuntime? _runtime;

    private static WebAssemblyRuntime Runtime
        => _runtime ??= WebAssemblyCore.AttachHeadless() ?? throw new InvalidOperationException("The browser substrate is not available outside WebAssembly.");

    /// <summary>Invokes one runtime command from JavaScript.</summary>
    /// <param name="command">Registered command name.</param>
    /// <param name="payloadJson">Command payload as JSON.</param>
    /// <returns>The command result as JSON.</returns>
    [JSExport]
    public static string Invoke(string command, string payloadJson) => Runtime.Invoke(command, payloadJson);

    /// <summary>Feeds one browser frame timestamp and returns queued events for the TypeScript host.</summary>
    /// <param name="timestampMs">Frame timestamp in milliseconds.</param>
    /// <returns>Queued events as JSON, or an empty string when none are pending.</returns>
    [JSExport]
    public static string OnBrowserFrame(double timestampMs)
    {
        Runtime.OnBrowserFrame(timestampMs);
        return Runtime.PollEvents();
    }

    /// <summary>Forwards page visibility changes to the runtime frame clock.</summary>
    /// <param name="hidden">Whether the page is hidden.</param>
    [JSExport]
    public static void OnVisibilityChanged(bool hidden) => Runtime.OnVisibilityChanged(hidden);

    /// <summary>Initializes the runtime so its exports are available to the browser host.</summary>
    /// <param name="args">Process arguments.</param>
    public static void Main(string[] args)
    {
        _ = Runtime;
    }
}
