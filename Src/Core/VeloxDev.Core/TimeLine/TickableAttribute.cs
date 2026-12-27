namespace VeloxDev.TimeLine
{
    /// <summary>
    /// Enables the instance to run tick-based lifecycle methods in the TimeLine system.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class TickableAttribute(string channel = TickManager.DEFAULT_CHANNEL, int fps = -1) : Attribute
    {
        /// <summary>
        /// The named channel this behaviour will be registered to.
        /// </summary>
        public string Channel { get; } = channel;

        /// <summary>
        /// The target FPS for the channel. -1 means use the channel's existing setting.
        /// </summary>
        public int TargetFPS { get; set; } = fps;

        /// <summary>
        /// Whether the tick loop holds this instance weakly. A weak tickable is not rooted by the static registry:
        /// dropping every other reference stops its callbacks and lets it be collected without
        /// <see cref="ITickable.CloseTickable"/>.
        /// </summary>
        public bool Weak { get; set; }

        /// <summary>
        /// The execution order of this behaviour within its channel, as read through <see cref="ITickableOrder"/>.
        /// Lower values run first; behaviours with equal order run in registration order. Defaults to 0.
        /// </summary>
        public int Order { get; set; }

        /// <summary>
        /// The thread this behaviour's hooks run on. Defaults to <see cref="TickThreadMode.Owner"/>, which captures
        /// <see cref="SynchronizationContext.Current"/> when <see cref="ITickable.InitializeTickable"/> runs and
        /// dispatches the hooks on that context (falling back to the pump thread when no context was captured).
        /// </summary>
        public TickThreadMode ThreadMode { get; set; } = TickThreadMode.Owner;

        /// <summary>
        /// How the channel delivers due fixed steps. Defaults to <see cref="TickFixedMode.Step"/>. Generated
        /// <see cref="ITickable.InitializeTickable"/> code passes this value to
        /// <see cref="TickManager.SetFixedUpdateMode(TickFixedMode, string)"/> before registration.
        /// </summary>
        /// <remarks>
        /// The generated class always declares and implements both the FixedUpdate and FixedBatch hooks; the channel's
        /// mode decides which one runs, so toggling this value never requires moving code between hooks.
        /// </remarks>
        public TickFixedMode FixedMode { get; set; } = TickFixedMode.Step;
    }
}
