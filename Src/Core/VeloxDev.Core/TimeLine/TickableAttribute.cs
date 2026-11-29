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
    }
}
