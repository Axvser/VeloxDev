namespace VeloxDev.WorkflowSystem;


/// <summary>The runtime state of a slot (a flags enum, so states can combine).</summary>
[Flags]
public enum SlotState : int
{
    StandBy = 1,

    PreviewSender = 2,

    PreviewReceiver = 4,

    Sender = 8,

    Receiver = 16
}
