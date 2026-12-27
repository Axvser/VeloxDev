using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using VeloxDev.Timing;

namespace VeloxDev.TimeLine
{
    /// <summary>The tick loop: fixed-rate channels that drive <c>ITickable</c> objects.</summary>
    public static class TickManager
    {
        #region Constants

        internal const int MIN_SLEEP_MS = 1;
        private const int OWNER_SYNC_TIMEOUT_MS = 200;
        internal const int DEFAULT_RESTART_CHECK_INTERVAL_MS = 5;
        internal const int RESTART_SHUTDOWN_TIMEOUT_MS = 1000;
        internal const int RESTART_QUEUE_CLEAR_TIMEOUT_MS = 500;
        internal const int THREAD_INACTIVITY_TIMEOUT_MS = 2000;

        internal const int MIN_FPS = 1;
        internal const int MAX_FPS = 1000;
        internal const int DEFAULT_TARGET_FPS = 60;
        internal const int DEFAULT_FIXED_UPDATE_INTERVAL_MS = 16;

        internal const int DEFAULT_OBJECT_POOL_SIZE = 50;
        // 手写调用入口的编译错误 ID；生成文件用 #pragma warning disable 针对性屏蔽。
        private const string GENERATED_ONLY_DIAGNOSTIC_ID = "VELOXTICK001";

        internal const float DEFAULT_TIME_SCALE = 1.0f;
        internal const int MIN_UPDATE_INTERVAL_MS = 1;
        internal const int MAX_UPDATE_INTERVAL_MS = 1000;
        // Step 模式偿还欠账时两次泵迭代之间至少让出的墙钟毫秒数，避免欠账时零等待热转。
        internal const int FIXED_CATCHUP_YIELD_MS = 1;

        // 睡多久就查一次令牌：既不忙等，也不让一次停止等上一整个间隔（最低目标帧率下预算有一秒长）。
        internal const int MAX_SLEEP_CHUNK_MS = 50;

        internal static readonly long OwnerSyncTimeoutTicks =
            (long)(OWNER_SYNC_TIMEOUT_MS * (double)Stopwatch.Frequency / 1000d);

        /// <summary>The channel name used when none is given.</summary>
        public const string DEFAULT_CHANNEL = "default";

        #endregion


        #region Configuration

        /// <summary>
        /// Uses async/await + Task.Delay instead of native Threads to drive the frame loop.
        /// Automatically enabled on platforms that do not support Thread (WASM, iOS NativeAOT, etc.).
        /// </summary>
        /// <remarks>
        /// Applies to the built-in timer pump only, and only when no host frame driver is attached or it runs the
        /// channel normally; an owner-context pump always uses the shared timer wait on the context-posted path.
        /// </remarks>
        public static bool UseAsyncLoop { get; set; } =
#if NET5_0_OR_GREATER
            OperatingSystem.IsBrowser() || OperatingSystem.IsIOS();
#else
            true;
#endif

        #endregion

        #region Channel management

        private static readonly ConcurrentDictionary<string, LoopChannel> _channels = new();
        // 只串行化注册表的创建与移除；读取（查询面、ChannelNames）仍直接走 ConcurrentDictionary。
        private static readonly object _channelRegistryGate = new();

        private static LoopChannel GetOrCreateChannel(string name)
        {
            lock (_channelRegistryGate)
            {
                while (true)
                {
                    if (_channels.TryGetValue(name, out var existing) && !existing.IsRemoved)
                        return existing;

                    if (existing is not null)
                        RemoveFromRegistry(name, existing);

                    var created = new LoopChannel(name);
                    created.Started += (s, e) => OnChannelStarted?.Invoke(s, new TickChannelEventArgs(name));
                    created.Paused += (s, e) => OnChannelPaused?.Invoke(s, new TickChannelEventArgs(name));
                    created.Resumed += (s, e) => OnChannelResumed?.Invoke(s, new TickChannelEventArgs(name));
                    created.Stopped += (s, e) => OnChannelStopped?.Invoke(s, new TickChannelEventArgs(name));
                    _channels[name] = created;
                    return created;
                }
            }
        }

        private static void RemoveFromRegistry(string name, LoopChannel channel)
        {
            ((System.Collections.Generic.ICollection<KeyValuePair<string, LoopChannel>>)_channels)
                .Remove(new KeyValuePair<string, LoopChannel>(name, channel));
        }

        /// <summary>
        /// Removes a stopped channel from the process-wide registry and releases its registered behaviours.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Returns <c>false</c> when <paramref name="channel"/> does not exist or is still running; stop it and wait
        /// for the stop to complete first. On success the channel leaves <see cref="ChannelNames"/> and every query
        /// treats it as absent. The channel's configured host frame driver is cleared, and an attached driver is
        /// detached. The channel's bound owner context is released so a recreated channel binds afresh.
        /// </para>
        /// <para>
        /// Behaviours still registered are torn down synchronously in dispatch order: each receives
        /// <see cref="ITickableLifecycle.InvokeExit"/>, with every hook's exception isolated and reported through
        /// <see cref="OnBehaviorError"/> (stage <c>Exit</c>) before it is released. On a channel with a bound owner
        /// context, an owner behaviour's hook is marshaled to that context when the caller is not on it (falling back
        /// to the calling thread if the context does not dispatch within the wait budget), and background behaviours
        /// run on the background path; on a channel without an owner context the hook runs on the calling thread.
        /// Unsettled register/unregister operations and queued main-thread actions are discarded without running
        /// hooks. No <see cref="OnChannelStopped"/> event is raised.
        /// </para>
        /// <para>
        /// A later <see cref="Start"/>, generated <see cref="ITickable.InitializeTickable"/>, or other command with the
        /// same name creates a fresh channel with default configuration and no behaviours.
        /// </para>
        /// </remarks>
        public static bool RemoveChannel(string channel)
        {
            LoopChannel? channelInstance;
            lock (_channelRegistryGate)
            {
                if (!_channels.TryGetValue(channel, out channelInstance)) return false;
                if (!channelInstance.TryBeginRemoval()) return false;
                RemoveFromRegistry(channel, channelInstance);
            }

            channelInstance!.CompleteRemoval();
            return true;
        }

        /// <summary>Gets the names of all created channels.</summary>
        public static IEnumerable<string> ChannelNames => _channels.Keys;

        #endregion

        #region Global events

        public static event EventHandler<TickChannelEventArgs>? OnChannelStarted;
        public static event EventHandler<TickChannelEventArgs>? OnChannelPaused;
        public static event EventHandler<TickChannelEventArgs>? OnChannelResumed;
        public static event EventHandler<TickChannelEventArgs>? OnChannelStopped;

        /// <summary>
        /// Raised on the thread executing the behavior or queued action when it throws. The loop keeps running;
        /// without a subscriber the error is only written to <see cref="Debug"/>, which Release builds drop.
        /// </summary>
        public static event EventHandler<TickBehaviorErrorEventArgs>? OnBehaviorError;

        internal static void ReportBehaviorError(string channel, string stage, Exception exception)
        {
            Debug.WriteLine($"[{channel}] {stage} error: {exception.Message}");
            try { OnBehaviorError?.Invoke(null, new TickBehaviorErrorEventArgs(channel, stage, exception)); }
            catch (Exception ex) { Debug.WriteLine($"[{channel}] OnBehaviorError handler failed: {ex.Message}"); }
        }

        #endregion

        #region Lifecycle management

        /// <summary>
        /// Starts the named channel, creating it when it does not exist. Starting a running channel is a no-op.
        /// </summary>
        public static void Start(string channel = DEFAULT_CHANNEL)
        {
            while (!GetOrCreateChannel(channel).Start()) { }
        }

        /// <summary>
        /// Stops the named channel and waits up to one second for its pump to exit.
        /// </summary>
        /// <remarks>
        /// Stopping an absent or stopped channel is a no-op. This overload does not report whether the pump actually
        /// exited within the shutdown budget; use <see cref="TryStopAsync(string)"/> when that result matters.
        /// Stopping also stops whichever frame driver is active: a host driver is detached (and reattached by a later
        /// start) while the built-in timer pump is cancelled. Stopping never runs behaviour lifecycle hooks:
        /// registered behaviours survive a stop or restart. Use <see cref="RemoveChannel(string)"/> to tear a stopped
        /// channel down.
        /// </remarks>
        public static Task StopAsync(string channel = DEFAULT_CHANNEL) => TryStopAsync(channel);

        /// <summary>
        /// Stops the named channel and reports whether its pump confirmed exit within the shutdown budget.
        /// </summary>
        /// <returns>
        /// <c>true</c> when the channel is absent, was not running, or its pump exited within 1000 ms; <c>false</c>
        /// when the pump was still running after the budget elapsed.
        /// </returns>
        /// <remarks>
        /// <para>
        /// The channel is marked stopped and its counters and queues are reset even when the result is <c>false</c>;
        /// the shutdown result only distinguishes a confirmed pump exit from a timed-out wait. The channel itself
        /// remains registered (stopped) until <see cref="RemoveChannel(string)"/> removes it, and a later
        /// <see cref="Start(string)"/> reuses it with its registered behaviours.
        /// </para>
        /// <para>
        /// Behaviour lifecycle hooks are not run by a stop. As with <see cref="StopAsync(string)"/>, querying an
        /// absent channel returns <c>true</c> without creating it. An attached host frame driver is detached and a
        /// later start reattaches the same configured driver.
        /// </para>
        /// </remarks>
        public static Task<bool> TryStopAsync(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.TryStopAsync() : Task.FromResult(true);

        public static void Pause(string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).Pause();

        public static void Resume(string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).Resume();

        public static Task RestartAsync(string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).RestartAsync();

        public static void TogglePause(string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).TogglePause();

        /// <summary>
        /// Registers a behaviour for generated <see cref="ITickable.InitializeTickable"/> code.
        /// </summary>
        /// <param name="behavior">The behaviour to register.</param>
        /// <param name="channel">The channel to register on, creating it when it does not exist.</param>
        /// <param name="threadMode">The thread the hooks run on.</param>
        /// <param name="ownerContext">The synchronization context captured by the generated entry point.</param>
        /// <remarks>
        /// Generated code only. Call the generated <see cref="ITickable.InitializeTickable"/> instead of calling this
        /// method directly.
        /// </remarks>
        // Obsolete(error: true) 发 CS0619 且无法被 pragma 抑制；Experimental 的诊断可按 ID 在生成文件里屏蔽。
        [Experimental(GENERATED_ONLY_DIAGNOSTIC_ID)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void RegisterGeneratedBehaviour(
            ITickable behavior,
            string channel,
            TickThreadMode threadMode,
            SynchronizationContext? ownerContext)
            => RegisterBehaviour(behavior, channel, threadMode, ownerContext);

        /// <summary>
        /// Registers a behaviour weakly for generated <see cref="ITickable.InitializeTickable"/> code.
        /// </summary>
        /// <param name="behavior">The behaviour to register without rooting it.</param>
        /// <param name="channel">The channel to register on, creating it when it does not exist.</param>
        /// <param name="threadMode">The thread the hooks run on.</param>
        /// <param name="ownerContext">The synchronization context captured by the generated entry point.</param>
        /// <remarks>
        /// Generated code only. Call the generated <see cref="ITickable.InitializeTickable"/> instead of calling this
        /// method directly.
        /// </remarks>
        [Experimental(GENERATED_ONLY_DIAGNOSTIC_ID)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void RegisterGeneratedBehaviourWeak(
            ITickable behavior,
            string channel,
            TickThreadMode threadMode,
            SynchronizationContext? ownerContext)
            => RegisterBehaviourWeak(behavior, channel, threadMode, ownerContext);

        /// <summary>
        /// Unregisters a behaviour for generated <see cref="ITickable.CloseTickable"/> code.
        /// </summary>
        /// <param name="behavior">The behaviour to unregister.</param>
        /// <param name="channel">The channel to unregister from.</param>
        /// <remarks>
        /// Generated code only. Call the generated <see cref="ITickable.CloseTickable"/> instead of calling this method
        /// directly.
        /// </remarks>
        [Experimental(GENERATED_ONLY_DIAGNOSTIC_ID)]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void UnregisterGeneratedBehaviour(ITickable behavior, string channel = DEFAULT_CHANNEL)
        {
            UnregisterBehaviour(behavior, channel);
        }

        // 强注册入队：由泵迭代按 FIFO 结算，注册只跑 Awake，Start 延后到首次帧阶段前。
        internal static void RegisterBehaviour(ITickable behavior, string channel = DEFAULT_CHANNEL)
        {
            while (!GetOrCreateChannel(channel).RegisterBehaviour(behavior)) { }
        }

        // 带线程模式与宿主上下文的强注册；未绑定上下文（含 null）回落后台路径。
        internal static void RegisterBehaviour(
            ITickable behavior,
            string channel,
            TickThreadMode threadMode,
            SynchronizationContext? ownerContext)
        {
            while (!GetOrCreateChannel(channel).RegisterBehaviour(behavior, threadMode, ownerContext)) { }
        }

        // 带线程模式的强注册，取调用线程当前的 SynchronizationContext。
        internal static void RegisterBehaviour(ITickable behavior, string channel, TickThreadMode threadMode)
            => RegisterBehaviour(behavior, channel, threadMode, SynchronizationContext.Current);

        // 弱注册入队：通道只弱持有行为，所有者释放后条目随对象回收消失。
        internal static void RegisterBehaviourWeak(ITickable behavior, string channel = DEFAULT_CHANNEL)
        {
            while (!GetOrCreateChannel(channel).RegisterBehaviourWeak(behavior)) { }
        }

        // 带线程模式与宿主上下文的弱注册。
        internal static void RegisterBehaviourWeak(
            ITickable behavior,
            string channel,
            TickThreadMode threadMode,
            SynchronizationContext? ownerContext)
        {
            while (!GetOrCreateChannel(channel).RegisterBehaviourWeak(behavior, threadMode, ownerContext)) { }
        }

        // 带线程模式的弱注册，取调用线程当前的 SynchronizationContext。
        internal static void RegisterBehaviourWeak(ITickable behavior, string channel, TickThreadMode threadMode)
            => RegisterBehaviourWeak(behavior, channel, threadMode, SynchronizationContext.Current);

        // 注销入队：结算时跑 Exit 后移出存储；未注册实例的空操作。
        internal static void UnregisterBehaviour(ITickable behavior, string channel = DEFAULT_CHANNEL)
        {
            while (!GetOrCreateChannel(channel).UnregisterBehaviour(behavior)) { }
        }

        #endregion

        #region Configuration API

        /// <summary>
        /// Attaches, replaces or detaches the host frame driver of the named channel, creating the channel when it
        /// does not exist.
        /// </summary>
        /// <param name="driver">
        /// The host driver that drives this channel's frames, or <see langword="null"/> to detach the host driver and
        /// restore the built-in timer pump.
        /// </param>
        /// <param name="channel">The channel whose driver changes.</param>
        /// <remarks>
        /// <para>
        /// A channel has exactly one active frame driver: the built-in timer pump by default, or the host driver
        /// supplied here. Passing a driver replaces the active driver — while it stays attached the timer pump is not
        /// started and does not wake, so the two never drive the channel together. Passing <see langword="null"/>
        /// detaches the host driver and restores the built-in timer pump when the channel is running.
        /// </para>
        /// <para>
        /// The change is hot-pluggable: it applies to a running channel without stopping it and preserves the time
        /// bus (pause and rate), the fixed-step accumulator, the update deadline, registered behaviours and
        /// statistics. The old driver is invalidated before it is detached, so callbacks it delivers after detach
        /// never run hooks; a pending wait or posted iteration from the old driver is discarded. On attach the
        /// update deadline is kept unless it is already overdue by a full target-frame period, in which case it is
        /// re-anchored one period ahead so a driver swap does not produce a burst of catch-up frames; the fixed-step
        /// debt is retained and repaid under the sampler's existing <see cref="SetFixedUpdateMaxSteps(int, string)"/>
        /// slicing.
        /// </para>
        /// <para>
        /// If the channel is stopped, the driver is stored and attached by the next <see cref="Start(string)"/>;
        /// stopping a running channel with a driver attached calls <see cref="ITickFrameDriver.Detach"/> and a later
        /// start reattaches the same driver. Setting the currently configured driver instance again is a no-op.
        /// <see cref="SetUseAsyncLoop(bool, string)"/> applies to the built-in timer pump only.
        /// </para>
        /// </remarks>
        public static void SetFrameDriver(ITickFrameDriver? driver, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetFrameDriver(driver);

        /// <summary>
        /// Returns the host frame driver configured for the named channel, or <see langword="null"/> when the channel
        /// does not exist or uses the built-in timer pump.
        /// </summary>
        /// <remarks>
        /// This is a query and never creates a channel as a side effect. The returned driver is the configured
        /// instance, whether the channel is currently running with it attached or stopped.
        /// </remarks>
        public static ITickFrameDriver? GetFrameDriver(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.FrameDriver : null;

        public static void SetTargetFPS(int fps, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetTargetFPS(fps);

        public static void SetFixedUpdateInterval(int intervalMs, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetFixedUpdateInterval(intervalMs);

        /// <summary>
        /// Sets the most fixed steps the channel's pump may deliver from one sampling call in
        /// <see cref="TickFixedMode.Step"/> mode.
        /// </summary>
        /// <remarks>
        /// Steps beyond this bound stay owed rather than being discarded, so the total count is unaffected and only
        /// the size of a single catch-up burst is capped; the sampler never drops owed steps. In
        /// <see cref="TickFixedMode.Batch"/> mode one wake delivers every owed step as one batch and ignores this
        /// bound. The value is applied before the next fixed-step sample. Values below 1 are ignored, matching
        /// <see cref="SetFixedUpdateInterval(int, string)"/>.
        /// </remarks>
        public static void SetFixedUpdateMaxSteps(int maxStepsPerCall, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetFixedUpdateMaxSteps(maxStepsPerCall);

        /// <summary>
        /// Sets how the named channel delivers due fixed steps, creating the channel when it does not exist.
        /// </summary>
        /// <param name="mode">The fixed-step delivery mode; values outside the declared members behave as <see cref="TickFixedMode.Step"/>.</param>
        /// <param name="channel">The channel whose fixed-step mode is bound.</param>
        /// <remarks>
        /// <para>
        /// The mode is channel-wide and defaults to <see cref="TickFixedMode.Step"/>, but it is unbound until the
        /// first call to this method. That first call binds the channel to the requested mode; once bound, a call
        /// with a different value reports <see cref="OnBehaviorError"/> with <c>Stage = "FixedMode"</c> and keeps the
        /// existing mode, whether or not the channel is currently running. A repeated call with the same value is a
        /// no-op. The bound mode is read by the pump from its next iteration on, so a running channel picks it up
        /// without a restart.
        /// </para>
        /// <para>
        /// Generated <see cref="ITickable.InitializeTickable"/> code always calls this method with its
        /// <see cref="TickableAttribute.FixedMode"/> value before registration, so two behaviours declaring different
        /// modes for the same channel conflict at the second binding.
        /// </para>
        /// </remarks>
        public static void SetFixedUpdateMode(TickFixedMode mode, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetFixedUpdateMode(mode);

        /// <summary>
        /// Requests that the named channel account for up to <paramref name="steps"/> still-undelivered fixed steps
        /// without invoking hooks.
        /// </summary>
        /// <param name="steps">The maximum number of owed steps to skip; non-positive values are ignored.</param>
        /// <param name="channel">The channel whose owed fixed steps are skipped; an absent channel is not created.</param>
        /// <remarks>
        /// <para>
        /// The request is accumulated atomically and consumed by the pump, so it is safe to call from any thread,
        /// including from inside a fixed hook. Each consumption skips at most the steps currently owed: the delivered
        /// step count and virtual total advance by the skipped count and the cumulative skipped count is reported by
        /// <see cref="TickChannelStatistics.FixedSkippedSteps"/>. Requests still pending when the channel stops or
        /// restarts are discarded. This is a command on an existing channel and never creates one.
        /// </para>
        /// <para>
        /// In <see cref="TickFixedMode.Step"/> mode the steps already counted for the current
        /// <see cref="SetFixedUpdateMaxSteps(int, string)"/> slice are delivered and cannot be cancelled by a skip
        /// request; the request applies to the debt left for later iterations and is picked up between steps of the
        /// current loop and at the next wake. In <see cref="TickFixedMode.Batch"/> mode a wake drains every pending
        /// step as one batch, so there is normally nothing left to skip and the request is a no-op.
        /// </para>
        /// </remarks>
        public static void SkipFixedSteps(long steps, string channel = DEFAULT_CHANNEL)
        {
            if (steps <= 0) return;
            if (_channels.TryGetValue(channel, out var existing)) existing.SkipFixedSteps(steps);
        }

        /// <summary>
        /// Sets the per-frame time budget used to count long Update frames on the named channel, creating the
        /// channel when it does not exist.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A produced Update frame whose wall-clock interval since the previous produced Update frame exceeds the
        /// budget increments <see cref="TickChannelStatistics.LongFrameCount"/>. A budget of zero or less disables
        /// budget accounting (the count stops increasing; it is not cleared). The value is handed to the pump thread
        /// and takes effect before the next frame. Positive values are converted to <see cref="Stopwatch"/> ticks and
        /// rounded up to at least one tick; the applied value is reported by
        /// <see cref="TickChannelStatistics.FrameBudgetMilliseconds"/>.
        /// </para>
        /// <para>
        /// The budget is configuration and survives a stop/restart; it resets only when the channel is removed and
        /// recreated.
        /// </para>
        /// </remarks>
        public static void SetFrameBudget(TimeSpan budget, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetFrameBudget(budget);

        public static void SetTimeScale(float timeScale, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetTimeScale(timeScale);

        public static void ExecuteOnMainThread(Action action, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).ExecuteOnMainThread(action);

        /// <summary>
        /// Sets whether the specified channel uses async/await instead of native Threads to drive the frame loop.
        /// Overrides the global <see cref="UseAsyncLoop"/> setting.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the channel is already running.</exception>
        public static void SetUseAsyncLoop(bool useAsyncLoop, string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).SetUseAsyncLoop(useAsyncLoop);

        /// <summary>
        /// Clears the specified channel's independent override, falling back to the global <see cref="UseAsyncLoop"/>.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the channel is already running.</exception>
        public static void ClearUseAsyncLoopOverride(string channel = DEFAULT_CHANNEL)
            => GetOrCreateChannel(channel).ClearUseAsyncLoopOverride();

        #endregion

        #region Status queries

        public static bool IsRunning(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) && c.IsRunning;

        public static bool IsPaused(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) && c.IsPaused;

        public static int CurrentFPS(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.CurrentFPS : 0;

        public static int TargetFPS(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.TargetFPS : DEFAULT_TARGET_FPS;

        public static TimeSpan TotalTime(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.TotalTime : TimeSpan.Zero;

        public static long TotalTimeMs(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.TotalTimeMs : 0;

        public static long TotalFrames(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.TotalFrames : 0;

        public static int ActiveBehaviorCount(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.ActiveBehaviorCount : 0;

        public static float TimeScale(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.TimeScale : DEFAULT_TIME_SCALE;

        /// <summary>
        /// The time source a channel's frames advance on, or null when that channel does not exist yet.
        /// </summary>
        /// <remarks>
        /// This is what lets an animation share a channel's transport: passing it to the snapshot's
        /// <c>Execute(target, timeline)</c> overload anchors the animation to the same clock, so one
        /// <c>Pause()</c> on the channel stops the frame callbacks and the animation together and the channel's rate
        /// multiplies both. Null is the honest answer for a channel that was never started — a query must not create
        /// one as a side effect.
        /// </remarks>
        public static ITimeSourceControl? Bus(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.Bus : null;

        /// <summary>
        /// Returns a snapshot of the named channel's frame statistics, or <see langword="null"/> when the channel
        /// does not exist.
        /// </summary>
        /// <remarks>
        /// This is a query and never creates a channel as a side effect, matching <see cref="Bus(string)"/>. A stopped
        /// channel that has not been removed still exists and reports zeroed counters; querying from another thread
        /// while the channel runs is safe. Percentile computation copies the interval window on the calling thread.
        /// </remarks>
        public static TickChannelStatistics? GetStatistics(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.GetStatistics() : null;

        public static string SystemStatus(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) ? c.SystemStatus : "Stopped";

        public static bool IsUpdateThreadAlive(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) && c.IsUpdateThreadAlive;

        public static bool IsFixedUpdateThreadAlive(string channel = DEFAULT_CHANNEL)
            => _channels.TryGetValue(channel, out var c) && c.IsFixedUpdateThreadAlive;

        #endregion
    }

}
