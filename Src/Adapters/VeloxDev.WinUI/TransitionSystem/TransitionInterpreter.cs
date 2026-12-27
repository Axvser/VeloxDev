using System;
using Microsoft.UI.Dispatching;
using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public partial class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect, DispatcherQueuePriority>
    {
        /// <inheritdoc />
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
        {
            if (!affinity.ThreadFor(target).TryGet<DispatcherQueue>(out var queue)) return null;

            if (WinUiHostFrameDriver.IsRenderHostActive(queue))
            {
                try
                {
                    return new HostFramePacer(new WinUiHostFrameDriver(queue));
                }
                catch (Exception)
                {
                    // 渲染驱动挂接失败时退回定时 pacer，避免循环停在没有帧源的等待上。
                }
            }

            return new DispatcherQueueFramePacer(queue);
        }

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
