using System;
using System.Collections.Generic;
using VeloxDev.AI;

namespace VeloxDev.Core.Test.AI;

/// <summary>
/// <see cref="AIContextTreeRegistry.PathFor"/> must answer even when reading a fragment keeps changing the
/// registry. The index is built outside the lock on purpose (reading a fragment can run another assembly's module
/// initializer, which registers and takes that very lock), so a fragment that registers while it is being read
/// makes the version change on every attempt — retrying for a fixed number of rounds and discarding each built
/// index then returns nothing at all.
/// </summary>
[TestClass]
[DoNotParallelize]   // 探针要独占这一次索引重建，并把它登记的分片原样收回
public class AIContextTreePathForTests
{
    private const string ProbeAssembly = "VeloxDev.Core.Test.PathForProbe";
    private const string MarkerAssembly = "VeloxDev.Core.Test.PathForMarker";
    private const string TargetType = "VeloxDev.Core.Test.PathForTarget";
    private const string TargetPath = "Customer/PathForTarget";

    /// <summary>Contributes nothing; registering it is what bumps the registry version.</summary>
    private sealed class MarkerFragment(string assemblyName) : AIContextFragment
    {
        public override string AssemblyName => assemblyName;
        public override IReadOnlyList<string> DirectoryPaths => [];
        public override IReadOnlyList<AIContextNode> ChildrenOf(string directoryPath) => [];
    }

    /// <summary>Contributes one type, and registers another fragment every time its members are read.</summary>
    private sealed class ReadingFragment(Action onTypeNames) : AIContextFragment
    {
        public override string AssemblyName => ProbeAssembly;
        public override IReadOnlyList<string> DirectoryPaths => [AIContextTreeRegistry.CustomerRoot];
        public override IReadOnlyList<AIContextNode> ChildrenOf(string directoryPath) => [];

        public override IReadOnlyList<string> TypeNames
        {
            get
            {
                onTypeNames();
                return [TargetType];
            }
        }

        public override IReadOnlyList<string> TypePaths => [TargetPath];
    }

    [TestMethod]
    public void PathFor_AnswersEvenWhenReadingTheFragmentKeepsRegistering()
    {
        var marker = new MarkerFragment(MarkerAssembly);

        // 登记探针顺带把已发布的索引作废，确保这次查找真的会重建它。
        AIContextTreeRegistry.RegisterFragment(
            new ReadingFragment(() => AIContextTreeRegistry.RegisterFragment(marker)));

        try
        {
            var path = AIContextTreeRegistry.PathFor(TargetType);

            Assert.AreEqual(TargetPath, path,
                "the snapshot's own fragment already knows the answer; a version that keeps moving must not discard it");
        }
        finally
        {
            AIContextTreeRegistry.UnregisterFragment(ProbeAssembly);
            AIContextTreeRegistry.UnregisterFragment(MarkerAssembly);
        }
    }
}
