namespace VeloxDev.WorkflowSystem;


/// <summary>The connection capacity of a slot in each direction (a flags enum).</summary>
[Flags]
public enum SlotChannel : int
{
    None = 0,

    OneTarget = 1,

    OneSource = 2,

    OneBoth = OneTarget | OneSource,

    MultipleTargets = 4,

    MultipleSources = 8,

    MultipleBoth = MultipleTargets | MultipleSources
}
