using System;
using Avalonia.Threading;
using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect, DispatcherPriority>
    {
        /// <inheritdoc />
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
            => affinity.ThreadFor(target).TryGet<Dispatcher>(out var dispatcher)
                ? new UiThreadFramePacer(dispatcher)
                : null;

        // 到点由 Core 的共享高分辨率调度器负责，这里只把续体投回 Avalonia UI 线程。
        private sealed class UiThreadFramePacer(Dispatcher dispatcher) : DispatchedFramePacer
        {
            protected override bool TryPost(Action action)
            {
                try
                {
                    dispatcher.Post(action, DispatcherPriority.Render);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }
    }
}
