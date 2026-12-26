using VeloxDev.Threading;
using VeloxDev.WebAssembly;

namespace VeloxDev.TransitionSystem
{
    /// <summary>
    /// The Blazor transition interpreter.
    /// </summary>
    /// <remarks>
    /// Without a pacer by default: Blazor has no timer that fires on the renderer's own thread, so the sampling loop
    /// waits on the thread-pool timer and posts each frame back through the circuit's synchronisation context. In a
    /// WebAssembly app that has called <see cref="BrowserFrames.AttachAsync"/>, the loop instead waits on the page's
    /// animation frames, which puts it on the browser's main thread at the display's own cadence.
    /// </remarks>
    public class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect>
    {
        /// <inheritdoc />
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
            => BrowserFrames.CreateFramePacer();
    }
}
