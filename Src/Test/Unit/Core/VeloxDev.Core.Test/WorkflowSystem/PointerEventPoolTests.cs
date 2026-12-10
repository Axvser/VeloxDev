using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.Core.Test.WorkflowSystem;

/// <summary>
/// The pooled pointer path: a rented argument is returned when the route ends, reused with only the new state, and
/// detached by <see cref="PointerEventArgs.Snapshot"/> when a subscriber must keep it.
/// </summary>
[TestClass]
public class PointerEventPoolTests : WorkflowInputTestBase
{
    [TestMethod]
    public void Route_ReturnsARentedArgumentToItsPool()
    {
        PointerMovedEventArgs? first = null;
        PointerMovedEventArgs? second = null;
        Exception? failure = null;

        // 池是 ThreadStatic：只有专用线程上的空池才能确定地证明「Route 归还了它」。
        var thread = new Thread(() =>
        {
            try
            {
                var link = ReadyLink(0, 0, 100, 0);
                var input = new WorkflowInput(TreeWith(link));
                var source = new SourceView();

                first = PointerEventPool.RentMoved(50, 0, 0, InputModifiers.None, source, link);
                input.Route(first);
                second = PointerEventPool.RentMoved(60, 0, 0, InputModifiers.None, source, link);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });

        thread.Start();
        thread.Join();

        Assert.IsNull(failure, failure?.ToString());
        Assert.AreSame(first, second, "Route must return a rented argument to its pool");
    }

    [TestMethod]
    public void Rent_ClearsTheStateOfAReusedArgument()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        var source = new SourceView();

        var args = PointerEventPool.RentMoved(50, 0, 0, InputModifiers.None, source, link);
        args.Handle.PreventDefault = true;
        args.Handle.StopPropagation = true;
        input.Route(args);

        // args 已归还且是栈顶：同一线程的下一次租借必然复用同一具。
        var next = PointerEventPool.RentMoved(10, 20, 3, InputModifiers.Shift, source, link);

        Assert.AreEqual(10d, next.Position.Horizontal);
        Assert.AreEqual(20d, next.Position.Vertical);
        Assert.AreEqual(3, next.Position.Layer);
        Assert.AreEqual(InputModifiers.Shift, next.Modifiers);
        Assert.IsFalse(next.Handle.PreventDefault);
        Assert.IsFalse(next.Handle.StopPropagation);

        PointerEventPool.Return(next);
    }

    [TestMethod]
    public void Snapshot_IsADetachedCopy()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var source = new SourceView();
        var args = PointerEventPool.RentMoved(1, 2, 3, InputModifiers.Control, source, link);
        args.Handle.PreventDefault = true;

        var copy = (PointerMovedEventArgs)args.Snapshot();

        Assert.AreNotSame(args.Position, copy.Position);
        Assert.AreNotSame(args.Handle, copy.Handle);
        Assert.AreEqual(1d, copy.Position.Horizontal);
        Assert.AreEqual(3, copy.Position.Layer);
        Assert.AreEqual(InputModifiers.Control, copy.Modifiers);
        Assert.IsTrue(copy.Handle.PreventDefault);
        Assert.AreSame(source, copy.Source);

        PointerEventPool.Return(args);
        PointerEventPool.Return(copy);
    }

    [TestMethod]
    public void PooledRoute_DoesNotAllocatePerEvent()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        var source = new SourceView();

        // 先让指针落在目标上：目标的第一次变化会合成一条 Entered，不属于稳态。
        input.Route(PointerEventPool.RentMoved(50, 0, 0, InputModifiers.None, source, link));
        for (var index = 0; index < 100; index++)
        {
            input.Route(PointerEventPool.RentMoved(50, 0, 0, InputModifiers.None, source, link));
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 1000; index++)
        {
            input.Route(PointerEventPool.RentMoved(50, 0, 0, InputModifiers.None, source, link));
        }
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(before, after, $"one pooled route allocated {(after - before) / 1000.0:F1} bytes");
    }
}
