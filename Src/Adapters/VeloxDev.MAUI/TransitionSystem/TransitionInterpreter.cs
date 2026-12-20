using Microsoft.Maui.Dispatching;
using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public partial class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect>
    {
        /// <inheritdoc />
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
            => affinity.ThreadFor(target).TryGet<IDispatcher>(out var dispatcher)
                ? new DispatcherFramePacer(dispatcher)
                : null;

        // 到点由 Core 的共享高分辨率调度器负责，这里只把续体投回 MAUI dispatcher。
        private sealed class DispatcherFramePacer(IDispatcher dispatcher) : DispatchedFramePacer
        {
            protected override bool TryPost(Action action) => dispatcher.Dispatch(action);
        }
    }
}
