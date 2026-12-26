using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.Core.Test.WorkflowSystem;

/// <summary>
/// Tests for the input route: an adapter hands it a standard input event whose target it already resolved, and the
/// route decides who hears about it and applies the framework's own reaction.
/// </summary>
[TestClass]
public class WorkflowInputTests : WorkflowInputTestBase
{
    // ── 目标跟踪 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Route_EnteringALink_TracksItAsThePointerTarget()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));

        input.Route(Enter(50, 0, link));

        Assert.AreSame(link, input.PointerTarget);
        Assert.AreSame(link, input.HoveredLink);
    }

    [TestMethod]
    public void LinkRemoved_ClearsHoveredLinkAndRaisesExited()
    {
        var tree = DeletableTree(out var link);
        var input = new WorkflowInput(tree);
        var exited = new List<ILinkComponent>();
        if (link.GetHelper() is IInputEvents events)
        {
            events.Input.PointerExited += (_, e) =>
            {
                if (e.Target is ILinkComponent removed) exited.Add(removed);
            };
        }

        input.Route(Move(0, 50, link));
        Assert.AreSame(link, input.HoveredLink);

        tree.Links.Remove(link);

        Assert.IsNull(input.PointerTarget);
        Assert.IsNull(input.HoveredLink);
        CollectionAssert.AreEqual(new[] { link }, exited);

        tree.Links.Add(link);
        Assert.IsNull(input.HoveredLink);
    }

    [TestMethod]
    public void NodeRemoved_ClearsSlotTargetUnderThatNode()
    {
        var tree = DeletableTree(out _);
        var node = tree.Nodes[0];
        var slot = node.Slots[0];
        var input = new WorkflowInput(tree);
        input.Route(Move(0, 0, slot));

        tree.Nodes.Remove(node);

        Assert.IsNull(input.PointerTarget);
    }

    [TestMethod]
    public void Route_MovingOffEveryLink_ClearsTheTarget()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        input.Route(Move(50, 0, link));

        input.Route(Move(50, 500));

        Assert.IsNull(input.PointerTarget);
    }

    [TestMethod]
    public void Route_PointerLeavingTheSurface_ClearsTheTarget()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        input.Route(Move(50, 0, link));

        input.Route(Exit(50, 0));

        Assert.IsNull(input.PointerTarget);
    }

    [TestMethod]
    public void Route_Suspended_LeavesTheTargetAlone()
    {
        // 宿主的菜单开着时指针在菜单上：那段时间的移动与离开都不该把菜单针对的那条线取消选中。
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        input.Route(Move(50, 0, link));
        input.IsSuspended = true;

        input.Route(Move(50, 500));
        input.Route(Exit(50, 500));

        Assert.AreSame(link, input.PointerTarget);
    }

    [TestMethod]
    public void Route_LeavingALink_TellsItBeforeItTellsTheNextOne()
    {
        // 逐组件订阅要能自己听到「我这条线不再被指着了」：路由先给留下那个发一次 Exited，再发新的那条。
        var left = ReadyLink(0, 0, 100, 0);
        var entered = ReadyLink(0, 200, 100, 200);
        var tree = TreeWith(left, entered);
        var input = WorkflowInput.For(tree);
        input.Route(Enter(50, 0, left));

        var events = new List<string>();
        Events(left).Input.PointerExited += (_, _) => events.Add("left-exited");
        Events(entered).Input.PointerEntered += (_, _) => events.Add("entered-entered");

        input.Route(Move(50, 200, entered));

        CollectionAssert.AreEqual(new[] { "left-exited", "entered-entered" }, events);
    }

    [TestMethod]
    public void Route_MovingOffEveryLink_TellsTheOneItLeft()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        input.Route(Move(50, 0, link));

        var exited = 0;
        Events(link).Input.PointerExited += (_, _) => exited++;

        input.Route(Move(500, 500));

        Assert.AreEqual(1, exited);
    }

    [TestMethod]
    public void Route_TracksWhateverTargetTheAdapterResolved()
    {
        // 命中是适配器的事：它说指到了哪条线就是哪条线，Core 不再自己按坐标判一次。
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));

        input.Route(Move(5000, 5000, link));

        Assert.AreSame(link, input.PointerTarget);
    }

    // ── 键：只路由，不做事 ──────────────────────────────────────────────────

    [TestMethod]
    public void Route_KeyDown_ActsOnNothingItself()
    {
        // 路由没有默认动作：删除是宿主订 KeyDown 自己做的（与高亮、菜单同一条路）。
        var tree = DeletableTree(out var link);

        WorkflowInput.For(tree).Route(Down(InputKey.Delete, link));

        Assert.IsTrue(tree.Links.Contains(link));
    }

    [TestMethod]
    public void Route_KeyDown_ReachesTheTargetSoAHostCanDelete()
    {
        var tree = DeletableTree(out var link);
        Events(link).Input.KeyDown += (_, e) =>
        {
            if (e.Key == InputKey.Delete) link.DeleteCommand.Execute(null);
        };

        WorkflowInput.For(tree).Route(Down(InputKey.Delete, link));

        Assert.IsFalse(tree.Links.Contains(link));
    }

    [TestMethod]
    public void Route_KeyDown_PreventDefault_IsReadByTheHandlerThatActs()
    {
        // 框架没有「默认那一手」可挡了，所以句柄由**动手的那个订阅方**自己查 —— 这正是七家菜单接线里
        // 对 PointerPressed 的同一种写法（先查 PreventDefault，再弹）。
        var tree = DeletableTree(out var link);
        Events(link).Input.KeyDown += (_, e) => e.Handle.PreventDefault = true;
        Events(tree).Input.KeyDown += (_, e) =>
        {
            if (e.Handle.PreventDefault) return;
            link.DeleteCommand.Execute(null);
        };

        WorkflowInput.For(tree).Route(Down(InputKey.Delete, link));

        Assert.IsTrue(tree.Links.Contains(link));
    }


    // ── 滚轮：拦给宿主，默认那一手不在这里 ──────────────────────────────────

    [TestMethod]
    public void Route_Wheel_OnEmptyCanvas_StillReachesTheTree()
    {
        // 画布上的滚轮不落在任何组件上，但树自己听得到 —— 宿主的「这一笔不竖滚、改横滚」就从这里接。
        var tree = TreeWith(ReadyLink(0, 0, 100, 0));
        var heard = 0;
        ((IInputEvents)tree.GetHelper()).Input.PointerWheelChanged += (_, _) => heard++;

        WorkflowInput.For(tree).Route(Wheel(500, 500, -120));

        Assert.AreEqual(1, heard);
    }

    [TestMethod]
    public void Route_Wheel_CarriesBothDeltasAndTheModifiers()
    {
        // 横向增量也要真的传（倾斜滚轮 / 平台自己算出的横向分量），否则订阅方拿不到左右的分量。
        var tree = TreeWith(ReadyLink(0, 0, 100, 0));
        var deltas = (x: 0d, y: 0d);
        var modifiers = InputModifiers.None;
        ((IInputEvents)tree.GetHelper()).Input.PointerWheelChanged += (_, e) =>
        {
            deltas = (e.DeltaX, e.DeltaY);
            modifiers = e.Modifiers;
        };

        WorkflowInput.For(tree).Route(Wheel(500, 500, -120, deltaX: 40, modifiers: InputModifiers.Shift));

        Assert.AreEqual(40, deltas.x);
        Assert.AreEqual(-120, deltas.y);
        Assert.AreEqual(InputModifiers.Shift, modifiers);
    }

    [TestMethod]
    public void Route_KeyDown_AModifierKeyItself_ReachesTheTree()
    {
        // 修饰键也要作为**按键本身**上报：`Modifiers` 说的是「按别的键时谁被按着」，
        // 想跟踪「Shift 现在按没按住」只能听它自己的按下与抬起。
        var tree = TreeWith(ReadyLink(0, 0, 100, 0));
        var seen = new List<InputKey>();
        ((IInputEvents)tree.GetHelper()).Input.KeyDown += (_, e) => seen.Add(e.Key);
        ((IInputEvents)tree.GetHelper()).Input.KeyUp += (_, e) => seen.Add(e.Key);

        var input = WorkflowInput.For(tree);
        input.Route(Down(InputKey.LeftShift));
        input.Route(Up(InputKey.LeftShift));

        CollectionAssert.AreEqual(new[] { InputKey.LeftShift, InputKey.LeftShift }, seen);
    }

    [TestMethod]
    public void Scroller_StartsNull_AndRoundTripsWhatAnAdapterRegisters()
    {
        // 适配器挂上/摘掉，宿主按「可能没有」读 —— 与 HitRadius / IsSuspended 那种路由自己的状态不同。
        var tree = TreeWith(ReadyLink(0, 0, 100, 0));
        var input = WorkflowInput.For(tree);
        Assert.IsNull(input.Scroller, "没有适配器注册过时必须是 null，宿主才敢直接用");

        var scroller = new StubScroller();
        input.Scroller = scroller;
        input.Scroller!.ScrollBy(0d, -120);
        input.Scroller = null;

        Assert.AreEqual((0d, -120d), scroller.Last, "宿主把收到的滚轮增量原样转发");
        Assert.IsNull(input.Scroller);
    }

    [TestMethod]
    public void Route_WheelAndPress_AlsoUpdateThePointerTarget()
    {
        // 键没有自己的命中 —— 七家的键盘一律拿 PointerTarget 当 target。所以**任何带 Target 的指针事件**
        // 都要更新它：只认 Entered/Moved 的话，「滚过一格但指针没移动过」之后按键盘，target 还停在上一次移动那一个。
        var link = ReadyLink(0, 0, 100, 0);
        var tree = TreeWith(link);
        var input = WorkflowInput.For(tree);

        input.Route(Wheel(50, 0, -120, link));
        Assert.AreSame(link, input.PointerTarget, "滚轮之后指针目标要跟上");

        input.Route(Press(500, 500, MouseButton.Right));
        Assert.IsNull(input.PointerTarget, "按在空白上，目标随之清空");
    }

    [TestMethod]
    public void Route_ASlotWithNoParent_StillReachesTheTree()
    {
        // 链的树一律取路由自己那棵，**不从模型的 Parent 推**：拖拽预览的插槽、还没挂上树的节点，Parent 都是
        // null，而适配器手里那棵永远是对的。这条钉住「树永远在最后一级」。
        var tree = TreeWith();
        var orphan = new SlotDefaultViewModel();
        var heard = 0;
        Events(tree).Input.KeyDown += (_, _) => heard++;

        WorkflowInput.For(tree).Route(Down(InputKey.Delete, orphan));

        Assert.AreEqual(1, heard);
    }

    // ── 宿主指针捕获 ────────────────────────────────────────────────────────

    [TestMethod]
    public void CapturePointer_RoutesMatchedEventsToTheTreeOnly()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var tree = TreeWith(link);
        var input = WorkflowInput.For(tree);
        var owner = new object();
        var linkHeard = 0;
        var treeHeard = 0;
        Events(link).Input.PointerPressed += (_, _) => linkHeard++;
        Events(tree).Input.PointerPressed += (_, e) => { if (e.Target is null) treeHeard++; };

        input.CapturePointer(owner);
        input.Route(Press(50, 0, MouseButton.Left, link));

        Assert.IsTrue(input.IsPointerCaptured);
        Assert.AreEqual(0, linkHeard);
        Assert.AreEqual(1, treeHeard);
        Assert.IsNull(input.PointerTarget);
        Assert.IsTrue(input.ReleasePointerCapture(owner));
        Assert.IsFalse(input.IsPointerCaptured);
    }

    [TestMethod]
    public void CapturePointer_ScopeFalse_LeavesNormalRoutingInPlace()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        var owner = new object();
        var linkHeard = 0;
        Events(link).Input.PointerMoved += (_, _) => linkHeard++;

        input.CapturePointer(owner, e => e.Position.Horizontal >= 200);
        input.Route(Move(50, 0, link));

        Assert.AreEqual(1, linkHeard);
        Assert.AreSame(link, input.PointerTarget);
    }

    [TestMethod]
    public void CapturePointer_OnlyTheOwnerCanReleaseIt()
    {
        var input = new WorkflowInput(TreeWith());
        var owner = new object();
        input.CapturePointer(owner);

        Assert.ThrowsExactly<InvalidOperationException>(() => input.CapturePointer(new object()));
        Assert.IsFalse(input.ReleasePointerCapture(new object()));
        Assert.IsTrue(input.IsPointerCaptured);
        Assert.IsTrue(input.ReleasePointerCapture(owner));
    }

    [TestMethod]
    public void CapturePointer_LeavesThePreviousHoveredTargetOnce()
    {
        var link = ReadyLink(0, 0, 100, 0);
        var input = new WorkflowInput(TreeWith(link));
        input.Route(Enter(50, 0, link));
        var exited = 0;
        Events(link).Input.PointerExited += (_, _) => exited++;

        input.CapturePointer(new object());
        input.Route(Move(50, 0, link));

        Assert.AreEqual(1, exited);
        Assert.IsNull(input.PointerTarget);
    }

    private sealed class StubScroller : IWorkflowSurfaceScroller
    {
        public (double X, double Y) Last { get; private set; }

        public void ScrollBy(double wheelDeltaX, double wheelDeltaY) => Last = (wheelDeltaX, wheelDeltaY);
    }


    // ── 落点 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void For_SameTree_ReturnsTheSameRoute()
    {
        // 只有一个位置：同一棵树拿到的一定是同一个实例，适配器与宿主因此不需要各自持有。
        var tree = TreeWith(ReadyLink(0, 0, 100, 0));

        Assert.AreSame(WorkflowInput.For(tree), WorkflowInput.For(tree));
    }

    [TestMethod]
    public void Route_EmptyCanvas_StillReachesTheTree()
    {
        // 空白画布上的输入不落在任何组件上，但树自己还是要听得到（宿主的画布手势就从这里接）。
        var tree = TreeWith(ReadyLink(0, 0, 100, 0));
        var heard = 0;
        ((IInputEvents)tree.GetHelper()).Input.PointerPressed += (_, _) => heard++;

        WorkflowInput.For(tree).Route(Press(500, 500, MouseButton.Right));

        Assert.AreEqual(1, heard);
    }
}
