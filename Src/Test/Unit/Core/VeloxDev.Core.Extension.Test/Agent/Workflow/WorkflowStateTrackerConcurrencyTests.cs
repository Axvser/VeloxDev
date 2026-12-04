using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Workflow;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Extension.Test.Agent.Workflow;

/// <summary>
/// A snapshot read is a read-modify-write of the baseline. Two callers arriving together must not both
/// build against "no previous snapshot" and both report the full state.
/// </summary>
[TestClass]
public class WorkflowStateTrackerConcurrencyTests
{
    /// <summary>
    /// Both calls are held inside their snapshot build. Exactly one must find no baseline and answer
    /// <c>full</c>; the other must see the baseline the first committed and answer <c>diff</c>.
    /// </summary>
    [TestMethod]
    public async Task ConcurrentChangeReads_SerialiseSoExactlyOneReturnsFull()
    {
        var tree = new BlockingTree();
        var tracker = new WorkflowStateTracker(tree);

        var first = Task.Run(() => tracker.GetChangesSinceLastSnapshot());
        var second = Task.Run(() => tracker.GetChangesSinceLastSnapshot());
        var results = await Task.WhenAll(first, second);

        Assert.AreEqual(1, tree.MaxConcurrent, "snapshot builds must not run against the same baseline at once");

        var statuses = results.Select(StatusOf).ToArray();
        Assert.AreEqual(1, statuses.Count(s => s == "full"), "only the first read has no baseline");
        Assert.AreEqual(1, statuses.Count(s => s == "diff"), "the second read must diff against the first");
    }

    private static string? StatusOf(string json)
        => JsonDocument.Parse(json).RootElement.GetProperty("status").GetString();

    // Nodes 的 getter 会短暂留住每个调用方，未加锁的两个读取必然重叠，最大并发便可观测。
    private sealed class BlockingTree : ITreeComponent
    {
        private readonly ObservableCollection<INodeComponent> _nodes = [];
        private readonly ManualResetEventSlim _overlap = new(false);
        private int _active;
        private int _maxActive;

        internal int MaxConcurrent => Volatile.Read(ref _maxActive);

        public ObservableCollection<INodeComponent> Nodes
        {
            get
            {
                var active = Interlocked.Increment(ref _active);
                if (active > Volatile.Read(ref _maxActive)) Volatile.Write(ref _maxActive, active);
                if (active >= 2) _overlap.Set();

                _overlap.Wait(TimeSpan.FromSeconds(1));
                Interlocked.Decrement(ref _active);
                return _nodes;
            }
            set { }
        }

        public CanvasLayout Layout { get; set; } = new();
        public ILinkComponent VirtualLink { get; set; } = null!;
        public ObservableCollection<ILinkComponent> Links { get; set; } = [];
        public Dictionary<ISlotComponent, Dictionary<ISlotComponent, ILinkComponent>> LinksMap { get; set; } = [];
        public IVeloxCommand CreateNodeCommand { get; } = new StubCommand();
        public IVeloxCommand SetPointerCommand { get; } = new StubCommand();
        public IVeloxCommand ResetVirtualLinkCommand { get; } = new StubCommand();
        public IVeloxCommand SendConnectionCommand { get; } = new StubCommand();
        public IVeloxCommand ReceiveConnectionCommand { get; } = new StubCommand();
        public IVeloxCommand SubmitCommand { get; } = new StubCommand();
        public IVeloxCommand RedoCommand { get; } = new StubCommand();
        public IVeloxCommand UndoCommand { get; } = new StubCommand();
        public IVeloxCommand CloseCommand { get; } = new StubCommand();
        public event PropertyChangingEventHandler? PropertyChanging;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void InitializeWorkflow() { }
        public void OnPropertyChanging(string p) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(p));
        public void OnPropertyChanged(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        public ITreeHelper GetHelper() => throw new NotSupportedException();
        public void SetHelper(ITreeHelper helper) { }
    }

    // 空命令，让树桩满足组件接口。
    private sealed class StubCommand : IVeloxCommand
    {
        public event EventHandler? CanExecuteChanged;
        public event CommandEventHandler? Created;
        public event CommandEventHandler? Started;
        public event CommandEventHandler? Completed;
        public event CommandEventHandler? Canceled;
        public event CommandEventHandler? Failed;
        public event CommandEventHandler? Exited;
        public event CommandEventHandler? Enqueued;
        public event CommandEventHandler? Dequeued;

        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { }
        public void Lock() { }
        public void Unlock() { }
        public void Notify() { }
        public void Clear() { }
        public void Interrupt() { }
        public void Continue() { }
        public void ChangeSemaphore(int semaphore) { }
        public Task ExecuteAsync(object? parameter) => Task.CompletedTask;
        public Task LockAsync() => Task.CompletedTask;
        public Task UnlockAsync() => Task.CompletedTask;
        public Task ClearAsync() => Task.CompletedTask;
        public Task InterruptAsync() => Task.CompletedTask;
        public Task ContinueAsync() => Task.CompletedTask;
        public Task ChangeSemaphoreAsync(int semaphore) => Task.CompletedTask;
    }
}
