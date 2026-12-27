namespace VeloxDev.Timing;

/// <summary>
/// Fixed-step sampling that repays what it owes: over any interval the number of steps earned equals
/// <c>floor(elapsed / <see cref="Step"/>)</c>, with no drift and no step silently lost. For consumers whose step
/// count must be exact — physics, fixed-rate integration.
/// </summary>
/// <remarks>
/// Differs from <see cref="IUncompensatedTimeSampler"/> in what it does with the two leftovers. A sub-step
/// remainder is carried to the next call, never rounded away; whole steps that <see cref="MaxStepsPerCall"/> would
/// not let through this call stay owed rather than being discarded, so the count still comes out right and only the
/// burst is spread. Debt is unbounded: this sampler never drops an owed step on its own. Steps are only removed when
/// the caller explicitly asks for it through <see cref="SkipPendingSteps(long)"/>, which counts them in
/// <see cref="SkippedSteps"/>.
/// <para>
/// A rebase of the source (see <see cref="ITimeSource.Epoch"/>) discards the debt instead of repaying it: a
/// backward seek must never produce negative pushes, and a forward one must not inject a burst that never happened.
/// </para>
/// </remarks>
public interface ICompensatingTimeSampler : ITimeSampler
{
    /// <summary>
    /// The fixed interval each step covers. Also what <see cref="TimeSample.Delta"/> reports, because a fixed step
    /// is what the consumer integrates with — the measured interval is deliberately not exposed.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    TimeSpan Step { get; set; }

    /// <summary>
    /// The most steps a single <see cref="Advance"/> may deliver. The excess stays owed, so this bounds the
    /// catch-up burst without affecting the total. <see cref="AdvanceAll"/> ignores this bound and delivers every
    /// pending step.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than one.</exception>
    int MaxStepsPerCall { get; set; }

    /// <summary>
    /// Steps owed but not yet delivered. Reading it after an <see cref="Advance"/> or <see cref="AdvanceAll"/> is
    /// the only way to tell a <see cref="MaxStepsPerCall"/> truncation (non-zero) from the consumer simply having
    /// reached the source's present (zero). Debt is retained without a cap.
    /// </summary>
    long PendingSteps { get; }

    /// <summary>
    /// Fixed steps the source's elapsed time has paid for since the last <see cref="ITimeSampler.Reset"/> or epoch
    /// rebase. Runs ahead of <see cref="DeliveredSteps"/> while debt is owed.
    /// </summary>
    long EarnedSteps { get; }

    /// <summary>
    /// Steps actually reported by <see cref="Advance"/> / <see cref="AdvanceAll"/>, plus steps accounted without
    /// callbacks by <see cref="SkipPendingSteps(long)"/>. The virtual clock is this count times <see cref="Step"/>.
    /// </summary>
    long DeliveredSteps { get; }

    /// <summary>
    /// The sub-step remainder as a fraction of <see cref="Step"/>, in <c>[0, 1)</c>.
    /// </summary>
    double AccumulatorFraction { get; }

    /// <summary>
    /// The <see cref="ITimeSource.Epoch"/> the sampler is currently anchored to. A change signals a rebase (pause,
    /// resume, seek or rate change) and resets the accumulator basis.
    /// </summary>
    long Epoch { get; }

    /// <summary>
    /// Steps accounted without callbacks by <see cref="SkipPendingSteps(long)"/> since the last
    /// <see cref="ITimeSampler.Reset"/>. Cumulative until reset; an epoch rebase does not clear it.
    /// </summary>
    long SkippedSteps { get; }

    /// <summary>
    /// How long until the next step is owed — <see cref="TimeSpan.Zero"/> while steps already are.
    /// </summary>
    /// <remarks>
    /// What a loop waits out between pushes. Sleeping exactly to the boundary is the point of exposing it: the
    /// alternative is waking on a fraction of the step and re-asking, which is both late and a wake-up per poll.
    /// The sub-step remainder is what this reports the complement of, so it is the same quantity the accumulator
    /// carries rather than a second one computed beside it.
    /// </remarks>
    TimeSpan TimeToNextStep { get; }

    /// <summary>
    /// Reports how many steps the caller should push now.
    /// </summary>
    /// <returns>
    /// The step count, at most <see cref="MaxStepsPerCall"/>. Zero when less than one step is owed. The caller
    /// pushes that many times, each with the same fixed <see cref="TimeSample.Delta"/>.
    /// </returns>
    int Advance(out TimeSample sample);

    /// <summary>
    /// Accumulates elapsed time exactly as <see cref="Advance"/> does, then reports every pending step at once with
    /// no <see cref="MaxStepsPerCall"/> bound and leaves <see cref="PendingSteps"/> at zero.
    /// </summary>
    /// <param name="sample">
    /// A sample whose <see cref="TimeSample.Delta"/> is <see cref="Step"/>, whose <see cref="TimeSample.Total"/> is
    /// <see cref="DeliveredSteps"/> times <see cref="Step"/>, and whose <see cref="TimeSample.Step"/> is the
    /// delivered count; <see langword="default"/> when no step is owed or after an epoch rebase reset.
    /// </param>
    /// <returns>The number of steps delivered, or zero when none were owed.</returns>
    long AdvanceAll(out TimeSample sample);

    /// <summary>
    /// Accounts for up to <paramref name="steps"/> owed steps without invoking callbacks, advancing the delivered
    /// count and virtual total as if they had been delivered.
    /// </summary>
    /// <param name="steps">The number of steps to skip; non-positive values are ignored.</param>
    /// <returns>The number of steps actually skipped, clamped to <see cref="PendingSteps"/> when the request exceeds it.</returns>
    /// <remarks>
    /// Does not sample the source: it acts on the debt the sampler currently holds. Callers that want elapsed time
    /// accounted first should call <see cref="Advance"/> or <see cref="AdvanceAll"/> before skipping. Skipped steps
    /// are added to <see cref="SkippedSteps"/>.
    /// </remarks>
    long SkipPendingSteps(long steps);
}
