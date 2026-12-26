// Typed bridge between the TypeScript SDK and VeloxDev.Core.WebAssembly's runtime; also owns the shared
// requestAnimationFrame scheduler that both C# frame waits and TS frame callbacks use.

export interface VeloxDotNetRef {
    invokeMethodAsync<T = unknown>(method: string, ...args: unknown[]): Promise<T>;
}

export interface WebAssemblyTransport {
    invoke<T = unknown>(command: string, payload?: unknown): Promise<T>;
}

export interface BridgeErrorBody {
    error: string;
    message?: string;
    detail?: string;
}

export class WebAssemblyBridgeError extends Error {
    constructor(readonly code: string, message: string, readonly detail?: string) {
        super(message);
        this.name = 'WebAssemblyBridgeError';
    }
}

let activeBridge: VeloxDotNetRef | null = null;
let pageHidden = false;
let visibilityBound = false;
const eventHandlers = new Map<string, Set<(payload: unknown) => void>>();

function ignoreResult(): void { }

function onVisibilityChange(): void {
    pageHidden = typeof document !== 'undefined' && document.visibilityState === 'hidden';
    const bridge = activeBridge;
    if (bridge) {
        bridge.invokeMethodAsync('OnVisibilityChanged', pageHidden).catch(ignoreResult);
    }
}

/** Entry point called by C# after importing this module; returns the initial hidden state. */
export function attachCore(dotNetRef: VeloxDotNetRef | null): boolean {
    activeBridge = dotNetRef;
    if (!visibilityBound && typeof document !== 'undefined') {
        document.addEventListener('visibilitychange', onVisibilityChange);
        visibilityBound = true;
        pageHidden = document.visibilityState === 'hidden';
    }
    return pageHidden;
}

/** Describes the functions a genuine JS host (for example a JSExport WASM host) must expose to the SDK. */
export interface ExternalHostBridge {
    /** Invokes one command and returns the JSON result string. */
    invoke(command: string, payloadJson: string): string | Promise<string>;
    /** Receives the current frame timestamp in milliseconds. */
    onBrowserFrame(timestampMs: number): void;
    /** Receives page visibility changes when the host subscribes to them. */
    onVisibilityChanged?(hidden: boolean): void;
}

/**
 * Attaches the SDK to an external host (such as a C# WASM JSExport module): routes the SDK transport and
 * browser frame callbacks through the supplied host functions and starts a requestAnimationFrame loop.
 */
export function attachExternalHost(host: ExternalHostBridge): WebAssemblyClient {
    const ref: VeloxDotNetRef = {
        async invokeMethodAsync<T>(method: string, ...args: unknown[]): Promise<T> {
            if (method === 'Invoke') {
                return (await host.invoke(String(args[0] ?? ''), String(args[1] ?? 'null'))) as unknown as T;
            }
            if (method === 'OnBrowserFrame') {
                host.onBrowserFrame(Number(args[0] ?? 0));
            } else if (method === 'OnVisibilityChanged') {
                host.onVisibilityChanged?.(Boolean(args[0]));
            }
            return undefined as unknown as T;
        }
    };
    attachCore(ref);
    if (typeof requestAnimationFrame === 'function') {
        const loop = (timestampMs: number): void => {
            void ref.invokeMethodAsync('OnBrowserFrame', timestampMs);
            requestAnimationFrame(loop);
        };
        requestAnimationFrame(loop);
    }
    return WebAssemblyClient.attach(new DotNetTransport());
}

/** Entry point called by C# WebAssemblyRuntime.DispatchEvent. */
export function dispatchToTs(eventName: string, payloadJson: string): void {
    const set = eventHandlers.get(eventName);
    if (!set || set.size === 0) return;
    let payload: unknown = null;
    if (payloadJson) {
        try { payload = JSON.parse(payloadJson); } catch { payload = payloadJson; }
    }
    for (const handler of Array.from(set)) {
        try { handler(payload); } catch { /* listener faults stay local */ }
    }
}

export class DotNetTransport implements WebAssemblyTransport {
    async invoke<T = unknown>(command: string, payload?: unknown): Promise<T> {
        const bridge = activeBridge;
        if (!bridge) throw new WebAssemblyBridgeError('bridge.detached', 'No WebAssembly runtime is attached.');
        const json = await bridge.invokeMethodAsync<string>('Invoke', command, JSON.stringify(payload ?? null));
        const parsed = typeof json === 'string' && json.length > 0 ? JSON.parse(json) : json;
        if (parsed && typeof parsed === 'object' && 'error' in parsed) {
            const error = parsed as BridgeErrorBody;
            throw new WebAssemblyBridgeError(error.error, error.message ?? error.error, error.detail);
        }
        return parsed as T;
    }
}

/** Local transport for tests and offline TS hosts: commands are answered by registered handlers. */
export class InMemoryTransport implements WebAssemblyTransport {
    private readonly handlers = new Map<string, (payload: unknown) => unknown>();

    register(command: string, handler: (payload: unknown) => unknown): this {
        this.handlers.set(command, handler);
        return this;
    }

    async invoke<T = unknown>(command: string, payload?: unknown): Promise<T> {
        const handler = this.handlers.get(command);
        if (!handler) throw new WebAssemblyBridgeError('command.unknown', `Unknown command '${command}'.`);
        return handler(payload) as T;
    }
}

// ── Protocol types (camelCase mirrors C# DTOs) ──────────────────────────────────────────────────────────────

export interface WorkflowNodeGeometry {
    id: string;
    left: number;
    top: number;
    width: number;
    height: number;
    designWidth: number;
    cardScale: number;
}

export interface WorkflowLinkGeometry {
    linkId: string;
    x0: number; y0: number; x1: number; y1: number;
    x2: number; y2: number; x3: number; y3: number;
    cubicPath: string;
    polylinePath: string;
}

export interface WorkflowNodeDragFrame {
    sessionId: number;
    nodeId: string;
    accepted: boolean;
    active: boolean;
}

export interface WorkflowSurfaceFrame {
    frameId: number;
    epoch: number;
    layoutX: number;
    layoutY: number;
    contentWidth: number;
    contentHeight: number;
    translateX: number;
    translateY: number;
    extentWidth: number;
    extentHeight: number;
    scrollX: number | null;
    scrollY: number | null;
    viewportWidth: number;
    viewportHeight: number;
    rulerReserve: number;
    scale: number;
    nodes: WorkflowNodeGeometry[] | null;
    links: WorkflowLinkGeometry[] | null;
    drag: WorkflowNodeDragFrame | null;
}

export interface WebLayoutState {
    originWidth: number;
    originHeight: number;
    positiveX: number;
    positiveY: number;
    negativeX: number;
    negativeY: number;
    scaleX: number;
    scaleY: number;
    viewportOffsetX: number;
    viewportOffsetY: number;
    zoomCenter: number;
    collapsePivotX: number;
    collapsePivotY: number;
    collapsePivotLayer: number;
}

export interface WebSlotAnchor {
    id: string;
    anchorX: number;
    anchorY: number;
    layer: number;
    measuredScale: number;
}

export interface WebSurfaceSyncResult {
    contentWidth: number;
    contentHeight: number;
    actualWidth: number;
    actualHeight: number;
    actualOffsetX: number;
    actualOffsetY: number;
    negativeX: number;
    negativeY: number;
    positiveX: number;
    positiveY: number;
    scaleX: number;
    scaleY: number;
}

export interface WebSurfaceOperationResult {
    changed: boolean;
    scrollX: number;
    scrollY: number;
    scaleX: number;
    scaleY: number;
    contentWidth: number;
    contentHeight: number;
    layout: WebLayoutState | null;
    slotAnchors: WebSlotAnchor[] | null;
    frame: WorkflowSurfaceFrame | null;
}

export interface SurfaceMetrics {
    surfaceWidth: number;
    surfaceHeight: number;
    verticalScrollBar: number;
    horizontalScrollBar: number;
    rulerBand: number;
}

export interface SurfaceViewport {
    scrollLeft: number;
    scrollTop: number;
    viewportWidth: number;
    viewportHeight: number;
    contentOffsetX: number;
    contentOffsetY: number;
}

export interface PointerInputPacket {
    kind: number;
    localX: number;
    localY: number;
    clientX: number;
    clientY: number;
    button: number;
    clickCount: number;
    modifiers: number;
    targetId: string | null;
    layer: number;
    epoch: number;
    frameId: number;
    scrollX: number;
    scrollY: number;
    viewportWidth: number;
    viewportHeight: number;
    fromMinimap: boolean;
}

export interface SlotMeasurementEntry {
    slotId: string;
    localX: number;
    localY: number;
    isMeasured: boolean;
    isVisible: boolean;
}

export interface SlotMeasurementBatch {
    epoch: number;
    frameId: number;
    requestId: number;
    nodeId: string | null;
    expectedSlotCount: number;
    hostWidth: number;
    hostHeight: number;
    slots: SlotMeasurementEntry[];
}

export interface WorkflowWheelScrollResult {
    prevented: boolean;
    frame: WorkflowSurfaceFrame | null;
}

export interface WebArrangeRequest {
    nodeId?: string | null;
    traversal?: 'Downstream' | 'Upstream' | 'Both' | string;
    pinStartNode?: boolean;
    maxDepth?: number;
    columnGap?: number;
    rowGap?: number;
    positionTolerance?: number;
    maxSweeps?: number;
    tileSize?: number;
    parallelThreshold?: number;
    measureCost?: boolean;
    dryRun?: boolean;
    pinnedIds?: string[];
}

export interface WebLayoutPlacement {
    nodeId: string;
    x: number;
    y: number;
    layer: number;
    moved: boolean;
    pinned: boolean;
}

export interface WebArrangeResult {
    dryRun: boolean;
    movedCount: number;
    placements: WebLayoutPlacement[];
    costMeasured: boolean;
    crossings: number;
    crossingsApproximate: boolean;
    overlaps: number;
    overlapArea: number;
    displacement: number;
    diagnostics: string[];
}

export interface WebHitTestSlotResult {
    slotId: string | null;
    nodeId: string | null;
}

export interface WebHitTestLinkResult {
    linkId: string | null;
}

export interface WebMinimapRequest {
    width?: number;
    height?: number;
    padding?: number;
    minSize?: number;
    minimumThumbSize?: number;
    availableRight?: number;
    availableTop?: number;
    availableBottom?: number;
    margin?: number;
    scrollX?: number;
    scrollY?: number;
    viewportWidth?: number;
    viewportHeight?: number;
    x?: number;
    y?: number;
}

export interface WebMinimapNode {
    id: string;
    x: number;
    y: number;
    width: number;
    height: number;
    mappedX: number;
    mappedY: number;
    mappedWidth: number;
    mappedHeight: number;
}

export interface WebMinimapResult {
    minimapX: number;
    minimapY: number;
    minimapWidth: number;
    minimapHeight: number;
    contentLeft: number;
    contentTop: number;
    contentWidth: number;
    contentHeight: number;
    originX: number;
    originY: number;
    scale: number;
    viewportX: number;
    viewportY: number;
    viewportWidth: number;
    viewportHeight: number;
    mappedViewportX: number;
    mappedViewportY: number;
    mappedViewportWidth: number;
    mappedViewportHeight: number;
    hasSelectionFrame: boolean;
    selectionX: number;
    selectionY: number;
    selectionWidth: number;
    selectionHeight: number;
    mappedSelectionX: number;
    mappedSelectionY: number;
    mappedSelectionWidth: number;
    mappedSelectionHeight: number;
    nodes: WebMinimapNode[];
    localX: number | null;
    localY: number | null;
    scrollX: number | null;
    scrollY: number | null;
}

export interface WebConnectionCheckResult {
    valid: boolean;
    reason: number;
    reasonName: string;
    message: string | null;
}

export interface WebGroupBoundsRequest {
    nodeIds?: string[] | null;
    margin?: number;
}

export interface WebGroupBoundsResult {
    count: number;
    x: number;
    y: number;
    width: number;
    height: number;
}

export interface WebForkPlanRequest {
    nodeIds?: string[] | null;
    source?: WebViewportRect | null;
    offsetX?: number;
    offsetY?: number;
    margin?: number;
}

export interface WebForkPlanResult {
    nodeIds: string[];
    linkIds: string[];
    x: number;
    y: number;
    width: number;
    height: number;
    offsetX: number;
    offsetY: number;
}

export interface WebSelectionState {
    revision: number;
    nodeIds: string[];
    boundsX: number;
    boundsY: number;
    boundsWidth: number;
    boundsHeight: number;
}

export interface WebEscapeResult {
    action: number;
    selection: WebSelectionState;
}

export interface WebViewportRect {
    x: number;
    y: number;
    width: number;
    height: number;
}

export interface WebSurfaceOverflowResult {
    changed: boolean;
    expanded: boolean;
    scrollX: number;
    scrollY: number;
    expandedX: number;
    expandedY: number;
    contentWidth: number;
    contentHeight: number;
    layout: WebLayoutState | null;
    frame: WorkflowSurfaceFrame | null;
}

// ── Typed client ───────────────────────────────────────────────────────────────────────────────────────────

export class WebAssemblyClient {
    private constructor(readonly transport: WebAssemblyTransport) { }

    static attach(transport: WebAssemblyTransport | null = null): WebAssemblyClient {
        return new WebAssemblyClient(transport ?? new DotNetTransport());
    }

    call<T = unknown>(command: string, payload?: unknown): Promise<T> {
        return this.transport.invoke<T>(command, payload);
    }

    on(eventName: string, handler: (payload: unknown) => void): () => void {
        let set = eventHandlers.get(eventName);
        if (!set) {
            set = new Set();
            eventHandlers.set(eventName, set);
        }
        set.add(handler);
        return () => { set?.delete(handler); };
    }

    async info(): Promise<{ name: string; version: string; events: boolean }> {
        return this.call('runtime.info');
    }

    async syncSurface(sessionId: string, payload: unknown): Promise<WebSurfaceSyncResult> {
        return this.call('surface.sync', { sessionId, ...(payload as object) });
    }

    async requestFrame(request: Record<string, unknown>): Promise<WorkflowSurfaceFrame> {
        return this.call('surface.frame', request);
    }

    async zoom(request: Record<string, unknown>): Promise<WebSurfaceOperationResult> {
        return this.call('surface.zoom', request);
    }

    async wheelScroll(request: Record<string, unknown>): Promise<WebSurfaceOperationResult> {
        return this.call('surface.scroll', request);
    }

    async pan(request: Record<string, unknown>): Promise<WebSurfaceOperationResult> {
        return this.call('surface.pan', request);
    }

    async center(request: Record<string, unknown>): Promise<WebSurfaceOperationResult> {
        return this.call('surface.center', request);
    }

    async arrange(request: WebArrangeRequest & { sessionId?: string } = {}): Promise<WebArrangeResult> {
        return this.call('surface.arrange', request);
    }

    async hitTestSlot(sessionId: string, x: number, y: number, radius?: number): Promise<WebHitTestSlotResult> {
        return this.call('surface.hitTestSlot', { sessionId, x, y, radius });
    }

    async hitTestLink(sessionId: string, x: number, y: number, radius?: number): Promise<WebHitTestLinkResult> {
        return this.call('surface.hitTestLink', { sessionId, x, y, radius });
    }

    async minimap(sessionId: string, request: WebMinimapRequest = {}): Promise<WebMinimapResult> {
        return this.call('surface.minimap', { sessionId, ...request });
    }

    async connectionCheck(sessionId: string, senderId: string, receiverId: string): Promise<WebConnectionCheckResult> {
        return this.call('workflow.connectionCheck', { sessionId, senderId, receiverId });
    }

    async groupBounds(sessionId: string, request: WebGroupBoundsRequest = {}): Promise<WebGroupBoundsResult> {
        return this.call('workflow.groupBounds', { sessionId, ...request });
    }

    async forkPlan(sessionId: string, request: WebForkPlanRequest = {}): Promise<WebForkPlanResult> {
        return this.call('workflow.forkPlan', { sessionId, ...request });
    }

    async overflow(request: {
        sessionId?: string;
        expected: WebViewportRect;
        actions?: number;
        context?: unknown;
        scrollX?: number;
        scrollY?: number;
        viewportWidth?: number;
        viewportHeight?: number;
        rulerReserve?: number;
        frameId?: number;
        epoch?: number;
    }): Promise<WebSurfaceOverflowResult> {
        return this.call('surface.overflow', request);
    }

    async selectionState(sessionId: string): Promise<WebSelectionState> {
        return this.call('selection.state', { sessionId });
    }

    async selectionSet(sessionId: string, nodeIds: string[]): Promise<WebSelectionState> {
        return this.call('selection.set', { sessionId, nodeIds });
    }

    async selectionAdd(sessionId: string, nodeIds: string[]): Promise<WebSelectionState> {
        return this.call('selection.add', { sessionId, nodeIds });
    }

    async selectionRemove(sessionId: string, nodeIds: string[]): Promise<WebSelectionState> {
        return this.call('selection.remove', { sessionId, nodeIds });
    }

    async selectionClear(sessionId: string): Promise<WebSelectionState> {
        return this.call('selection.clear', { sessionId });
    }

    async escape(sessionId: string): Promise<WebEscapeResult> {
        return this.call('input.escape', { sessionId });
    }

    async resetOverflowDrive(sessionId: string): Promise<{ reset: boolean }> {
        return this.call('input.overflow.reset', { sessionId });
    }

    async clearOverflowRequest(sessionId: string): Promise<{ cleared: boolean }> {
        return this.call('input.overflow.clear', { sessionId });
    }

    async updateOverflowExpected(sessionId: string, expected: WebViewportRect): Promise<{ updated: boolean }> {
        return this.call('input.overflow.expect', { sessionId, expected });
    }

    async disposeSurface(sessionId: string): Promise<void> {
        await this.call('surface.dispose', { sessionId });
    }
}

// ── Shared requestAnimationFrame scheduler + C# frame loop ─────────────────────────────────────────────────

type FrameCallback = (timestampMs: number) => void;

const callbacks: Array<FrameCallback | null> = [];
let callbackCount = 0;
let nextCallbackId = 1;
let rafId = 0;
let loopRunning = false;
let csharpFrameRequested = false;
let lastTimestamp = 0;

function hasWork(): boolean {
    return callbackCount > 0 || csharpFrameRequested;
}

function requestTick(): void {
    if (loopRunning || typeof requestAnimationFrame !== 'function') return;
    loopRunning = true;
    rafId = requestAnimationFrame(tick);
}

function tick(timestamp: number): void {
    loopRunning = false;
    rafId = 0;
    lastTimestamp = timestamp;
    if (csharpFrameRequested && activeBridge) {
        activeBridge.invokeMethodAsync('OnBrowserFrame', timestamp).catch(ignoreResult);
    }
    for (let i = 0; i < callbacks.length; i++) {
        const callback = callbacks[i];
        if (callback) {
            callbacks[i] = null;
            callbackCount--;
            try { callback(timestamp); } catch { /* a callback fault must not stop the loop */ }
        }
    }
    if (hasWork()) requestTick();
}

/** Schedules a one-shot frame callback; returns an id for cancelFrame. */
export function scheduleFrame(callback: FrameCallback): number {
    const id = nextCallbackId++;
    callbacks[id] = callback;
    callbackCount++;
    requestTick();
    return id;
}

export function cancelFrame(id: number): void {
    if (id <= 0) return;
    if (callbacks[id]) {
        callbacks[id] = null;
        callbackCount--;
    }
}

export function nextFrame(callback: FrameCallback): Promise<number> {
    return new Promise(resolve => resolve(scheduleFrame(callback)));
}

/** C# BrowserFrameDriver.SyncLoop entry: starts/stops the shared rAF loop for the C# clock. */
export function startFrameLoop(): void {
    csharpFrameRequested = true;
    requestTick();
}

export function stopFrameLoop(): void {
    csharpFrameRequested = false;
    if (!hasWork() && loopRunning) {
        if (typeof cancelAnimationFrame === 'function') cancelAnimationFrame(rafId);
        rafId = 0;
        loopRunning = false;
    }
}

export function lastFrameTimestamp(): number {
    return lastTimestamp;
}
