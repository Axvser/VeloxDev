using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Pipelines;

namespace VeloxDev.Core.Extension.Test.Agent.Pipelines;

/// <summary>
/// The pipeline's two shared-state edges: buffered text must survive a dispatch that never happened, and
/// the stage list must not be invalidated under an enumerator when a stage is appended.
/// </summary>
[TestClass]
public class PipelineConcurrencyTests
{
    /// <summary>
    /// A text batch is buffered, then the UI dispatch throws before writing it. The text must stay buffered
    /// so the next boundary still delivers it rather than losing the answer.
    /// </summary>
    [TestMethod]
    public async Task AFailedTextDispatch_KeepsTheBatchForTheNextBoundary()
    {
        SynchronizationContext? context = new ThrowingContext();
        var transcript = new AgentTranscript();
        var pipeline = new AgentPipeline().Use(new TextPipeline(() => transcript, () => context));

        await pipeline.PublishAsync(new AgentTextDelta("hello"));
        Assert.IsEmpty(transcript.Entries, "precondition: the dispatch failed, so nothing was written");

        context = null;
        await pipeline.PublishAsync(new AgentTurnCompleted(AgentRunKind.Streaming, null, TimeSpan.Zero));

        var answer = transcript.Entries.Single(e => e.Role == AgentTranscriptRole.Assistant);
        Assert.AreEqual("hello", answer.Text, "the buffered batch must reach the next boundary");
    }

    /// <summary>
    /// A caller may hold an enumerator over <see cref="AgentPipeline.Stages"/> and append a stage from
    /// another thread; the captured snapshot must not be invalidated.
    /// </summary>
    [TestMethod]
    public void AnEnumeratorOverStages_SurvivesAnAppendedStage()
    {
        var pipeline = new AgentPipeline();
        pipeline.Use(new DelegateAgentPipelineStage((e, next, ct) => next(e)));

        var captured = pipeline.Stages;
        using var enumerator = captured.GetEnumerator();
        Assert.IsTrue(enumerator.MoveNext(), "precondition: the enumerator is mid-list");

        pipeline.Use(new DelegateAgentPipelineStage((e, next, ct) => next(e)));

        Assert.IsFalse(enumerator.MoveNext(), "the enumerator walks the snapshot it captured, not the live list");
    }

    // 调度器已关闭的上下文：每次投递都抛。
    private sealed class ThrowingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("the dispatcher is shut down");
    }
}
