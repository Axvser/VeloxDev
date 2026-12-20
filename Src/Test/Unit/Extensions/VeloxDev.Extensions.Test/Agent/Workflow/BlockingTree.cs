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


namespace VeloxDev.Extensions.Test.Agent.Workflow;

internal sealed class BlockingTree : ITreeComponent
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
