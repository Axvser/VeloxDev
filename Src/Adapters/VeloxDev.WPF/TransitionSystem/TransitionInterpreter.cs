using System.Windows.Threading;
using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect, DispatcherPriority>
    {
        /// <inheritdoc />
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
        {
            if (!affinity.ThreadFor(target).TryGet<Dispatcher>(out var dispatcher)) return null;

            if (WpfHostFrameDriver.IsRenderHostActive(dispatcher))
            {
                try
                {
                    return new HostFramePacer(new WpfHostFrameDriver(dispatcher));
                }
                catch (Exception)
                {
                    // 渲染驱动挂接失败时退回定时 pacer，避免循环停在没有帧源的等待上。
                }
            }

            return new DispatcherFramePacer(dispatcher);
        }

        // 到点由 Core 的共享高分辨率调度器负责，这里只把续体以 Render 优先级投回 WPF dispatcher。
        private sealed class DispatcherFramePacer(Dispatcher dispatcher) : DispatchedFramePacer
        {
            protected override bool TryPost(Action action)
            {
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
                dispatcher.InvokeAsync(action, DispatcherPriority.Render);
                return true;
            }
        }
    }
}
