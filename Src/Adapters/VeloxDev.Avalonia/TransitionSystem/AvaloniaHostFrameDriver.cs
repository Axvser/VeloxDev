using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using VeloxDev.TimeLine;

namespace VeloxDev.TransitionSystem
{
    /// <summary>
    /// Delivers one frame per Avalonia render pass through <see cref="TopLevel.RequestAnimationFrame(Action{TimeSpan})"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Create the driver and call <see cref="Attach"/> on the Avalonia UI thread; <see cref="Attach"/> throws
    /// <see cref="InvalidOperationException"/> when called off that thread or when the driver is already attached.
    /// Each attach requests one animation frame through the <see cref="TopLevel"/>; the frame callback re-requests the
    /// next frame with a delegate cached per driver, so steady-state frames allocate nothing on the driver side.
    /// Avalonia's own render scheduling still allocates its shared render operation per render pass.
    /// </para>
    /// <para>
    /// If the callback throws, the driver detaches itself before the exception propagates, so a faulting callback
    /// cannot leave a subscription requesting frames forever. <see cref="Detach"/> is idempotent, clears the callback
    /// so a late frame is ignored, stops further frame requests, and may be called from any thread.
    /// </para>
    /// <para>
    /// Feed an instance to <see cref="TickManager.SetFrameDriver(ITickFrameDriver?, string)"/> to drive a tick channel
    /// from render frames; <see cref="TransitionInterpreter"/> also uses it with <c>HostFramePacer</c> when a
    /// <see cref="TopLevel"/> can be resolved for the target.
    /// </para>
    /// </remarks>
    public sealed class AvaloniaHostFrameDriver : ITickFrameDriver
    {
        private readonly TopLevel _topLevel;
        private readonly Action<TimeSpan> _onAnimationFrame;
        private readonly object _gate = new();
        private Action? _onFrame;
        private bool _attached;
        private int _generation;
        private int _pendingFrames;

        /// <summary>Creates a driver that requests animation frames through <paramref name="topLevel"/>.</summary>
        /// <param name="topLevel">The top level used as the animation-frame facade.</param>
        /// <exception cref="ArgumentNullException"><paramref name="topLevel"/> is <see langword="null"/>.</exception>
        public AvaloniaHostFrameDriver(TopLevel topLevel)
        {
            _topLevel = topLevel ?? throw new ArgumentNullException(nameof(topLevel));
            _onAnimationFrame = OnAnimationFrame;
        }

        /// <summary>Creates a driver for a <see cref="TopLevel"/> reachable from <paramref name="target"/>, if any.</summary>
        /// <param name="target">The transition target or tick owner used to resolve a top level.</param>
        /// <param name="driver">The created driver when the method returns <see langword="true"/>; otherwise <see langword="null"/>.</param>
        /// <returns><see langword="true"/> when a top level was resolved and a driver was created; otherwise <see langword="false"/>.</returns>
        /// <remarks>
        /// <para>
        /// A <see cref="Visual"/> target resolves its own top level through <see cref="TopLevel.GetTopLevel(Visual)"/>.
        /// Any other target falls back to the application lifetime: the first open window of a classic desktop
        /// lifetime, or <see cref="ISingleViewApplicationLifetime.MainView"/> when it is a <see cref="Visual"/>.
        /// Resolution never throws; a detached visual or a target with no application window or view returns
        /// <see langword="false"/>. Call it on the UI thread when the target or application lifetime is UI-owned.
        /// </para>
        /// </remarks>
        public static bool TryCreate(object? target, out AvaloniaHostFrameDriver? driver)
        {
            var topLevel = ResolveTopLevel(target);
            if (topLevel is null)
            {
                driver = null;
                return false;
            }

            driver = new AvaloniaHostFrameDriver(topLevel);
            return true;
        }

        /// <inheritdoc />
        public void Attach(Action onFrame)
        {
            if (onFrame is null) throw new ArgumentNullException(nameof(onFrame));
            if (!Dispatcher.UIThread.CheckAccess())
                throw new InvalidOperationException("AvaloniaHostFrameDriver.Attach must be called on the Avalonia UI thread.");

            lock (_gate)
            {
                if (_attached)
                    throw new InvalidOperationException("AvaloniaHostFrameDriver is already attached.");

                _onFrame = onFrame;
                _attached = true;
                _generation++;
                _pendingFrames++;
                try
                {
                    _topLevel.RequestAnimationFrame(_onAnimationFrame);
                }
                catch (Exception)
                {
                    DetachLocked();
                    throw;
                }
            }
        }

        /// <inheritdoc />
        public void Detach()
        {
            lock (_gate)
            {
                if (!_attached) return;
                DetachLocked();
            }
        }

        private void OnAnimationFrame(TimeSpan timestamp)
        {
            Action? callback;
            int generation;
            lock (_gate)
            {
                if (!_attached || _pendingFrames <= 0) return;
                _pendingFrames--;
                // 摘除/重新挂接后，旧请求回调可能仍在队列里；只消费到当前挂接真正请求的那一拍。
                if (_pendingFrames > 0) return;
                callback = _onFrame;
                generation = _generation;
            }

            if (callback is null) return;

            try
            {
                callback();
            }
            catch (Exception)
            {
                // 回调抛异常时就地摘除，避免这一帧之后继续为坏状态续订。
                lock (_gate)
                {
                    if (_generation == generation) DetachLocked();
                }
                throw;
            }

            lock (_gate)
            {
                // 回调期间若已摘除，或摘除后重新挂接，由新状态自己请求帧，这里不再续订。
                if (!_attached || _generation != generation) return;
                _pendingFrames++;
                try
                {
                    _topLevel.RequestAnimationFrame(_onAnimationFrame);
                }
                catch (Exception)
                {
                    DetachLocked();
                    throw;
                }
            }
        }

        // 先清回调：已经排队的一帧即使仍被派发也会直接返回；世代号让旧回调不会给新挂接续订。
        private void DetachLocked()
        {
            _attached = false;
            _onFrame = null;
            _generation++;
        }

        private static TopLevel? ResolveTopLevel(object? target)
        {
            if (target is null) return null;

            if (target is Visual visual)
            {
                try
                {
                    return TopLevel.GetTopLevel(visual);
                }
                catch (Exception)
                {
                    // 脱离可视树或来自别的运行时的 Visual 视为没有 TopLevel。
                    return null;
                }
            }

            try
            {
                switch (Application.Current?.ApplicationLifetime)
                {
                    case IClassicDesktopStyleApplicationLifetime desktop:
                        foreach (var window in desktop.Windows)
                        {
                            if (window is not null) return window;
                        }
                        return null;

                    case ISingleViewApplicationLifetime singleView when singleView.MainView is Visual mainView:
                        return TopLevel.GetTopLevel(mainView);

                    default:
                        return null;
                }
            }
            catch (Exception)
            {
                // 生命周期枚举时关闭或平台尚未初始化：视为没有可用 TopLevel。
                return null;
            }
        }
    }
}
