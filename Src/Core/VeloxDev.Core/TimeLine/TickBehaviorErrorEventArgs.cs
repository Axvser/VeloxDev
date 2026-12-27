using System;
namespace VeloxDev.TimeLine;

public sealed class TickBehaviorErrorEventArgs(string channelName, string stage, Exception exception) : EventArgs
{
    /// <summary>The channel the error happened on.</summary>
    public string ChannelName { get; } = channelName;

    /// <summary>
    /// The stage that threw: Awake, Start, Update, LateUpdate, FixedUpdate, FixedBatch, Exit, FixedMode, MainThread,
    /// ThreadMode, FrameDriver, OwnerPost or Pump.
    /// </summary>
    public string Stage { get; } = stage;

    /// <summary>The exception that was thrown.</summary>
    public Exception Exception { get; } = exception;
}
