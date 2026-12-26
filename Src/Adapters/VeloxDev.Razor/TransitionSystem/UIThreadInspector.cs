using VeloxDev.Threading;

namespace VeloxDev.TransitionSystem
{
    public class UIThreadInspector : TransitionHostBase<NonPriority>
    {
        private static SynchronizationContext? _uiSyncContext;
        private static int _uiThreadId = -1;
        private static volatile bool _isAppRunning = true;

        /// <summary>
        /// Optionally capture on the Blazor circuit thread. If not called, capture also happens automatically on first UI-thread access
        /// (see <see cref="EnsureCaptured"/>); it is only needed when an animation starts from a background thread for the first time,
        /// e.g. calling <c>Execute</c> from a non-UI thread via <c>Task.Run</c>.
        /// </summary>
        public static void CaptureUIThread()
        {
            if (_uiThreadId != -1) return;
            EnsureCaptured();
        }

        /// <summary>Marks the application as no longer running so background transition queues stop dispatching.</summary>
        public static void NotifyShutdown() => _isAppRunning = false;

        /// <summary>
        /// Lazy capture: records the context and thread id the first time this class is touched on a thread with a SynchronizationContext
        /// (such as the circuit thread). Calling from a background thread (no SynchronizationContext) has no side effects.
        /// </summary>
        private static void EnsureCaptured()
        {
            if (_uiThreadId != -1) return;

            var current = SynchronizationContext.Current;
            if (current == null) return;

            _uiSyncContext = current;
            _uiThreadId = Thread.CurrentThread.ManagedThreadId;
            _isAppRunning = true;
        }

        /// <inheritdoc />
        public override bool IsAlive => _isAppRunning;

        /// <summary>
        /// The calling thread's context when it has one, and the captured one otherwise.
        /// </summary>
        /// <remarks>
        /// A Blazor Server process runs many circuits, each with its own synchronisation context, so "the UI thread"
        /// is not a process-wide answer — it is whichever circuit is asking. A run is started on its circuit's thread
        /// and pins the answer there (see <c>TransitionRun.Thread</c>), which is what keeps two live circuits from
        /// posting into each other; the fallback serves an animation started from a background thread, where
        /// <c>CaptureUIThread</c> on the circuit thread is what supplies it.
        /// <para>
        /// WebAssembly is single-threaded and has no circuit synchronisation context to record: the reference is
        /// <see cref="ThreadRef.None"/> there, and <see cref="IsCurrentFor"/> treats every caller as the UI thread so
        /// the animation's Awake and frame writes run inline on the browser's main thread instead of being dropped.
        /// </para>
        /// </remarks>
        public override ThreadRef ThreadFor(object target)
        {
            EnsureCaptured();
            return ThreadRef.From(SynchronizationContext.Current ?? _uiSyncContext);
        }

        /// <inheritdoc />
        protected override bool IsCurrentFor(object target, ThreadRef thread)
            => OperatingSystem.IsBrowser() || IsCurrentThread(thread);

        /// <inheritdoc />
        protected override bool IsCurrentThread(ThreadRef thread)
            => thread.TryGet<SynchronizationContext>(out var context)
               && ReferenceEquals(SynchronizationContext.Current, context);

        /// <inheritdoc />
        protected override bool PostCore(object target, ThreadRef thread, Action action, NonPriority priority)
        {
            if (!thread.TryGet<SynchronizationContext>(out var context)) return false;

            // Post 没有失败信号：投递本身抛错时必须报 false，否则 PostAsync 会拿着永不完成的 TCS 等下去。
            // 静默丢弃（关闭中的队列）仍只能由帧侧的取消标记兜住。
            try
            {
                context.Post(_ => action(), null);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return false;
            }
        }
    }
}
