using System;
using System.IO;
using System.Threading.Tasks;
using VeloxDev.Serialization;

namespace VeloxDev.Core.Test.Serialization;

/// <summary>
/// The exclusion set is ambient for the whole write, not affine to the thread that started it. The writers are
/// generated, so the excluded member types cannot be threaded through them as a parameter — the ambient slot is
/// the only carrier, and a <c>[ThreadStatic]</c> one loses it the first time an await resumes elsewhere.
/// </summary>
[TestClass]
[DoNotParallelize]   // 探针类型要往进程级注册表里登记一个写入器
public class AsyncExclusionScopeTests
{
    private sealed class ExclusionProbe
    {
    }

    /// <summary>Holds its write open until another thread releases it, then reads the exclusion that is in scope.</summary>
    private sealed class ProbeWriter : IVeloxJsonWriter
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What <see cref="VeloxJsonSerializer.IsExcluded"/> answered after the await resumed.</summary>
        public bool SawExclusion { get; private set; }

        public void Write(VeloxJsonWriter writer, object value, Type? declaredType)
        {
        }

        public async Task WriteAsync(VeloxJsonWriter writer, object value, Type? declaredType)
        {
            // 这个 await 的续体在放行的那个线程上跑 —— 正是 [ThreadStatic] 丢上下文的那一刻。
            await _gate.Task.ConfigureAwait(false);
            SawExclusion = VeloxJsonSerializer.IsExcluded(typeof(ExclusionProbe));
            await writer.WriteNullAsync().ConfigureAwait(false);
        }

        /// <summary>Releases the pending write from whichever thread calls this.</summary>
        public void Open() => _gate.SetResult();
    }

    private sealed class EmptyReader : IVeloxJsonReader
    {
        public object Create() => new object();

        public void Read(VeloxJsonReader reader, object target) => reader.SkipValue();

        public Task ReadAsync(VeloxJsonReader reader, object target) => reader.SkipValueAsync();
    }

    [TestMethod]
    public async Task AnAwaitThatResumesOnAnotherThread_StillSeesTheExclusions()
    {
        var probe = new ProbeWriter();
        VeloxJsonRegistry.Register(
            [new VeloxJsonTypeRegistration(typeof(ExclusionProbe), probe, new EmptyReader(), "ExclusionProbe", declaresType: true)],
            []);

        using var text = new StringWriter();
        var pending = VeloxJsonSerializer.WriteToAsync(
            text, new ExclusionProbe(), indented: false, excludedTypes: [typeof(ExclusionProbe)]);

        // 从另一个线程放行，确保续体不在发起写入的线程上恢复。
        await Task.Run(probe.Open).ConfigureAwait(false);
        await pending.ConfigureAwait(false);

        Assert.IsTrue(probe.SawExclusion,
            "the exclusion is ambient for the whole write: moving to another thread must not drop it");
    }
}
