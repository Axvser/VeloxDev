using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// One entry of a conditional slot provider, seen without its slot type argument.
/// </summary>
/// <remarks>
/// The generic <see cref="ConditionalSlot{TSlot}"/> names its slot type, so a caller holding only an object
/// cannot read <see cref="Slot"/> out of it; this view erases that argument.
/// </remarks>
public interface IConditionalSlot
{
    /// <summary>The entry's label — the selector value it stands for, or a name the provider gave it.</summary>
    public string Name { get; }

    /// <summary>The selector value this entry answers to.</summary>
    public object? Value { get; }

    /// <summary>The slot created for this entry.</summary>
    public ISlotComponent Slot { get; }
}
