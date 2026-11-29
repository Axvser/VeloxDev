using System.Drawing;
using Easel.Visuals;
using VeloxDev.AdapterTestKit;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using DrawingSize = System.Drawing.Size;
using VisualCanvas = Easel.Visuals.Controls.Canvas;

namespace VeloxDev.WinForms.Headless.Tests.Tests;

// 六行 HUD 的显示契约：单位换算、移动偏移、静止复用与元素计数。
[STATestClass]
public sealed class InfoOverlayHeadlessTests
{
    [TestMethod]
    public void InfoOverlay_ShowsViewportWorldAndOriginInSurfaceUnits()
    {
        using var fixture = new HudFixture();
        fixture.Hud.ScrollOffsetX = 120d;
        fixture.Hud.ScrollOffsetY = -40d;
        fixture.Hud.ContentOffsetX = 10d;
        fixture.Hud.ContentOffsetY = 20d;
        fixture.Hud.Zoom = 1.5d;
        fixture.Render();

        var lines = fixture.Hud.Lines;
        Assert.AreEqual(6, lines.Count);
        Assert.AreEqual("视口(画布) 120, -40  1000×700", lines[1]);
        Assert.AreEqual("视口(世界) 110, -60  667×467", lines[2]);
        Assert.AreEqual("缩放 150%  ·  相机 1.50", lines[3]);
        Assert.AreEqual("原点 10, 20", lines[4]);
    }

    [TestMethod]
    public void InfoOverlay_ReusesStaticLinesAndUpdatesOnlyTheMovingOnes()
    {
        using var fixture = new HudFixture();
        fixture.Hud.ScrollOffsetX = 120d;
        fixture.Hud.ScrollOffsetY = -40d;
        fixture.Hud.ContentOffsetX = 10d;
        fixture.Hud.ContentOffsetY = 20d;
        fixture.Hud.Zoom = 1.25d;
        fixture.Render();

        var first = fixture.Hud.Lines;
        fixture.Render();
        var second = fixture.Hud.Lines;
        CollectionAssert.AreEqual(first.ToArray(), second.ToArray(), "an unchanged frame must show the same text");

        fixture.Hud.ScrollOffsetX = 130d;
        fixture.Hud.ScrollOffsetY = -30d;
        fixture.Render();
        var moved = fixture.Hud.Lines;

        Assert.AreEqual("视口(画布) 130, -30  1000×700", moved[1]);
        Assert.AreEqual("视口(世界) 120, -50  800×560", moved[2]);
        Assert.AreEqual(first[0], moved[0]);
        Assert.AreEqual(first[3], moved[3]);
        Assert.AreEqual(first[4], moved[4]);
        Assert.AreEqual(first[5], moved[5]);
    }

    [TestMethod]
    public void InfoOverlay_FormattingKeepsTheKAndMUnits()
    {
        using var fixture = new HudFixture();
        fixture.Hud.ScrollOffsetX = 12_500d;
        fixture.Hud.ContentOffsetX = -12_500d;
        fixture.Render();

        var lines = fixture.Hud.Lines;
        Assert.AreEqual("视口(画布) 12.5K, 0  1000×700", lines[1]);
        Assert.AreEqual("视口(世界) 25K, 0  1000×700", lines[2]);
        Assert.AreEqual("原点 -12.5K, 0", lines[4]);

        fixture.Hud.ScrollOffsetX = 1_500_000d;
        fixture.Render();
        lines = fixture.Hud.Lines;
        Assert.AreEqual("视口(画布) 1.5M, 0  1000×700", lines[1]);
    }

    [TestMethod]
    public void InfoOverlay_NonPositiveZoomFallsBackToOne()
    {
        using var fixture = new HudFixture();
        fixture.Hud.ScrollOffsetX = 100d;
        fixture.Hud.Zoom = 0d;
        fixture.Render();
        var lines = fixture.Hud.Lines;
        Assert.AreEqual("缩放 100%  ·  相机 1.00", lines[3]);
        Assert.AreEqual("视口(世界) 100, 0  1000×700", lines[2]);

        fixture.Hud.Zoom = -2d;
        fixture.Render();
        lines = fixture.Hud.Lines;
        Assert.AreEqual("缩放 100%  ·  相机 1.00", lines[3]);
    }

    [TestMethod]
    public void InfoOverlay_CountsNodesAndLinksAndFollowsRemoval()
    {
        using var fixture = new HudFixture();
        fixture.Render();
        Assert.AreEqual("元素 节点 3/3 · 连线 1/1", fixture.Hud.Lines[5]);

        fixture.Graph.Far.GetHelper().Delete();
        fixture.Graph.Tree.GetHelper().Viewport = new Viewport(0d, 0d, 100_000d, 100_000d);
        fixture.Render();
        Assert.AreEqual("元素 节点 2/2 · 连线 1/1", fixture.Hud.Lines[5]);
    }

    [TestMethod]
    public void InfoOverlay_UnboundShowsThePlaceholderLine()
    {
        using var fixture = new HudFixture(bindTree: false);
        fixture.Render();
        var lines = fixture.Hud.Lines;
        Assert.AreEqual(1, lines.Count);
        Assert.AreEqual("VeloxDev Workflow — 未绑定画布", lines[0]);
    }

    private sealed class HudFixture : IDisposable
    {
        private readonly Bitmap _bitmap;
        private readonly Graphics _graphics;
        private readonly VisualHost _host;

        public HudFixture(bool bindTree = true)
        {
            Graph = TestGraph.Create();
            Graph.Tree.GetHelper().Viewport = new Viewport(0d, 0d, 100_000d, 100_000d);

            SurfaceBorder = new VisualCanvas { Name = "PART_SurfaceBorder", Width = 1000, Height = 700 };
            Hud = new WorkflowInfoOverlay();
            SurfaceBorder.Add(Hud);
            if (bindTree)
            {
                Hud.DataContext = Graph.Tree;
            }

            _host = new VisualHost { Size = new DrawingSize(1200, 800), DpiScaleOverride = 1f };
            _host.Root = SurfaceBorder;
            _bitmap = new Bitmap(1200, 800);
            _graphics = Graphics.FromImage(_bitmap);
            Render();
        }

        public TestGraph Graph { get; }

        public WorkflowInfoOverlay Hud { get; }

        public VisualCanvas SurfaceBorder { get; }

        public void Render()
        {
            Hud.InvalidateVisual();
            _host.RenderTo(_graphics, new DrawingSize(1200, 800));
        }

        public void Dispose()
        {
            _graphics.Dispose();
            _bitmap.Dispose();
            _host.Dispose();
        }
    }
}
