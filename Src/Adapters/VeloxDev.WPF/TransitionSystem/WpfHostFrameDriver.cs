using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using VeloxDev.TimeLine;

namespace VeloxDev.TransitionSystem
{
    /// <summary>
    /// Delivers one frame per WPF composition render pass from <see cref="CompositionTarget.Rendering"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The driver is bound to a <see cref="Dispatcher"/> and raises frames on that dispatcher's thread. Create it and
    /// call <see cref="Attach"/> on the UI thread; <see cref="Attach"/> throws <see cref="InvalidOperationException"/>
    /// when called off that thread, when the dispatcher is shutting down, or when the driver is already attached.
    /// </para>
    /// <para>
    /// A single cached event handler is subscribed once per <see cref="Attach"/>; each host frame only reads the
    /// callback field. <see cref="Detach"/> is idempotent, clears the callback before unsubscribing so late frames are
    /// ignored, and when called off the dispatcher thread posts the unsubscribe back to it (or drops the subscription
    /// when the dispatcher has shut down).
    /// </para>
    /// <para>
    /// Feed an instance to <see cref="TickManager.SetFrameDriver(ITickFrameDriver?, string)"/> to drive a tick channel
    /// from render frames; <see cref="TransitionInterpreter"/> also uses it with <c>HostFramePacer</c> while a
    /// presentation source is active.
    /// </para>
    /// </remarks>
    public sealed class WpfHostFrameDriver : ITickFrameDriver
    {
        private readonly Dispatcher _dispatcher;
        private readonly object _gate = new();
        private Action? _onFrame;
        private EventHandler? _handler;
        private bool _attached;
        private int _generation;

        /// <summary>Creates a driver bound to the current thread's WPF dispatcher.</summary>
        /// <exception cref="InvalidOperationException">The current thread has no WPF dispatcher.</exception>
        public WpfHostFrameDriver()
            : this(Dispatcher.FromThread(Thread.CurrentThread)
                ?? throw new InvalidOperationException("WpfHostFrameDriver must be created on the WPF UI thread."))
        {
        }

        /// <summary>Creates a driver bound to <paramref name="dispatcher"/>.</summary>
        /// <param name="dispatcher">The dispatcher that owns the render callbacks.</param>
        /// <exception cref="ArgumentNullException"><paramref name="dispatcher"/> is <see langword="null"/>.</exception>
        public WpfHostFrameDriver(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        /// <inheritdoc />
        public void Attach(Action onFrame)
        {
            if (onFrame is null) throw new ArgumentNullException(nameof(onFrame));
            if (!_dispatcher.CheckAccess())
                throw new InvalidOperationException("WpfHostFrameDriver.Attach must be called on its dispatcher thread.");
            if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
                throw new InvalidOperationException("The WPF dispatcher has shut down.");

            lock (_gate)
            {
                if (_attached)
                    throw new InvalidOperationException("WpfHostFrameDriver is already attached.");

                var generation = ++_generation;
                EventHandler handler = (_, _) => OnRendering(generation);
                _handler = handler;
                Volatile.Write(ref _onFrame, onFrame);
                _attached = true;
                CompositionTarget.Rendering += handler;
            }
        }

        /// <inheritdoc />
        public void Detach()
        {
            EventHandler? handler;
            lock (_gate)
            {
                if (!_attached) return;
                _attached = false;
                _generation++;

                // 先摘回调：晚到的事件即使仍被派发也不会进入调用方。
                Volatile.Write(ref _onFrame, null);
                handler = _handler;
                _handler = null;
            }

            if (handler is null) return;

            if (_dispatcher.CheckAccess())
            {
                CompositionTarget.Rendering -= handler;
                return;
            }

            if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
            try
            {
                _dispatcher.BeginInvoke(
                    DispatcherPriority.Send,
                    new Action(() => CompositionTarget.Rendering -= handler));
            }
            catch (InvalidOperationException)
            {
                // 调度器在检查与投递之间关闭：事件不会再从它派发。
            }
        }

        private void OnRendering(int generation)
        {
            if (Volatile.Read(ref _generation) != generation) return;
            var callback = Volatile.Read(ref _onFrame);
            if (callback is not null) callback();
        }

        // 有真实的呈现源（窗口）时渲染事件才会持续派发；headless 测试没有窗口，保持定时 pacer。
        internal static bool IsRenderHostActive(Dispatcher dispatcher)
        {
            if (dispatcher is null || !dispatcher.CheckAccess()) return false;
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;

            try
            {
                // PresentationSource.CurrentSources 是 IEnumerable，没有 Count。
                foreach (var source in PresentationSource.CurrentSources)
                {
                    if (source is not null) return true;
                }

                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
