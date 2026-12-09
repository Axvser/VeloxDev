using System;
using System.Collections.Specialized;
using Easel.Visuals;
using VeloxDev.WorkflowSystem;
using VisualPanel = Easel.Visuals.Controls.Panel;

namespace VeloxDev.WorkflowSystem.ViewHosting;


// 把 Core 的批反馈转成一次外部通知；自适应策略仍收到它自己的反馈。
internal sealed class WinFormsViewPoolPolicy : IViewPoolPolicy, IViewBatchFeedback
{
    private readonly IViewPoolPolicy _inner;
    private readonly IViewBatchFeedback? _feedback;
    private readonly Action _batchCompleted;

    internal WinFormsViewPoolPolicy(IViewPoolPolicy inner, Action batchCompleted)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _feedback = inner as IViewBatchFeedback;
        _batchCompleted = batchCompleted ?? throw new ArgumentNullException(nameof(batchCompleted));
    }

    public int BatchSize => _inner.BatchSize;

    public double FrameBudgetMilliseconds => _inner.FrameBudgetMilliseconds;

    public int MaxRecycledViewsPerType => _inner.MaxRecycledViewsPerType;

    public int MaxActiveViews => _inner.MaxActiveViews;

    public void OnBatchCompleted(int processed, long elapsedTicks, int pending)
    {
        _feedback?.OnBatchCompleted(processed, elapsedTicks, pending);
        if (processed > 0)
        {
            _batchCompleted();
        }
    }
}
