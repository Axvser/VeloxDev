using System.Text.Json;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WebAssembly
{

    /// <summary>
    /// Host-neutral surface geometry backend exposed to the TypeScript SDK: synchronizes the TS model snapshot
    /// into Core proxy components and answers frame, zoom, scroll, pan and center requests with Core math.
    /// </summary>
    public sealed class WebAssemblySurfaceService
    {
        private readonly WebAssemblyRuntime _runtime;
        private readonly Dictionary<string, WebSurfaceSession> _sessions = new(StringComparer.Ordinal);

        internal WebAssemblySurfaceService(WebAssemblyRuntime runtime)
        {
            _runtime = runtime;
        }

        internal void RegisterCommands()
        {
            _runtime.RegisterCommand("surface.sync", payload => Sync(payload));
            _runtime.RegisterCommand("surface.frame", payload => Frame(payload));
            _runtime.RegisterCommand("surface.zoom", payload => Zoom(payload));
            _runtime.RegisterCommand("surface.scroll", payload => Scroll(payload, wheel: true));
            _runtime.RegisterCommand("surface.pan", payload => Scroll(payload, wheel: false));
            _runtime.RegisterCommand("surface.center", payload => Center(payload));
            _runtime.RegisterCommand("surface.arrange", payload => Arrange(payload));
            _runtime.RegisterCommand("surface.hitTestSlot", payload => HitTestSlot(payload));
            _runtime.RegisterCommand("surface.hitTestLink", payload => HitTestLink(payload));
            _runtime.RegisterCommand("surface.minimap", payload => Minimap(payload));
            _runtime.RegisterCommand("workflow.connectionCheck", payload => ConnectionCheck(payload));
            _runtime.RegisterCommand("workflow.groupBounds", payload => GroupBounds(payload));
            _runtime.RegisterCommand("workflow.forkPlan", payload => ForkPlan(payload));
            _runtime.RegisterCommand("surface.overflow", payload => Overflow(payload));
            _runtime.RegisterCommand("surface.dispose", payload => DisposeSession(payload));
            _runtime.RegisterCommand("selection.state", payload => SelectionState(payload));
            _runtime.RegisterCommand("selection.set", payload => SelectionSet(payload));
            _runtime.RegisterCommand("selection.add", payload => SelectionAdd(payload));
            _runtime.RegisterCommand("selection.remove", payload => SelectionRemove(payload));
            _runtime.RegisterCommand("selection.clear", payload => SelectionClear(payload));
            _runtime.RegisterCommand("input.escape", payload => Escape(payload));
            _runtime.RegisterCommand("input.overflow.reset", payload => OverflowReset(payload));
            _runtime.RegisterCommand("input.overflow.clear", payload => OverflowClear(payload));
            _runtime.RegisterCommand("input.overflow.expect", payload => OverflowExpect(payload));
        }

        private WebSurfaceSession ResolveSession(string? sessionId)
        {
            var id = string.IsNullOrEmpty(sessionId) ? "default" : sessionId!;
            if (!_sessions.TryGetValue(id, out var session))
            {
                session = new WebSurfaceSession(id);
                _sessions[id] = session;
                var captured = session;
                WorkflowInput.For(session.Tree).OverflowStepped += (_, e) => DispatchOverflowStepped(captured, e.Result);
            }

            return session;
        }

        private void DispatchOverflowStepped(WebSurfaceSession session, SurfaceOverflowResult result)
        {
            if (_runtime is null) return;
            var layout = session.Tree.Layout;
            var (contentWidth, contentHeight) = session.ComputeContentExtent();
            session.LastContentWidth = contentWidth;
            session.LastContentHeight = contentHeight;
            var frame = session.BuildFrame(
                session.NextFrameId(),
                session.LastEpoch,
                session.ViewportWidth,
                session.ViewportHeight,
                session.RulerReserve,
                session.ScrollX,
                session.ScrollY,
                contentWidth,
                contentHeight,
                includeNodes: false,
                includeLinks: false,
                drag: null);
            _runtime!.DispatchEvent("surface.overflow", Serialize(new WebSurfaceOperationResult
            {
                Changed = result.Changed,
                ScrollX = session.ScrollX,
                ScrollY = session.ScrollY,
                ScaleX = layout.Scale.Horizontal,
                ScaleY = layout.Scale.Vertical,
                ContentWidth = contentWidth,
                ContentHeight = contentHeight,
                Layout = WebLayoutDto.From(layout),
                Frame = frame,
            }));
        }

        internal string Sync(string? payloadJson)
        {
            var request = Deserialize<WebSurfaceSyncRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            session.Apply(request);
            var (width, height) = session.ComputeContentExtent();
            var layout = session.Tree.Layout;
            return Serialize(new WebSurfaceSyncResult
            {
                ContentWidth = width,
                ContentHeight = height,
                ActualWidth = layout.ActualSize.Width,
                ActualHeight = layout.ActualSize.Height,
                ActualOffsetX = layout.ActualOffset.Horizontal,
                ActualOffsetY = layout.ActualOffset.Vertical,
                NegativeX = layout.NegativeOffset.Horizontal,
                NegativeY = layout.NegativeOffset.Vertical,
                PositiveX = layout.PositiveOffset.Horizontal,
                PositiveY = layout.PositiveOffset.Vertical,
                ScaleX = layout.Scale.Horizontal,
                ScaleY = layout.Scale.Vertical,
            });
        }

        internal string Frame(string? payloadJson)
        {
            var request = Deserialize<WebFrameRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            session.LastEpoch = request.Epoch;
            var frame = session.BuildFrame(
                session.ResolveFrameId(request.FrameId), request.Epoch, request.ViewportWidth, request.ViewportHeight,
                request.RulerReserve, request.ScrollX, request.ScrollY,
                request.ContentWidth, request.ContentHeight,
                request.IncludeNodes, request.IncludeLinks, request.Drag);
            return Serialize(frame);
        }

        internal string Zoom(string? payloadJson)
        {
            var request = Deserialize<WebZoomRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            session.LastEpoch = request.Epoch;
            var tree = session.Tree;
            var layout = tree.Layout;
            var viewportWidth = Math.Max(1d, Fin(request.ViewportWidth, 1d));
            var viewportHeight = Math.Max(1d, Fin(request.ViewportHeight, 1d));
            var rulerReserve = Math.Max(0d, Fin(request.RulerReserve, 0d));

            var previousScale = layout.Scale.Horizontal;
            var count = (int)Math.Max(1, Math.Round(Math.Abs(request.WheelDelta) / 120d));
            var nextScale = WorkflowSurfaceMath.NextZoomScale(previousScale, request.WheelDelta, count);
            if (Math.Abs(nextScale - previousScale) <= 1e-12d)
            {
                return Serialize(new WebSurfaceOperationResult
                {
                    Changed = false,
                    ScrollX = session.ScrollX,
                    ScrollY = session.ScrollY,
                    ScaleX = previousScale,
                    ScaleY = layout.Scale.Vertical,
                    ContentWidth = session.LastContentWidth,
                    ContentHeight = session.LastContentHeight,
                });
            }

            var currentScrollX = Math.Max(0d, Fin(request.ScrollX, session.ScrollX));
            var currentScrollY = Math.Max(0d, Fin(request.ScrollY, session.ScrollY));
            var reachW = Math.Max(0d, Fin(request.ReachWidth, 0d));
            var reachH = Math.Max(0d, Fin(request.ReachHeight, 0d));

            double targetScrollX;
            double targetScrollY;
            double contentExtentW;
            double contentExtentH;

            if (layout.ZoomCenter == ZoomCenter.ViewportCenter)
            {
                var (wx, wy) = WorkflowSurfaceMath.WorldAtViewportCenter(
                    currentScrollX - rulerReserve, currentScrollY - rulerReserve,
                    viewportWidth, viewportHeight, layout);
                layout.CollapsePivot = new Anchor(wx, wy, 0);
                layout.Scale = new Scale(nextScale, nextScale);
                WorkflowSurfaceMath.EnsureNegativeCover(tree);

                contentExtentW = ExtentWidth(session, reachW);
                contentExtentH = ExtentHeight(session, reachH);
                var maxX = Math.Max(0d, rulerReserve + contentExtentW - viewportWidth);
                var maxY = Math.Max(0d, rulerReserve + contentExtentH - viewportHeight);

                var (baseX, baseY) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, viewportWidth, viewportHeight);
                var desiredX = rulerReserve + baseX;
                var desiredY = rulerReserve + baseY;
                var clampedX = WorkflowSurfaceMath.ClampScrollOffset(desiredX, maxX, layout, horizontal: true);
                var clampedY = WorkflowSurfaceMath.ClampScrollOffset(desiredY, maxY, layout, horizontal: false);

                if (Math.Abs(clampedX - desiredX) > double.Epsilon || Math.Abs(clampedY - desiredY) > double.Epsilon)
                {
                    contentExtentW = ExtentWidth(session, reachW);
                    contentExtentH = ExtentHeight(session, reachH);
                    maxX = Math.Max(0d, rulerReserve + contentExtentW - viewportWidth);
                    maxY = Math.Max(0d, rulerReserve + contentExtentH - viewportHeight);
                    (baseX, baseY) = WorkflowSurfaceMath.PivotCenterScroll(wx, wy, layout, viewportWidth, viewportHeight);
                    desiredX = rulerReserve + baseX;
                    desiredY = rulerReserve + baseY;
                }

                targetScrollX = WorkflowSurfaceMath.ClampValue(desiredX, 0d, maxX);
                targetScrollY = WorkflowSurfaceMath.ClampValue(desiredY, 0d, maxY);
            }
            else
            {
                layout.Scale = new Scale(nextScale, nextScale);
                WorkflowSurfaceMath.EnsureNegativeCover(tree);
                contentExtentW = ExtentWidth(session, reachW);
                contentExtentH = ExtentHeight(session, reachH);
                var maxX = Math.Max(0d, rulerReserve + contentExtentW - viewportWidth);
                var maxY = Math.Max(0d, rulerReserve + contentExtentH - viewportHeight);
                targetScrollX = WorkflowSurfaceMath.ClampValue(currentScrollX, 0d, maxX);
                targetScrollY = WorkflowSurfaceMath.ClampValue(currentScrollY, 0d, maxY);
            }

            var predicted = PredictSlotAnchors(session, previousScale, nextScale);
            session.ScrollX = targetScrollX;
            session.ScrollY = targetScrollY;
            session.ViewportWidth = viewportWidth;
            session.ViewportHeight = viewportHeight;
            session.RulerReserve = rulerReserve;
            session.LastContentWidth = contentExtentW;
            session.LastContentHeight = contentExtentH;

            var frame = session.BuildFrame(
                session.ResolveFrameId(request.FrameId),
                request.Epoch,
                viewportWidth,
                viewportHeight,
                rulerReserve,
                targetScrollX,
                targetScrollY,
                contentExtentW,
                contentExtentH,
                includeNodes: true,
                includeLinks: true,
                drag: null);

            return Serialize(new WebSurfaceOperationResult
            {
                Changed = true,
                ScrollX = targetScrollX,
                ScrollY = targetScrollY,
                ScaleX = nextScale,
                ScaleY = nextScale,
                ContentWidth = contentExtentW,
                ContentHeight = contentExtentH,
                Layout = WebLayoutDto.From(layout),
                SlotAnchors = predicted,
                Frame = frame,
            });
        }

        internal string Scroll(string? payloadJson, bool wheel)
        {
            var request = Deserialize<WebScrollRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            session.LastEpoch = request.Epoch;
            var viewportWidth = Math.Max(1d, Fin(request.ViewportWidth, 1d));
            var viewportHeight = Math.Max(1d, Fin(request.ViewportHeight, 1d));
            var rulerReserve = Math.Max(0d, Fin(request.RulerReserve, 0d));

            session.ViewportWidth = viewportWidth;
            session.ViewportHeight = viewportHeight;
            session.RulerReserve = rulerReserve;
            session.ScrollX = Math.Max(0d, Fin(request.ScrollX, session.ScrollX));
            session.ScrollY = Math.Max(0d, Fin(request.ScrollY, session.ScrollY));

            var host = new WebSurfaceScrollHost(session);
            var scroller = new SurfaceScrollerCore(host);
            if (wheel)
            {
                scroller.ScrollBy(request.DeltaX, request.DeltaY);
            }
            else
            {
                scroller.PanBy(request.DeltaX, request.DeltaY);
            }

            var (contentWidth, contentHeight) = session.ComputeContentExtent();
            session.LastContentWidth = contentWidth;
            session.LastContentHeight = contentHeight;
            var frame = session.BuildFrame(
                session.ResolveFrameId(request.FrameId),
                request.Epoch,
                viewportWidth,
                viewportHeight,
                rulerReserve,
                session.ScrollX,
                session.ScrollY,
                contentWidth,
                contentHeight,
                includeNodes: false,
                includeLinks: false,
                drag: null);

            return Serialize(new WebSurfaceOperationResult
            {
                Changed = true,
                ScrollX = session.ScrollX,
                ScrollY = session.ScrollY,
                ScaleX = session.Tree.Layout.Scale.Horizontal,
                ScaleY = session.Tree.Layout.Scale.Vertical,
                ContentWidth = contentWidth,
                ContentHeight = contentHeight,
                Layout = WebLayoutDto.From(session.Tree.Layout),
                Frame = frame,
            });
        }

        internal string Center(string? payloadJson)
        {
            var request = Deserialize<WebCenterRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            session.LastEpoch = request.Epoch;
            var viewportWidth = Math.Max(1d, Fin(request.ViewportWidth, 1d));
            var viewportHeight = Math.Max(1d, Fin(request.ViewportHeight, 1d));
            var rulerReserve = Math.Max(0d, Fin(request.RulerReserve, 0d));
            session.ViewportWidth = viewportWidth;
            session.ViewportHeight = viewportHeight;
            session.RulerReserve = rulerReserve;

            var host = new WebSurfaceScrollHost(session);
            var scroller = new SurfaceScrollerCore(host);
            scroller.CenterOn(request.LocalX, request.LocalY, rulerReserve, rulerReserve);

            var (contentWidth, contentHeight) = session.ComputeContentExtent();
            session.LastContentWidth = contentWidth;
            session.LastContentHeight = contentHeight;
            var frame = session.BuildFrame(
                session.ResolveFrameId(request.FrameId),
                request.Epoch,
                viewportWidth,
                viewportHeight,
                rulerReserve,
                session.ScrollX,
                session.ScrollY,
                contentWidth,
                contentHeight,
                includeNodes: false,
                includeLinks: false,
                drag: null);

            return Serialize(new WebSurfaceOperationResult
            {
                Changed = true,
                ScrollX = session.ScrollX,
                ScrollY = session.ScrollY,
                ScaleX = session.Tree.Layout.Scale.Horizontal,
                ScaleY = session.Tree.Layout.Scale.Vertical,
                ContentWidth = contentWidth,
                ContentHeight = contentHeight,
                Layout = WebLayoutDto.From(session.Tree.Layout),
                Frame = frame,
            });
        }

        internal string DisposeSession(string? payloadJson)
        {
            var request = Deserialize<WebSessionRequest>(payloadJson);
            var id = string.IsNullOrEmpty(request.SessionId) ? "default" : request.SessionId!;
            if (_sessions.TryGetValue(id, out var session))
                WorkflowInput.For(session.Tree).ClearOverflowRequest();
            _sessions.Remove(id);
            return "{\"disposed\":true}";
        }

        internal string SelectionState(string? payloadJson)
        {
            var request = Deserialize<WebSessionRequest>(payloadJson);
            var session = ResolveSession(request?.SessionId);
            return Serialize(SelectionStateOf(session));
        }

        internal string SelectionSet(string? payloadJson) => MutateSelection(payloadJson, static (selection, nodes) => selection.Set(nodes));
        internal string SelectionAdd(string? payloadJson) => MutateSelection(payloadJson, static (selection, nodes) => selection.Add(nodes));
        internal string SelectionRemove(string? payloadJson) => MutateSelection(payloadJson, static (selection, nodes) => selection.Remove(nodes));
        internal string SelectionClear(string? payloadJson) => MutateSelection(payloadJson, null);

        private string MutateSelection(string? payloadJson, Action<WorkflowSelection, IEnumerable<INodeComponent>>? mutate)
        {
            var request = Deserialize<WebSelectionRequest>(payloadJson);
            var session = ResolveSession(request?.SessionId);
            var selection = WorkflowSelection.For(session.Tree);
            if (mutate is null)
            {
                selection.Clear();
            }
            else
            {
                var ids = request?.NodeIds ?? Array.Empty<string>();
                var nodes = session.NodesFor(ids);
                mutate(selection, nodes);
            }
            return Serialize(SelectionStateOf(session));
        }

        private static WebSelectionStateDto SelectionStateOf(WebSurfaceSession session)
        {
            var selection = WorkflowSelection.For(session.Tree);
            var nodes = selection.Nodes;
            var ids = new List<string>(nodes.Count);
            foreach (var node in nodes)
            {
                if (node is WebNode web) ids.Add(web.Id);
            }

            var bounds = selection.GetBounds();
            return new WebSelectionStateDto
            {
                Revision = selection.Revision,
                NodeIds = ids.ToArray(),
                BoundsX = bounds.IsEmpty ? 0d : bounds.Horizontal,
                BoundsY = bounds.IsEmpty ? 0d : bounds.Vertical,
                BoundsWidth = bounds.IsEmpty ? 0d : bounds.Width,
                BoundsHeight = bounds.IsEmpty ? 0d : bounds.Height,
            };
        }

        internal string OverflowExpect(string? payloadJson)
        {
            var request = Deserialize<WebOverflowExpectRequest>(payloadJson) ?? new WebOverflowExpectRequest();
            var session = ResolveSession(request.SessionId);
            var expected = request.Expected ?? new WebViewportDto();
            WorkflowInput.For(session.Tree).UpdateOverflowExpectedViewport(
                new Viewport(expected.X, expected.Y, Math.Max(1d, expected.Width), Math.Max(1d, expected.Height)));
            return Serialize(new WebOverflowExpectResult { Updated = true });
        }

        internal string OverflowReset(string? payloadJson)
        {
            var request = Deserialize<WebSessionRequest>(payloadJson);
            var session = ResolveSession(request?.SessionId);
            WorkflowInput.For(session.Tree).ResetOverflowDrive();
            return Serialize(new WebOverflowResetResult { Reset = true });
        }

        internal string OverflowClear(string? payloadJson)
        {
            var request = Deserialize<WebSessionRequest>(payloadJson);
            var session = ResolveSession(request?.SessionId);
            WorkflowInput.For(session.Tree).ClearOverflowRequest();
            return Serialize(new WebOverflowClearResult { Cleared = true });
        }

        internal string Escape(string? payloadJson)
        {
            var request = Deserialize<WebSessionRequest>(payloadJson);
            var session = ResolveSession(request?.SessionId);
            var input = WorkflowInput.For(session.Tree);
            input.EnableEscapePreset();
            var action = input.ApplyEscapePreset();
            return Serialize(new WebEscapeResultDto
            {
                Action = (int)action,
                Selection = SelectionStateOf(session),
            });
        }

        internal string Overflow(string? payloadJson)
        {
            var request = Deserialize<WebSurfaceOverflowRequest>(payloadJson) ?? new WebSurfaceOverflowRequest();
            var session = ResolveSession(request.SessionId);
            session.LastEpoch = request.Epoch;
            if (request.ViewportWidth > 0d) session.ViewportWidth = request.ViewportWidth;
            if (request.ViewportHeight > 0d) session.ViewportHeight = request.ViewportHeight;
            if (request.RulerReserve >= 0d) session.RulerReserve = request.RulerReserve;
            if (request.ScrollX is { } syncScrollX && IsFinite(syncScrollX)) session.ScrollX = Math.Max(0d, syncScrollX);
            if (request.ScrollY is { } syncScrollY && IsFinite(syncScrollY)) session.ScrollY = Math.Max(0d, syncScrollY);

            var layout = session.Tree.Layout;
            var host = new ReserveAwareScrollHost(session);
            var input = WorkflowInput.For(session.Tree);
            input.ScrollHost = host;
            var expected = request.Expected ?? new WebViewportDto();
            var actions = request.Actions == 0
                ? SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll
                : (SurfaceOverflowActions)request.Actions;
            var current = new Viewport(
                host.HorizontalOffset - layout.ActualOffset.Horizontal,
                host.VerticalOffset - layout.ActualOffset.Vertical,
                host.ViewportWidth,
                host.ViewportHeight);
            var result = input.RequestOverflow(new SurfaceOverflowContext
            {
                Context = request.Context ?? SelectionStateOf(session),
                CurrentViewport = current,
                ExpectedViewport = new Viewport(expected.X, expected.Y, Math.Max(1d, expected.Width), Math.Max(1d, expected.Height)),
                Actions = actions,
            });

            var (contentWidth, contentHeight) = session.ComputeContentExtent();
            session.LastContentWidth = contentWidth;
            session.LastContentHeight = contentHeight;
            var frame = session.BuildFrame(
                session.ResolveFrameId(request.FrameId),
                request.Epoch,
                session.ViewportWidth,
                session.ViewportHeight,
                session.RulerReserve,
                session.ScrollX,
                session.ScrollY,
                contentWidth,
                contentHeight,
                includeNodes: false,
                includeLinks: false,
                drag: null);
            return Serialize(new WebSurfaceOverflowResultDto
            {
                Changed = result.Changed,
                Expanded = result.Expanded,
                ScrollX = session.ScrollX,
                ScrollY = session.ScrollY,
                ExpandedX = layout.NegativeOffset.Horizontal,
                ExpandedY = layout.NegativeOffset.Vertical,
                ContentWidth = contentWidth,
                ContentHeight = contentHeight,
                Layout = WebLayoutDto.From(layout),
                Frame = frame,
            });
        }

        internal string HitTestSlot(string? payloadJson)
        {
            var request = Deserialize<WebHitTestRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            var hit = SlotHitTestEx.HitTest(
                session.Tree, request.X, request.Y,
                request.Radius is { } radius && IsFinite(radius) && radius > 0d ? radius : SlotHitTestEx.DefaultHitRadius);
            return Serialize(new WebHitTestSlotResult
            {
                SlotId = (hit as WebSlot)?.Id,
                NodeId = (hit?.Parent as WebNode)?.Id,
            });
        }

        internal string HitTestLink(string? payloadJson)
        {
            var request = Deserialize<WebHitTestRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            var hit = session.Tree.HitTestVisibleLinks(
                request.X, request.Y,
                request.Radius is { } radius && IsFinite(radius) && radius > 0d ? radius : LinkHitTestEx.DefaultHitRadius);
            return Serialize(new WebHitTestLinkResult { LinkId = (hit as WebLink)?.Id });
        }

        internal string Minimap(string? payloadJson)
        {
            var request = Deserialize<WebMinimapRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            var tree = session.Tree;
            var width = Math.Max(1d, Fin(request.Width, 200d));
            var height = Math.Max(1d, Fin(request.Height, 140d));
            var padding = Math.Max(0d, Fin(request.Padding, 2d));
            var minSize = Math.Max(1d, Fin(request.MinSize, 20d));
            var minThumb = Math.Max(0d, Fin(request.MinimumThumbSize, 2d));
            var area = new SurfaceAvailableArea
            {
                Right = Math.Max(0d, Fin(request.AvailableRight, 0d)),
                Top = Math.Max(0d, Fin(request.AvailableTop, 0d)),
                Bottom = Math.Max(0d, Fin(request.AvailableBottom, 0d)),
                Margin = Math.Max(0d, Fin(request.Margin, 12d)),
            };
            var placement = area.GetRect(width, height, minSize);
            var mmW = Math.Max(1d, placement.Width);
            var mmH = Math.Max(1d, placement.Height);

            var rects = new List<(double X, double Y, double W, double H)>();
            var nodes = new List<(WebNode Node, double X, double Y, double W, double H)>();
            foreach (var node in tree.Nodes)
            {
                if (node is not WebNode web) continue;
                var anchor = web.Anchor;
                var size = web.Size;
                if (!IsFinite(anchor.Horizontal) || !IsFinite(anchor.Vertical)
                    || !IsFinite(size.Width) || !IsFinite(size.Height)) continue;
                rects.Add((anchor.Horizontal, anchor.Vertical, size.Width, size.Height));
                nodes.Add((web, anchor.Horizontal, anchor.Vertical, size.Width, size.Height));
            }

            var content = WorkflowBounds.FromNodes(rects);
            var scrollX = request.ScrollX ?? session.ScrollX;
            var scrollY = request.ScrollY ?? session.ScrollY;
            var viewportW = Math.Max(1d, request.ViewportWidth ?? session.ViewportWidth);
            var viewportH = Math.Max(1d, request.ViewportHeight ?? session.ViewportHeight);
            var layout = tree.Layout;
            var vpLeft = scrollX - session.RulerReserve - layout.ActualOffset.Horizontal;
            var vpTop = scrollY - session.RulerReserve - layout.ActualOffset.Vertical;
            var (originX, originY, scale) = WorkflowSurfaceMath.MinimapFit(
                content.Width, content.Height, mmW - padding * 2d, mmH - padding * 2d, padding);

            var result = new WebMinimapResult
            {
                MinimapX = placement.Left, MinimapY = placement.Top,
                MinimapWidth = mmW, MinimapHeight = mmH,
                ContentLeft = content.Left, ContentTop = content.Top,
                ContentWidth = content.Width, ContentHeight = content.Height,
                OriginX = originX, OriginY = originY, Scale = scale,
                ViewportX = vpLeft, ViewportY = vpTop,
                ViewportWidth = viewportW, ViewportHeight = viewportH,
            };

            if (!content.IsEmpty)
            {
                foreach (var (node, x, y, w, h) in nodes)
                {
                    var (mx, my) = WorkflowSurfaceMath.MinimapLocal(x, y, content.Left, content.Top, originX, originY, scale);
                    result.Nodes.Add(new WebMinimapNodeDto
                    {
                        Id = node.Id, X = x, Y = y, Width = w, Height = h,
                        MappedX = mx, MappedY = my,
                        MappedWidth = Math.Max(minThumb, w * scale),
                        MappedHeight = Math.Max(minThumb, h * scale),
                    });
                }

                var (vx, vy, vw, vh) = WorkflowSurfaceMath.MinimapViewportRect(
                    originX, originY, scale,
                    vpLeft, vpTop, viewportW, viewportH,
                    content.Left, content.Top,
                    mmW, mmH, minRectSize: 2d);
                result.MappedViewportX = vx;
                result.MappedViewportY = vy;
                result.MappedViewportWidth = vw;
                result.MappedViewportHeight = vh;

                var selection = WorkflowSelection.For(tree);
                if (selection.Count >= 2)
                {
                    var selectionBounds = selection.GetBounds(12d);
                    if (!selectionBounds.IsEmpty)
                    {
                        var (sx, sy, sw, sh) = WorkflowSurfaceMath.MinimapViewportRect(
                            originX, originY, scale,
                            selectionBounds.Horizontal, selectionBounds.Vertical,
                            selectionBounds.Width, selectionBounds.Height,
                            content.Left, content.Top, mmW, mmH, minRectSize: 1d);
                        result.HasSelectionFrame = true;
                        result.SelectionX = selectionBounds.Horizontal;
                        result.SelectionY = selectionBounds.Vertical;
                        result.SelectionWidth = selectionBounds.Width;
                        result.SelectionHeight = selectionBounds.Height;
                        result.MappedSelectionX = sx;
                        result.MappedSelectionY = sy;
                        result.MappedSelectionWidth = sw;
                        result.MappedSelectionHeight = sh;
                    }
                }
            }

            if (request.X is { } mmX && request.Y is { } mmY && IsFinite(mmX) && IsFinite(mmY))
            {
                var (lx, ly) = WorkflowSurfaceMath.MinimapToCanvasLocal(
                    mmX, mmY, originX, originY, scale, content.Left, content.Top);
                var (sx, sy) = WorkflowSurfaceMath.MinimapToScroll(
                    lx, ly, viewportW, viewportH, layout.ActualOffset.Horizontal, layout.ActualOffset.Vertical);
                result.LocalX = lx;
                result.LocalY = ly;
                result.ScrollX = Math.Max(0d, session.RulerReserve + sx);
                result.ScrollY = Math.Max(0d, session.RulerReserve + sy);
            }

            return Serialize(result);
        }

        internal string ConnectionCheck(string? payloadJson)
        {
            var request = Deserialize<WebConnectionCheckRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            var sender = session.FindSlot(request.SenderId)
                ?? throw new ArgumentException($"Unknown sender slot '{request.SenderId}'.");
            var receiver = session.FindSlot(request.ReceiverId)
                ?? throw new ArgumentException($"Unknown receiver slot '{request.ReceiverId}'.");
            var check = session.Tree.StandardCheckConnection(sender, receiver);
            return Serialize(new WebConnectionCheckResult
            {
                Valid = check.IsValid,
                Reason = (int)check.Reason,
                ReasonName = check.Reason.ToString(),
                Message = check.Message,
            });
        }

        internal string GroupBounds(string? payloadJson)
        {
            var request = Deserialize<WebGroupBoundsRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            var nodes = request.NodeIds is { Length: > 0 }
                ? session.NodesFor(request.NodeIds)
                : new List<INodeComponent>(WorkflowSelection.For(session.Tree).Nodes);
            if (nodes.Count == 0)
            {
                return Serialize(new WebGroupBoundsResult());
            }

            var margin = request.Margin > 0d && IsFinite(request.Margin) ? request.Margin : 0d;
            var group = session.Tree.SelectGroup(nodes, margin);
            var bounds = group.Bounds;
            return Serialize(new WebGroupBoundsResult
            {
                Count = group.Count,
                X = bounds.IsEmpty ? 0d : bounds.Horizontal,
                Y = bounds.IsEmpty ? 0d : bounds.Vertical,
                Width = bounds.IsEmpty ? 0d : bounds.Width,
                Height = bounds.IsEmpty ? 0d : bounds.Height,
            });
        }

        internal string ForkPlan(string? payloadJson)
        {
            var request = Deserialize<WebForkPlanRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            var margin = request.Margin > 0d && IsFinite(request.Margin) ? request.Margin : 0d;
            NodeGroup group;
            if (request.Source is { } source && IsFinite(source.X) && IsFinite(source.Y)
                && IsFinite(source.Width) && IsFinite(source.Height) && source.Width > 0d && source.Height > 0d)
            {
                group = session.Tree.SelectGroup(new Viewport(source.X, source.Y, source.Width, source.Height), margin);
            }
            else
            {
                var nodes = request.NodeIds is { Length: > 0 }
                    ? session.NodesFor(request.NodeIds)
                    : new List<INodeComponent>(WorkflowSelection.For(session.Tree).Nodes);
                group = session.Tree.SelectGroup(nodes, margin);
            }

            var selected = new HashSet<INodeComponent>(group.Nodes);
            var result = new WebForkPlanResult
            {
                OffsetX = Fin(request.OffsetX, 0d),
                OffsetY = Fin(request.OffsetY, 0d),
            };
            foreach (var node in group.Nodes)
            {
                if (node is WebNode web) result.NodeIds.Add(web.Id);
            }
            foreach (var link in session.Tree.Links)
            {
                if (link is not WebLink webLink) continue;
                if (link.Sender?.Parent is { } sender && link.Receiver?.Parent is { } receiver
                    && selected.Contains(sender) && selected.Contains(receiver))
                {
                    result.LinkIds.Add(webLink.Id);
                }
            }
            var bounds = group.Bounds;
            result.X = bounds.IsEmpty ? 0d : bounds.Horizontal;
            result.Y = bounds.IsEmpty ? 0d : bounds.Vertical;
            result.Width = bounds.IsEmpty ? 0d : bounds.Width;
            result.Height = bounds.IsEmpty ? 0d : bounds.Height;
            return Serialize(result);
        }

        internal string Arrange(string? payloadJson)
        {
            var request = Deserialize<WebArrangeRequest>(payloadJson);
            var session = ResolveSession(request.SessionId);
            var tree = session.Tree;

            INodeComponent? startNode = null;
            if (!string.IsNullOrEmpty(request.NodeId))
            {
                foreach (var node in tree.Nodes)
                {
                    if (node is WebNode webNode && string.Equals(webNode.Id, request.NodeId, StringComparison.Ordinal))
                    {
                        startNode = node;
                        break;
                    }
                }

                if (startNode is null)
                {
                    throw new ArgumentException($"Unknown layout start node '{request.NodeId}'.");
                }
            }

            HashSet<string>? pinnedIds = request.PinnedIds is { Length: > 0 }
                ? new HashSet<string>(request.PinnedIds, StringComparer.Ordinal)
                : null;

            var options = new WorkflowLayoutOptions
            {
                Traversal = ParseTraversal(request.Traversal),
                PinStartNode = request.PinStartNode,
                MaxDepth = request.MaxDepth,
                ColumnGap = Fin(request.ColumnGap, 64d),
                RowGap = Fin(request.RowGap, 32d),
                PositionTolerance = Fin(request.PositionTolerance, 8d),
                MaxSweeps = request.MaxSweeps > 0 ? request.MaxSweeps : 8,
                TileSize = Fin(request.TileSize, 256d),
                ParallelThreshold = request.ParallelThreshold > 0 ? request.ParallelThreshold : 64,
                MeasureCost = request.MeasureCost,
                DryRun = request.DryRun,
                StartNode = startNode,
                Pinned = pinnedIds is null
                    ? null
                    : node => node is WebNode webNode && pinnedIds.Contains(webNode.Id),
            };

            var problem = WorkflowLayoutProblemBuilder.Build(tree, options);
            var solution = new WorkflowLayoutPipeline().Solve(problem, options);

            var placements = new List<WebLayoutPlacementDto>(solution.Placements.Count);
            var movedCount = 0;
            for (var i = 0; i < solution.Placements.Count; i++)
            {
                var placement = solution.Placements[i];
                var source = solution.Problem.Sources[i];
                var nodeId = source is WebNode webNode ? webNode.Id : string.Empty;
                var layer = solution.Problem.Nodes[i].Layer;
                placements.Add(new WebLayoutPlacementDto
                {
                    NodeId = nodeId,
                    X = placement.X,
                    Y = placement.Y,
                    Layer = layer,
                    Moved = placement.Moved,
                    Pinned = placement.IsPinned,
                });
                if (placement.Moved) movedCount++;
            }

            var cost = solution.Cost;
            return Serialize(new WebArrangeResultDto
            {
                DryRun = options.DryRun,
                MovedCount = movedCount,
                Placements = placements,
                CostMeasured = cost.CostMeasured,
                Crossings = cost.Crossings,
                CrossingsApproximate = cost.CrossingsApproximate,
                Overlaps = cost.Overlaps,
                OverlapArea = cost.OverlapArea,
                Displacement = cost.Displacement,
                Diagnostics = new List<string>(solution.Diagnostics),
            });
        }

        private static WorkflowLayoutTraversal ParseTraversal(string? traversal)
        {
            if (string.IsNullOrWhiteSpace(traversal)) return WorkflowLayoutTraversal.Downstream;
            if (Enum.TryParse<WorkflowLayoutTraversal>(traversal, ignoreCase: true, out var parsed)) return parsed;
            throw new ArgumentException($"Unknown layout traversal '{traversal}'.");
        }

        private static List<WebSlotAnchorDto> PredictSlotAnchors(WebSurfaceSession session, double previousScale, double nextScale)
        {
            var result = new List<WebSlotAnchorDto>();
            foreach (var node in session.Tree.Nodes)
            {
                if (node is not WebNode webNode) continue;
                foreach (var slot in webNode.Slots)
                {
                    if (slot is not WebSlot webSlot) continue;
                    var anchor = webSlot.Anchor;
                    if (!IsFinite(anchor.Horizontal) || !IsFinite(anchor.Vertical)) continue;
                    var measured = webSlot.MeasuredScale;
                    var factor = (measured > 0d ? measured : previousScale) / nextScale;
                    var predicted = new Anchor(anchor.Horizontal * factor, anchor.Vertical * factor, anchor.Layer);
                    webSlot.Anchor = predicted;
                    webSlot.MeasuredScale = nextScale;
                    result.Add(new WebSlotAnchorDto
                    {
                        Id = webSlot.Id,
                        AnchorX = predicted.Horizontal,
                        AnchorY = predicted.Vertical,
                        Layer = predicted.Layer,
                        MeasuredScale = nextScale,
                    });
                }
            }

            return result;
        }

        private static double ExtentWidth(WebSurfaceSession session, double reachWidth)
        {
            var (width, _) = session.SyncExtentWithReach(reachWidth, 0d);
            return Math.Max(1d, width);
        }

        private static double ExtentHeight(WebSurfaceSession session, double reachHeight)
        {
            var (_, height) = session.SyncExtentWithReach(0d, reachHeight);
            return Math.Max(1d, height);
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static double Fin(double value, double fallback)
            => !double.IsNaN(value) && !double.IsInfinity(value) ? value : fallback;

        private static T Deserialize<T>(string? json) where T : new()
            => string.IsNullOrWhiteSpace(json)
                ? new T()
                : JsonSerializer.Deserialize<T>(json, WebAssemblyRuntime.JsonOptions) ?? new T();

        private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, WebAssemblyRuntime.JsonOptions);
    }
}
