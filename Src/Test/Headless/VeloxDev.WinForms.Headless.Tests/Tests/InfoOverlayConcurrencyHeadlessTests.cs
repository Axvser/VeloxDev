using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using Easel.Visuals;
using VeloxDev.AdapterTestKit;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using DrawingSize = System.Drawing.Size;
using VisualCanvas = Easel.Visuals.Controls.Canvas;

namespace VeloxDev.WinForms.Headless.Tests.Tests;

// VisibleItems 由虚拟化在别的线程增删；HUD 的计数扫描不能枚举那个活集合。
[STATestClass]
public sealed class InfoOverlayConcurrencyHeadlessTests
{
    [TestMethod]
    public void InfoOverlay_SurvivesVisibleItemsChangingDuringTheCountScan()
    {
        var link = TestGraph.Create().Link!;
        var tree = new MutatingTree(link);

        var hud = new WorkflowInfoOverlay { DataContext = tree };
        var border = new VisualCanvas { Name = "PART_SurfaceBorder", Width = 1000, Height = 700 };
        border.Add(hud);

        using var host = new VisualHost { Size = new DrawingSize(1200, 800), DpiScaleOverride = 1f };
        host.Root = border;
        using var bitmap = new Bitmap(1200, 800);
        using var graphics = Graphics.FromImage(bitmap);

        // 基线里 VirtualLink 的 getter 会在 foreach 中途增删 VisibleItems，于是集合枚举器抛
        // “Collection was modified”。快照后扫描只读自己的副本。
        hud.InvalidateVisual();
        host.RenderTo(graphics, new DrawingSize(1200, 800));

        Assert.AreEqual(6, hud.Lines.Count);
    }

    // 只有 VirtualLink 的 getter 有副作用：可见集里的真实连线一读到它，就模拟一次后台增删。
    private sealed class MutatingTree : ITreeComponent
    {
        private readonly ILinkComponent _link;
        private readonly StubTreeHelper _helper = new();
        private bool _mutated;

        public MutatingTree(ILinkComponent link)
        {
            _link = link;
            _helper.VisibleItems.Add(link);
        }

        public CanvasLayout Layout { get; set; } = new();

        public ILinkComponent VirtualLink
        {
            get
            {
                if (!_mutated)
                {
                    _mutated = true;
                    _helper.VisibleItems.Remove(_link);
                    _helper.VisibleItems.Add(_link);
                }

                return _link;
            }
            set { }
        }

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

    private sealed class StubTreeHelper : ITreeHelper
    {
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
