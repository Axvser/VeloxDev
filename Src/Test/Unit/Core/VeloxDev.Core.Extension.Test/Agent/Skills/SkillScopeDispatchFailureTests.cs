using System;
using System.Collections.Generic;
using System.Threading;
using VeloxDev.AI;
using VeloxDev.AI.Skills;

namespace VeloxDev.Core.Extension.Test.Agent.Skills;

/// <summary>
/// Discovery marshals its result onto the host's UI thread with a blocking send. A shutdown dispatcher
/// must not escape <see cref="SkillScope.Refresh"/> after discovery and leave the scope half-committed.
/// </summary>
[TestClass]
public class SkillScopeDispatchFailureTests
{
    /// <summary>
    /// The send throws. Refresh must not throw, and the version must not move — nothing was committed, so
    /// a provider caching against it must keep seeing the same discovered set.
    /// </summary>
    [TestMethod]
    public void RefreshingOnAShutdownDispatcher_DoesNotThrowOrCommit()
    {
        var scope = new SkillScope()
            .WithSource(new OneSkillSource())
            .WithSynchronizationContext(new ThrowingContext());

        var before = scope.Version;
        scope.Refresh();

        Assert.AreEqual(before, scope.Version, "a discovery that never reached the UI must not be committed");
    }

    // 调度器已关闭的上下文：投递和发送都抛。
    private sealed class ThrowingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("the dispatcher is shut down");

        public override void Send(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("the dispatcher is shut down");
    }

    // 只发现一个技能，不读取任何正文。
    private sealed class OneSkillSource : ISkillSource
    {
        public SkillSourceKind Kind => SkillSourceKind.File;

        public IReadOnlyList<SkillDescriptor> Discover() =>
            [new SkillDescriptor { Name = "alpha", Description = "first", Source = SkillSourceKind.File }];

        public string? ReadBody(string skillName, AgentLanguages language) => null;

        public string? ReadResource(string skillName, string relativePath, AgentLanguages language) => null;
    }
}
