using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public class TransitionInterpreter() : TransitionInterpreterCore<TransitionEffect>
    {
        /// <inheritdoc />
        /// <remarks>
        /// The wait cannot be a <see cref="System.Windows.Forms.Timer"/>: Windows synthesizes <c>WM_TIMER</c> only
        /// while the message queue holds nothing else, and hands out one such idle moment at a time to whichever
        /// expired timer asks first. A drag answers every mouse message with a synchronous repaint, so the queue
        /// always holds the next one and the clock stops for as long as the drag lasts; the rest of the time every
        /// timer in the process shares the same idle moments. The frame is therefore posted to the target's own
        /// window — or to a live form when the target has none, such as a clock — with <see cref="Control.BeginInvoke(Delegate)"/>
        /// from the shared high-resolution scheduler: posted messages arrive in order without waiting for the queue
        /// to empty, and the continuation still resumes on the control's thread — so the property writes stay direct
        /// and <c>Update</c>/<c>LateUpdate</c> stay on that thread, which is what a pacer is for. Starting on the
        /// target's thread is still the condition, so a first animation started elsewhere keeps the documented
        /// fallback, where each write marshals itself.
        /// </remarks>
        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
            // 非控件目标（如 WorkflowFlowClock）没有自己的窗口，采样仍借宿主的活窗体回到 UI 线程；
            // 没有活窗体时 pacer 拿到 null，按默认的线程池路径放行。
            => affinity.IsCurrent(target) ? new PostedFramePacer(UIThreadInspector.DispatcherFor(target)) : null;

        private sealed class PostedFramePacer(Control? target) : DispatchedFramePacer
        {
            protected override bool TryPost(Action action)
            {
                if (target is { IsDisposed: false, IsHandleCreated: true } control)
                {
                    try
                    {
                        control.BeginInvoke(action);
                        return true;
                    }
                    catch (InvalidOperationException)
                    {
                        // 句柄在检查与投递之间消失：无句柄抛 InvalidOperationException，已释放的控件抛它的派生类 ObjectDisposedException。
                    }
                }

                // 目标窗口不在，就地放行 —— 与默认的线程池等待同形，属性写入本来各自编组。
                return false;
            }
        }
    }
}
