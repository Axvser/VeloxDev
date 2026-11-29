namespace VeloxDev.TransitionSystem;

/// <summary>
/// Optional typed companion of <see cref="ISampleable"/> for a value type whose animatable members are all
/// <see cref="double"/>: the assembler hands the interpolated members in a reused buffer and the type writes itself
/// through the typed setter, so neither the members nor the assembled value are boxed on a middle frame.
/// </summary>
/// <remarks>
/// <para>
/// Implementing this interface is optional. A type that does not implement it, or one whose
/// <see cref="DoubleMemberCount"/> does not match its animatable member count, keeps the boxed
/// <see cref="ISampleable"/> path unchanged.
/// </para>
/// <para>
/// The typed path is limited to double members on purpose: it removes the boxing without reaching any reflection over
/// the value type, which keeps the assembly and NativeAOT behaviour of the boxed path intact.
/// </para>
/// </remarks>
public interface IDoubleSampleable
{
    /// <summary>
    /// The number of animatable members, in <see cref="ISampleable.GetAnimatableMembers"/> order, that
    /// <see cref="WriteDoubleFrame"/> consumes. Must equal the member count and every member must be
    /// <see cref="double"/>, or the assembler falls back to the boxed path.
    /// </summary>
    int DoubleMemberCount { get; }

    /// <summary>
    /// Assembles the value from <paramref name="memberValues"/> (length <see cref="DoubleMemberCount"/>, in member
    /// order) and writes it through <paramref name="property"/>, reusing <paramref name="working"/> to cache the
    /// typed setter. Implementations construct through their constructor and call
    /// <see cref="TypedTransitionPropertyExtensions.WriteTyped{T}"/>, e.g.
    /// <c>property.WriteTyped(ref working, target, new Viewport(v[0], v[1], v[2], v[3]))</c>.
    /// The buffer is reused by the assembler across frames, so an implementation must read it and must not retain it.
    /// </summary>
    void WriteDoubleFrame(object target, ITransitionProperty property, ref object? working, double[] memberValues);
}
