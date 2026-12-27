using System;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using VeloxDev.TimeLine;

namespace VeloxDev.TransitionSystem
{
    /// <summary>
    /// Delivers one frame per WinUI composition render pass from
    /// <see cref="CompositionTarget.Rendering"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The driver is bound to a <see cref="DispatcherQueue"/> and raises frames on that queue's thread. Create it and
    /// call <see cref="Attach"/> on the UI thread; <see cref="Attach"/> throws <see cref="InvalidOperationException"/>
    /// when called off that thread or when the driver is already attached.
    /// </para>
    /// <para>
    /// A single cached render handler is subscribed once per <see cref="Attach"/>; each host frame
    /// only reads the callback field. <see cref="Detach"/> is idempotent, clears the callback before unsubscribing so
    /// late frames are ignored, and when called off the UI thread posts the unsubscribe through the queue (dropping it
    /// when the queue refuses work because it is shutting down).
    /// </para>
    /// <para>
    /// Feed an instance to <see cref="TickManager.SetFrameDriver(ITickFrameDriver?, string)"/> to drive a tick channel
    /// from render frames; <see cref="TransitionInterpreter"/> also uses it with <c>HostFramePacer</c> while a XAML
    /// application is active.
    /// </para>
    /// </remarks>
    public sealed class WinUiHostFrameDriver : ITickFrameDriver
    {
        private readonly DispatcherQueue _queue;
        private readonly object _gate = new();
        private Action? _onFrame;
        private EventHandler<object>? _handler;
        private DispatcherQueueHandler? _unsubscribe;
        private bool _attached;
        private int _generation;

        /// <summary>Creates a driver bound to the current thread's <see cref="DispatcherQueue"/>.</summary>
        /// <exception cref="InvalidOperationException">The current thread has no dispatcher queue.</exception>
        public WinUiHostFrameDriver()
            : this(DispatcherQueue.GetForCurrentThread()
                ?? throw new InvalidOperationException("WinUiHostFrameDriver must be created on the WinUI UI thread."))
        {
        }

        /// <summary>Creates a driver bound to <paramref name="queue"/>.</summary>
        /// <param name="queue">The dispatcher queue that owns the render callbacks.</param>
        /// <exception cref="ArgumentNullException"><paramref name="queue"/> is <see langword="null"/>.</exception>
        public WinUiHostFrameDriver(DispatcherQueue queue)
        {
            _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        }

        /// <inheritdoc />
        public void Attach(Action onFrame)
        {
            if (onFrame is null) throw new ArgumentNullException(nameof(onFrame));
            if (!_queue.HasThreadAccess)
                throw new InvalidOperationException("WinUiHostFrameDriver.Attach must be called on its dispatcher queue thread.");

            lock (_gate)
            {
                if (_attached)
                    throw new InvalidOperationException("WinUiHostFrameDriver is already attached.");

                var generation = ++_generation;
                EventHandler<object> handler = (_, _) => OnRendering(generation);
                var unsubscribe = CreateUnsubscribe(handler);
                _handler = handler;
                _unsubscribe = unsubscribe;
                Volatile.Write(ref _onFrame, onFrame);
                _attached = true;
                CompositionTarget.Rendering += handler;
            }
        }

        /// <inheritdoc />
        public void Detach()
        {
            EventHandler<object>? handler;
            DispatcherQueueHandler? unsubscribe;
            lock (_gate)
            {
                if (!_attached) return;
                _attached = false;
                _generation++;

                // 先摘回调：晚到的渲染事件即使仍被派发也不会进入调用方。
                Volatile.Write(ref _onFrame, null);
                handler = _handler;
                unsubscribe = _unsubscribe;
                _handler = null;
                _unsubscribe = null;
            }

            if (handler is null) return;

            if (_queue.HasThreadAccess)
            {
                CompositionTarget.Rendering -= handler;
                return;
            }

            if (unsubscribe is not null)
            {
                try
                {
                    _queue.TryEnqueue(DispatcherQueuePriority.Normal, unsubscribe);
                }
                catch (Exception)
                {
                    // 队列在检查与投递之间关闭：事件不会再从该 UI 线程派发。
                }
            }
        }

        private DispatcherQueueHandler CreateUnsubscribe(EventHandler<object> handler)
            => () => CompositionTarget.Rendering -= handler;

        private void OnRendering(int generation)
        {
            if (Volatile.Read(ref _generation) != generation) return;
            var callback = Volatile.Read(ref _onFrame);
            if (callback is not null) callback();
        }

        // XAML 应用存在时才相信 CompositionTarget 会持续派发；没有 Application 时退回定时 pacer。
        internal static bool IsRenderHostActive(DispatcherQueue queue)
        {
            if (queue is null || !queue.HasThreadAccess) return false;

            try
            {
                return Application.Current is not null;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
