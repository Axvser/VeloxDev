// VeloxDev Workflow — Blazor interaction helpers.
// Surface pan / scroll, node drag, slot connection, slot layout measurement, and minimap navigation.
// Every init* function returns a `{ dispose() }` handle so components can tear down listeners.

interface CanvasPoint { x: number; y: number; }
interface MinimapRectRegistration {
    rect: Element | null;
    el: HTMLElement;
    width: number;
    height: number;
    nodeRects: Element[];
}

// Typed contracts mirroring the Core DTOs (System.Text.Json camelCase).
interface WorkflowNodeGeometry {
    id: string;
    left: number; top: number; width: number; height: number;
    designWidth?: number;
    cardScale?: number;
}
interface WorkflowLinkGeometry {
    linkId: string;
    x0: number; y0: number; x1: number; y1: number;
    x2: number; y2: number; x3: number; y3: number;
    cubicPath: string;
    polylinePath: string;
}
interface WorkflowNodeDragFrame {
    sessionId: number;
    nodeId: string;
    accepted: boolean;
    active: boolean;
}
interface WorkflowSurfaceFrame {
    frameId: number;
    epoch: number;
    layoutX: number; layoutY: number;
    contentWidth: number; contentHeight: number;
    translateX: number; translateY: number;
    extentWidth: number; extentHeight: number;
    scrollX: number | null;
    scrollY: number | null;
    viewportWidth: number; viewportHeight: number;
    rulerReserve: number;
    scale: number;
    nodes: WorkflowNodeGeometry[] | null;
    links: WorkflowLinkGeometry[] | null;
    drag?: WorkflowNodeDragFrame | null;
}
interface WorkflowWheelScrollResult {
    prevented: boolean;
    frame: WorkflowSurfaceFrame | null;
}
// Browser pointer packet for the C# input route (SurfacePointerKind / PointerInputPacket).
interface PointerInputPacket {
    kind: number;
    localX: number; localY: number;
    clientX: number; clientY: number;
    button: number;
    clickCount: number;
    modifiers: number;
    targetId: string | null;
    layer: number;
    epoch: number;
    frameId: number;
    scrollX: number; scrollY: number;
    viewportWidth: number; viewportHeight: number;
    fromMinimap: boolean;
}
interface PointerHitResult {
    localX: number; localY: number;
    targetId: string | null;
    layer: number;
}
interface HitTarget { id: string | null; layer: number; }
// DOM facts reported to C# so SurfaceMetrics is assembled there.
interface SurfaceFacts {
    surfaceWidth: number;
    surfaceHeight: number;
    verticalScrollBar: number;
    horizontalScrollBar: number;
    rulerBand: number;
}
const PointerKind = {
    Entered: 0,
    Moved: 1,
    Exited: 2,
    Pressed: 3,
    Released: 4,
    Wheel: 5,
    CaptureGained: 6,
    CaptureLost: 7
} as const;
interface SlotMeasurementEntry {
    slotId: string;
    canvasLocalX: number;
    canvasLocalY: number;
    isMeasured: boolean;
    isVisible: boolean;
}
interface SlotMeasurementBatch {
    epoch: number;
    frameId: number;
    requestId: number;
    nodeId: string;
    expectedSlotCount: number;
    hostWidth: number;
    hostHeight: number;
    slots: SlotMeasurementEntry[];
}
interface SurfacePanState { lastX: number; lastY: number; }
interface NodeDragState { startX: number; startY: number; lastX: number; lastY: number; pointerId: number; sessionId: number; }
interface ActiveDrag { sessionId: number; geometry: WorkflowNodeGeometry; }
interface SlotLayoutEntry {
    hostEl: Element;
    nodeId: string;
    dotnetRef: VeloxDotNetRef | null;
    epochFallback: number;
    requestSeq: number;
    raf: number;
    disposed: boolean;
}

// Versioned stale-render guard: the newest frame's node/link geometry is re-asserted on any DOM
// mutation that lands while the guard window is open, so a late async Blazor render cannot paint an
// older collapse state. A real pointer gesture clears the guard first.
interface SurfaceGuard {
    until: number;
    nodes: Record<string, WorkflowNodeGeometry>;
    links: Record<string, WorkflowLinkGeometry>;
}

interface GroupDragNode {
    el: HTMLElement;
    id: string;
    baseLeft: number;
    baseTop: number;
    authLeft: number;
    authTop: number;
    width: number;
    height: number;
    designWidth: number;
    cardScale: number;
}

interface GroupDragFrame {
    el: HTMLElement;
    baseLeft: number;
    baseTop: number;
    authLeft: number;
    authTop: number;
    hasAuth: boolean;
}

interface GroupDragPreview {
    startX: number;
    startY: number;
    pointerX: number;
    pointerY: number;
    released: boolean;
    settleTimer: number;
    nodes: Record<string, GroupDragNode>;
    nodeList: GroupDragNode[];
    frames: GroupDragFrame[];
}

interface SurfaceState {
    scrollerEl: HTMLElement;
    hostEl: HTMLElement;
    canvasEl: Element | null;
    contentEl: HTMLElement | null;
    gridEl: HTMLElement | null;
    axisXEl: HTMLElement | null;
    axisYEl: HTMLElement | null;
    rulerRoot: HTMLElement | null;
    rulerInnerX: HTMLElement | null;
    rulerInnerY: HTMLElement | null;
    rulerReserve: number;
    epoch: number;
    frameId: number;
    translateX: number;
    translateY: number;
    extentWidth: number;
    extentHeight: number;
    scrollX: number;
    scrollY: number;
    viewportWidth: number;
    viewportHeight: number;
    lastAppliedScrollX: number;
    lastAppliedScrollY: number;
    dotnetRef: VeloxDotNetRef | null;
    panState: SurfacePanState | null;
    panPendingX: number;
    panPendingY: number;
    panBusy: boolean;
    guard: SurfaceGuard | null;
    guardObserver: MutationObserver | null;
    activeDrags: Record<string, ActiveDrag>;
    // Latest applied authoritative geometry per node/link, kept after the short guard window so a
    // zoom step can re-arm the guard against Blazor renders that land before its frame does.
    lastNodes: Record<string, WorkflowNodeGeometry>;
    lastLinks: Record<string, WorkflowLinkGeometry>;
    linkPreviews: Record<string, WorkflowLinkGeometry>;
    externalPreviewRaf: number;
    externalPreviewSlots: Record<string, boolean>;
    groupDrag: GroupDragPreview | null;
    nodeWrappers: Record<string, HTMLElement>;
    pendingReport: number | null;
    disposed: boolean;
    captureDepth: number;
    captureTargetId: string | null;
    lastHitId: string | null;
    lastHitLayer: number;
    lastLocalX: number;
    lastLocalY: number;
    facts: SurfaceFacts | null;
    deferFacts: boolean;
}

// ── Generic browser utilities (exposed on window, used via JSInvoke) ──────────
window.downloadFile = function (fileName: string, contentType: string, base64: string): void {
    const bytes = atob(base64);
    const arr = new Uint8Array(bytes.length);
    for (let i = 0; i < bytes.length; i++) arr[i] = bytes.charCodeAt(i);
    const blob = new Blob([arr], { type: contentType });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = fileName;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    URL.revokeObjectURL(url);
};

window.openFileDialog = function (accept?: string): Promise<string | null> {
    return new Promise(function (resolve) {
        const input = document.createElement('input');
        input.type = 'file';
        input.accept = accept || '';
        input.onchange = function () {
            const file = input.files && input.files[0];
            if (!file) { resolve(null); return; }
            const reader = new FileReader();
            reader.onload = function () { resolve(reader.result as string | null); };
            reader.readAsText(file);
        };
        input.click();
    });
};

window.veloxdevWorkflow = ((): VeloxWorkflowApi => {
    'use strict';

    // Reads the translate of a canvas element from its computed CSS transform.
    // Serialized as matrix(a,b,c,d,e,f) or matrix3d(...). Falls back to {0,0}.
    function getCanvasTranslate(canvasEl: Element | null): CanvasPoint {
        if (!canvasEl) return { x: 0, y: 0 };
        const st = getComputedStyle(canvasEl);
        const t = st.transform;
        if (!t || t === 'none') return { x: 0, y: 0 };
        const m = t.match(/matrix\(([^)]+)\)/);
        if (m) {
            const parts = m[1].split(',').map(v => parseFloat(v.trim()));
            return { x: parts[4] || 0, y: parts[5] || 0 };
        }
        const m3 = t.match(/matrix3d\(([^)]+)\)/);
        if (m3) {
            const parts = m3[1].split(',').map(v => parseFloat(v.trim()));
            return { x: parts[12] || 0, y: parts[13] || 0 };
        }
        return { x: 0, y: 0 };
    }

    // Converts a viewport (client) point into a surface's canvas-local space — the space the link
    // views publish their curves in and the slot anchors live in. Mirrors measureSlotCenters's
    // measurement (client − canvas rect − content-wrapper offset); the content wrapper is a plain
    // translate, so no scale factor applies. Returns null when the surface is not in the DOM.
    function toCanvasLocal(scrollerId: string, clientX: number, clientY: number): [number, number] | null {
        const el = document.getElementById(scrollerId);
        if (!el) return null;
        const canvasEl = el.querySelector('.veloxdev-wf-canvas');
        if (!canvasEl) return null;
        const contentEl = canvasEl.querySelector('.veloxdev-wf-canvas-content') as HTMLElement | null;
        const rect = canvasEl.getBoundingClientRect();
        const contentX = contentEl ? contentEl.offsetLeft : 0;
        const contentY = contentEl ? contentEl.offsetTop : 0;
        return [clientX - rect.left - contentX, clientY - rect.top - contentY];
    }

    // ════════════════════════════════════════════════════════════
    // SURFACE — the DOM apply layer. Geometry, offsets, clamping, overscroll and extent are decided
    // in C#/Core and arrive as WorkflowSurfaceFrame packets; this module only writes the DOM and
    // reports measurements/input back.
    // ════════════════════════════════════════════════════════════
    // Per-surface live state keyed by scroller id.
    const surfaceStates: Record<string, SurfaceState> = {};

    // Slot-layout hosts register here so frame acknowledgements can request a stamped DOM measure for
    // the nodes a frame just moved, without a timer/settle heuristic.
    const slotLayoutEntries: SlotLayoutEntry[] = [];

    // Monotonic drag gesture session shared by every node drag on this page.
    let nodeDragSessionSeq = 0;

    // The minimap's viewport-block <rect> and node rect elements, keyed by scroller id and registered
    // by initMinimap / refreshMinimapNodes. C# computes every coordinate; this module only writes
    // SVG attributes.
    const minimapRects: Record<string, MinimapRectRegistration> = {};

    // Measures the free corner a full-surface minimap layer may draw into:
    //   [availableRight, availableTop, availableBottom, overlayWidth]
    // availableRight = surface width − vertical scrollbar, availableTop = ruler band height,
    // availableBottom = surface height − horizontal scrollbar. The scrollbar thicknesses come from
    // offset/client deltas (the browser reports no scrollbar size); the ruler band is read from the
    // grid decorator's data attribute and falls back to the top band's box. The overlay shares the
    // scroll container's origin, so these lengths need no extra offset.
    function measureMinimapArea(scrollerId: string): [number, number, number, number] | null {
        const scroller = document.getElementById(scrollerId);
        if (!scroller) return null;
        const vBar = Math.max(0, scroller.offsetWidth - scroller.clientWidth);
        const hBar = Math.max(0, scroller.offsetHeight - scroller.clientHeight);
        const surfaceWidth = Math.max(0, scroller.offsetWidth);
        const surfaceHeight = Math.max(0, scroller.offsetHeight);

        let ruler = 0;
        const surface = scroller.closest('.veloxdev-wf-surface');
        const rulerEl = surface ? surface.querySelector('.veloxdev-wf-ruler') : null;
        if (rulerEl) {
            const attr = parseFloat(rulerEl.getAttribute('data-veloxdev-ruler-thickness') as string);
            if (isFinite(attr) && attr >= 0) {
                ruler = attr;
            } else {
                const band = rulerEl.querySelector('.veloxdev-wf-ruler-top');
                if (band) ruler = Math.max(0, band.getBoundingClientRect().height);
            }
        }

        return [
            Math.max(0, surfaceWidth - vBar),
            Math.max(0, ruler),
            Math.max(0, surfaceHeight - hBar),
            surfaceWidth
        ];
    }

    // Positions a node wrapper at an absolute world coordinate (canvas-content-relative). Used by the
    // node-drag behavior for external anchor changes (undo/redo, layout commands); during a live drag
    // the drag handler owns the position directly.
    function setNodePosition(nodeEl: HTMLElement | null, x: number, y: number): void {
        if (!nodeEl) return;
        const sid = scrollerIdOf(nodeEl);
        const state = sid ? surfaceStates[sid] : undefined;
        const id = nodeEl.getAttribute('data-veloxdev-node-id');
        const group = state ? state.groupDrag : null;
        if (state && group && id && group.nodes[id]) {
            const node = group.nodes[id];
            node.authLeft = x;
            node.authTop = y;
            // Keep the optimistic pointer delta, but bake server-side movement (for example overflow
            // auto-scroll) into the base so the wrapper follows it while the pointer stays still.
            const d = groupDragDelta(group);
            node.baseLeft = x - d.dx;
            node.baseTop = y - d.dy;
            const left = px(node.baseLeft + d.dx);
            const top = px(node.baseTop + d.dy);
            if (node.el.style.left !== left) node.el.style.left = left;
            if (node.el.style.top !== top) node.el.style.top = top;
            addExternalPreviewSlots(state, node.el);
            scheduleExternalLinkPreviews(node.el);
            scheduleMeasureForNodeWrapper(nodeEl);
            if (group.released) settleGroupDragIfReady(state);
            return;
        }
        nodeEl.style.left = x + 'px';
        nodeEl.style.top = y + 'px';
        scheduleExternalLinkPreviews(nodeEl);
        scheduleMeasureForNodeWrapper(nodeEl);
    }

    // Legacy fallback design width for templates that have not supplied WorkflowNodeDragBehavior.DesignWidth:
    // the stamped data attribute when present, otherwise its inline width, falling back to 260.
    function cardDesignWidth(card: HTMLElement | null): number {
        if (!card) return 260;
        const attr = parseFloat(card.getAttribute('data-veloxdev-node-design-width') as string);
        if (isFinite(attr) && attr > 0) return attr;
        const inline = parseFloat(card.style.width);
        if (isFinite(inline) && inline > 0) return inline;
        return 260;
    }

    // Formats with the same rounding the Razor templates use (lowercase css scale and wrapper styles),
    // so a frame write and a Blazor render produce identical attribute strings and the stale-render
    // guard does not churn attributes that already match visually.
    function fmt3(value: number): string {
        return String(Math.round(value * 1000) / 1000);
    }

    function fmt4(value: number): string {
        return String(Math.round(value * 10000) / 10000);
    }

    function px(value: number): string {
        return fmt3(value) + 'px';
    }

    function scaleCss(value: number): string {
        return 'scale(' + fmt4(value) + ')';
    }

    // Applies one node's size to its wrapper + card in place, without a Blazor re-render. designWidth
    // is supplied by WorkflowNodeDragBehavior when known; zero falls back to the DOM attribute.
    function setNodeSize(nodeEl: HTMLElement | null, width: number, height: number, designWidth?: number): void {
        if (!nodeEl) return;
        if (width > 0) nodeEl.style.width = px(width);
        if (height > 0) nodeEl.style.height = px(height);
        const card = nodeEl.querySelector('.veloxdev-wf-node-card') as HTMLElement | null;
        if (card && width > 0) {
            const design = (designWidth && isFinite(designWidth) && designWidth > 0) ? designWidth : cardDesignWidth(card);
            card.style.transform = scaleCss(width / design);
            card.style.transformOrigin = 'top left';
        }
        scheduleMeasureForNodeWrapper(nodeEl);
    }

    // Writes an SVG numeric attribute at 0.001 precision; all minimap geometry is computed in C#.
    function coordAttr(value: number): string {
        return isFinite(value) ? String(Math.round(value * 1000) / 1000) : '0';
    }

    // Writes the exact minimap-local viewport block rect computed by Core (MappedViewport). JS only
    // writes the four SVG attributes; no mapping or clamping happens here.
    function setMinimapViewportRect(scrollerId: string, x: number, y: number, w: number, h: number): void {
        const reg = minimapRects[scrollerId];
        const rect = reg ? reg.rect : null;
        if (!rect) return;
        rect.setAttribute('x', coordAttr(x));
        rect.setAttribute('y', coordAttr(y));
        rect.setAttribute('width', coordAttr(w));
        rect.setAttribute('height', coordAttr(h));
    }

    // The .NET node-rect layer renders its <rect>s keyed by node id; after a re-render replaced the
    // subtree this re-reads the viewport block and node rects in DOM order so later pushes target live
    // elements. setMinimapNodeRect / applyMinimapNodeRects then write only changed rects.
    function refreshMinimapNodes(scrollerId: string): void {
        const reg = minimapRects[scrollerId];
        if (!reg || !reg.el) return;
        reg.rect = reg.el.querySelector('.veloxdev-wf-minimap-viewport');
        const layer = reg.el.querySelector('.veloxdev-wf-minimap-nodes');
        reg.nodeRects = layer
            ? Array.prototype.slice.call(layer.querySelectorAll('.veloxdev-wf-minimap-node')) as Element[]
            : [];
    }

    function setMinimapNodeRect(scrollerId: string, index: number, x: number, y: number, w: number, h: number): void {
        const reg = minimapRects[scrollerId];
        const rects = reg && reg.nodeRects;
        const el = rects ? rects[index] : null;
        if (!el) return;
        el.setAttribute('x', coordAttr(x));
        el.setAttribute('y', coordAttr(y));
        el.setAttribute('width', coordAttr(w));
        el.setAttribute('height', coordAttr(h));
    }

    function applyMinimapNodeRects(scrollerId: string, indices: number[], xs: number[], ys: number[], ws: number[], hs: number[]): void {
        const reg = minimapRects[scrollerId];
        const rects = reg && reg.nodeRects;
        if (!rects) return;
        for (let i = 0; i < indices.length; i++) {
            const el = rects[indices[i]];
            if (!el) continue;
            el.setAttribute('x', coordAttr(xs[i]));
            el.setAttribute('y', coordAttr(ys[i]));
            el.setAttribute('width', coordAttr(ws[i]));
            el.setAttribute('height', coordAttr(hs[i]));
        }
    }

    // Routes a pan delta (scroll-offset units; positive advances the scroll offset) through C# so
    // Core SurfaceScrollerCore owns clamping and model overscroll. The returned frame is applied here.
    function panSurfaceBy(scrollerId: string, dx: number, dy: number): void {
        const state = surfaceStates[scrollerId];
        if (!state) {
            const el = document.getElementById(scrollerId);
            if (!el) return;
            const maxX = Math.max(0, el.scrollWidth - el.clientWidth);
            const maxY = Math.max(0, el.scrollHeight - el.clientHeight);
            el.scrollLeft = Math.max(0, Math.min(el.scrollLeft + dx, maxX));
            el.scrollTop = Math.max(0, Math.min(el.scrollTop + dy, maxY));
            return;
        }

        state.panPendingX += dx;
        state.panPendingY += dy;
        pumpPan(state);
    }

    function pumpPan(state: SurfaceState): void {
        if (state.panBusy || state.disposed) return;
        const dx = state.panPendingX;
        const dy = state.panPendingY;
        if (dx === 0 && dy === 0) return;
        state.panPendingX = 0;
        state.panPendingY = 0;
        state.panBusy = true;

        const ref = state.dotnetRef;
        const request = ref
            ? ref.invokeMethodAsync<WorkflowSurfaceFrame | null>('OnSurfacePan', dx, dy)
            : Promise.resolve<WorkflowSurfaceFrame | null>(null);
        Promise.resolve(request).then(function (frame) {
            if (frame) applySurfaceFrameToState(state, frame);
            if (state.panState && (state.panPendingX !== 0 || state.panPendingY !== 0)) {
                applyLocalScrollPrediction(state, state.panPendingX, state.panPendingY);
            }
        }).catch(function () { }).then(function () {
            state.panBusy = false;
            if (!state.disposed && state.panState && (state.panPendingX !== 0 || state.panPendingY !== 0)) {
                pumpPan(state);
            }
        });
    }

    // Scrolls a surface by a world delta (minimap navigation). Routed through C# pan so an overshoot
    // past a minimap edge grows the canvas in the model instead of stopping at the DOM edge.
    function scrollByDelta(scrollerId: string, dx: number, dy: number): void {
        panSurfaceBy(scrollerId, dx, dy);
    }

    // Legacy alias kept for callers that used the wheel-era JS helper; same C# pan path.
    function scrollSurfaceBy(scrollerId: string, dx: number, dy: number): void {
        panSurfaceBy(scrollerId, dx, dy);
    }

    function escapeAttr(value: string): string {
        return value.replace(/\\/g, '\\\\').replace(/"/g, '\\"');
    }

    function scrollerIdOf(element: Element | null): string | null {
        if (!element) return null;
        const scroll = element.closest('.veloxdev-wf-scroll') as HTMLElement | null;
        return scroll && scroll.id ? scroll.id : null;
    }

    // Resolves a node wrapper by id, replacing a detached cached entry after a Blazor re-render
    // replaced the wrapper element.
    function findNodeWrapper(state: SurfaceState, id: string): HTMLElement | null {
        const cached = state.nodeWrappers[id];
        if (cached && cached.isConnected) return cached;
        const found = state.hostEl.querySelector(
            '.veloxdev-wf-node-drag[data-veloxdev-node-id="' + escapeAttr(id) + '"]') as HTMLElement | null;
        if (found) state.nodeWrappers[id] = found;
        else delete state.nodeWrappers[id];
        return found;
    }

    // Card scale: the backend frame's cardScale wins; otherwise its designWidth; DOM attribute only as
    // the legacy fallback for templates that never supplied DesignWidth.
    function resolveCardScale(nodeEl: HTMLElement, g: WorkflowNodeGeometry): number {
        if (isFinite(g.cardScale as number) && (g.cardScale as number) > 0) return g.cardScale as number;
        if (isFinite(g.designWidth as number) && (g.designWidth as number) > 0) return g.width / (g.designWidth as number);
        const card = nodeEl.querySelector('.veloxdev-wf-node-card') as HTMLElement | null;
        return g.width / cardDesignWidth(card);
    }

    // Applies one typed node geometry entry in place; returns true when a DOM attribute changed.
    // While a node is under an active pointer drag its wrapper position belongs to the drag handler
    // (optimistic local position); frames and stale renders skip it unless they carry the drag session.
    function applyNodeGeometryEntry(state: SurfaceState, g: WorkflowNodeGeometry, allowDragging?: boolean): boolean {
        if (!g || !g.id) return false;
        if (!allowDragging && (state.activeDrags[g.id] || (state.groupDrag !== null && state.groupDrag.nodes[g.id]))) return false;
        if (!(g.width > 0) || !(g.height > 0) || !isFinite(g.left) || !isFinite(g.top)) return false;
        const nodeEl = findNodeWrapper(state, g.id);
        if (!nodeEl) return false;
        let dirty = false;
        const left = px(g.left);
        const top = px(g.top);
        const width = px(g.width);
        const height = px(g.height);
        if (nodeEl.style.left !== left) { nodeEl.style.left = left; dirty = true; }
        if (nodeEl.style.top !== top) { nodeEl.style.top = top; dirty = true; }
        if (nodeEl.style.width !== width) { nodeEl.style.width = width; dirty = true; }
        if (nodeEl.style.height !== height) { nodeEl.style.height = height; dirty = true; }
        const card = nodeEl.querySelector('.veloxdev-wf-node-card') as HTMLElement | null;
        if (card) {
            const tf = scaleCss(resolveCardScale(nodeEl, g));
            if (card.style.transform !== tf) { card.style.transform = tf; dirty = true; }
            if (card.style.transformOrigin !== 'top left') { card.style.transformOrigin = 'top left'; dirty = true; }
        }
        return dirty;
    }


    // ════════════════════════════════════════════════════════════
    // LINK FRAME APPLY — Core computes control points and final SVG
    // paths; JS only writes `d` and dispatches the geometry event.
    // ════════════════════════════════════════════════════════════
    // A WorkflowLinkGeometry packet carries both final path strings: marked views (the opt-in
    // LINK_CURVE_ATTR element) get the cubic form and unmarked views the sampled polyline, both
    // formatted by Core WorkflowLinkPathFormatter so they match a Blazor render byte for byte.
    // Flow comet/halo paths belong to flow.ts and are never touched by the frame writer.
    const LINK_CURVE_ATTR = 'data-veloxdev-link-curve';

    // The on-screen box to measure for a slot: prefer the actual glyph (<svg.veloxdev-wf-slot-svg>)
    // inside the stamped wrapper, so link endpoints sit on the drawing's center and not on the wrapper
    // box — an inline <svg> leaves a baseline-gap strip below it that makes the wrapper center drift
    // off the glyph. Falls back to the wrapper when no glyph element is present.
    function glyphRect(el: Element | null): DOMRect | null {
        if (!el) return null;
        const glyph = el.querySelector('.veloxdev-wf-slot-svg');
        return glyph ? glyph.getBoundingClientRect() : el.getBoundingClientRect();
    }

    // Measures every stamped slot center inside hostEl as canvas-local coordinates and returns
    // [[slotId, "x", "y"], ...] (the shape OnSlotLayoutBatch / OnNodeDrag consume). Measurement is
    // the only slot-geometry work left in JS; anchors and link curves are decided in C# Core.
    function measureSlotCenters(hostEl: Element | null): string[][] | null {
        if (!hostEl) return null;
        const canvasEl = hostEl.closest('.veloxdev-wf-canvas');
        if (!canvasEl) return null;
        const canvasRect = canvasEl.getBoundingClientRect();
        const contentEl = canvasEl.querySelector('.veloxdev-wf-canvas-content') as HTMLElement | null;
        const contentX = contentEl ? contentEl.offsetLeft : 0;
        const contentY = contentEl ? contentEl.offsetTop : 0;
        const seen: Record<string, string[]> = Object.create(null);
        hostEl.querySelectorAll('[data-veloxdev-slot-id]').forEach(function (el) {
            const id = el.getAttribute('data-veloxdev-slot-id');
            if (!id) return;
            const r = glyphRect(el);
            if (!r || (r.width <= 0 && r.height <= 0)) return;
            const cx = ((r.left + r.width / 2) - canvasRect.left - contentX).toFixed(2);
            const cy = ((r.top + r.height / 2) - canvasRect.top - contentY).toFixed(2);
            seen[id] = [id, cx, cy];
        });
        const batch = [];
        for (const id in seen) batch.push(seen[id]);
        return batch.length ? batch : null;
    }

    // Builds the stamped slot-measurement batch for one host: every stamped slot element has an entry,
    // including hidden/zero-size ones, so Core can tell a complete pass from a transient one.
    function buildSlotMeasurementBatch(
        hostEl: Element, nodeId: string, epoch: number, frameId: number, requestId: number): SlotMeasurementBatch {
        const canvasEl = hostEl.closest('.veloxdev-wf-canvas');
        let canvasRect: DOMRect | null = null;
        let contentX = 0;
        let contentY = 0;
        if (canvasEl) {
            canvasRect = canvasEl.getBoundingClientRect();
            const contentEl = canvasEl.querySelector('.veloxdev-wf-canvas-content') as HTMLElement | null;
            contentX = contentEl ? contentEl.offsetLeft : 0;
            contentY = contentEl ? contentEl.offsetTop : 0;
        }

        const seen: Record<string, SlotMeasurementEntry> = Object.create(null);
        hostEl.querySelectorAll('[data-veloxdev-slot-id]').forEach(function (el) {
            const id = el.getAttribute('data-veloxdev-slot-id');
            if (!id) return;
            const style = getComputedStyle(el);
            const hasRects = typeof el.getClientRects === 'function' ? el.getClientRects().length > 0 : true;
            const explicitlyHidden = style.display === 'none'
                || style.visibility === 'hidden' || style.visibility === 'collapse';
            const displayed = hasRects && !explicitlyHidden;
            const r = glyphRect(el);
            const hasBox = !!r && r.width > 0 && r.height > 0;
            const isVisible = displayed;
            const isMeasured = displayed && hasBox && !!canvasRect;
            let cx = 0;
            let cy = 0;
            if (isMeasured && r && canvasRect) {
                cx = Math.round(((r.left + r.width / 2) - canvasRect.left - contentX) * 100) / 100;
                cy = Math.round(((r.top + r.height / 2) - canvasRect.top - contentY) * 100) / 100;
            }
            seen[id] = {
                slotId: id, canvasLocalX: cx, canvasLocalY: cy,
                isMeasured: isMeasured, isVisible: isVisible
            };
        });

        const slots: SlotMeasurementEntry[] = [];
        for (const id in seen) slots.push(seen[id]);
        const nodeEl = hostEl.querySelector('.veloxdev-wf-node-drag') as HTMLElement | null;
        const sizeRect = (nodeEl || hostEl).getBoundingClientRect();
        const hostWidth = sizeRect && sizeRect.width > 0 ? Math.round(sizeRect.width * 1000) / 1000 : 0;
        const hostHeight = sizeRect && sizeRect.height > 0 ? Math.round(sizeRect.height * 1000) / 1000 : 0;
        return {
            epoch: epoch,
            frameId: frameId,
            requestId: requestId,
            nodeId: nodeId,
            expectedSlotCount: slots.length,
            hostWidth: hostWidth,
            hostHeight: hostHeight,
            slots: slots
        };
    }

    // Measures one registered slot-layout host and sends a stamped batch; the stamp is read from the
    // surface state at measure time so a late rAF answers the frame actually applied.
    function measureSlotEntry(entry: SlotLayoutEntry): void {
        if (entry.disposed || !entry.dotnetRef) return;
        const scrollerId = scrollerIdOf(entry.hostEl);
        const state = scrollerId ? surfaceStates[scrollerId] : undefined;
        const epoch = state ? state.epoch : entry.epochFallback;
        const frameId = state ? state.frameId : 0;
        const requestId = ++entry.requestSeq;
        const batch = buildSlotMeasurementBatch(entry.hostEl, entry.nodeId, epoch, frameId, requestId);
        try {
            const pending = entry.dotnetRef.invokeMethodAsync('OnSlotMeasurementBatch', batch);
            if (pending && typeof pending.catch === 'function') pending.catch(function () { });
        } catch (_) { }
    }

    function scheduleSlotEntryMeasure(entry: SlotLayoutEntry): void {
        if (entry.disposed || entry.raf) return;
        entry.raf = requestAnimationFrame(function () {
            entry.raf = 0;
            if (!entry.disposed) measureSlotEntry(entry);
        });
    }

    function scheduleFrameNodeMeasure(scrollerId: string, nodeIds: string[]): void {
        if (!nodeIds.length) return;
        for (let i = 0; i < slotLayoutEntries.length; i++) {
            const entry = slotLayoutEntries[i];
            if (entry.disposed || entry.nodeId.length === 0) continue;
            if (nodeIds.indexOf(entry.nodeId) < 0) continue;
            if (scrollerIdOf(entry.hostEl) !== scrollerId) continue;
            scheduleSlotEntryMeasure(entry);
        }
    }

    // External geometry writes (setNodePosition / setNodeSize) also move slots; request a stamped measure
    // for that node's registered hosts instead of observing every style mutation in the subtree.
    function scheduleMeasureForNodeWrapper(nodeEl: HTMLElement | null): void {
        if (!nodeEl) return;
        const id = nodeEl.getAttribute('data-veloxdev-node-id');
        if (!id) return;
        const scrollerId = scrollerIdOf(nodeEl);
        if (scrollerId) scheduleFrameNodeMeasure(scrollerId, [id]);
    }

    // Resolves a link's live curve elements by its stamped data-veloxdev-link-id. Marked views expose
    // one opt-in curve; unmarked views expose every non-comet path (the flow.ts comet/halo tail is owned
    // by the animation module and is never written here). Pooled link views are re-stamped in place, so
    // this queries per pass rather than caching element identity.
    function linkCurvesOf(svg: Element | null): { paths: NodeListOf<Element>; marked: boolean } | null {
        if (!svg) return null;
        const marked = svg.querySelectorAll('[' + LINK_CURVE_ATTR + ']');
        const paths = marked.length ? marked : svg.querySelectorAll('path:not(.wf-flow-halo):not(.wf-flow-comet)');
        return paths.length ? { paths: paths, marked: marked.length > 0 } : null;
    }

    function isFlowTailPath(el: Element): boolean {
        return !!el.classList && (el.classList.contains('wf-flow-halo') || el.classList.contains('wf-flow-comet'));
    }

    // Applies one typed link geometry entry: marked paths get the cubic string, unmarked views the
    // sampled polyline. Core already produced both final strings; JS only writes `d` and dispatches
    // veloxdev-link-geometry so flow.ts drops its cached arc length.
    function applyLinkGeometryToSvg(svg: Element, g: WorkflowLinkGeometry): boolean {
        if (!g) return false;
        const curves = linkCurvesOf(svg);
        if (!curves) return false;
        const d = curves.marked ? g.cubicPath : g.polylinePath;
        if (!d) return false;
        let changed = false;
        for (let k = 0; k < curves.paths.length; k++) {
            if (curves.paths[k].getAttribute('d') !== d) {
                curves.paths[k].setAttribute('d', d);
                changed = true;
            }
        }
        if (changed) svg.dispatchEvent(new CustomEvent('veloxdev-link-geometry'));
        return changed;
    }

    function applyLinkGeometryEntry(state: SurfaceState, g: WorkflowLinkGeometry): boolean {
        if (!g || !g.linkId) return false;
        const svg = state.hostEl.querySelector('[data-veloxdev-link-id="' + escapeAttr(g.linkId) + '"]');
        if (!svg) return false;
        return applyLinkGeometryToSvg(svg, g);
    }

    // ── Frame application (the single DOM writer) ──────────────────────────
    // One C#-built WorkflowSurfaceFrame is applied in one synchronous browser task: host extent,
    // content/grid/axis translate, node geometry, link paths, scroll and ruler. Frames from an older
    // epoch or with a frameId not newer than the last applied one are rejected (stale-frame guard).

    function applySurfaceFrame(scrollerId: string, frame: WorkflowSurfaceFrame | null | undefined): boolean {
        const state = surfaceStates[scrollerId];
        if (!state || !frame) return false;
        return applySurfaceFrameToState(state, frame);
    }

    function applySurfaceFrameToState(
        state: SurfaceState, frame: WorkflowSurfaceFrame, context?: { dragSession?: number }): boolean {
        if (state.disposed || !frame) return false;
        if (frame.epoch !== state.epoch) return false;
        if (frame.frameId <= state.frameId) return false;
        state.frameId = frame.frameId;

        const translateX = isFinite(frame.translateX) ? frame.translateX : 0;
        const translateY = isFinite(frame.translateY) ? frame.translateY : 0;
        state.translateX = translateX;
        state.translateY = translateY;
        const extentW = isFinite(frame.extentWidth) ? Math.max(0, frame.extentWidth) : state.extentWidth;
        const extentH = isFinite(frame.extentHeight) ? Math.max(0, frame.extentHeight) : state.extentHeight;
        state.extentWidth = extentW;
        state.extentHeight = extentH;
        if (isFinite(frame.rulerReserve) && frame.rulerReserve >= 0) state.rulerReserve = frame.rulerReserve;

        if (extentW > 0) state.hostEl.style.width = px(extentW);
        if (extentH > 0) state.hostEl.style.height = px(extentH);
        if (state.contentEl) {
            state.contentEl.style.left = px(translateX);
            state.contentEl.style.top = px(translateY);
        }
        if (state.gridEl) state.gridEl.style.backgroundPosition = px(translateX) + ' ' + px(translateY);
        if (state.axisXEl) state.axisXEl.style.left = px(translateX);
        if (state.axisYEl) state.axisYEl.style.top = px(translateY);

        if (frame.nodes && frame.nodes.length) {
            const dragSession = context ? context.dragSession : undefined;
            const movedNodeIds: string[] = [];
            for (let i = 0; i < frame.nodes.length; i++) {
                const g = frame.nodes[i];
                if (!g) continue;
                if (g.id) state.lastNodes[g.id] = g;
                const active = state.activeDrags[g.id];
                const allow = !active || (dragSession !== undefined && active.sessionId === dragSession);
                if (allow) movedNodeIds.push(g.id);
                applyNodeGeometryEntry(state, g, allow);
            }
            // Frame acknowledgement drives slot measurement for the nodes this frame moved: one rAF after
            // the writes above (so any re-applied local drag deltas are already in the DOM), no settle loop.
            const scrollerId = state.scrollerEl.id;
            if (scrollerId && movedNodeIds.length) scheduleFrameNodeMeasure(scrollerId, movedNodeIds);
        }
        if (frame.links && frame.links.length) {
            const hasNodePayload = !!(frame.nodes && frame.nodes.length);
            for (let i = 0; i < frame.links.length; i++) {
                const g = frame.links[i];
                if (g && g.linkId) state.lastLinks[g.linkId] = g;
                if (g && g.linkId && state.linkPreviews[g.linkId]) {
                    if (hasNodePayload || linkPreviewMatchesFrame(state.linkPreviews[g.linkId], g)) {
                        delete state.linkPreviews[g.linkId];
                    } else {
                        continue;
                    }
                }
                applyLinkGeometryEntry(state, g);
            }
        }

        const el = state.scrollerEl;
        if (frame.scrollX !== null && frame.scrollX !== undefined) {
            const target = Math.max(0, frame.scrollX);
            if (Math.abs(el.scrollLeft - target) > 0.001) el.scrollLeft = target;
        }
        if (frame.scrollY !== null && frame.scrollY !== undefined) {
            const target = Math.max(0, frame.scrollY);
            if (Math.abs(el.scrollTop - target) > 0.001) el.scrollTop = target;
        }
        state.scrollX = el.scrollLeft;
        state.scrollY = el.scrollTop;
        state.lastAppliedScrollX = el.scrollLeft;
        state.lastAppliedScrollY = el.scrollTop;
        applyRulerPosition(state);

        if ((frame.nodes && frame.nodes.length) || (frame.links && frame.links.length)) {
            ensureGuard(state, frame);
        }
        reportSurfaceFacts(state);
        return true;
    }

    // Local optimistic pan prediction: keeps the pointer 1:1 while the C# pan frame is in flight. The
    // frame remains authoritative and reconciles extent/overscroll/scroll when it lands.
    function applyLocalScrollPrediction(state: SurfaceState, dx: number, dy: number): void {
        const el = state.scrollerEl;
        const maxX = Math.max(0, el.scrollWidth - el.clientWidth);
        const maxY = Math.max(0, el.scrollHeight - el.clientHeight);
        const nx = Math.max(0, Math.min(el.scrollLeft + dx, maxX));
        const ny = Math.max(0, Math.min(el.scrollTop + dy, maxY));
        if (Math.abs(el.scrollLeft - nx) > 0.001) el.scrollLeft = nx;
        if (Math.abs(el.scrollTop - ny) > 0.001) el.scrollTop = ny;
        state.scrollX = el.scrollLeft;
        state.scrollY = el.scrollTop;
        state.lastAppliedScrollX = el.scrollLeft;
        state.lastAppliedScrollY = el.scrollTop;
        applyRulerPosition(state);
    }

    // Pins the ruler overlay to the scroll port and translates its tick layer so world 0 and the grid
    // line up: ruler inner = translate - scroll (translate already includes the fixed ruler reserve).
    function applyRulerPosition(state: SurfaceState): void {
        const el = state.scrollerEl;
        if (state.rulerRoot) {
            const pin = 'translate(' + fmt3(el.scrollLeft) + 'px,' + fmt3(el.scrollTop) + 'px)';
            if (state.rulerRoot.style.transform !== pin) state.rulerRoot.style.transform = pin;
        }
        if (!state.rulerInnerX && !state.rulerInnerY) return;
        const txCss = 'translateX(' + fmt3(state.translateX - el.scrollLeft) + 'px)';
        const tyCss = 'translateY(' + fmt3(state.translateY - el.scrollTop) + 'px)';
        if (state.rulerInnerX && state.rulerInnerX.style.transform !== txCss) state.rulerInnerX.style.transform = txCss;
        if (state.rulerInnerY && state.rulerInnerY.style.transform !== tyCss) state.rulerInnerY.style.transform = tyCss;
    }

    // ── Versioned stale-render guard ───────────────────────────────────────
    // Templates and frames now produce identical geometry, so the old rAF settle loop is replaced by a
    // targeted MutationObserver: while the guard window is open, any stale Blazor write to a guarded
    // wrapper/card style or guarded curve `d` is overwritten before paint. Real pointer gestures clear it.

    const GUARD_TAIL_MS = 300;

    function hasActiveDrags(state: SurfaceState): boolean {
        return Object.keys(state.activeDrags).length > 0;
    }

    function hasGroupDrag(state: SurfaceState): boolean {
        return state.groupDrag !== null;
    }

    function ensureGuardObserver(state: SurfaceState): void {
        if (state.guardObserver || typeof MutationObserver === 'undefined') return;
        state.guardObserver = new MutationObserver(function (records) { reconcileGuard(state, records); });
        state.guardObserver.observe(state.hostEl, {
            attributes: true, attributeFilter: ['style', 'd'], childList: true, subtree: true
        });
    }

    function hasLinkPreviews(state: SurfaceState): boolean {
        for (const id in state.linkPreviews) return true;
        return false;
    }

    function clearGuard(state: SurfaceState): void {
        state.guard = null;
        if (state.guardObserver && !hasActiveDrags(state) && !hasLinkPreviews(state) && !hasGroupDrag(state)) {
            state.guardObserver.disconnect();
            state.guardObserver = null;
        }
    }

    function releaseIdleGuardObserver(state: SurfaceState): void {
        if (hasActiveDrags(state) || hasLinkPreviews(state) || hasGroupDrag(state)) return;
        if (state.guard && performance.now() <= state.guard.until) return;
        clearGuard(state);
    }

    // Reads the geometry currently on screen so the guard can hold it while a zoom request is in flight.
    // The initial frame carries no node/link payload, so the first zoom has no stored pack yet.
    function captureDomGeometry(state: SurfaceState): {
        nodes: Record<string, WorkflowNodeGeometry>;
        links: Record<string, WorkflowLinkGeometry>;
    } {
        const nodes: Record<string, WorkflowNodeGeometry> = Object.create(null);
        const links: Record<string, WorkflowLinkGeometry> = Object.create(null);
        const wrappers = state.hostEl.querySelectorAll('.veloxdev-wf-node-drag[data-veloxdev-node-id]');
        for (let i = 0; i < wrappers.length; i++) {
            const el = wrappers[i] as HTMLElement;
            const id = el.getAttribute('data-veloxdev-node-id');
            if (!id) continue;
            const left = parseFloat(el.style.left) || el.offsetLeft || 0;
            const top = parseFloat(el.style.top) || el.offsetTop || 0;
            const width = parseFloat(el.style.width) || el.offsetWidth || 0;
            const height = parseFloat(el.style.height) || el.offsetHeight || 0;
            if (!(width > 0) || !(height > 0)) continue;
            const card = el.querySelector('.veloxdev-wf-node-card') as HTMLElement | null;
            const designWidth = cardDesignWidth(card);
            nodes[id] = {
                id: id, left: left, top: top, width: width, height: height,
                designWidth: designWidth, cardScale: width / designWidth
            };
        }
        const svgs = state.hostEl.querySelectorAll('[data-veloxdev-link-id]');
        for (let i = 0; i < svgs.length; i++) {
            const svg = svgs[i];
            const id = svg.getAttribute('data-veloxdev-link-id');
            if (!id) continue;
            const curves = linkCurvesOf(svg);
            if (!curves) continue;
            let d = '';
            for (let k = 0; k < curves.paths.length; k++) {
                const value = curves.paths[k].getAttribute('d');
                if (value) { d = value; break; }
            }
            if (!d) continue;
            links[id] = {
                linkId: id,
                x0: 0, y0: 0, x1: 0, y1: 0, x2: 0, y2: 0, x3: 0, y3: 0,
                cubicPath: d, polylinePath: d
            };
        }
        return { nodes: nodes, links: links };
    }

    // Re-arms the guard with the geometry currently on screen before a zoom request mutates the model.
    // Blazor re-renders triggered by the scale/geometry change can reach the browser before the zoom
    // frame does; reverting them to the held geometry keeps content position atomic until the frame lands.
    function armZoomGuard(state: SurfaceState | undefined): void {
        if (!state || state.disposed) return;
        const captured = captureDomGeometry(state);
        const nodes: Record<string, WorkflowNodeGeometry> = Object.create(null);
        const links: Record<string, WorkflowLinkGeometry> = Object.create(null);
        for (const id in state.lastNodes) nodes[id] = state.lastNodes[id];
        for (const id in state.lastLinks) links[id] = state.lastLinks[id];
        for (const id in captured.nodes) nodes[id] = captured.nodes[id];
        for (const id in captured.links) links[id] = captured.links[id];
        state.guard = { until: performance.now() + GUARD_TAIL_MS, nodes: nodes, links: links };
        ensureGuardObserver(state);
    }

    function ensureGuard(state: SurfaceState, frame: WorkflowSurfaceFrame): void {
        const now = performance.now();
        if (!state.guard) state.guard = { until: now + GUARD_TAIL_MS, nodes: {}, links: {} };
        state.guard.until = now + GUARD_TAIL_MS;
        if (frame.nodes) {
            for (let i = 0; i < frame.nodes.length; i++) {
                const g = frame.nodes[i];
                if (g && g.id) state.guard.nodes[g.id] = g;
            }
        }
        if (frame.links) {
            for (let i = 0; i < frame.links.length; i++) {
                const g = frame.links[i];
                if (g && g.linkId) state.guard.links[g.linkId] = g;
            }
        }
        ensureGuardObserver(state);
    }

    // A wrapper's effective guarded geometry: an active drag's optimistic position wins over the last frame.
    function guardedNodeGeometry(state: SurfaceState, id: string): WorkflowNodeGeometry | null {
        const active = state.activeDrags[id];
        if (active) return active.geometry;
        const group = state.groupDrag;
        if (group) {
            const groupNode = group.nodes[id];
            if (groupNode) return groupNodeGeometry(group, groupNode);
        }
        const guard = state.guard;
        if (guard && performance.now() <= guard.until && guard.nodes[id]) return guard.nodes[id];
        return null;
    }

    function guardedLinkGeometry(state: SurfaceState, id: string): WorkflowLinkGeometry | null {
        const preview = state.linkPreviews[id];
        if (preview) return preview;
        const guard = state.guard;
        if (guard && performance.now() <= guard.until && guard.links[id]) return guard.links[id];
        return null;
    }

    function reconcileGuard(state: SurfaceState, records: MutationRecord[]): void {
        if (state.disposed) { clearGuard(state); return; }
        const guard = state.guard && performance.now() <= state.guard.until ? state.guard : null;
        if (!guard && !hasActiveDrags(state) && !hasLinkPreviews(state) && !hasGroupDrag(state)) { clearGuard(state); return; }
        if (!guard && state.guard) state.guard = null;

        for (let i = 0; i < records.length; i++) {
            const r = records[i];
            if (r.type === 'attributes' && r.attributeName === 'd') {
                const target = r.target as Element;
                if (!target || isFlowTailPath(target)) continue;
                const svg = target.closest('[data-veloxdev-link-id]');
                const id = svg ? svg.getAttribute('data-veloxdev-link-id') : null;
                const geometry = id ? guardedLinkGeometry(state, id) : null;
                if (svg && geometry) applyLinkGeometryToSvg(svg, geometry);
            } else if (r.type === 'attributes' && r.attributeName === 'style') {
                const target = r.target as HTMLElement;
                if (!target || target.nodeType !== 1) continue;
                const group = state.groupDrag;
                if (group && target.matches && target.matches('[data-veloxdev-selection-frame]')) {
                    const frame = findGroupFrame(group, target);
                    if (frame) {
                        const curLeft = parseFloat(target.style.left);
                        const curTop = parseFloat(target.style.top);
                        const d = groupDragDelta(group);
                        const optLeft = frame.baseLeft + d.dx;
                        const optTop = frame.baseTop + d.dy;
                        if (isFinite(curLeft) && isFinite(curTop)
                            && (Math.abs(curLeft - optLeft) > 0.01 || Math.abs(curTop - optTop) > 0.01)) {
                            frame.authLeft = curLeft;
                            frame.authTop = curTop;
                            frame.hasAuth = true;
                            // Server frame moved (overflow follow): rebase so the optimistic pointer
                            // delta continues from the authoritative position.
                            frame.baseLeft = curLeft - d.dx;
                            frame.baseTop = curTop - d.dy;
                            applyGroupFrameStyle(frame, curLeft, curTop);
                            continue;
                        }
                        applyGroupFrameStyle(frame, optLeft, optTop);
                        continue;
                    }
                }
                const wrapper = target.closest('.veloxdev-wf-node-drag') as HTMLElement | null;
                if (!wrapper) continue;
                const id = wrapper.getAttribute('data-veloxdev-node-id');
                const geometry = id ? guardedNodeGeometry(state, id) : null;
                if (geometry) applyNodeGeometryEntry(state, geometry, true);
            } else if (r.type === 'childList') {
                for (let a = 0; a < r.addedNodes.length; a++) {
                    const node = r.addedNodes[a] as Element;
                    if (!node || node.nodeType !== 1) continue;
                    const wrappers = node.matches && node.matches('.veloxdev-wf-node-drag')
                        ? [node as HTMLElement]
                        : Array.prototype.slice.call(node.querySelectorAll ? node.querySelectorAll('.veloxdev-wf-node-drag') : []) as HTMLElement[];
                    for (let w = 0; w < wrappers.length; w++) {
                        const id = wrappers[w].getAttribute('data-veloxdev-node-id');
                        const geometry = id ? guardedNodeGeometry(state, id) : null;
                        if (id && geometry) {
                            state.nodeWrappers[id] = wrappers[w];
                            applyNodeGeometryEntry(state, geometry, true);
                        }
                    }
                    const svgs = node.matches && node.matches('[data-veloxdev-link-id]')
                        ? [node as Element]
                        : Array.prototype.slice.call(node.querySelectorAll ? node.querySelectorAll('[data-veloxdev-link-id]') : []) as Element[];
                    for (let s = 0; s < svgs.length; s++) {
                        const id = svgs[s].getAttribute('data-veloxdev-link-id');
                        const geometry = id ? guardedLinkGeometry(state, id) : null;
                        if (geometry) applyLinkGeometryToSvg(svgs[s], geometry);
                    }
                }
            }
        }
    }

    // Initializes the DOM apply layer for one surface: applies the initial typed frame, attaches
    // input/measurement listeners, reports the real viewport/scroll once (awaited by C# before restore),
    // and keeps the ruler transform pinned. All geometry/offset decisions stay in C#/Core.
    async function initSurface(
        scrollerElArg: HTMLElement | null,
        canvasHostElArg: HTMLElement | null,
        dotnetRef: VeloxDotNetRef | null,
        epoch: number,
        rulerReserve: number,
        initialFrame: WorkflowSurfaceFrame | null): Promise<VeloxDisposableHandle | null> {
        if (!scrollerElArg || !canvasHostElArg) return null;
        const scrollerEl: HTMLElement = scrollerElArg;
        const canvasHostEl: HTMLElement = canvasHostElArg;
        const canvasEl = canvasHostEl.querySelector('.veloxdev-wf-canvas');
        const contentEl = canvasHostEl.querySelector('.veloxdev-wf-canvas-content') as HTMLElement | null;
        const gridEl = canvasHostEl.querySelector('.veloxdev-wf-grid') as HTMLElement | null;
        const axisXEl = canvasHostEl.querySelector('.veloxdev-wf-axis-x') as HTMLElement | null;
        const axisYEl = canvasHostEl.querySelector('.veloxdev-wf-axis-y') as HTMLElement | null;
        const surfaceRoot = scrollerEl.parentElement;
        const rulerRoot = surfaceRoot ? surfaceRoot.querySelector('.veloxdev-wf-ruler') as HTMLElement | null : null;
        const rulerBandX = surfaceRoot ? surfaceRoot.querySelector('.veloxdev-wf-ruler-top') : null;
        const rulerBandY = surfaceRoot ? surfaceRoot.querySelector('.veloxdev-wf-ruler-left') : null;
        const rulerInnerX = rulerBandX ? rulerBandX.querySelector('.veloxdev-wf-ruler-inner') as HTMLElement | null : null;
        const rulerInnerY = rulerBandY ? rulerBandY.querySelector('.veloxdev-wf-ruler-inner') as HTMLElement | null : null;
        const reserve = isFinite(rulerReserve) && rulerReserve >= 0 ? rulerReserve : 0;

        let spaceHeld = false;
        // Browser pointer capture for host gestures that start on the canvas (group drag, marquee,
        // blank-canvas pan): fast pointer moves that cross child elements or leave the scroll port keep
        // delivering pointermove/pointerup to this scroller instead of turning into a pointerleave exit.
        let surfacePointerCaptureId: number | null = null;
        const releaseSurfacePointerCapture = function (pointerId?: number): void {
            if (surfacePointerCaptureId === null) return;
            if (pointerId !== undefined && pointerId !== surfacePointerCaptureId) return;
            const id = surfacePointerCaptureId;
            surfacePointerCaptureId = null;
            try {
                if (typeof scrollerEl.hasPointerCapture !== 'function' || scrollerEl.hasPointerCapture(id)) {
                    scrollerEl.releasePointerCapture(id);
                }
            } catch (_) { }
        };
        const state: SurfaceState = {
            scrollerEl,
            hostEl: canvasHostEl,
            canvasEl,
            contentEl,
            gridEl,
            axisXEl,
            axisYEl,
            rulerRoot,
            rulerInnerX,
            rulerInnerY,
            rulerReserve: reserve,
            epoch: isFinite(epoch) ? epoch : 0,
            frameId: -1,
            translateX: reserve,
            translateY: reserve,
            extentWidth: 0,
            extentHeight: 0,
            scrollX: 0,
            scrollY: 0,
            viewportWidth: Math.max(1, scrollerEl.clientWidth),
            viewportHeight: Math.max(1, scrollerEl.clientHeight),
            lastAppliedScrollX: 0,
            lastAppliedScrollY: 0,
            dotnetRef,
            panState: null,
            panPendingX: 0,
            panPendingY: 0,
            panBusy: false,
            guard: null,
            guardObserver: null,
            activeDrags: {},
            lastNodes: {},
            lastLinks: {},
            linkPreviews: {},
            externalPreviewRaf: 0,
            externalPreviewSlots: {},
            groupDrag: null,
            nodeWrappers: {},
            pendingReport: null,
            disposed: false,
            captureDepth: 0,
            captureTargetId: null,
            lastHitId: null,
            lastHitLayer: 0,
            lastLocalX: 0,
            lastLocalY: 0,
            facts: null,
            deferFacts: true
        };
        surfaceStates[scrollerEl.id] = state;

        if (initialFrame) {
            applySurfaceFrameToState(state, initialFrame);
        } else {
            canvasHostEl.style.width = '0px';
            canvasHostEl.style.height = '0px';
        }
        state.scrollX = scrollerEl.scrollLeft;
        state.scrollY = scrollerEl.scrollTop;
        state.lastAppliedScrollX = scrollerEl.scrollLeft;
        state.lastAppliedScrollY = scrollerEl.scrollTop;
        applyRulerPosition(state);

        // Measure DOM facts after the initial frame so the reported surface size/scrollbars reflect
        // the laid-out host, not the pre-frame zero-size state.
        const initialFacts = measureSurfaceFacts(state);
        state.facts = initialFacts;
        state.deferFacts = false;

        // Coalesce scroll reports for native scrolling (scrollbar drag, keyboard). Programmatic frame
        // writes and optimistic pan predictions update lastAppliedScroll and are not echoed back.
        function report(): void {
            if (!state.dotnetRef || state.disposed) return;
            reportSurfaceFacts(state);
            try {
                state.dotnetRef.invokeMethodAsync('OnSurfaceScroll',
                    state.scrollerEl.scrollLeft, state.scrollerEl.scrollTop,
                    Math.max(1, state.scrollerEl.clientWidth), Math.max(1, state.scrollerEl.clientHeight));
            } catch (_) { }
        }
        let pendingReport: number | null = null;
        function scheduleReport(): void {
            if (pendingReport) return;
            pendingReport = requestAnimationFrame(function () {
                pendingReport = null;
                if (!state.disposed) report();
            });
        }
        const onScroll = function (): void {
            applyRulerPosition(state);
            const el = state.scrollerEl;
            state.scrollX = el.scrollLeft;
            state.scrollY = el.scrollTop;
            if (Math.abs(el.scrollLeft - state.lastAppliedScrollX) <= 0.5
                && Math.abs(el.scrollTop - state.lastAppliedScrollY) <= 0.5) {
                return;
            }
            scheduleReport();
        };
        scrollerEl.addEventListener('scroll', onScroll);

        const keydown = function (e: KeyboardEvent): void { if (e.code === 'Space' && !e.repeat) { spaceHeld = true; e.preventDefault(); } };
        const keyup = function (e: KeyboardEvent): void { if (e.code === 'Space') spaceHeld = false; };
        document.addEventListener('keydown', keydown);
        document.addEventListener('keyup', keyup);

        function startPan(e: MouseEvent): void {
            e.preventDefault();
            clearGuard(state);
            state.panState = { lastX: e.clientX, lastY: e.clientY };
            scrollerEl.style.cursor = 'grabbing';
            beginSurfaceCapture(scrollerEl, null);
            const panRef = state.dotnetRef;
            if (panRef) {
                try { panRef.invokeMethodAsync('OnSurfacePanBegin').catch(function () { }); } catch (_) { }
            }
        }

        function endPan(): void {
            if (state.panState) {
                scrollerEl.style.cursor = '';
                state.panState = null;
                const panRef = state.dotnetRef;
                if (panRef) {
                    try { panRef.invokeMethodAsync('OnSurfacePanEnd').catch(function () { }); } catch (_) { }
                }
            }
            endSurfaceCapture(scrollerEl);
        }

        // Pan is the framework's own hand here, so the press is routed first and a refusal skips it.
        scrollerEl.addEventListener('mousedown', function (e) {
            if (e.button === 1) { e.preventDefault(); pressWhenAllowed(dotnetRef, canvasEl, e, function () { startPan(e); }); return; }
            if (e.button === 0 && spaceHeld) { e.preventDefault(); pressWhenAllowed(dotnetRef, canvasEl, e, function () { startPan(e); }); return; }
            if (e.button === 0 && e.target !== scrollerEl &&
                !(e.target as Element).closest('.veloxdev-wf-node-drag, .veloxdev-wf-slot, select, input, button, textarea')) {
                pressWhenAllowed(dotnetRef, canvasEl, e, function () { startPan(e); });
            }
        });

        // ── Pointer route (typed packets; moves leading-edge throttled + rAF coalesced) ──
        function surfaceTargetOf(e: PointerEvent): { local: [number, number]; hit: HitTarget } | null {
            if (isMinimapSource(e.target)) return null;
            const local = canvasLocalFrom(canvasEl, e.clientX, e.clientY);
            if (!local) return null;
            return { local: local, hit: hitTargetOf(e.clientX, e.clientY) };
        }

        type PendingPointerMove = {
            localX: number;
            localY: number;
            clientX: number;
            clientY: number;
            modifiers: number;
            hitId: string | null;
            hitLayer: number;
            previousId: string | null;
            previousLayer: number;
            suppressHover: boolean;
        };
        let pendingPointerMove: PendingPointerMove | null = null;
        let pendingPointerMoveRaf = 0;
        let lastPointerMoveSentAt = -1e9;
        // Send the first move of a frame immediately so the server starts on it before the next paint;
        // moves arriving within this window coalesce into the trailing rAF packet.
        const POINTER_MOVE_MIN_INTERVAL_MS = 8;

        function flushPendingPointerMove(): void {
            if (pendingPointerMoveRaf) {
                cancelAnimationFrame(pendingPointerMoveRaf);
                pendingPointerMoveRaf = 0;
            }
            const p = pendingPointerMove;
            pendingPointerMove = null;
            if (!p || state.disposed) return;
            lastPointerMoveSentAt = performance.now();
            if (!p.suppressHover && p.previousId !== p.hitId) {
                if (p.previousId !== null) {
                    sendPointerPacket(state, buildPointerPacket(
                        state, PointerKind.Exited, p.localX, p.localY, p.clientX, p.clientY,
                        0, 0, p.modifiers, p.previousId, p.previousLayer, false));
                }
                if (p.hitId !== null) {
                    sendPointerPacket(state, buildPointerPacket(
                        state, PointerKind.Entered, p.localX, p.localY, p.clientX, p.clientY,
                        0, 0, p.modifiers, p.hitId, p.hitLayer, false));
                }
            }
            sendPointerPacket(state, buildPointerPacket(
                state, PointerKind.Moved, p.localX, p.localY, p.clientX, p.clientY,
                0, 1, p.modifiers, p.hitId, p.hitLayer, false));
        }

        function onPointerMove(e: PointerEvent): void {
            if (state.groupDrag && !state.groupDrag.released) {
                updateGroupDragPointer(state, e.clientX, e.clientY);
            }
            const info = surfaceTargetOf(e);
            if (!info) return;
            state.lastLocalX = info.local[0];
            state.lastLocalY = info.local[1];
            // While a surface gesture owns pointer capture the hover route stays frozen; the gesture
            // itself forwards its own frames. Capture gain/loss resets the hover baseline.
            if (state.captureDepth > 0) return;
            const hit = info.hit;
            const modifiers = modifiersOf(e);
            if (!pendingPointerMove) {
                pendingPointerMove = {
                    localX: info.local[0], localY: info.local[1],
                    clientX: e.clientX, clientY: e.clientY, modifiers: modifiers,
                    hitId: hit.id, hitLayer: hit.layer,
                    previousId: state.lastHitId, previousLayer: state.lastHitLayer,
                    suppressHover: e.buttons !== 0
                };
            } else {
                pendingPointerMove.localX = info.local[0];
                pendingPointerMove.localY = info.local[1];
                pendingPointerMove.clientX = e.clientX;
                pendingPointerMove.clientY = e.clientY;
                pendingPointerMove.modifiers = modifiers;
                pendingPointerMove.hitId = hit.id;
                pendingPointerMove.hitLayer = hit.layer;
                pendingPointerMove.suppressHover = e.buttons !== 0;
            }
            state.lastHitId = hit.id;
            state.lastHitLayer = hit.layer;
            if (performance.now() - lastPointerMoveSentAt >= POINTER_MOVE_MIN_INTERVAL_MS) {
                flushPendingPointerMove();
            } else if (!pendingPointerMoveRaf) {
                pendingPointerMoveRaf = requestAnimationFrame(function () {
                    pendingPointerMoveRaf = 0;
                    flushPendingPointerMove();
                });
            }
        }

        function onPointerUp(e: PointerEvent): void {
            if (state.groupDrag) finishGroupDragPointer(state, e.clientX, e.clientY);
            flushPendingPointerMove();
            const info = surfaceTargetOf(e);
            if (info) {
                state.lastLocalX = info.local[0];
                state.lastLocalY = info.local[1];
                sendPointerPacket(state, buildPointerPacket(
                    state, PointerKind.Released, info.local[0], info.local[1], e.clientX, e.clientY,
                    e.button, e.detail || 1, modifiersOf(e), info.hit.id, info.hit.layer, false));
            }
            releaseSurfacePointerCapture(e.pointerId);
        }

        function onPointerCancel(e: PointerEvent): void {
            if (surfacePointerCaptureId === null) return;
            if (e.pointerId !== undefined && e.pointerId !== surfacePointerCaptureId) return;
            cancelGroupDrag(state);
            if (pendingPointerMoveRaf) { cancelAnimationFrame(pendingPointerMoveRaf); pendingPointerMoveRaf = 0; }
            pendingPointerMove = null;
            releaseSurfacePointerCapture(e.pointerId);
            const previousId = state.lastHitId;
            const previousLayer = state.lastHitLayer;
            state.lastHitId = null;
            state.lastHitLayer = 0;
            sendPointerPacket(state, buildPointerPacket(
                state, PointerKind.Exited, state.lastLocalX, state.lastLocalY, 0, 0,
                0, 0, 0, previousId, previousLayer, false));
        }

        function onLostPointerCapture(e: PointerEvent): void {
            if (surfacePointerCaptureId === null) return;
            if (e.pointerId !== undefined && e.pointerId !== surfacePointerCaptureId) return;
            cancelGroupDrag(state);
            if (pendingPointerMoveRaf) { cancelAnimationFrame(pendingPointerMoveRaf); pendingPointerMoveRaf = 0; }
            pendingPointerMove = null;
            surfacePointerCaptureId = null;
            const previousId = state.lastHitId;
            const previousLayer = state.lastHitLayer;
            state.lastHitId = null;
            state.lastHitLayer = 0;
            sendPointerPacket(state, buildPointerPacket(
                state, PointerKind.Exited, state.lastLocalX, state.lastLocalY, 0, 0,
                0, 0, 0, previousId, previousLayer, false));
        }

        function onPointerLeave(e: PointerEvent): void {
            if (isMinimapSource(e.target) || state.captureDepth > 0
                || surfacePointerCaptureId !== null || e.buttons !== 0) return;
            flushPendingPointerMove();
            const previousId = state.lastHitId;
            const previousLayer = state.lastHitLayer;
            state.lastHitId = null;
            state.lastHitLayer = 0;
            sendPointerPacket(state, buildPointerPacket(
                state, PointerKind.Exited, state.lastLocalX, state.lastLocalY, e.clientX, e.clientY,
                0, 0, modifiersOf(e), previousId, previousLayer, false));
        }

        scrollerEl.addEventListener('pointermove', onPointerMove);
        scrollerEl.addEventListener('pointerup', onPointerUp);
        scrollerEl.addEventListener('pointercancel', onPointerCancel);
        scrollerEl.addEventListener('lostpointercapture', onLostPointerCapture);
        scrollerEl.addEventListener('pointerleave', onPointerLeave);

        const onMove = function (e: MouseEvent): void {
            if (!state.panState) return;
            const dx = e.clientX - state.panState.lastX;
            const dy = e.clientY - state.panState.lastY;
            if (dx === 0 && dy === 0) return;
            state.panState.lastX = e.clientX;
            state.panState.lastY = e.clientY;
            // Dragging the content right moves the scroll offset left (and vice versa).
            const deltaScrollX = -dx;
            const deltaScrollY = -dy;
            state.panPendingX += deltaScrollX;
            state.panPendingY += deltaScrollY;
            applyLocalScrollPrediction(state, deltaScrollX, deltaScrollY);
            pumpPan(state);
        };
        const onUp = function (): void { endPan(); };
        const onPanBlur = function (): void { endPan(); };
        const onSurfaceBlur = function (): void {
            if (surfacePointerCaptureId === null) return;
            cancelGroupDrag(state);
            releaseSurfacePointerCapture();
            const previousId = state.lastHitId;
            const previousLayer = state.lastHitLayer;
            state.lastHitId = null;
            state.lastHitLayer = 0;
            sendPointerPacket(state, buildPointerPacket(
                state, PointerKind.Exited, state.lastLocalX, state.lastLocalY, 0, 0,
                0, 0, 0, previousId, previousLayer, false));
        };
        document.addEventListener('mousemove', onMove);
        document.addEventListener('mouseup', onUp);
        window.addEventListener('blur', onPanBlur);
        window.addEventListener('blur', onSurfaceBlur);
        scrollerEl.addEventListener('auxclick', function (e: MouseEvent) { if (e.button === 1) e.preventDefault(); });

        scrollerEl.addEventListener('pointerdown', onUserPointerDown);
        function onUserPointerDown(e: PointerEvent): void {
            // Any real pointer gesture supersedes a zoom/drag stale-render guard.
            clearGuard(state);
            const surfaceEl = scrollerEl.closest('.veloxdev-wf-surface') as HTMLElement | null;
            const target = e && (e.target as Element | null);
            if (surfaceEl && e && target && typeof target.closest === 'function'
                && !target.closest('input, textarea, select, button, [contenteditable="true"]')) {
                surfaceEl.focus({ preventScroll: true });
            }
            // Capture the pointer for canvas-owned gestures (group drag / marquee / blank pan). Node and
            // slot drags install their own capture on their child element and are excluded here; inputs,
            // buttons and the scroller's native scrollbars are left alone.
            if (target && target !== scrollerEl && typeof target.closest === 'function'
                && scrollerEl.contains(target)
                && (e.button === 0 || e.button === 1)
                && !target.closest('.veloxdev-wf-node-drag, .veloxdev-wf-slot, select, option, input, button, textarea, [contenteditable="true"]')
                && surfacePointerCaptureId === null
                && typeof e.pointerId === 'number' && e.pointerId >= 0) {
                try {
                    scrollerEl.setPointerCapture(e.pointerId);
                    surfacePointerCaptureId = e.pointerId;
                } catch (_) { }
            }
            if (e.button === 0 && !e.altKey && !(e.detail >= 2)
                && target && typeof target.closest === 'function'
                && target.closest('[data-veloxdev-group-drag]')) {
                beginGroupDrag(state, e.clientX, e.clientY);
            }
        }

        // Viewport/fact changes (window/panel resize, scrollbar appearance) are reported to C#.
        let ro: ResizeObserver | null = null;
        if (window.ResizeObserver) {
            ro = new ResizeObserver(function () {
                if (state.disposed) return;
                reportSurfaceFacts(state);
                const w = Math.max(1, scrollerEl.clientWidth);
                const h = Math.max(1, scrollerEl.clientHeight);
                if (w === state.viewportWidth && h === state.viewportHeight) return;
                state.viewportWidth = w;
                state.viewportHeight = h;
                report();
            });
            ro.observe(scrollerEl);
        }

        // First reports are awaited: C# has the DOM metrics and real viewport/scroll before it schedules
        // viewport restore or further frames.
        if (dotnetRef) {
            try {
                await dotnetRef.invokeMethodAsync('OnSurfaceMetricsMeasured',
                    initialFacts.surfaceWidth, initialFacts.surfaceHeight,
                    initialFacts.verticalScrollBar, initialFacts.horizontalScrollBar,
                    initialFacts.rulerBand);
            } catch (_) { }
            try {
                await dotnetRef.invokeMethodAsync('OnSurfaceScroll',
                    scrollerEl.scrollLeft, scrollerEl.scrollTop,
                    Math.max(1, scrollerEl.clientWidth), Math.max(1, scrollerEl.clientHeight));
            } catch (_) { }
        }

        return {
            dispose: function (): void {
                state.disposed = true;
                if (state.groupDrag && state.groupDrag.settleTimer) {
                    clearTimeout(state.groupDrag.settleTimer);
                    state.groupDrag.settleTimer = 0;
                }
                state.groupDrag = null;
                if (state.externalPreviewRaf) { cancelAnimationFrame(state.externalPreviewRaf); state.externalPreviewRaf = 0; }
                state.externalPreviewSlots = {};
                if (pendingPointerMoveRaf) { cancelAnimationFrame(pendingPointerMoveRaf); pendingPointerMoveRaf = 0; }
                pendingPointerMove = null;
                clearGuard(state);
                if (state.captureDepth > 0) state.captureDepth = 0;
                state.captureTargetId = null;
                delete surfaceStates[scrollerEl.id];
                scrollerEl.removeEventListener('scroll', onScroll);
                releaseSurfacePointerCapture();
                scrollerEl.removeEventListener('pointermove', onPointerMove);
                scrollerEl.removeEventListener('pointerup', onPointerUp);
                scrollerEl.removeEventListener('pointercancel', onPointerCancel);
                scrollerEl.removeEventListener('lostpointercapture', onLostPointerCapture);
                scrollerEl.removeEventListener('pointerleave', onPointerLeave);
                document.removeEventListener('keydown', keydown);
                document.removeEventListener('keyup', keyup);
                document.removeEventListener('mousemove', onMove);
                document.removeEventListener('mouseup', onUp);
                window.removeEventListener('blur', onPanBlur);
                window.removeEventListener('blur', onSurfaceBlur);
                scrollerEl.removeEventListener('pointerdown', onUserPointerDown);
                if (pendingReport) cancelAnimationFrame(pendingReport);
                if (ro) ro.disconnect();
                scrollerEl.style.cursor = '';
            }
        };
    }

    function getViewportSize(scrollerEl: HTMLElement | null): { w: number; h: number } {
        if (scrollerEl) return { w: scrollerEl.clientWidth, h: scrollerEl.clientHeight };
        return { w: 800, h: 600 };
    }

    function scrollToRatio(scrollerId: string, ratioX: number, ratioY: number): void {
        const el = document.getElementById(scrollerId);
        if (!el) return;
        el.scrollLeft = ratioX * Math.max(0, el.scrollWidth - el.clientWidth);
        el.scrollTop = ratioY * Math.max(0, el.scrollHeight - el.clientHeight);
        syncExternalScroll(scrollerId, el);
    }

    // Sets the scroller to an absolute scroll position in pixels — NOT a world coordinate. Programmatic
    // callers should prefer the C# frame path; this keeps the legacy helper coherent with surface state.
    function scrollToPosition(scrollerId: string, x: number, y: number): void {
        const el = document.getElementById(scrollerId);
        if (!el) return;
        el.scrollLeft = Math.max(0, x);
        el.scrollTop = Math.max(0, y);
        syncExternalScroll(scrollerId, el);
    }

    function syncExternalScroll(scrollerId: string, el: HTMLElement): void {
        const state = surfaceStates[scrollerId];
        if (!state) return;
        state.scrollX = el.scrollLeft;
        state.scrollY = el.scrollTop;
        state.lastAppliedScrollX = el.scrollLeft;
        state.lastAppliedScrollY = el.scrollTop;
        applyRulerPosition(state);
    }

    // Transient optimistic curve for the node-drag gesture: Core's control points use axis-aligned
    // outward normals and max(pullMinimum, gap/2). Moving an endpoint along that axis lets the client
    // shift the endpoints and recompute the same control points until the authoritative frame lands.
    const DRAG_LINK_PULL_MIN = 40; // WorkflowSurfaceFrameBuilder.DefaultPullMinimum

    function dragLinkNormal(fromX: number, fromY: number, cx: number, cy: number): [number, number] {
        const vx = cx - fromX;
        const vy = cy - fromY;
        if (Math.abs(vx) < 1e-9 && Math.abs(vy) < 1e-9) return [0, 0];
        if (Math.abs(vx) >= Math.abs(vy)) return [vx >= 0 ? 1 : -1, 0];
        return [0, vy >= 0 ? 1 : -1];
    }

    function dragLinkControlPoint(
        px: number, py: number, nx: number, ny: number, otherX: number, otherY: number): [number, number] {
        if (nx === 0 && ny === 0) return [px, py];
        const gap = Math.abs(nx !== 0 ? otherX - px : otherY - py);
        const pull = Math.max(DRAG_LINK_PULL_MIN, gap * 0.5);
        return [px + nx * pull, py + ny * pull];
    }

    function dragLinkFmt1(value: number): string {
        return (Math.abs(value) < 0.05 ? 0 : value).toFixed(1);
    }

    function previewLinkGeometryFromPoints(
        base: WorkflowLinkGeometry, x0: number, y0: number, x3: number, y3: number): WorkflowLinkGeometry | null {
        const n1 = dragLinkNormal(base.x0, base.y0, base.x1, base.y1);
        const n2 = dragLinkNormal(base.x3, base.y3, base.x2, base.y2);
        if (n1[0] === 0 && n1[1] === 0 && n2[0] === 0 && n2[1] === 0) return null;
        const c1 = dragLinkControlPoint(x0, y0, n1[0], n1[1], x3, y3);
        const c2 = dragLinkControlPoint(x3, y3, n2[0], n2[1], x0, y0);
        const path = 'M ' + dragLinkFmt1(x0) + ',' + dragLinkFmt1(y0)
            + ' C ' + dragLinkFmt1(c1[0]) + ',' + dragLinkFmt1(c1[1])
            + ' ' + dragLinkFmt1(c2[0]) + ',' + dragLinkFmt1(c2[1])
            + ' ' + dragLinkFmt1(x3) + ',' + dragLinkFmt1(y3);
        return {
            linkId: base.linkId,
            x0: x0, y0: y0, x1: c1[0], y1: c1[1], x2: c2[0], y2: c2[1], x3: x3, y3: y3,
            cubicPath: path, polylinePath: path
        };
    }

    function previewLinkGeometry(
        base: WorkflowLinkGeometry, sdx: number, sdy: number, rdx: number, rdy: number): WorkflowLinkGeometry | null {
        return previewLinkGeometryFromPoints(base, base.x0 + sdx, base.y0 + sdy, base.x3 + rdx, base.y3 + rdy);
    }

    function linkPreviewMatchesFrame(preview: WorkflowLinkGeometry, frame: WorkflowLinkGeometry): boolean {
        const tolerance = 0.75;
        const dx0 = preview.x0 - frame.x0, dy0 = preview.y0 - frame.y0;
        const dx3 = preview.x3 - frame.x3, dy3 = preview.y3 - frame.y3;
        return (dx0 * dx0 + dy0 * dy0) <= tolerance * tolerance
            && (dx3 * dx3 + dy3 * dy3) <= tolerance * tolerance;
    }

    function slotCanvasLocalCenter(state: SurfaceState, slotId: string): { x: number; y: number } | null {
        if (!slotId || !state.canvasEl) return null;
        const el = state.hostEl.querySelector('[data-veloxdev-slot-id="' + escapeAttr(slotId) + '"]');
        if (!el) return null;
        const r = glyphRect(el);
        if (!r || (r.width <= 0 && r.height <= 0)) return null;
        const canvasRect = state.canvasEl.getBoundingClientRect();
        const contentX = state.contentEl ? state.contentEl.offsetLeft : 0;
        const contentY = state.contentEl ? state.contentEl.offsetTop : 0;
        return {
            x: (r.left + r.width / 2) - canvasRect.left - contentX,
            y: (r.top + r.height / 2) - canvasRect.top - contentY
        };
    }

    // External node moves (group/selection drag, undo/redo, layout commands) arrive through setNodePosition
    // one node at a time; coalesce the connected link previews to the next frame so all moved wrappers and
    // their link endpoints commit before the same paint.
    function addExternalPreviewSlots(state: SurfaceState, nodeEl: HTMLElement): void {
        const slots = nodeEl.querySelectorAll('[data-veloxdev-slot-id]');
        for (let i = 0; i < slots.length; i++) {
            const id = slots[i].getAttribute('data-veloxdev-slot-id');
            if (id) state.externalPreviewSlots[id] = true;
        }
    }

    function scheduleExternalLinkPreviews(nodeEl: HTMLElement | null): void {
        if (!nodeEl) return;
        const sid = scrollerIdOf(nodeEl);
        const state = sid ? surfaceStates[sid] : undefined;
        if (!state || state.disposed) return;
        addExternalPreviewSlots(state, nodeEl);
        if (state.externalPreviewRaf) return;
        state.externalPreviewRaf = requestAnimationFrame(function () {
            state.externalPreviewRaf = 0;
            if (state.disposed) return;
            updateExternalLinkPreviews(state);
        });
    }

    function updateExternalLinkPreviewsNow(state: SurfaceState): void {
        if (state.externalPreviewRaf) {
            cancelAnimationFrame(state.externalPreviewRaf);
            state.externalPreviewRaf = 0;
        }
        updateExternalLinkPreviews(state);
    }

    function updateExternalLinkPreviews(state: SurfaceState): void {
        const pending = state.externalPreviewSlots;
        state.externalPreviewSlots = {};
        let hasPending = false;
        for (const id in pending) { hasPending = true; break; }
        if (!hasPending) return;
        const svgs = state.hostEl.querySelectorAll('[data-veloxdev-link-id]');
        for (let i = 0; i < svgs.length; i++) {
            const svg = svgs[i];
            const linkId = svg.getAttribute('data-veloxdev-link-id');
            if (!linkId) continue;
            const base = state.lastLinks[linkId];
            if (!base) continue;
            const senderId = svg.getAttribute('data-veloxdev-sender-slot') || '';
            const receiverId = svg.getAttribute('data-veloxdev-receiver-slot') || '';
            if (pending[senderId] !== true && pending[receiverId] !== true) continue;
            const sender = slotCanvasLocalCenter(state, senderId);
            const receiver = slotCanvasLocalCenter(state, receiverId);
            if (!sender || !receiver) continue;
            const moved = Math.abs(sender.x - base.x0) > 1e-6 || Math.abs(sender.y - base.y0) > 1e-6
                || Math.abs(receiver.x - base.x3) > 1e-6 || Math.abs(receiver.y - base.y3) > 1e-6;
            if (!moved) {
                if (state.linkPreviews[linkId]) {
                    delete state.linkPreviews[linkId];
                    applyLinkGeometryEntry(state, base);
                }
                continue;
            }
            const preview = previewLinkGeometryFromPoints(base, sender.x, sender.y, receiver.x, receiver.y);
            if (!preview) continue;
            state.linkPreviews[linkId] = preview;
            applyLinkGeometryEntry(state, preview);
            ensureGuardObserver(state);
        }
        releaseIdleGuardObserver(state);
    }

    function groupDragDelta(group: GroupDragPreview): { dx: number; dy: number } {
        return { dx: group.pointerX - group.startX, dy: group.pointerY - group.startY };
    }

    function groupNodeGeometry(group: GroupDragPreview, node: GroupDragNode): WorkflowNodeGeometry {
        const d = groupDragDelta(group);
        return {
            id: node.id, left: node.baseLeft + d.dx, top: node.baseTop + d.dy,
            width: node.width, height: node.height,
            designWidth: node.designWidth, cardScale: node.cardScale
        };
    }

    function findGroupFrame(group: GroupDragPreview, el: Element): GroupDragFrame | null {
        for (let i = 0; i < group.frames.length; i++) {
            if (group.frames[i].el === el) return group.frames[i];
        }
        return null;
    }

    function applyGroupFrameStyle(frame: GroupDragFrame, left: number, top: number): void {
        const leftCss = px(left);
        const topCss = px(top);
        if (frame.el.style.left !== leftCss) frame.el.style.left = leftCss;
        if (frame.el.style.top !== topCss) frame.el.style.top = topCss;
    }

    function beginGroupDrag(state: SurfaceState, startX: number, startY: number): void {
        if (state.groupDrag) return;
        const wrapperEls = state.hostEl.querySelectorAll('.veloxdev-wf-node-drag[data-veloxdev-group-selected="true"]');
        if (!wrapperEls.length) return;
        const nodes: Record<string, GroupDragNode> = Object.create(null);
        const nodeList: GroupDragNode[] = [];
        for (let i = 0; i < wrapperEls.length; i++) {
            const el = wrapperEls[i] as HTMLElement;
            const id = el.getAttribute('data-veloxdev-node-id');
            if (!id) continue;
            const left = parseFloat(el.style.left) || el.offsetLeft || 0;
            const top = parseFloat(el.style.top) || el.offsetTop || 0;
            const width = parseFloat(el.style.width) || el.offsetWidth || 0;
            const height = parseFloat(el.style.height) || el.offsetHeight || 0;
            if (!(width > 0) || !(height > 0)) continue;
            const card = el.querySelector('.veloxdev-wf-node-card') as HTMLElement | null;
            const designWidth = cardDesignWidth(card);
            const node: GroupDragNode = {
                el: el, id: id, baseLeft: left, baseTop: top,
                authLeft: left, authTop: top,
                width: width, height: height, designWidth: designWidth, cardScale: width / designWidth
            };
            nodes[id] = node;
            nodeList.push(node);
        }
        if (!nodeList.length) return;
        const frames: GroupDragFrame[] = [];
        const frameEls = state.hostEl.querySelectorAll('[data-veloxdev-selection-frame]');
        for (let i = 0; i < frameEls.length; i++) {
            const el = frameEls[i] as HTMLElement;
            const left = parseFloat(el.style.left) || 0;
            const top = parseFloat(el.style.top) || 0;
            frames.push({
                el: el, baseLeft: left, baseTop: top,
                authLeft: left, authTop: top, hasAuth: false
            });
        }
        state.groupDrag = {
            startX: startX, startY: startY, pointerX: startX, pointerY: startY,
            released: false, settleTimer: 0,
            nodes: nodes, nodeList: nodeList, frames: frames
        };
        ensureGuardObserver(state);
    }

    function updateGroupDragVisual(state: SurfaceState): void {
        const group = state.groupDrag;
        if (!group) return;
        const d = groupDragDelta(group);
        for (let i = 0; i < group.nodeList.length; i++) {
            const node = group.nodeList[i];
            const left = px(node.baseLeft + d.dx);
            const top = px(node.baseTop + d.dy);
            if (node.el.style.left !== left) node.el.style.left = left;
            if (node.el.style.top !== top) node.el.style.top = top;
            addExternalPreviewSlots(state, node.el);
        }
        for (let i = 0; i < group.frames.length; i++) {
            const frame = group.frames[i];
            applyGroupFrameStyle(frame, frame.baseLeft + d.dx, frame.baseTop + d.dy);
        }
        updateExternalLinkPreviewsNow(state);
    }

    function updateGroupDragPointer(state: SurfaceState, clientX: number, clientY: number): void {
        const group = state.groupDrag;
        if (!group || group.released) return;
        group.pointerX = clientX;
        group.pointerY = clientY;
        updateGroupDragVisual(state);
    }

    function endGroupDrag(state: SurfaceState, snapToServer: boolean): void {
        const group = state.groupDrag;
        if (!group) return;
        if (group.settleTimer) { clearTimeout(group.settleTimer); group.settleTimer = 0; }
        state.groupDrag = null;
        const d = groupDragDelta(group);
        for (let i = 0; i < group.nodeList.length; i++) {
            const node = group.nodeList[i];
            const left = px(node.authLeft);
            const top = px(node.authTop);
            if (node.el.style.left !== left) node.el.style.left = left;
            if (node.el.style.top !== top) node.el.style.top = top;
            scheduleMeasureForNodeWrapper(node.el);
            scheduleExternalLinkPreviews(node.el);
        }
        for (let i = 0; i < group.frames.length; i++) {
            const frame = group.frames[i];
            let left: number;
            let top: number;
            if (snapToServer) {
                if (frame.hasAuth) {
                    left = frame.authLeft;
                    top = frame.authTop;
                } else {
                    const ref = group.nodeList[0];
                    const sdx = ref ? ref.authLeft - ref.baseLeft : 0;
                    const sdy = ref ? ref.authTop - ref.baseTop : 0;
                    left = frame.baseLeft + sdx;
                    top = frame.baseTop + sdy;
                }
            } else {
                left = frame.baseLeft + d.dx;
                top = frame.baseTop + d.dy;
            }
            applyGroupFrameStyle(frame, left, top);
        }
        releaseIdleGuardObserver(state);
    }

    function settleGroupDragIfReady(state: SurfaceState): boolean {
        const group = state.groupDrag;
        if (!group || !group.released) return false;
        const d = groupDragDelta(group);
        for (let i = 0; i < group.nodeList.length; i++) {
            const node = group.nodeList[i];
            if (Math.abs(node.authLeft - (node.baseLeft + d.dx)) > 0.75
                || Math.abs(node.authTop - (node.baseTop + d.dy)) > 0.75) {
                return false;
            }
        }
        endGroupDrag(state, false);
        return true;
    }

    function finishGroupDragPointer(state: SurfaceState, clientX: number, clientY: number): void {
        const group = state.groupDrag;
        if (!group || group.released) return;
        group.pointerX = clientX;
        group.pointerY = clientY;
        group.released = true;
        updateGroupDragVisual(state);
        if (settleGroupDragIfReady(state)) return;
        if (!group.settleTimer) {
            group.settleTimer = window.setTimeout(function () {
                group.settleTimer = 0;
                if (state.groupDrag === group) endGroupDrag(state, true);
            }, 500);
        }
    }

    function cancelGroupDrag(state: SurfaceState): void {
        if (state.groupDrag) endGroupDrag(state, true);
    }

    // ════════════════════════════════════════════════════════════
    // NODE DRAG — optimistic local position, authoritative C# frames.
    // ════════════════════════════════════════════════════════════
    // Each drag frame carries the dragged node's authoritative collapsed geometry + affected link paths
    // plus a drag session stamp. JS moves the wrapper locally for 1:1 tracking under pointer capture,
    // coalesces moves to one rAF, serializes requests (one in flight, pending coalesced), reconciles to
    // the returned frame, and re-applies unsent local deltas over it. A rejected move rolls the wrapper
    // back to the frame's geometry and ends the gesture. While dragging, the wrapper is marked with
    // data-veloxdev-dragging="<session>" and the guard observer keeps stale Blazor renders on the
    // optimistic position.
    function initNodeDrag(nodeEl: HTMLElement | null, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null {
        if (!nodeEl) return null;
        let dragState: NodeDragState | null = null;
        let activeSession = 0;
        let latestSession = 0;
        let pendingDx = 0;
        let pendingDy = 0;
        let inFlight = false;
        let flushRaf = 0;
        let endAfterDrain = false;
        let endSent = false;
        let pressPending = false;
        let pressReleased = false;
        let pressCancelled = false;
        let gesturePointerId: number | null = null;
        let captureHeld = false;
        let surfaceCaptureHeld = false;
        let gestureBaseLeft = 0;
        let gestureBaseTop = 0;
        let gestureLinks: {
            linkId: string;
            senderOnNode: boolean;
            receiverOnNode: boolean;
            base: WorkflowLinkGeometry | null;
        }[] = [];

        const nodeId = function (): string | null { return nodeEl.getAttribute('data-veloxdev-node-id'); };
        const releaseSurfaceCapture = function (): void {
            if (!surfaceCaptureHeld) return;
            surfaceCaptureHeld = false;
            endSurfaceCapture(nodeEl);
        };
        const stateOf = function (): SurfaceState | undefined {
            const id = scrollerIdOf(nodeEl);
            return id ? surfaceStates[id] : undefined;
        };
        const localPosition = function (): { left: number; top: number } {
            return {
                left: parseFloat(nodeEl.style.left) || nodeEl.offsetLeft || 0,
                top: parseFloat(nodeEl.style.top) || nodeEl.offsetTop || 0
            };
        };

        const collectGestureLinks = function (state: SurfaceState): void {
            const slotIds: Record<string, boolean> = Object.create(null);
            const slotEls = nodeEl.querySelectorAll('[data-veloxdev-slot-id]');
            for (let i = 0; i < slotEls.length; i++) {
                const slotId = slotEls[i].getAttribute('data-veloxdev-slot-id');
                if (slotId) slotIds[slotId] = true;
            }
            gestureLinks = [];
            const svgs = state.hostEl.querySelectorAll('[data-veloxdev-link-id]');
            for (let i = 0; i < svgs.length; i++) {
                const svg = svgs[i];
                const linkId = svg.getAttribute('data-veloxdev-link-id');
                if (!linkId) continue;
                const senderId = svg.getAttribute('data-veloxdev-sender-slot') || '';
                const receiverId = svg.getAttribute('data-veloxdev-receiver-slot') || '';
                const senderOnNode = senderId.length > 0 && slotIds[senderId] === true;
                const receiverOnNode = receiverId.length > 0 && slotIds[receiverId] === true;
                if (!senderOnNode && !receiverOnNode) continue;
                gestureLinks.push({
                    linkId: linkId,
                    senderOnNode: senderOnNode,
                    receiverOnNode: receiverOnNode,
                    base: state.lastLinks[linkId] || null
                });
            }
        };

        const syncGestureBase = function (state: SurfaceState): void {
            const id = nodeId();
            if (id && state.lastNodes[id]) {
                gestureBaseLeft = state.lastNodes[id].left;
                gestureBaseTop = state.lastNodes[id].top;
            }
            for (let i = 0; i < gestureLinks.length; i++) {
                const entry = gestureLinks[i];
                const geometry = state.lastLinks[entry.linkId];
                if (geometry) entry.base = geometry;
            }
        };

        const clearGesturePreviews = function (state: SurfaceState | undefined): void {
            if (!state) return;
            for (let i = 0; i < gestureLinks.length; i++) {
                delete state.linkPreviews[gestureLinks[i].linkId];
            }
        };

        const restoreGestureLinks = function (state: SurfaceState | undefined): void {
            if (!state) return;
            for (let i = 0; i < gestureLinks.length; i++) {
                const entry = gestureLinks[i];
                const geometry = entry.base || state.lastLinks[entry.linkId];
                if (geometry) applyLinkGeometryEntry(state, geometry);
            }
        };

        const applyOptimisticLinks = function (state: SurfaceState | undefined): void {
            if (!state || gestureLinks.length === 0) return;
            const cur = localPosition();
            const dx = cur.left - gestureBaseLeft;
            const dy = cur.top - gestureBaseTop;
            const moving = Math.abs(dx) > 1e-9 || Math.abs(dy) > 1e-9;
            if (!moving) {
                let hadPreview = false;
                for (let i = 0; i < gestureLinks.length; i++) {
                    if (state.linkPreviews[gestureLinks[i].linkId]) {
                        delete state.linkPreviews[gestureLinks[i].linkId];
                        hadPreview = true;
                    }
                }
                if (hadPreview) restoreGestureLinks(state);
                return;
            }
            for (let i = 0; i < gestureLinks.length; i++) {
                const entry = gestureLinks[i];
                const base = entry.base || state.lastLinks[entry.linkId];
                if (!base) continue;
                const preview = previewLinkGeometry(
                    base,
                    entry.senderOnNode ? dx : 0, entry.senderOnNode ? dy : 0,
                    entry.receiverOnNode ? dx : 0, entry.receiverOnNode ? dy : 0);
                if (!preview) {
                    delete state.linkPreviews[entry.linkId];
                    continue;
                }
                state.linkPreviews[entry.linkId] = preview;
                applyLinkGeometryEntry(state, preview);
            }
        };

        const activeGeometry = function (left: number, top: number): WorkflowNodeGeometry | null {
            const id = nodeId();
            if (!id) return null;
            const width = parseFloat(nodeEl.style.width) || nodeEl.offsetWidth || 0;
            const height = parseFloat(nodeEl.style.height) || nodeEl.offsetHeight || 0;
            if (!(width > 0) || !(height > 0)) return null;
            const card = nodeEl.querySelector('.veloxdev-wf-node-card') as HTMLElement | null;
            const design = cardDesignWidth(card);
            return { id: id, left: left, top: top, width: width, height: height, designWidth: design, cardScale: width / design };
        };

        const setActiveDrag = function (left: number, top: number): void {
            const state = stateOf();
            const id = nodeId();
            if (!state || !id) return;
            const geometry = activeGeometry(left, top);
            if (!geometry) return;
            state.activeDrags[id] = { sessionId: activeSession, geometry: geometry };
            ensureGuardObserver(state);
        };

        const clearActiveDrag = function (session: number): void {
            const state = stateOf();
            const id = nodeId();
            if (!state || !id) return;
            const active = state.activeDrags[id];
            if (active && active.sessionId === session) delete state.activeDrags[id];
            if (state.guard && performance.now() > state.guard.until && !hasActiveDrags(state)) clearGuard(state);
        };

        const detachPointerListeners = function (): void {
            document.removeEventListener('pointermove', onMove, true);
            document.removeEventListener('pointerup', onUp, true);
            document.removeEventListener('pointercancel', onCancel, true);
            window.removeEventListener('blur', onBlur);
            nodeEl.removeEventListener('lostpointercapture', onLostCapture);
        };

        const releaseCapture = function (): void {
            if (captureHeld && gesturePointerId !== null && gesturePointerId >= 0) {
                try { nodeEl.releasePointerCapture(gesturePointerId); } catch (_) { }
            }
            captureHeld = false;
            gesturePointerId = null;
        };

        const finishLocal = function (session: number): void {
            clearActiveDrag(session);
            clearGesturePreviews(stateOf());
            nodeEl.removeAttribute('data-veloxdev-dragging');
        };

        const scheduleFlush = function (): void {
            if (flushRaf) return;
            flushRaf = requestAnimationFrame(function () {
                flushRaf = 0;
                flushDelta();
            });
        };

        const sendDragEnd = function (session: number): void {
            if (endSent) return;
            endSent = true;
            if (!dotnetRef) { finishLocal(session); return; }
            const state = stateOf();
            Promise.resolve(dotnetRef.invokeMethodAsync<WorkflowSurfaceFrame | null>('OnNodeDragEnd', session))
                .then(function (frame) {
                    if (session !== latestSession) return;
                    // Clear the marker first so the end frame's authoritative geometry is applied normally.
                    finishLocal(session);
                    if (frame && state) applySurfaceFrameToState(state, frame);
                    else restoreGestureLinks(state || stateOf());
                }).catch(function () {
                    if (session === latestSession) {
                        finishLocal(session);
                        restoreGestureLinks(state || stateOf());
                    }
                });
        };

        // A cancelled gesture discards unsent optimistic deltas and drains to an end frame so C# leaves
        // the dragging state and the wrapper snaps back to the model's last accepted position.
        const cancelGesture = function (): void {
            pendingDx = 0;
            pendingDy = 0;
            dragState = null;
            endAfterDrain = true;
            detachPointerListeners();
            releaseCapture();
            releaseSurfaceCapture();
            if (inFlight) return;
            if (flushRaf) return;
            sendDragEnd(latestSession);
        };

        const flushDelta = function (): void {
            if (inFlight || !dotnetRef) return;
            const session = latestSession;
            if (pendingDx === 0 && pendingDy === 0) {
                if (endAfterDrain) sendDragEnd(session);
                return;
            }
            const d = { dx: pendingDx, dy: pendingDy };
            pendingDx = 0;
            pendingDy = 0;
            inFlight = true;
            const state = stateOf();
            const slots = measureSlotCenters(nodeEl);
            Promise.resolve(dotnetRef.invokeMethodAsync<WorkflowSurfaceFrame | null>('OnNodeDrag', d.dx, d.dy, slots, session))
                .then(function (frame) {
                    if (session !== latestSession || !frame || !state) return;
                    const drag = frame.drag;
                    if (drag && drag.sessionId !== 0 && drag.sessionId !== session) return;
                    if (drag && drag.accepted === false) {
                        // Rejected move: roll the local DOM back to the frame's authoritative geometry and
                        // close the gesture; C# already left its dragging state.
                        pendingDx = 0;
                        pendingDy = 0;
                        endAfterDrain = false;
                        finishLocal(session);
                        dragState = null;
                        endSent = true;
                        detachPointerListeners();
                        releaseCapture();
                        releaseSurfaceCapture();
                        applySurfaceFrameToState(state, frame);
                        // An end frame is built after every move/zoom frame, so it can still reconcile
                        // the wrapper if the rejection frame itself was older than an applied frame.
                        try {
                            Promise.resolve(dotnetRef.invokeMethodAsync<WorkflowSurfaceFrame | null>('OnNodeDragEnd', session))
                                .then(function (endFrame) {
                                    if (endFrame && session === latestSession) {
                                        clearActiveDrag(session);
                                        applySurfaceFrameToState(state, endFrame);
                                    }
                                }).catch(function () { });
                        } catch (_) { }
                        return;
                    }
                    const applied = applySurfaceFrameToState(state, frame, { dragSession: session });
                    syncGestureBase(state);
                    if (applied && (pendingDx !== 0 || pendingDy !== 0)) {
                        // Re-apply unsent local deltas over the authoritative position this frame covered.
                        const cur = localPosition();
                        const left = cur.left + pendingDx;
                        const top = cur.top + pendingDy;
                        nodeEl.style.left = px(left);
                        nodeEl.style.top = px(top);
                        setActiveDrag(left, top);
                    }
                    applyOptimisticLinks(state);
                }).catch(function () { }).then(function () {
                    inFlight = false;
                    if (session !== latestSession || endSent) return;
                    if (pendingDx !== 0 || pendingDy !== 0) {
                        scheduleFlush();
                    } else if (endAfterDrain) {
                        sendDragEnd(session);
                    }
                });
        };

        const onMove = function (e: PointerEvent): void {
            if (gesturePointerId !== null && e.pointerId !== gesturePointerId) return;
            if (!dragState) return;
            e.preventDefault();
            const dx = e.clientX - dragState.lastX;
            const dy = e.clientY - dragState.lastY;
            dragState.lastX = e.clientX;
            dragState.lastY = e.clientY;
            if (dx === 0 && dy === 0) return;

            const cur = localPosition();
            const left = cur.left + dx;
            const top = cur.top + dy;
            nodeEl.style.left = px(left);
            nodeEl.style.top = px(top);
            setActiveDrag(left, top);
            applyOptimisticLinks(stateOf());

            pendingDx += dx;
            pendingDy += dy;
            scheduleFlush();
        };

        const onUp = function (e: PointerEvent): void {
            if (gesturePointerId !== null && e.pointerId !== gesturePointerId) return;
            if (!dragState) {
                if (pressPending) {
                    pressReleased = true;
                    detachPointerListeners();
                    releaseCapture();
                }
                return;
            }
            const session = dragState.sessionId;
            dragState = null;
            detachPointerListeners();
            releaseCapture();
            releaseSurfaceCapture();
            if (inFlight || pendingDx !== 0 || pendingDy !== 0 || flushRaf) {
                endAfterDrain = true;
                if (!inFlight && !flushRaf) scheduleFlush();
            } else {
                sendDragEnd(session);
            }
        };

        const onCancel = function (e: PointerEvent): void {
            if (gesturePointerId !== null && e.pointerId !== gesturePointerId) return;
            if (dragState) { cancelGesture(); return; }
            if (pressPending) { pressCancelled = true; detachPointerListeners(); releaseCapture(); }
        };

        const onLostCapture = function (): void {
            if (!captureHeld) return;
            captureHeld = false;
            if (dragState) { cancelGesture(); return; }
            if (pressPending) { pressCancelled = true; detachPointerListeners(); }
        };

        const onBlur = function (): void {
            if (dragState) { cancelGesture(); return; }
            if (pressPending) { pressCancelled = true; detachPointerListeners(); releaseCapture(); }
        };

        const onDown = function (e: PointerEvent): void {
            if (e.button !== 0) return;
            if ((e.target as Element).closest('select, option, input, button, textarea, .veloxdev-wf-slot')) return;
            if (dragState || pressPending) return;
            e.preventDefault();
            const pointerId = typeof e.pointerId === 'number' ? e.pointerId : -1;
            gesturePointerId = pointerId;
            captureHeld = false;
            if (pointerId >= 0) {
                try { nodeEl.setPointerCapture(pointerId); captureHeld = true; } catch (_) { }
            }
            pressPending = true;
            pressReleased = false;
            pressCancelled = false;
            document.addEventListener('pointermove', onMove, true);
            document.addEventListener('pointerup', onUp, true);
            document.addEventListener('pointercancel', onCancel, true);
            window.addEventListener('blur', onBlur);
            nodeEl.addEventListener('lostpointercapture', onLostCapture);

            requestPressVerdict(dotnetRef, nodeEl.closest('.veloxdev-wf-canvas'), e).then(function (prevented) {
                if (prevented || pressReleased || pressCancelled || dragState) {
                    pressPending = false;
                    if (!dragState) { detachPointerListeners(); releaseCapture(); }
                    return;
                }
                pressPending = false;
                const session = ++nodeDragSessionSeq;
                activeSession = session;
                latestSession = session;
                const state = stateOf();
                if (state) clearGuard(state);
                dragState = { startX: e.clientX, startY: e.clientY, lastX: e.clientX, lastY: e.clientY, pointerId: pointerId, sessionId: session };
                pendingDx = 0;
                pendingDy = 0;
                endAfterDrain = false;
                endSent = false;
                const cur = localPosition();
                gestureBaseLeft = cur.left;
                gestureBaseTop = cur.top;
                if (state) collectGestureLinks(state);
                else gestureLinks = [];
                nodeEl.setAttribute('data-veloxdev-dragging', String(session));
                surfaceCaptureHeld = true;
                beginSurfaceCapture(nodeEl, nodeId());
                setActiveDrag(cur.left, cur.top);
            });
        };

        nodeEl.addEventListener('pointerdown', onDown);

        return {
            dispose: function (): void {
                nodeEl.removeEventListener('pointerdown', onDown);
                detachPointerListeners();
                releaseCapture();
                releaseSurfaceCapture();
                if (flushRaf) { cancelAnimationFrame(flushRaf); flushRaf = 0; }
                if (latestSession) clearActiveDrag(latestSession);
                clearGesturePreviews(stateOf());
                gestureLinks = [];
                nodeEl.removeAttribute('data-veloxdev-dragging');
                pressPending = false;
                pendingDx = 0;
                pendingDy = 0;
                endAfterDrain = false;
                dragState = null;
            }
        };
    }

    // ════════════════════════════════════════════════════════════
    // SLOT CONNECTION — drag from a slot to another slot.
    // Pointer capture + rAF coalescing; C# owns the start anchor, pointer, preview, completion target
    // (Core SlotHitTestEx) and returns typed virtual-link frames that JS only applies. Release is
    // routed through C# so a cancel/lost capture/blur always cleans up the virtual link.
    // ════════════════════════════════════════════════════════════
    function initSlotConnection(slotEl: HTMLElement | null, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null {
        if (!slotEl) return null;
        let active = false;
        let starting = false;
        let releasedEarly = false;
        let cancelledEarly = false;
        let pointerId: number | null = null;
        let captureHeld = false;
        let surfaceCaptureHeld = false;
        let raf = 0;
        let moveBusy = false;
        let movePending = false;
        let lastClientX = 0;
        let lastClientY = 0;
        let startLocal: [number, number] | null = null;

        const canvasOf = function (): Element | null { return slotEl.closest('.veloxdev-wf-canvas'); };
        const scrollerIdOfSlot = function (): string | null { return scrollerIdOf(slotEl); };
        const currentScroller = function (): string | null {
            const sid = scrollerIdOfSlot();
            return sid && surfaceStates[sid] ? sid : null;
        };

        const resolveDomSlotId = function (x: number, y: number): string | null {
            let cur = document.elementFromPoint(x, y);
            while (cur && cur !== document.body) {
                if (cur.getAttribute) {
                    const id = cur.getAttribute('data-veloxdev-slot-id');
                    if (id) return id;
                }
                cur = cur.parentElement;
            }
            return null;
        };

        const detachListeners = function (): void {
            document.removeEventListener('pointermove', onMove, true);
            document.removeEventListener('pointerup', onUp, true);
            document.removeEventListener('pointercancel', onCancel, true);
            window.removeEventListener('blur', onBlur);
            slotEl.removeEventListener('lostpointercapture', onLostCapture);
        };

        const releaseCapture = function (): void {
            if (captureHeld && pointerId !== null && pointerId >= 0) {
                try { slotEl.releasePointerCapture(pointerId); } catch (_) { }
            }
            captureHeld = false;
        };

        const cancelRemote = function (): void {
            if (!dotnetRef) return;
            try {
                const pending = dotnetRef.invokeMethodAsync('OnSlotConnectionCancel');
                if (pending && typeof pending.catch === 'function') pending.catch(function () { });
            } catch (_) { }
        };

        const releaseSurfaceCapture = function (): void {
            if (!surfaceCaptureHeld) return;
            surfaceCaptureHeld = false;
            endSurfaceCapture(slotEl);
        };

        const cleanupGesture = function (): void {
            detachListeners();
            releaseCapture();
            releaseSurfaceCapture();
            if (raf) { cancelAnimationFrame(raf); raf = 0; }
            pointerId = null;
            active = false;
            starting = false;
            moveBusy = false;
            movePending = false;
        };

        const localFromClient = function (x: number, y: number): [number, number] | null {
            return canvasLocalFrom(canvasOf(), x, y);
        };

        const flushMove = function (): void {
            raf = 0;
            if (!active || !dotnetRef) return;
            if (moveBusy) { movePending = true; return; }
            const local = localFromClient(lastClientX, lastClientY);
            if (!local) return;
            const domId = resolveDomSlotId(lastClientX, lastClientY);
            const sid = currentScroller();
            moveBusy = true;
            Promise.resolve(dotnetRef.invokeMethodAsync<WorkflowSurfaceFrame | null>(
                    'OnSlotConnectionMove', local[0], local[1], domId, 0))
                .then(function (frame) {
                    if (frame && active && sid) applySurfaceFrame(sid, frame);
                }).catch(function () { }).then(function () {
                    moveBusy = false;
                    if (movePending && active) { movePending = false; scheduleMove(); }
                });
        };

        const scheduleMove = function (): void {
            if (raf) return;
            raf = requestAnimationFrame(flushMove);
        };

        const onMove = function (e: PointerEvent): void {
            if (pointerId !== null && e.pointerId !== pointerId) return;
            if (!active) return;
            e.preventDefault();
            lastClientX = e.clientX;
            lastClientY = e.clientY;
            scheduleMove();
        };

        const onUp = function (e: PointerEvent): void {
            if (pointerId !== null && e.pointerId !== pointerId) return;
            if (!active) {
                if (starting) {
                    releasedEarly = true;
                    detachListeners();
                    releaseCapture();
                }
                return;
            }
            // While a connection gesture is active the release is owned by this gesture and routed once
            // by C#; stopping the bubble keeps the surface's hover-target release route from duplicating it.
            e.stopPropagation();
            const x = e.clientX;
            const y = e.clientY;
            const local = localFromClient(x, y);
            const domId = resolveDomSlotId(x, y);
            const modifiers = modifiersOf(e);
            cleanupGesture();
            if (!dotnetRef) return;
            if (local) {
                Promise.resolve(dotnetRef.invokeMethodAsync('OnSlotConnectionRelease', local[0], local[1], domId, modifiers))
                    .catch(function () { });
            } else {
                cancelRemote();
            }
        };

        const onCancel = function (e: PointerEvent): void {
            if (pointerId !== null && e.pointerId !== pointerId) return;
            if (active) {
                e.stopPropagation();
                cancelRemote();
                cleanupGesture();
            } else if (starting) {
                cancelledEarly = true;
                cleanupGesture();
            }
        };

        const onLostCapture = function (): void {
            if (!captureHeld) return;
            captureHeld = false;
            if (active) {
                cancelRemote();
                cleanupGesture();
            } else if (starting) {
                cancelledEarly = true;
                cleanupGesture();
            }
        };

        const onBlur = function (): void {
            if (active) {
                cancelRemote();
                cleanupGesture();
            } else if (starting) {
                cancelledEarly = true;
                cleanupGesture();
            }
        };

        const onDown = function (e: PointerEvent): void {
            if (e.button !== 0) return;
            if (active || starting) return;
            e.preventDefault();
            releasedEarly = false;
            cancelledEarly = false;
            starting = true;
            pointerId = typeof e.pointerId === 'number' ? e.pointerId : -1;
            captureHeld = false;
            if (pointerId >= 0) {
                try { slotEl.setPointerCapture(pointerId); captureHeld = true; } catch (_) { }
            }

            // Measure this slot's own center up-front with the same glyph rect measureSlotCenters uses,
            // so a fresh slot's virtual link starts where the layout pipeline will place it.
            const r = glyphRect(slotEl) || slotEl.getBoundingClientRect();
            startLocal = localFromClient(r.left + r.width / 2, r.top + r.height / 2);

            document.addEventListener('pointermove', onMove, true);
            document.addEventListener('pointerup', onUp, true);
            document.addEventListener('pointercancel', onCancel, true);
            window.addEventListener('blur', onBlur);
            slotEl.addEventListener('lostpointercapture', onLostCapture);

            requestPressVerdict(dotnetRef, canvasOf(), e).then(function (prevented) {
                if (prevented || releasedEarly || cancelledEarly || !starting) {
                    if (!active) cleanupGesture();
                    return;
                }
                starting = false;
                active = true;
                if (!dotnetRef) return;
                if (!startLocal) {
                    active = false;
                    cancelRemote();
                    cleanupGesture();
                    return;
                }
                const local = startLocal;
                const sid = currentScroller();
                surfaceCaptureHeld = true;
                beginSurfaceCapture(slotEl, slotEl.getAttribute('data-veloxdev-slot-id'));
                Promise.resolve(dotnetRef.invokeMethodAsync<WorkflowSurfaceFrame | null>('OnSlotConnectionStart', local[0], local[1]))
                    .then(function (frame) {
                        if (frame && active && sid) applySurfaceFrame(sid, frame);
                    }).catch(function () { });
            });
        };

        slotEl.addEventListener('pointerdown', onDown);

        return {
            dispose: function (): void {
                slotEl.removeEventListener('pointerdown', onDown);
                if (active) cancelRemote();
                cleanupGesture();
            }
        };
    }

    // ════════════════════════════════════════════════════════════
    // SLOT LAYOUT — measures slot element centers inside a host and
    // reports them as canvas (world) coordinates so .NET can write
    // each slot's Anchor.
    // ════════════════════════════════════════════════════════════
    function initSlotLayout(
        hostEl: Element | null, dotnetRef: VeloxDotNetRef | null,
        nodeIdArg?: string | null, epochFallback?: number): VeloxSlotLayoutHandle | null {
        if (!hostEl) return null;
        const nodeId = (nodeIdArg && nodeIdArg.length > 0)
            ? nodeIdArg
            : (hostEl.getAttribute('data-veloxdev-node-id') || '');
        const entry: SlotLayoutEntry = {
            hostEl: hostEl,
            nodeId: nodeId,
            dotnetRef: dotnetRef,
            epochFallback: typeof epochFallback === 'number' && isFinite(epochFallback) ? epochFallback : 0,
            requestSeq: 0,
            raf: 0,
            disposed: false
        };
        slotLayoutEntries.push(entry);

        const schedule = function (): void { scheduleSlotEntryMeasure(entry); };

        // Frame acknowledgements (applySurfaceFrame), external geometry writes, resize and child-list
        // changes all schedule a stamped batch; the old drag-event/style-observer/layout-changed trigger
        // policy and the double-rAF heuristic are gone.
        measureSlotEntry(entry);
        window.addEventListener('resize', schedule);

        let ro: ResizeObserver | null = null;
        if (window.ResizeObserver) {
            ro = new ResizeObserver(schedule);
            ro.observe(hostEl);
            const nodeEl = hostEl.querySelector('.veloxdev-wf-node-drag');
            if (nodeEl) ro.observe(nodeEl);
        }

        // DOM-only fallback: slot elements added/removed (e.g. a selector switching its output slots).
        let mo: MutationObserver | null = null;
        if (window.MutationObserver) {
            mo = new MutationObserver(function (mutations) {
                for (const m of mutations) {
                    if (m.type !== 'childList') continue;
                    const hasSlotChange = [...m.addedNodes, ...m.removedNodes].some(function (n) {
                        const el = n as Element;
                        return el.nodeType === 1
                            && !!(el.querySelector?.('[data-veloxdev-slot-id]') || el.matches?.('[data-veloxdev-slot-id]'));
                    });
                    if (hasSlotChange) { schedule(); return; }
                }
            });
            mo.observe(hostEl, { childList: true, subtree: true });
        }

        return {
            dispose: function (): void {
                entry.disposed = true;
                const index = slotLayoutEntries.indexOf(entry);
                if (index >= 0) slotLayoutEntries.splice(index, 1);
                window.removeEventListener('resize', schedule);
                if (entry.raf) { cancelAnimationFrame(entry.raf); entry.raf = 0; }
                if (ro) ro.disconnect();
                if (mo) mo.disconnect();
            },
            request: function (): void { schedule(); }
        };
    }

    // ════════════════════════════════════════════════════════════
    // WHEEL ZOOM — Ctrl + wheel collapses/expands nodes toward the world origin
    // (mirrors the WPF surface Ctrl+wheel zoom). Non-passive so the browser's default
    // scroll is suppressed while Ctrl is held; plain wheel still scrolls.
    // ════════════════════════════════════════════════════════════
    function initWheelZoom(scrollerElArg: HTMLElement | null, dotnetRefArg: VeloxDotNetRef | null): VeloxDisposableHandle | null {
        if (!scrollerElArg || !dotnetRefArg) return null;
        const scrollerEl: HTMLElement = scrollerElArg;
        const dotnetRef: VeloxDotNetRef = dotnetRefArg;
        // Coalescing queue: at most ONE .NET zoom step is in flight at a time, and wheel events that
        // arrive while one is processing accumulate into a pending net delta applied right after.
        // A request carries the burst's canvas-local position, modifiers and hit target so the
        // adapter routes the subscribers' verdict and applies the zoom in the same round trip.
        let busy = false;
        let pending = 0;
        let localX = 0;
        let localY = 0;
        let modifiers = 0;
        let targetId: string | null = null;
        async function pump(): Promise<void> {
            if (busy) return;
            const delta = pending;
            if (delta === 0) return;
            busy = true;
            pending = 0;
            try {
                const state = surfaceStates[scrollerEl.id];
                const hostEl = state ? state.hostEl : null;
                const reserve = state ? state.rulerReserve : 0;
                const reachW = hostEl ? Math.max(0, hostEl.offsetWidth - reserve) : 0;
                const reachH = hostEl ? Math.max(0, hostEl.offsetHeight - reserve) : 0;
                armZoomGuard(state);
                await dotnetRef.invokeMethodAsync('OnWheelZoomRequest', delta,
                    localX, localY, modifiers, targetId,
                    scrollerEl.scrollLeft,
                    scrollerEl.scrollTop,
                    scrollerEl.clientWidth,
                    scrollerEl.clientHeight,
                    reachW,
                    reachH);
            } finally {
                busy = false;
                if (pending !== 0) pump();
            }
        }
        function onWheel(e: WheelEvent): void {
            if (!e.ctrlKey) return;
            // preventDefault must run synchronously so the browser never starts its own scroll before
            // the request is in flight. A vetoed burst is swallowed by the server, not handed back.
            e.preventDefault();
            e.stopPropagation();
            if (pending === 0) {
                const local = canvasLocalFrom(scrollerEl.querySelector('.veloxdev-wf-canvas'), e.clientX, e.clientY);
                localX = local ? local[0] : 0;
                localY = local ? local[1] : 0;
                modifiers = modifiersOf(e);
                targetId = hitTargetId(e.clientX, e.clientY);
            }
            pending += e.deltaY > 0 ? -120 : 120;
            pump();
        }
        scrollerEl.addEventListener('wheel', onWheel, { passive: false });
        return {
            dispose: function (): void {
                scrollerEl.removeEventListener('wheel', onWheel);
            }
        };
    }

    // ════════════════════════════════════════════════════════════
    // WHEEL SCROLL — the canvas wheel belongs entirely to the adapter.
    // A plain wheel must never scroll the page's own scroll container: a subscriber has to be able to
    // refuse this notch (and then scroll wherever it wants). preventDefault is the only way to stop the
    // platform scroll and it must run SYNCHRONOUSLY inside the wheel event, so the whole plain wheel
    // lives here — it suppresses the default, asks .NET for the verdict, and the adapter returns the
    // default-scroll frame (RequestWheelScroll → Core SurfaceScrollerCore → applySurfaceFrame).
    // Ctrl + wheel is skipped: initWheelZoom owns that gesture. The two listeners split on ctrlKey, so
    // one physical wheel is routed exactly once (the surface markup no longer binds @onwheel).
    // The listener hangs off the surface ROOT — see initWheelScroll — so the minimap and the ruler,
    // which sit outside the scroll container, now get a reaction instead of swallowing the wheel.
    // ════════════════════════════════════════════════════════════

    // A wheel delta in CSS pixels. deltaMode 1 is lines and 2 is pages on some platforms (Firefox, some
    // trackpads, page-scroll devices); both are normalised here so the adapter's step is the same
    // wherever the wheel came from.
    function wheelPixels(e: WheelEvent, scrollerEl: HTMLElement): { x: number; y: number } {
        const unit = e.deltaMode === 1 ? 16 : (e.deltaMode === 2 ? (scrollerEl.clientHeight || 600) : 1);
        return { x: (e.deltaX || 0) * unit, y: (e.deltaY || 0) * unit };
    }

    function initWheelScroll(scrollerElArg: HTMLElement | null, dotnetRefArg: VeloxDotNetRef | null): VeloxDisposableHandle | null {
        if (!scrollerElArg || !dotnetRefArg) return null;
        const scrollerEl: HTMLElement = scrollerElArg;
        const dotnetRef: VeloxDotNetRef = dotnetRefArg;
        // The listener sits on the surface ROOT, not on the scroll container. The minimap and the ruler
        // are SIBLINGS of .veloxdev-wf-scroll, outside it, so a wheel over them never reached the
        // listener on the container (nor initWheelZoom's — it hangs off the same node). From the root a
        // single non-passive wheel listener serves all three jobs: the inner gate, the Ctrl dispatch
        // (its `if (e.ctrlKey) return` hands Ctrl to initWheelZoom, which still hears the bubbled event
        // on the container), and the route. Fall back to the container if the surface marker is absent.
        const surfaceEl = (scrollerEl.closest('.veloxdev-wf-surface') || scrollerEl) as HTMLElement;
        // Optimistic scroll + one request in flight (pending deltas coalesce into the next trip), the
        // same shape as pan: the DOM follows the wheel now and the server frame reconciles scroll,
        // extent and overscroll when it lands. A vetoed request restores the pre-burst scroll.
        let pendingX = 0;
        let pendingY = 0;
        let busy = false;
        let localX = 0;
        let localY = 0;
        let modifiers = 0;
        let targetId: string | null = null;
        let optimisticBaseLeft = 0;
        let optimisticBaseTop = 0;
        let hasOptimistic = false;

        function syncScrollState(): void {
            const state = surfaceStates[scrollerEl.id];
            if (!state) return;
            state.scrollX = scrollerEl.scrollLeft;
            state.scrollY = scrollerEl.scrollTop;
            state.lastAppliedScrollX = scrollerEl.scrollLeft;
            state.lastAppliedScrollY = scrollerEl.scrollTop;
            applyRulerPosition(state);
        }

        function restoreOptimistic(): void {
            if (!hasOptimistic) return;
            hasOptimistic = false;
            if (Math.abs(scrollerEl.scrollLeft - optimisticBaseLeft) > 0.001) scrollerEl.scrollLeft = optimisticBaseLeft;
            if (Math.abs(scrollerEl.scrollTop - optimisticBaseTop) > 0.001) scrollerEl.scrollTop = optimisticBaseTop;
            syncScrollState();
        }

        function pump(): void {
            if (busy) return;
            if (pendingX === 0 && pendingY === 0) return;
            const dx = pendingX;
            const dy = pendingY;
            pendingX = 0;
            pendingY = 0;
            busy = true;
            // Shared sign convention: away from the user (scrolling up) is positive, so the browser's
            // downward-positive deltaY is negated before crossing to .NET; deltaX is not negated because
            // its positive direction already matches WfInput.PointerWheelEventArgs.DeltaX.
            Promise.resolve(dotnetRef.invokeMethodAsync<WorkflowWheelScrollResult>('RequestWheelScroll',
                localX, localY, dx, -dy, modifiers, targetId))
                .then(function (result) {
                    if (result && result.frame) {
                        applySurfaceFrame(scrollerEl.id, result.frame);
                        const state = surfaceStates[scrollerEl.id];
                        if (pendingX === 0 && pendingY === 0) {
                            hasOptimistic = false;
                        } else if (state) {
                            // The frame is authoritative for what was sent; rebase the optimistic
                            // prediction on it for whatever arrived while the request was in flight.
                            optimisticBaseLeft = scrollerEl.scrollLeft;
                            optimisticBaseTop = scrollerEl.scrollTop;
                            hasOptimistic = true;
                            applyLocalScrollPrediction(state, pendingX, pendingY);
                        }
                        return null;
                    }

                    pendingX = 0;
                    pendingY = 0;
                    // A subscriber may have vetoed and scrolled the surface itself (Shift+wheel to
                    // horizontal): ask the surface for an authoritative frame instead of guessing the
                    // scroll to restore.
                    return Promise.resolve(dotnetRef.invokeMethodAsync<WorkflowSurfaceFrame | null>('CaptureSurfaceFrame'))
                        .then(function (frame) {
                            hasOptimistic = false;
                            if (frame) applySurfaceFrame(scrollerEl.id, frame);
                            else restoreOptimistic();
                        });
                })
                .catch(function () { restoreOptimistic(); })
                .then(function () {
                    busy = false;
                    if (pendingX !== 0 || pendingY !== 0) pump();
                });
        }

        function onWheel(e: WheelEvent): void {
            if (e.ctrlKey) return;
            const px = wheelPixels(e, scrollerEl);
            // Inner gate, BEFORE preventDefault: a nested scroll box under the pointer with room along
            // this notch gets the notch whole — no preventDefault, no stopPropagation, no route, no
            // canvas scroll. Its own scroll is the entire answer; the browser chains to the canvas
            // container by itself once it reaches its edge (see innerScrollerHasRoom).
            if (innerScrollerHasRoom(e.target, scrollerEl, surfaceEl, px.x, px.y)) return;
            // preventDefault must run synchronously — awaiting a verdict first would already have scrolled.
            e.preventDefault();
            e.stopPropagation();
            const startsBatch = pendingX === 0 && pendingY === 0;
            if (startsBatch) {
                const local = canvasLocalFrom(scrollerEl.querySelector('.veloxdev-wf-canvas'), e.clientX, e.clientY);
                localX = local ? local[0] : 0;
                localY = local ? local[1] : 0;
                modifiers = modifiersOf(e);
                targetId = hitTargetId(e.clientX, e.clientY);
            }
            if (!hasOptimistic) {
                optimisticBaseLeft = scrollerEl.scrollLeft;
                optimisticBaseTop = scrollerEl.scrollTop;
                hasOptimistic = true;
            }
            const state = surfaceStates[scrollerEl.id];
            if (state) applyLocalScrollPrediction(state, px.x, px.y);
            pendingX += px.x;
            pendingY += px.y;
            pump();
        }
        surfaceEl.addEventListener('wheel', onWheel, { passive: false });
        return {
            dispose: function (): void {
                surfaceEl.removeEventListener('wheel', onWheel);
            }
        };
    }

    // The inner gate. Walks from the wheel target up to (but not including) the surface's own scroll
    // container and answers whether the NEAREST scroll container it meets still has room along this
    // notch. A real user-scrollable box is marked by getComputedStyle().overflowY/X of auto|scroll —
    // `hidden` can only be scrolled by script and `visible` is not a container, so .wf-card-scroll
    // (overflow:visible) is correctly not one while .py-port-strip / .enum-fields are. Room is measured
    // in the browser's own sign (deltaY > 0 is downward) with a 1px epsilon for HiDPI sub-pixel offsets.
    // The nearest container decides on its own (it never chains past its edge — the six native adapters
    // read the same way), so once found we return for it and do not look for a second one. A direction
    // whose axis that container cannot scroll counts as no room, which sends the notch to the canvas.
    function innerScrollerHasRoom(target: EventTarget | null, scrollerEl: HTMLElement, surfaceEl: Element, dx: number, dy: number): boolean {
        if (dx === 0 && dy === 0) return false;
        let el = (target instanceof Element ? target : null) as HTMLElement | null;
        while (el && el !== scrollerEl && el !== surfaceEl && el !== document.body) {
            const style = getComputedStyle(el);
            const scrollableY = style.overflowY === 'auto' || style.overflowY === 'scroll';
            const scrollableX = style.overflowX === 'auto' || style.overflowX === 'scroll';
            if (scrollableY || scrollableX) {
                const roomY = dy === 0 ? null
                    : scrollableY && (dy > 0
                        ? el.scrollTop + el.clientHeight < el.scrollHeight - 1
                        : el.scrollTop > 0);
                const roomX = dx === 0 ? null
                    : scrollableX && (dx > 0
                        ? el.scrollLeft + el.clientWidth < el.scrollWidth - 1
                        : el.scrollLeft > 0);
                return (roomY === null || roomY) && (roomX === null || roomX);
            }
            el = el.parentElement;
        }
        return false;
    }

    // ════════════════════════════════════════════════════════════
    // MINIMAP — pointer packets only. Core owns mapping, navigation and the viewport block;
    // this module sends overlay-local pointer packets, writes SVG attributes C# pushes, and
    // never inverts or clamps minimap geometry itself.
    // ════════════════════════════════════════════════════════════
    function initMinimap(minimapEl: HTMLElement | null, scrollerId: string, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null {
        if (!minimapEl || !scrollerId) return null;
        const overlayEl = (minimapEl.closest('.veloxdev-wf-minimap') || minimapEl.parentElement || minimapEl) as HTMLElement;
        const scrollerEl = document.getElementById(scrollerId);

        // Register the viewport-block <rect> and index the node rects rendered by .NET so C# pushes
        // exact x/y/w/h attributes into live elements.
        minimapRects[scrollerId] = {
            rect: minimapEl.querySelector('.veloxdev-wf-minimap-viewport'),
            el: minimapEl,
            width: 0,
            height: 0,
            nodeRects: []
        };
        refreshMinimapNodes(scrollerId);

        // Standalone fallback: a minimap outside a surface has no SurfaceMetrics feed, so it still
        // reports its DOM-measured corner and scroll range. Inside a surface the surface reports facts.
        let lastArea: [number, number, number, number] | null = null;
        let lastMaxX: number | null = null;
        let lastMaxY: number | null = null;
        let areaFrame = 0;
        let areaDisposed = false;
        const pushArea = function (): void {
            areaFrame = 0;
            if (areaDisposed || !dotnetRef || surfaceStates[scrollerId]) return;
            if (scrollerEl) {
                const maxX = Math.max(0, scrollerEl.scrollWidth - scrollerEl.clientWidth);
                const maxY = Math.max(0, scrollerEl.scrollHeight - scrollerEl.clientHeight);
                if (maxX !== lastMaxX || maxY !== lastMaxY) {
                    lastMaxX = maxX;
                    lastMaxY = maxY;
                    try {
                        const pendingRange = dotnetRef.invokeMethodAsync('OnMinimapScrollRange', maxX, maxY);
                        if (pendingRange && typeof pendingRange.catch === 'function') pendingRange.catch(function () { });
                    } catch (_) { }
                }
            }
            const area = measureMinimapArea(scrollerId);
            if (!area) return;
            if (lastArea
                && Math.abs(lastArea[0] - area[0]) < 0.5
                && Math.abs(lastArea[1] - area[1]) < 0.5
                && Math.abs(lastArea[2] - area[2]) < 0.5
                && Math.abs(lastArea[3] - area[3]) < 0.5) {
                return;
            }
            lastArea = area;
            try {
                const pending = dotnetRef.invokeMethodAsync(
                    'OnMinimapAreaMeasured', area[0], area[1], area[2], area[3]);
                if (pending && typeof pending.catch === 'function') pending.catch(function () { });
            } catch (_) { }
        };
        const scheduleArea = function (): void {
            if (areaFrame) return;
            areaFrame = (typeof requestAnimationFrame === 'function')
                ? requestAnimationFrame(pushArea)
                : setTimeout(pushArea, 16);
        };
        if (scrollerEl) scrollerEl.addEventListener('scroll', scheduleArea, { passive: true });
        setTimeout(pushArea, 0);

        // Overlay-local coordinates: the full-surface overlay shares the surface's origin.
        const localOf = function (e: PointerEvent): [number, number] {
            const rect = overlayEl.getBoundingClientRect();
            return [e.clientX - rect.left, e.clientY - rect.top];
        };

        const sendMinimapInput = function (kind: number, local: [number, number], e: PointerEvent | null): Promise<boolean> {
            if (!dotnetRef) return Promise.resolve(false);
            const surfaceState = surfaceStates[scrollerId];
            const packet: PointerInputPacket = {
                kind: kind, localX: local[0], localY: local[1],
                clientX: e ? e.clientX : 0, clientY: e ? e.clientY : 0,
                button: e ? e.button : 0, clickCount: 1,
                modifiers: e ? modifiersOf(e) : 0,
                targetId: null, layer: 0,
                epoch: surfaceState ? surfaceState.epoch : 0,
                frameId: surfaceState ? surfaceState.frameId : 0,
                scrollX: scrollerEl ? scrollerEl.scrollLeft : 0,
                scrollY: scrollerEl ? scrollerEl.scrollTop : 0,
                viewportWidth: scrollerEl ? Math.max(1, scrollerEl.clientWidth) : 1,
                viewportHeight: scrollerEl ? Math.max(1, scrollerEl.clientHeight) : 1,
                fromMinimap: true
            };
            try {
                return dotnetRef.invokeMethodAsync<boolean>('OnMinimapPointerInput', packet)
                    .then(function (v) { return v === true; }, function () { return false; });
            } catch (_) {
                return Promise.resolve(false);
            }
        };

        let activePointer: number | null = null;
        let moveRaf = 0;
        let pendingLocal: [number, number] | null = null;
        let lastLocal: [number, number] = [0, 0];

        const releaseDomCapture = function (): void {
            const pointerId = activePointer;
            activePointer = null;
            if (pointerId !== null && pointerId >= 0) {
                try { minimapEl.releasePointerCapture(pointerId); } catch (_) { }
            }
        };

        const onPointerDown = function (e: PointerEvent): void {
            if (e.button !== 0 || activePointer !== null) return;
            e.preventDefault();
            e.stopPropagation();
            activePointer = e.pointerId;
            try { minimapEl.setPointerCapture(e.pointerId); } catch (_) { }
            const local = localOf(e);
            lastLocal = local;
            const pointerId = e.pointerId;
            void sendMinimapInput(PointerKind.Pressed, local, e).then(function (started) {
                if (!started && activePointer === pointerId) releaseDomCapture();
            });
        };

        const onPointerMove = function (e: PointerEvent): void {
            if (activePointer === null || e.pointerId !== activePointer) return;
            e.preventDefault();
            e.stopPropagation();
            pendingLocal = localOf(e);
            lastLocal = pendingLocal;
            if (moveRaf) return;
            moveRaf = requestAnimationFrame(function () {
                moveRaf = 0;
                if (activePointer === null || !pendingLocal) return;
                const local = pendingLocal;
                pendingLocal = null;
                void sendMinimapInput(PointerKind.Moved, local, null);
            });
        };

        const finishPointer = function (e: PointerEvent | null, sendRelease: boolean): void {
            if (moveRaf) { cancelAnimationFrame(moveRaf); moveRaf = 0; }
            pendingLocal = null;
            const local = e ? localOf(e) : lastLocal;
            lastLocal = local;
            releaseDomCapture();
            if (sendRelease) {
                void sendMinimapInput(PointerKind.Released, local, e);
            } else {
                void sendMinimapInput(PointerKind.CaptureLost, local, null);
            }
        };

        const onPointerUp = function (e: PointerEvent): void {
            if (activePointer === null || e.pointerId !== activePointer) return;
            e.preventDefault();
            e.stopPropagation();
            finishPointer(e, true);
        };

        const onPointerCancel = function (e: PointerEvent): void {
            if (activePointer === null || e.pointerId !== activePointer) return;
            finishPointer(e, false);
        };

        const onLostCapture = function (e: PointerEvent): void {
            if (activePointer === null) return;
            if (e.pointerId !== undefined && e.pointerId !== activePointer) return;
            finishPointer(null, false);
        };

        const onContextMenu = function (e: Event): void {
            e.preventDefault();
            e.stopPropagation();
        };

        minimapEl.addEventListener('pointerdown', onPointerDown);
        minimapEl.addEventListener('pointermove', onPointerMove);
        minimapEl.addEventListener('pointerup', onPointerUp);
        minimapEl.addEventListener('pointercancel', onPointerCancel);
        minimapEl.addEventListener('lostpointercapture', onLostCapture);
        minimapEl.addEventListener('contextmenu', onContextMenu);

        let resizeObserver: ResizeObserver | null = null;
        if (scrollerEl && typeof ResizeObserver !== 'undefined') {
            resizeObserver = new ResizeObserver(function () { scheduleArea(); });
            resizeObserver.observe(scrollerEl);
        }

        return {
            dispose: function (): void {
                areaDisposed = true;
                releaseDomCapture();
                if (moveRaf) { cancelAnimationFrame(moveRaf); moveRaf = 0; }
                minimapEl.removeEventListener('pointerdown', onPointerDown);
                minimapEl.removeEventListener('pointermove', onPointerMove);
                minimapEl.removeEventListener('pointerup', onPointerUp);
                minimapEl.removeEventListener('pointercancel', onPointerCancel);
                minimapEl.removeEventListener('lostpointercapture', onLostCapture);
                minimapEl.removeEventListener('contextmenu', onContextMenu);
                if (scrollerEl) scrollerEl.removeEventListener('scroll', scheduleArea);
                if (areaFrame) {
                    if (typeof cancelAnimationFrame === 'function') cancelAnimationFrame(areaFrame);
                    areaFrame = 0;
                }
                if (resizeObserver) resizeObserver.disconnect();
                if (minimapRects[scrollerId]) delete minimapRects[scrollerId];
            }
        };
    }

    // ════════════════════════════════════════════════════════════
    // GESTURE VERDICT — before a built-in gesture (pan, node drag, slot
    // connection, zoom) acts, .NET routes the press and answers whether
    // a subscriber refused it (WorkflowEventHandle.PreventDefault). The
    // cross-boundary round trip is the price of that contract here: the
    // gesture does not start at all when it is refused.
    // ════════════════════════════════════════════════════════════
    // Client (viewport) point → a surface's canvas-local space. Same formula as toCanvasLocal, but
    // keyed by the canvas element the gesture already holds (a node/slot drag has no scroller id).
    function canvasLocalFrom(canvasEl: Element | null, clientX: number, clientY: number): [number, number] | null {
        if (!canvasEl) return null;
        const rect = canvasEl.getBoundingClientRect();
        const contentEl = canvasEl.querySelector('.veloxdev-wf-canvas-content') as HTMLElement | null;
        return [
            clientX - rect.left - (contentEl ? contentEl.offsetLeft : 0),
            clientY - rect.top - (contentEl ? contentEl.offsetTop : 0)
        ];
    }

    // Which workflow component is under the point: walk the hit element's visual ancestors (itself
    // first) for the id the node/slot wrappers stamp and the layer they carry. Null means empty canvas
    // or a link — that side is left to the shared curve hit test in .NET.
    function hitTargetOf(clientX: number, clientY: number): HitTarget {
        let el = document.elementFromPoint(clientX, clientY);
        let id: string | null = null;
        let layer = 0;
        let hasLayer = false;
        while (el && el !== document.body) {
            if (el.getAttribute) {
                if (!hasLayer) {
                    const layerAttr = el.getAttribute('data-veloxdev-layer');
                    if (layerAttr !== null) {
                        const parsed = parseInt(layerAttr, 10);
                        if (isFinite(parsed)) { layer = parsed; hasLayer = true; }
                    }
                }
                if (!id) {
                    const found = el.getAttribute('data-veloxdev-node-id')
                        || el.getAttribute('data-veloxdev-slot-id');
                    if (found) id = found;
                }
            }
            el = el.parentElement;
        }
        return { id, layer };
    }

    function hitTargetId(clientX: number, clientY: number): string | null {
        return hitTargetOf(clientX, clientY).id;
    }

    function isMinimapSource(target: EventTarget | null): boolean {
        return target instanceof Element && !!target.closest('.veloxdev-wf-minimap');
    }

    // One DOM query for the Blazor context-menu route: canvas-local position plus node/slot id + layer.
    function resolvePointerHit(scrollerId: string, clientX: number, clientY: number): PointerHitResult | null {
        const el = document.getElementById(scrollerId);
        if (!el) return null;
        const canvasEl = el.querySelector('.veloxdev-wf-canvas');
        const local = canvasLocalFrom(canvasEl, clientX, clientY);
        if (!local) return null;
        const hit = hitTargetOf(clientX, clientY);
        return { localX: local[0], localY: local[1], targetId: hit.id, layer: hit.layer };
    }

    // ── Pointer packets & DOM facts ─────────────────────────────────────────
    // The browser computes local coordinates + DOM hit once and sends one typed packet; C# routes it
    // without calling back for toCanvasLocal. Surface gestures suppress hover moves while they own
    // pointer capture and send CaptureGained/CaptureLost around the capture.
    function buildPointerPacket(
        state: SurfaceState, kind: number, localX: number, localY: number,
        clientX: number, clientY: number, button: number, clickCount: number,
        modifiers: number, targetId: string | null, layer: number, fromMinimap: boolean): PointerInputPacket {
        const el = state.scrollerEl;
        return {
            kind: kind, localX: localX, localY: localY, clientX: clientX, clientY: clientY,
            button: button, clickCount: clickCount, modifiers: modifiers,
            targetId: targetId, layer: layer,
            epoch: state.epoch, frameId: state.frameId,
            scrollX: el.scrollLeft, scrollY: el.scrollTop,
            viewportWidth: Math.max(1, el.clientWidth), viewportHeight: Math.max(1, el.clientHeight),
            fromMinimap: fromMinimap
        };
    }

    function sendPointerPacket(state: SurfaceState, packet: PointerInputPacket): void {
        if (!state.dotnetRef || state.disposed) return;
        try {
            const pending = state.dotnetRef.invokeMethodAsync('OnPointerInput', packet);
            if (pending && typeof pending.catch === 'function') pending.catch(function () { });
        } catch (_) { }
    }

    function beginSurfaceCapture(el: Element | null, targetId: string | null): void {
        if (!el) return;
        const sid = scrollerIdOf(el);
        const state = sid ? surfaceStates[sid] : undefined;
        if (!state || state.disposed) return;
        state.captureDepth++;
        if (state.captureDepth === 1) {
            state.captureTargetId = targetId;
            sendPointerPacket(state, buildPointerPacket(
                state, PointerKind.CaptureGained, state.lastLocalX, state.lastLocalY,
                0, 0, -1, 0, 0, targetId, 0, false));
        }
    }

    function endSurfaceCapture(el: Element | null): void {
        if (!el) return;
        const sid = scrollerIdOf(el);
        const state = sid ? surfaceStates[sid] : undefined;
        if (!state || state.disposed || state.captureDepth <= 0) return;
        state.captureDepth--;
        if (state.captureDepth === 0) {
            const targetId = state.captureTargetId;
            state.captureTargetId = null;
            state.lastHitId = null;
            state.lastHitLayer = 0;
            sendPointerPacket(state, buildPointerPacket(
                state, PointerKind.CaptureLost, state.lastLocalX, state.lastLocalY,
                0, 0, -1, 0, 0, targetId, 0, false));
        }
    }

    function measureSurfaceFacts(state: SurfaceState): SurfaceFacts {
        const el = state.scrollerEl;
        const surfaceWidth = Math.max(0, el.offsetWidth);
        const surfaceHeight = Math.max(0, el.offsetHeight);
        let rulerBand = 0;
        if (state.rulerRoot) {
            const attr = parseFloat(state.rulerRoot.getAttribute('data-veloxdev-ruler-thickness') as string);
            if (isFinite(attr) && attr >= 0) {
                rulerBand = attr;
            } else {
                const band = state.rulerRoot.querySelector('.veloxdev-wf-ruler-top');
                if (band) rulerBand = Math.max(0, band.getBoundingClientRect().height);
            }
        }
        return {
            surfaceWidth: surfaceWidth,
            surfaceHeight: surfaceHeight,
            verticalScrollBar: Math.max(0, el.offsetWidth - el.clientWidth),
            horizontalScrollBar: Math.max(0, el.offsetHeight - el.clientHeight),
            rulerBand: rulerBand
        };
    }

    function sameSurfaceFacts(a: SurfaceFacts, b: SurfaceFacts): boolean {
        return Math.abs(a.surfaceWidth - b.surfaceWidth) < 0.5
            && Math.abs(a.surfaceHeight - b.surfaceHeight) < 0.5
            && Math.abs(a.verticalScrollBar - b.verticalScrollBar) < 0.5
            && Math.abs(a.horizontalScrollBar - b.horizontalScrollBar) < 0.5
            && Math.abs(a.rulerBand - b.rulerBand) < 0.5;
    }

    // Reports DOM facts only when they change; SurfaceMetrics arithmetic stays in C#.
    function reportSurfaceFacts(state: SurfaceState): void {
        if (!state.dotnetRef || state.disposed || state.deferFacts) return;
        const facts = measureSurfaceFacts(state);
        if (state.facts && sameSurfaceFacts(state.facts, facts)) return;
        state.facts = facts;
        try {
            const pending = state.dotnetRef.invokeMethodAsync('OnSurfaceMetricsMeasured',
                facts.surfaceWidth, facts.surfaceHeight,
                facts.verticalScrollBar, facts.horizontalScrollBar, facts.rulerBand);
            if (pending && typeof pending.catch === 'function') pending.catch(function () { });
        } catch (_) { }
    }

    // The browser's modifier flags map onto WfInput.InputModifiers one for one: Alt=1 Ctrl=2 Shift=4 Meta=8.
    function modifiersOf(e: MouseEvent | WheelEvent): number {
        return (e.altKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.shiftKey ? 4 : 0) | (e.metaKey ? 8 : 0);
    }

    // Asks .NET whether a subscriber refused this press before a gesture starts (the contract: a
    // PreventDefault on the route keeps the framework's own hand from executing). Returns Promise<bool>.
    // A failed round trip counts as "not refused" — the verdict gates the gesture, it must not wedge it.
    function requestPressVerdict(dotnetRef: VeloxDotNetRef | null, canvasEl: Element | null, e: MouseEvent): Promise<boolean> {
        if (!dotnetRef) return Promise.resolve(false);
        const local = canvasLocalFrom(canvasEl, e.clientX, e.clientY);
        if (!local) return Promise.resolve(false);
        return dotnetRef.invokeMethodAsync<boolean>('RequestPressVerdict',
                local[0], local[1], e.button, modifiersOf(e), hitTargetId(e.clientX, e.clientY))
            .then(function (v) { return v === true; }, function () { return false; });
    }

    // Starts a gesture only once the verdict says it may. If the button was released while the verdict
    // was in flight the start is dropped — otherwise a pan/drag would be left with no button holding it.
    function pressWhenAllowed(dotnetRef: VeloxDotNetRef | null, canvasEl: Element | null, e: MouseEvent, start: () => void): void {
        let released = false;
        const onEarlyUp = function () { released = true; };
        document.addEventListener('mouseup', onEarlyUp, { once: true });
        requestPressVerdict(dotnetRef, canvasEl, e).then(function (prevented) {
            document.removeEventListener('mouseup', onEarlyUp);
            if (prevented || released) return;
            start();
        });
    }

    return {
        getCanvasTranslate,
        toCanvasLocal,
        resolvePointerHit,
        initSurface,
        getViewportSize,
        scrollToRatio,
        scrollToPosition,
        measureMinimapArea,
        setNodePosition,
        setNodeSize,
        setMinimapViewportRect,
        refreshMinimapNodes,
        setMinimapNodeRect,
        applyMinimapNodeRects,
        scrollByDelta,
        scrollSurfaceBy,
        applySurfaceFrame,
        initNodeDrag,
        initSlotConnection,
        initSlotLayout,
        initMinimap,
        initWheelZoom,
        initWheelScroll
    };
})();

// Named exports so Blazor components can call these via the imported module
// namespace (module.InvokeAsync("initNodeDrag", ...)).
export const getCanvasTranslate = window.veloxdevWorkflow.getCanvasTranslate;
export const toCanvasLocal = window.veloxdevWorkflow.toCanvasLocal;
export const resolvePointerHit = window.veloxdevWorkflow.resolvePointerHit;
export const initSurface = window.veloxdevWorkflow.initSurface;
export const getViewportSize = window.veloxdevWorkflow.getViewportSize;
export const scrollToRatio = window.veloxdevWorkflow.scrollToRatio;
export const scrollToPosition = window.veloxdevWorkflow.scrollToPosition;
export const measureMinimapArea = window.veloxdevWorkflow.measureMinimapArea;
export const setNodePosition = window.veloxdevWorkflow.setNodePosition;
export const setNodeSize = window.veloxdevWorkflow.setNodeSize;
export const setMinimapViewportRect = window.veloxdevWorkflow.setMinimapViewportRect;
export const refreshMinimapNodes = window.veloxdevWorkflow.refreshMinimapNodes;
export const setMinimapNodeRect = window.veloxdevWorkflow.setMinimapNodeRect;
export const applyMinimapNodeRects = window.veloxdevWorkflow.applyMinimapNodeRects;
export const scrollByDelta = window.veloxdevWorkflow.scrollByDelta;
export const scrollSurfaceBy = window.veloxdevWorkflow.scrollSurfaceBy;
export const applySurfaceFrame = window.veloxdevWorkflow.applySurfaceFrame;
export const initNodeDrag = window.veloxdevWorkflow.initNodeDrag;
export const initSlotConnection = window.veloxdevWorkflow.initSlotConnection;
export const initSlotLayout = window.veloxdevWorkflow.initSlotLayout;
export const initMinimap = window.veloxdevWorkflow.initMinimap;
export const initWheelZoom = window.veloxdevWorkflow.initWheelZoom;
export const initWheelScroll = window.veloxdevWorkflow.initWheelScroll;
