using System;
using Avalonia.Threading;
using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect, DispatcherPriority>
    {
        /// <inheritdoc />
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
        {
            if (!affinity.ThreadFor(target).TryGet<Dispatcher>(out var dispatcher)) return null;

            if (AvaloniaHostFrameDriver.TryCreate(target, out var driver) && driver is not null)
            {
                try
                {
                    return new HostFramePacer(driver);
                }
                catch (Exception)
                {
                    // 渲染驱动挂接失败时退回定时 pacer，避免循环停在没有帧源的等待上。
                }
            }

            return new UiThreadFramePacer(dispatcher);
        }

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
