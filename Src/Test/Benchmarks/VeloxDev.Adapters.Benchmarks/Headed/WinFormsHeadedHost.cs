extern alias wf;

using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using VeloxDev.WorkflowSystem;
using Easel.Visuals;
using WfControls = Easel.Visuals.Controls;
using DrawingSize = System.Drawing.Size;
using WfPipeline = wf::VeloxDev.WorkflowSystem.ViewHosting.ViewSourcePipeline;

namespace VeloxDev.Adapters.Benchmarks.Headed;

// 一家一个宿主：真实 WinForms 窗口里的 Easel VisualHost + 一份场景。几何由视图自己绑定模型，
// 池只负责物化与回收；批经 BeginInvoke 回到消息泵，Quiesce 用 DoEvents 排空。
internal sealed class WinFormsHeadedHost : IHeadedBenchmarkHost
{
    private readonly HeadedOptions _options;
    private readonly Form _form;
    private readonly VisualHost _host;
    private readonly WfControls.Canvas _canvas;
    private readonly VisualTemplateSelector _selector;
    private readonly Bitmap _bitmap;
    private readonly Graphics _graphics;
    private SyntheticWorkflow? _workflow;
    private WfPipeline? _system;

    internal Form Form => _form;

    public WinFormsHeadedHost(HeadedOptions options)
    {
        _options = options;
        _selector = new WinFormsBenchmarkTemplateSelector();
        _canvas = new WfControls.Canvas
        {
            Width = options.ViewportWidth,
            Height = options.ViewportHeight,
            Background = Color.FromArgb(0x1E, 0x22, 0x2A),
        };
        _host = new VisualHost { Dock = DockStyle.Fill };
        _host.Root = _canvas;
        _form = new Form
        {
            Text = "VeloxDev view pipeline — WinForms",
            ClientSize = new DrawingSize((int)options.ViewportWidth, (int)options.ViewportHeight),
            StartPosition = FormStartPosition.CenterScreen,
        };
        _form.Controls.Add(_host);
        _bitmap = new Bitmap((int)options.ViewportWidth, (int)options.ViewportHeight);
        _graphics = Graphics.FromImage(_bitmap);
    }

    public Task ResetScenarioAsync()
    {
        _system?.Dispose();
        _system = null;
        _canvas.Children.Clear();

        _workflow = SyntheticWorkflow.Create(_options);
        IViewPoolPolicy policy = _options.Policy == "adaptive"
            ? new AdaptiveViewPoolPolicy(_options.BatchSize, _options.FrameBudgetMilliseconds)
            : new BenchmarkFixedPoolPolicy(_options.BatchSize, _options.FrameBudgetMilliseconds);
        _system = new WfPipeline(
            _canvas,
            _selector,
            _workflow.Tree.GetHelper().VisibleItems,
            null,
            policy);

        Quiesce();
        return Task.CompletedTask;
    }

    public Task<PipelineSnapshot> MeasureInitialAsync()
        => Task.FromResult(Measure(() => SetViewport(new Viewport(0d, 0d, _options.ViewportWidth, _options.ViewportHeight))));

    public Task<IReadOnlyList<PipelineSnapshot>> MeasureScrollAsync()
    {
        var workflow = _workflow ?? throw new InvalidOperationException("ResetScenarioAsync was not called.");
        var maxX = Math.Max(0d, workflow.ContentWidth - _options.ViewportWidth);
        var maxY = Math.Max(0d, workflow.ContentHeight - _options.ViewportHeight);
        var steps = Math.Max(1, _options.ScrollSteps);
        var results = new List<PipelineSnapshot>(steps);
        for (var step = 1; step <= steps; step++)
        {
            var x = maxX * step / steps;
            var y = maxY * step / steps;
            results.Add(Measure(() => SetViewport(new Viewport(x, y, _options.ViewportWidth, _options.ViewportHeight))));
        }

        return Task.FromResult<IReadOnlyList<PipelineSnapshot>>(results);
    }

    public Task<PipelineSnapshot> MeasureFullAsync()
    {
        var workflow = _workflow ?? throw new InvalidOperationException("ResetScenarioAsync was not called.");
        return Task.FromResult(Measure(() => SetViewport(new Viewport(0d, 0d, workflow.ContentWidth, workflow.ContentHeight))));
    }

    public void Dispose()
    {
        _system?.Dispose();
        _system = null;
        _canvas.Children.Clear();
        _graphics.Dispose();
        _bitmap.Dispose();
        _form.Close();
    }

    private void SetViewport(Viewport viewport)
        => (_workflow ?? throw new InvalidOperationException("ResetScenarioAsync was not called."))
            .Tree.GetHelper().Viewport = viewport;

    private PipelineSnapshot Measure(Action action)
    {
        var beforeAllocated = GC.GetTotalAllocatedBytes(precise: true);
        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var started = Stopwatch.GetTimestamp();

        action();
        Quiesce();

        var elapsed = Stopwatch.GetTimestamp() - started;
        var afterAllocated = GC.GetTotalAllocatedBytes(precise: true);
        return Snapshot(
            elapsed,
            afterAllocated - beforeAllocated,
            GC.CollectionCount(0) - gen0,
            GC.CollectionCount(1) - gen1,
            GC.CollectionCount(2) - gen2);
    }

    private PipelineSnapshot Snapshot(long elapsedTicks, long allocatedBytes, int gen0, int gen1, int gen2)
    {
        var pool = (_system ?? throw new InvalidOperationException("ResetScenarioAsync was not called.")).Pool;
        return new PipelineSnapshot(
            elapsedTicks,
            allocatedBytes,
            gen0,
            gen1,
            gen2,
            pool.ActiveViewCount,
            pool.PendingViewCount,
            pool.RecycledViewCount,
            pool.CreatedViewCount,
            pool.ReusedViewCount,
            pool.DestroyedViewCount,
            _workflow?.Tree.GetHelper().VisibleItems.Count ?? 0);
    }

    private void Quiesce()
    {
        var system = _system ?? throw new InvalidOperationException("ResetScenarioAsync was not called.");

        // 批由 ViewScheduler 经 BeginInvoke 投递；DoEvents 把已排的回调跑完。
        for (var spins = 0; spins < 10_000 && system.Pool.PendingViewCount > 0; spins++)
        {
            Application.DoEvents();
        }

        // 视觉树没有 WPF 的 UpdateLayout；RenderTo 会先跑一次完整排版，再画一帧。
        _host.RenderTo(_graphics, new DrawingSize((int)_options.ViewportWidth, (int)_options.ViewportHeight));
        Application.DoEvents();
    }
}
