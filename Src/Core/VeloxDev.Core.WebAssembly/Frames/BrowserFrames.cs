using Microsoft.JSInterop;
using VeloxDev.TransitionSystem;

namespace VeloxDev.WebAssembly
{
    /// <summary>
    /// Connects the process to the browser's animation-frame loop and installs the browser timing substrate.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a thin facade over <see cref="WebAssemblyCore.AttachAsync"/> kept for hosts that only need the
    /// frame clock (transition animations). The full TypeScript model and bridge are attached by the same call.
    /// </para>
    /// </remarks>
    public static class BrowserFrames
    {
        /// <summary>
        /// <see langword="true"/> once the browser frame loop has been attached in this process;
        /// <see langword="false"/> outside a browser and before attaching.
        /// </summary>
        public static bool IsAttached => WebAssemblyCore.IsAttached;

        /// <summary>
        /// Attaches the browser frame loop, visibility-aware time source and wait scheduler.
        /// </summary>
        /// <param name="runtime">The app's JS interop runtime.</param>
        /// <returns>A task that completes once the runtime is connected; a no-op outside a browser.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="runtime"/> is null.</exception>
        public static Task AttachAsync(IJSRuntime runtime)
        {
            if (runtime is null)
            {
                throw new ArgumentNullException(nameof(runtime));
            }

            return AttachCoreAsync(runtime);
        }

        private static async Task AttachCoreAsync(IJSRuntime runtime)
        {
            await WebAssemblyCore.AttachAsync(runtime).ConfigureAwait(false);
        }

        /// <summary>
        /// Creates a frame pacer bound to the attached browser loop, or <see langword="null"/> when nothing is attached.
        /// </summary>
        /// <returns>The pacer, or <see langword="null"/> when the browser loop is not attached.</returns>
        public static FramePacerCore? CreateFramePacer()
            => WebAssemblyCore.Current?.CreatePacer();
    }
}
