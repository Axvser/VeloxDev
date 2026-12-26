using System.Text.Json;
using Microsoft.JSInterop;
using VeloxDev.Timing;

namespace VeloxDev.WebAssembly
{

    /// <summary>Options for <see cref="WebAssemblyCore.AttachAsync"/>.</summary>
    public sealed class WebAssemblyOptions
    {
        /// <summary>Gets or sets whether the TypeScript bridge accepts remote event subscriptions. Defaults to <see langword="true"/>.</summary>
        public bool EnableEvents { get; set; } = true;

        /// <summary>Gets or sets the optional commands prefix reported in diagnostics.</summary>
        public string? DiagnosticsPrefix { get; set; }
    }
}
