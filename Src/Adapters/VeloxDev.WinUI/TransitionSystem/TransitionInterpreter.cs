using System;
using Microsoft.UI.Dispatching;
using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public partial class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect, DispatcherQueuePriority>
    {
        /// <inheritdoc />
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
            => affinity.ThreadFor(target).TryGet<DispatcherQueue>(out var queue)
                ? new DispatcherQueueFramePacer(queue)
                : null;

        // 到点由 Core 的共享高分辨率调度器负责，这里只把续体投回 DispatcherQueue。
        private sealed class DispatcherQueueFramePacer : DispatchedFramePacer
        {
            private readonly DispatcherQueue _queue;
            private readonly DispatcherQueueHandler _handler;
            private Action? _action;

            public DispatcherQueueFramePacer(DispatcherQueue queue)
            {
                _queue = queue;
                _handler = OnEnqueued;
            }

            protected override bool TryPost(Action action)
            {
                _action = action;
                return _queue.TryEnqueue(DispatcherQueuePriority.Normal, _handler);
            }

            private void OnEnqueued() => _action?.Invoke();
        }
    }
}
