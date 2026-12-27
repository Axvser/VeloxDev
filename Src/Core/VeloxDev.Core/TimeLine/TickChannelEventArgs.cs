using System;
namespace VeloxDev.TimeLine;

public sealed class TickChannelEventArgs(string channelName) : EventArgs
{
    /// <summary>The channel the event belongs to.</summary>
    public string ChannelName { get; } = channelName;
}
