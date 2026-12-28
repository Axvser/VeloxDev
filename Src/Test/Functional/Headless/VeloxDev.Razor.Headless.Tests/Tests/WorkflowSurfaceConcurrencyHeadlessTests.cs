using System.Collections.ObjectModel;
using System.ComponentModel;
using Bunit;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.Razor.Headless.Tests.Tests;

// 画布尺寸重扫只在结构变化后发生，但它读的是模型集合；节点几何的 getter 可能触发模型改动。
[TestClass]
public sealed class WorkflowSurfaceConcurrencyHeadlessTests
{
    [TestMethod]
    public void Surface_SurvivesNodesChangingDuringTheCanvasSizeScan()
    {
        using var ctx = new BunitContext();
        var tree = new StubTree();
        var extra = new MutatingNode(() => { });

        // Anchor getter 在 ComputeCanvasSize 的 foreach 中间增删一个兄弟节点。
        var changing = new MutatingNode(() =>
        {
            tree.Nodes.Add(extra);
            tree.Nodes.Remove(extra);
        });
        tree.Nodes.Add(changing);

        // 基线里 ComputeCanvasSize 直接 foreach Tree.Nodes，Anchor 的副作用会让枚举器抛
        // “Collection was modified”。快照后扫描只读自己的副本。
        var cut = ctx.Render<WorkflowSurfaceBehavior>(p => p
            .Add(x => x.Tree, tree)
            .Add(x => x.IsEnabled, false));

        Assert.IsNotNull(cut.Find(".veloxdev-wf-surface"));
    }

    private sealed class MutatingNode(Action onAnchor) : INodeComponent
    {
        private int _reads;

        public ITreeComponent? Parent { get; set; }

        public Anchor Anchor
        {
            get
            {
                if (_reads++ == 0)
                {
                    onAnchor();
                }

                return new Anchor(10d, 10d, 0);
            }
            set { }
        }

        public Size Size { get; set; } = new(20d, 20d);
        public ObservableCollection<ISlotComponent> Slots { get; set; } = [];
        public IVeloxCommand MoveCommand { get; } = new StubCommand();
        public IVeloxCommand SetAnchorCommand { get; } = new StubCommand();
        public IVeloxCommand SetSizeCommand { get; } = new StubCommand();
        public IVeloxCommand CreateSlotCommand { get; } = new StubCommand();
        public IVeloxCommand DeleteCommand { get; } = new StubCommand();
        public IVeloxCommand ReceiveCommand { get; } = new StubCommand();
        public IVeloxCommand BroadcastCommand { get; } = new StubCommand();
        public IVeloxCommand ReverseBroadcastCommand { get; } = new StubCommand();
        public IVeloxCommand CloseCommand { get; } = new StubCommand();
        public event PropertyChangingEventHandler? PropertyChanging;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void InitializeWorkflow() { }
        public void OnPropertyChanging(string propertyName) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(propertyName));
        public void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        public INodeHelper GetHelper() => throw new NotSupportedException();
        public void SetHelper(INodeHelper helper) { }
    }

    private sealed class StubTree : ITreeComponent
    {
        private readonly StubTreeHelper _helper = new();

        public CanvasLayout Layout { get; set; } = new();
        public ILinkComponent VirtualLink { get; set; } = null!;
        public ObservableCollection<INodeComponent> Nodes { get; set; } = [];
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
        public void OnPropertyChanging(string propertyName) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(propertyName));
        public void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        public ITreeHelper GetHelper() => _helper;
        public void SetHelper(ITreeHelper helper) { }
    }

    private sealed class StubTreeHelper : ITreeHelper, IInputEvents
    {
        public InputRelay Input { get; } = new();
        public ObservableCollection<IWorkflowComponent> VisibleItems { get; set; } = [];
        public Viewport Viewport { get; set; } = new();
        public event EventHandler<INodeComponent>? NodeAdded;
        public event EventHandler<INodeComponent>? NodeRemoved;
        public event EventHandler<ILinkComponent>? LinkAdded;
        public event EventHandler<ILinkComponent>? LinkRemoved;
        public event EventHandler<IWorkflowComponent>? VisibleItemAdded;
        public event EventHandler<IWorkflowComponent>? VisibleItemRemoved;
        public void Install(ITreeComponent tree) { }
        public void Uninstall(ITreeComponent tree) { }
        public void CreateNode(INodeComponent node) { }
        public ILinkComponent CreateLink(ISlotComponent sender, ISlotComponent receiver) => throw new NotSupportedException();
        public ILinkComponent CreateVirtualLink() => throw new NotSupportedException();
        public void SetPointer(Anchor anchor) { }
        public bool ValidateConnection(ISlotComponent sender, ISlotComponent receiver) => false;
        public void SendConnection(ISlotComponent slot) { }
        public void ReceiveConnection(ISlotComponent slot) { }
        public void ResetVirtualLink() { }
        public void Virtualize(Viewport viewport) { }
        public void Submit(IActionPair actionPair) { }
        public void Redo() { }
        public void Undo() { }
        public void ClearHistory() { }
        public void MarkDirty() { }
        public void Closing() { }
        public Task CloseAsync() => Task.CompletedTask;
        public void Closed() { }
    }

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
