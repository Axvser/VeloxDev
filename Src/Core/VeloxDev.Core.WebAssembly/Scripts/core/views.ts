// View-side base classes: component lifecycle hooks, polymorphic template registry and the DOM-neutral
// surface host base that talks to the C# surface backend. No templates, CSS or concrete interactions live here.

import { VeloxDisposable } from './events.js';
import { Anchor, CanvasLayout, Offset, Scale, Size, Viewport } from './geometry.js';
import {
    scheduleFrame, cancelFrame,
    WebAssemblyClient,
    WebArrangeRequest,
    WebArrangeResult,
    WorkflowSurfaceFrame,
    WorkflowNodeGeometry,
    WorkflowLinkGeometry,
    WebSurfaceOperationResult,
    WebSelectionState,
    WebEscapeResult,
    WebViewportRect,
    WebSurfaceOverflowResult,
    WebHitTestSlotResult,
    WebHitTestLinkResult,
    WebMinimapRequest,
    WebMinimapResult,
    WebConnectionCheckResult,
    WebGroupBoundsRequest,
    WebGroupBoundsResult,
    WebForkPlanRequest,
    WebForkPlanResult,
    SurfaceMetrics,
    PointerInputPacket,
    SlotMeasurementBatch,
    SlotMeasurementEntry,
} from './bridge.js';
import {
    NodeComponent, SlotComponent, TreeComponent, WorkflowLink, WorkflowComponent,
} from './workflow.js';

export type MaybePromise<T> = T | Promise<T>;

/**
 * Component base for TS views. Lifecycle order:
 * initialize -> onInitialized -> setParameters -> onParametersSet -> render -> onAfterRender -> requestRender...
 * dispose -> onBeforeDispose -> onDispose.
 */
export abstract class ViewComponent implements VeloxDisposable {
    private initialized = false;
    private disposed = false;
    private dirty = false;
    private renderHandle = 0;
    private firstRender = true;
    private pendingParameters: unknown = undefined;
    private hasPendingParameters = false;

    readonly stateChanged = { listeners: [] as Array<() => void> };
    protected readonly requestAniHandle = (): number => this.renderHandle;

    initialize(): void {
        if (this.initialized || this.disposed) return;
        this.initialized = true;
        this.onInitialized();
        this.flushParameters();
        this.renderNow();
    }

    setParameters(parameters: unknown): MaybePromise<void> {
        if (this.disposed) return undefined;
        this.pendingParameters = parameters;
        this.hasPendingParameters = true;
        if (!this.initialized) this.initialize();
        const result = this.onParametersSet(parameters);
        if (result instanceof Promise) {
            return result.then(() => { this.requestRender(); });
        }
        this.requestRender();
        return undefined;
    }

    protected onInitialized(): void { }
    protected onParametersSet(_parameters: unknown): MaybePromise<void> { }
    protected onAfterRender(_firstRender: boolean): void { }
    protected shouldRender(): boolean { return true; }
    protected onBeforeDispose(): void { }
    protected onDispose(): void { }

    /** Override to build/update the view; called at most once per animation frame. */
    protected render(): void { }

    requestRender(): void {
        if (this.disposed || this.dirty) return;
        this.dirty = true;
        this.renderHandle = scheduleFrame(() => {
            this.renderHandle = 0;
            this.dirty = false;
            if (this.disposed) return;
            if (!this.shouldRender()) return;
            this.flushParameters();
            this.render();
            this.onAfterRender(this.firstRender);
            this.firstRender = false;
        });
    }

    private flushParameters(): void {
        if (!this.hasPendingParameters) return;
        this.hasPendingParameters = false;
        void this.pendingParameters;
    }

    private renderNow(): void {
        if (this.disposed || !this.shouldRender()) return;
        this.render();
        this.onAfterRender(this.firstRender);
        this.firstRender = false;
    }

    dispose(): void {
        if (this.disposed) return;
        this.disposed = true;
        if (this.renderHandle) cancelFrame(this.renderHandle);
        this.renderHandle = 0;
        this.onBeforeDispose();
        this.onDispose();
        this.stateChanged.listeners.length = 0;
    }

    get isDisposed(): boolean { return this.disposed; }
}

/** DOM base for template views; subclasses create/update their own element in the hooks. */
export abstract class DomComponent<TModel> extends ViewComponent implements VeloxDisposable {
    element: HTMLElement | null = null;
    private _model: TModel | null = null;
    private _mounted = false;

    get model(): TModel | null { return this._model; }

    setModel(model: TModel | null): void {
        if (this._model === model) return;
        const old = this._model;
        this._model = model;
        this.onModelChanging(old, model);
        this.onModelChanged(old, model);
        this.requestRender();
    }

    mount(parent: Element | null): void {
        if (this._mounted) return;
        this._mounted = true;
        this.initialize();
        this.element = this.createElement();
        if (this.element && parent) parent.appendChild(this.element);
        this.onMounted(this.element);
        this.render();
        this.onAfterRender(true);
    }

    unmount(): void {
        if (!this._mounted) return;
        this._mounted = false;
        this.onUnmounting();
        if (this.element?.parentNode) this.element.parentNode.removeChild(this.element);
        this.element = null;
        this.dispose();
        this.onUnmounted();
    }

    get isMounted(): boolean { return this._mounted; }

    /** Creates the root element once while mounting; templates override. */
    protected abstract createElement(): HTMLElement;
    protected onModelChanging(_old: TModel | null, _next: TModel | null): void { }
    protected onModelChanged(_old: TModel | null, _next: TModel | null): void { }
    protected onMounted(_element: HTMLElement | null): void { }
    protected onUnmounting(): void { }
    protected onUnmounted(): void { }
}

/**
 * Fetches a view markup file into a reusable `<template>` and registers its stylesheet once.
 * @param htmlUrl URL of the HTML fragment; pass `new URL('./X.html', import.meta.url)` so bundlers emit it as an asset.
 * @param cssUrl Optional stylesheet URL linked once for all view instances.
 */
export async function loadViewTemplate(htmlUrl: URL, cssUrl?: URL): Promise<HTMLTemplateElement> {
    if (cssUrl) ensureStyleSheet(cssUrl);
    const response = await fetch(htmlUrl);
    if (!response.ok) throw new Error(`Failed to load view template '${htmlUrl.href}' (${response.status}).`);
    const template = document.createElement('template');
    template.innerHTML = await response.text();
    // Dev servers can inject client scripts into .html responses; view fragments carry markup only, so drop them.
    for (const script of Array.from(template.content.querySelectorAll('script'))) script.remove();
    return template;
}

/** Adds a stylesheet link once per URL. */
export function ensureStyleSheet(cssUrl: URL): void {
    const links = document.head.querySelectorAll<HTMLLinkElement>('link[data-velox-view-style]');
    for (let i = 0; i < links.length; i++) {
        if (links[i].href === cssUrl.href) return;
    }
    const link = document.createElement('link');
    link.rel = 'stylesheet';
    link.href = cssUrl.href;
    link.dataset.veloxViewStyle = '';
    document.head.appendChild(link);
}

export interface ViewTemplate<TModel> {
    readonly key: string | Function;
    create(): DomComponent<TModel>;
}

export class TemplateRegistry<TModel> implements VeloxDisposable {
    private readonly templates = new Map<unknown, () => DomComponent<TModel>>();

    register(key: string | Function, factory: () => DomComponent<TModel>): VeloxDisposable {
        this.templates.set(key, factory);
        return { dispose: () => { this.templates.delete(key); } };
    }

    resolve(key: string | Function): DomComponent<TModel> | null {
        const factory = this.templates.get(key);
        return factory ? factory() : null;
    }

    has(key: string | Function): boolean {
        return this.templates.has(key);
    }

    clear(): void {
        this.templates.clear();
    }

    dispose(): void {
        this.templates.clear();
    }
}

export interface SurfaceSnapshotOptions {
    sessionId?: string;
    viewportWidth?: number;
    viewportHeight?: number;
    rulerReserve?: number;
}

/** Serializes a TS workflow tree into the backend's sync payload (ids come from runtimeId). */
export function snapshotSurface(tree: TreeComponent, options: SurfaceSnapshotOptions = {}): Record<string, unknown> {
    const layout = tree.layout;
    const layoutState = {
        originWidth: layout.originSize.width,
        originHeight: layout.originSize.height,
        positiveX: layout.positiveOffset.horizontal,
        positiveY: layout.positiveOffset.vertical,
        negativeX: layout.negativeOffset.horizontal,
        negativeY: layout.negativeOffset.vertical,
        scaleX: layout.scale.horizontal,
        scaleY: layout.scale.vertical,
        viewportOffsetX: layout.viewportOffset.horizontal,
        viewportOffsetY: layout.viewportOffset.vertical,
        zoomCenter: layout.zoomCenter,
        collapsePivotX: layout.collapsePivot.horizontal,
        collapsePivotY: layout.collapsePivot.vertical,
        collapsePivotLayer: layout.collapsePivot.layer,
    };

    const nodes = tree.nodes.toArray().map(node => ({
        id: node.runtimeId,
        anchorX: node.anchor.expand(layout.scale).horizontal,
        anchorY: node.anchor.expand(layout.scale).vertical,
        layer: node.anchor.layer,
        width: node.size.expand(layout.scale).width,
        height: node.size.expand(layout.scale).height,
        designWidth: designWidthOf(node),
        slots: node.slots.toArray().map(slot => ({
            id: slot.runtimeId,
            anchorX: slot.anchor.horizontal,
            anchorY: slot.anchor.vertical,
            layer: slot.anchor.layer,
            measuredScale: slot.measuredScale,
            channel: slot.channel,
        })),
    }));

    const links = tree.links.toArray().map(link => ({
        id: link.runtimeId,
        senderId: link.sender?.runtimeId ?? null,
        receiverId: link.receiver?.runtimeId ?? null,
        isVisible: link.isVisible,
    }));

    return {
        layout: layoutState,
        nodes,
        links,
        viewportWidth: options.viewportWidth ?? 0,
        viewportHeight: options.viewportHeight ?? 0,
        rulerReserve: options.rulerReserve ?? -1,
    };
}

function designWidthOf(node: NodeComponent): number {
    const provider = node as unknown as { designWidth?: unknown };
    return typeof provider.designWidth === 'number' ? provider.designWidth : 0;
}

/**
 * DOM-neutral surface host base. Adapters subclass it and implement `applyFrame` to write the DOM;
 * all geometry, scroll, zoom and anchor prediction comes from the C# backend through `client`.
 */
export class SurfaceViewBase extends ViewComponent {
    readonly client: WebAssemblyClient;
    protected readonly sessionId: string;
    protected tree: TreeComponent | null = null;
    protected epoch = 1;
    protected frameId = 0;
    protected lastFrame: WorkflowSurfaceFrame | null = null;
    protected rulerReserve = 0;
    protected viewportWidth = 1;
    protected viewportHeight = 1;
    protected scrollX = 0;
    protected scrollY = 0;
    protected zoomEnabled = true;
    /** Optional callback invoked after a backend `surface.overflow` event has been applied. */
    onOverflowApplied: ((result: WebSurfaceOperationResult) => void) | null = null;
    private overflowEventUnsubscribe: (() => void) | null = null;

    constructor(client: WebAssemblyClient, sessionId = 'default') {
        super();
        this.client = client;
        this.sessionId = sessionId;
        this.overflowEventUnsubscribe = client.on('surface.overflow', payload => {
            if (payload && typeof payload === 'object') {
                const result = payload as WebSurfaceOperationResult;
                this.applyOperation(result);
                this.onOverflowApplied?.(result);
            }
        });
    }

    bindTree(tree: TreeComponent | null): void {
        this.tree = tree;
    }

    /** Pulls the current TS model snapshot into the C# backend. */
    async syncModel(viewportWidth = this.viewportWidth, viewportHeight = this.viewportHeight): Promise<void> {
        if (!this.tree) return;
        this.viewportWidth = Math.max(1, viewportWidth);
        this.viewportHeight = Math.max(1, viewportHeight);
        const payload = snapshotSurface(this.tree, {
            sessionId: this.sessionId,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            rulerReserve: this.rulerReserve,
        });
        await this.client.syncSurface(this.sessionId, payload);
    }

    async requestFrame(options: {
        includeNodes?: boolean;
        includeLinks?: boolean;
        scrollX?: number | null;
        scrollY?: number | null;
        contentWidth?: number | null;
        contentHeight?: number | null;
    } = {}): Promise<WorkflowSurfaceFrame> {
        const frame = await this.client.requestFrame({
            sessionId: this.sessionId,
            frameId: ++this.frameId,
            epoch: this.epoch,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            rulerReserve: this.rulerReserve,
            scrollX: options.scrollX ?? null,
            scrollY: options.scrollY ?? null,
            contentWidth: options.contentWidth ?? null,
            contentHeight: options.contentHeight ?? null,
            includeNodes: options.includeNodes ?? true,
            includeLinks: options.includeLinks ?? true,
        });
        this.acceptFrame(frame);
        return frame;
    }

    async zoom(wheelDelta: number, scrollX = this.scrollX, scrollY = this.scrollY, reachWidth = 0, reachHeight = 0): Promise<WebSurfaceOperationResult> {
        if (!this.zoomEnabled) {
            return { changed: false, scrollX, scrollY, scaleX: 1, scaleY: 1, contentWidth: 0, contentHeight: 0, layout: null, slotAnchors: null, frame: null };
        }
        const result = await this.client.zoom({
            sessionId: this.sessionId,
            wheelDelta,
            scrollX,
            scrollY,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            reachWidth,
            reachHeight,
            rulerReserve: this.rulerReserve,
            frameId: ++this.frameId,
            epoch: this.epoch,
        });
        this.applyOperation(result);
        return result;
    }

    async wheelScroll(deltaX: number, deltaY: number, scrollX = this.scrollX, scrollY = this.scrollY): Promise<WebSurfaceOperationResult> {
        const result = await this.client.wheelScroll({
            sessionId: this.sessionId,
            deltaX,
            deltaY,
            scrollX,
            scrollY,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            rulerReserve: this.rulerReserve,
            frameId: ++this.frameId,
            epoch: this.epoch,
        });
        this.applyOperation(result);
        return result;
    }

    async pan(deltaX: number, deltaY: number, scrollX = this.scrollX, scrollY = this.scrollY): Promise<WebSurfaceOperationResult> {
        const result = await this.client.pan({
            sessionId: this.sessionId,
            deltaX,
            deltaY,
            scrollX,
            scrollY,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            rulerReserve: this.rulerReserve,
            frameId: ++this.frameId,
            epoch: this.epoch,
        });
        this.applyOperation(result);
        return result;
    }

    async center(localX: number, localY: number): Promise<WebSurfaceOperationResult> {
        const result = await this.client.center({
            sessionId: this.sessionId,
            localX,
            localY,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            rulerReserve: this.rulerReserve,
            frameId: ++this.frameId,
            epoch: this.epoch,
        });
        this.applyOperation(result);
        return result;
    }

    protected applyOperation(result: WebSurfaceOperationResult): void {
        this.scrollX = result.scrollX;
        this.scrollY = result.scrollY;
        if (result.layout && this.tree) {
            applyLayoutState(this.tree.layout, result.layout);
        }
        if (result.slotAnchors && this.tree) {
            applySlotAnchors(this.tree, result.slotAnchors);
        }
        if (result.frame) this.acceptFrame(result.frame);
    }

    protected acceptFrame(frame: WorkflowSurfaceFrame): void {
        if (!frame || frame.epoch !== this.epoch || frame.frameId <= (this.lastFrame?.frameId ?? 0)) return;
        this.frameId = Math.max(this.frameId, frame.frameId);
        this.lastFrame = frame;
        if (frame.rulerReserve >= 0) this.rulerReserve = frame.rulerReserve;
        if (frame.viewportWidth > 0) this.viewportWidth = frame.viewportWidth;
        if (frame.viewportHeight > 0) this.viewportHeight = frame.viewportHeight;
        if (frame.scrollX !== null && frame.scrollX !== undefined) this.scrollX = frame.scrollX;
        if (frame.scrollY !== null && frame.scrollY !== undefined) this.scrollY = frame.scrollY;
        this.applyFrame(frame);
    }

    /** Subclasses write the frame into their DOM here. */
    protected applyFrame(_frame: WorkflowSurfaceFrame): void { }

    /** Builds one typed pointer packet from a DOM pointer event; subclasses supply measured coordinates. */
    createPointerPacket(
        kind: number, localX: number, localY: number, clientX: number, clientY: number,
        button: number, clickCount: number, modifiers: number,
        targetId: string | null, layer: number, fromMinimap = false): PointerInputPacket {
        return {
            kind, localX, localY, clientX, clientY, button, clickCount, modifiers,
            targetId, layer, epoch: this.epoch, frameId: this.frameId,
            scrollX: this.scrollX, scrollY: this.scrollY,
            viewportWidth: this.viewportWidth, viewportHeight: this.viewportHeight, fromMinimap,
        };
    }

    /** Builds a slot measurement batch for one node; slot centers are host-supplied DOM facts. */
    createSlotMeasurementBatch(
        frameId: number, requestId: number, nodeId: string | null,
        expectedSlotCount: number, hostWidth: number, hostHeight: number,
        slots: SlotMeasurementEntry[]): SlotMeasurementBatch {
        return {
            epoch: this.epoch, frameId, requestId, nodeId, expectedSlotCount,
            hostWidth, hostHeight, slots,
        };
    }

    /** Reads the DOM facts the backend needs for SurfaceMetrics. */
    static measureSurface(scrollerElement: HTMLElement | null, rulerBand = 0): SurfaceMetrics {
        if (!scrollerElement) {
            return { surfaceWidth: 0, surfaceHeight: 0, verticalScrollBar: 0, horizontalScrollBar: 0, rulerBand };
        }
        return {
            surfaceWidth: scrollerElement.offsetWidth,
            surfaceHeight: scrollerElement.offsetHeight,
            verticalScrollBar: Math.max(0, scrollerElement.offsetWidth - scrollerElement.clientWidth),
            horizontalScrollBar: Math.max(0, scrollerElement.offsetHeight - scrollerElement.clientHeight),
            rulerBand,
        };
    }

    /** Measures the center of every slot glyph inside a host element, in canvas-local coordinates. */
    static measureSlotCenters(
        hostElement: HTMLElement | null,
        canvasElement: HTMLElement | null,
        contentElement: HTMLElement | null): SlotMeasurementEntry[] {
        if (!hostElement || !canvasElement) return [];
        const canvasRect = canvasElement.getBoundingClientRect();
        const offsetX = contentElement ? contentElement.offsetLeft : 0;
        const offsetY = contentElement ? contentElement.offsetTop : 0;
        const result: SlotMeasurementEntry[] = [];
        const nodes = hostElement.querySelectorAll('[data-veloxdev-slot-id]');
        for (let i = 0; i < nodes.length; i++) {
            const element = nodes[i] as HTMLElement;
            const slotId = element.getAttribute('data-veloxdev-slot-id');
            if (!slotId) continue;
            const glyph = element.querySelector('.veloxdev-wf-slot-svg') || element;
            const rect = glyph.getBoundingClientRect();
            if (rect.width <= 0 || rect.height <= 0) {
                result.push({ slotId, localX: Number.NaN, localY: Number.NaN, isMeasured: false, isVisible: false });
                continue;
            }
            const centerX = rect.left + rect.width / 2 - canvasRect.left - offsetX;
            const centerY = rect.top + rect.height / 2 - canvasRect.top - offsetY;
            result.push({ slotId, localX: centerX, localY: centerY, isMeasured: true, isVisible: true });
        }
        return result;
    }

    /**
     * Solves a layout through the Core backend and writes the solved anchors back to the TypeScript model.
     * The backend only solves; a dry run and a zero-move solution leave every anchor untouched.
     * @param options Layout options; omit to arrange the whole tree with the Core defaults.
     */
    async arrange(options: WebArrangeRequest = {}): Promise<WebArrangeResult> {
        await this.syncModel();
        const result = await this.client.arrange({ ...options, sessionId: this.sessionId });
        if (!result.dryRun && result.movedCount > 0 && this.tree) {
            const nodes = new Map<string, NodeComponent>();
            for (const node of this.tree.nodes) nodes.set(node.runtimeId, node);
            for (const placement of result.placements) {
                if (!placement.moved) continue;
                const node = nodes.get(placement.nodeId);
                if (!node) continue;
                node.anchor = new Anchor(placement.x, placement.y, placement.layer);
            }
            await this.syncModel();
        }
        return result;
    }

    /** Core slot hit test against the latest synced proxy model. */
    async hitTestSlot(x: number, y: number, radius?: number): Promise<WebHitTestSlotResult> {
        await this.syncModel();
        return this.client.hitTestSlot(this.sessionId, x, y, radius);
    }

    /** Core visible-link hit test (published curve + node occlusion) against the latest synced model. */
    async hitTestLink(x: number, y: number, radius?: number): Promise<WebHitTestLinkResult> {
        await this.syncModel();
        return this.client.hitTestLink(this.sessionId, x, y, radius);
    }

    /** Core minimap fit/mapping and optional hit-to-canvas navigation. */
    async minimapMap(options: WebMinimapRequest = {}): Promise<WebMinimapResult> {
        await this.syncModel();
        return this.client.minimap(this.sessionId, {
            scrollX: this.scrollX,
            scrollY: this.scrollY,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            ...options,
        });
    }

    /** Core connection capability/rule check for a sender/receiver slot pair. */
    async connectionCheck(senderId: string, receiverId: string): Promise<WebConnectionCheckResult> {
        await this.syncModel();
        return this.client.connectionCheck(this.sessionId, senderId, receiverId);
    }

    /** Core NodeGroup bounds for selected or explicit node ids with an optional margin. */
    async groupBounds(options: WebGroupBoundsRequest = {}): Promise<WebGroupBoundsResult> {
        await this.syncModel();
        return this.client.groupBounds(this.sessionId, options);
    }

    /** Core fork selection/offset/internal-link plan for a source viewport or explicit node ids. */
    async forkPlan(options: WebForkPlanRequest = {}): Promise<WebForkPlanResult> {
        await this.syncModel();
        return this.client.forkPlan(this.sessionId, options);
    }

    /** Reads the backend node-selection channel state for this surface. */
    async selectionState(): Promise<WebSelectionState> {
        const state = await this.client.selectionState(this.sessionId);
        this.applySelectionState(state);
        return state;
    }

    /** Replaces the backend node selection; detached nodes are ignored by the Core channel. */
    async setSelection(nodeIds: Iterable<string>): Promise<WebSelectionState> {
        await this.syncModel();
        const state = await this.client.selectionSet(this.sessionId, Array.from(nodeIds));
        this.applySelectionState(state);
        return state;
    }

    /** Adds nodes to the backend node selection. */
    async addSelection(nodeIds: Iterable<string>): Promise<WebSelectionState> {
        await this.syncModel();
        const state = await this.client.selectionAdd(this.sessionId, Array.from(nodeIds));
        this.applySelectionState(state);
        return state;
    }

    /** Removes nodes from the backend node selection. */
    async removeSelection(nodeIds: Iterable<string>): Promise<WebSelectionState> {
        await this.syncModel();
        const state = await this.client.selectionRemove(this.sessionId, Array.from(nodeIds));
        this.applySelectionState(state);
        return state;
    }

    /** Clears the backend node selection. */
    async clearSelection(): Promise<WebSelectionState> {
        const state = await this.client.selectionClear(this.sessionId);
        this.applySelectionState(state);
        return state;
    }

    /** Applies the Core Escape preset routed on this surface's tree input. */
    async escape(): Promise<WebEscapeResult> {
        const result = await this.client.escape(this.sessionId);
        this.applySelectionState(result.selection);
        return result;
    }

    /** Clears the Core overflow pipeline's smoothed region drive without stopping the active request. */
    async resetOverflowDrive(): Promise<void> {
        await this.client.resetOverflowDrive(this.sessionId);
    }

    /** Stops driving through the Core overflow FixedUpdate ticker and clears the active request and smoothed drive. */
    async clearOverflowRequest(): Promise<void> {
        await this.client.clearOverflowRequest(this.sessionId);
    }

    /** Replaces the active overflow context's expected viewport without stepping it. */
    async updateOverflowExpected(expected: WebViewportRect): Promise<void> {
        await this.client.updateOverflowExpected(this.sessionId, expected);
    }

    /**
     * Sends a surface overflow signal through the Core pipeline: expand the canvas cover when requested,
     * then minimally scroll so the expected viewport is completely visible.
     */
    async overflow(
        expected: WebViewportRect,
        actions = 3,
        context: unknown = null): Promise<WebSurfaceOverflowResult> {
        const result = await this.client.overflow({
            sessionId: this.sessionId,
            expected,
            actions,
            context,
            scrollX: this.scrollX,
            scrollY: this.scrollY,
            viewportWidth: this.viewportWidth,
            viewportHeight: this.viewportHeight,
            rulerReserve: this.rulerReserve,
            frameId: ++this.frameId,
            epoch: this.epoch,
        });
        this.scrollX = result.scrollX;
        this.scrollY = result.scrollY;
        if (result.layout && this.tree) {
            applyLayoutState(this.tree.layout, result.layout);
        }
        if (result.frame) this.acceptFrame(result.frame);
        return result;
    }

    /** Subclasses mirror the backend node selection into their host state here. */
    protected applySelectionState(_state: WebSelectionState): void { }

    override dispose(): void {
        this.overflowEventUnsubscribe?.();
        this.overflowEventUnsubscribe = null;
        if (!this.isDisposed && this.tree) {
            void this.client.disposeSurface(this.sessionId).catch(() => undefined);
        }
        super.dispose();
    }
}

/** Base class for node card templates. */
export class NodeViewBase extends DomComponent<NodeComponent> {
    protected createElement(): HTMLElement {
        const element = document.createElement('div');
        element.className = 'veloxdev-node';
        element.setAttribute('data-veloxdev-node-id', this.model?.runtimeId ?? '');
        return element;
    }

    applyGeometry(geometry: WorkflowNodeGeometry): void {
        this.onGeometry(geometry);
    }

    protected onGeometry(_geometry: WorkflowNodeGeometry): void { }
}

/** Base class for slot templates. */
export class SlotViewBase extends DomComponent<SlotComponent> {
    protected createElement(): HTMLElement {
        const element = document.createElement('div');
        element.className = 'veloxdev-slot';
        element.setAttribute('data-veloxdev-slot-id', this.model?.runtimeId ?? '');
        return element;
    }
}

/** Base class for link templates. */
export class LinkViewBase extends DomComponent<WorkflowLink> {
    protected createElement(): HTMLElement {
        const element = document.createElementNS('http://www.w3.org/2000/svg', 'svg') as unknown as HTMLElement;
        element.setAttribute('data-veloxdev-link-id', this.model?.runtimeId ?? '');
        return element;
    }

    applyGeometry(geometry: WorkflowLinkGeometry): void {
        this.onGeometry(geometry);
    }

    protected onGeometry(_geometry: WorkflowLinkGeometry): void { }
}

/** Base class for overlay views (ruler/grid/minimap HUDs) that consume viewport metrics. */
export class OverlayViewBase extends DomComponent<any> {
    protected viewport: Viewport = Viewport.empty;

    protected createElement(): HTMLElement {
        const element = document.createElement('div');
        element.className = 'veloxdev-overlay';
        return element;
    }

    setViewport(viewport: Viewport): void {
        this.viewport = viewport;
        this.requestRender();
    }
}

function applyLayoutState(layout: CanvasLayout, state: {
    originWidth: number; originHeight: number;
    positiveX: number; positiveY: number;
    negativeX: number; negativeY: number;
    scaleX: number; scaleY: number;
    viewportOffsetX: number; viewportOffsetY: number;
    zoomCenter: number; collapsePivotX: number; collapsePivotY: number; collapsePivotLayer: number;
}): void {
    layout.originSize = new Size(state.originWidth, state.originHeight);
    layout.positiveOffset = new Offset(state.positiveX, state.positiveY);
    layout.negativeOffset = new Offset(state.negativeX, state.negativeY);
    layout.zoomCenter = state.zoomCenter === 0 ? 0 : 1;
    layout.collapsePivot = new Anchor(state.collapsePivotX, state.collapsePivotY, state.collapsePivotLayer);
    layout.scale = new Scale(state.scaleX, state.scaleY);
    layout.viewportOffset = new Offset(state.viewportOffsetX, state.viewportOffsetY);
}

function applySlotAnchors(tree: TreeComponent, anchors: Array<{ id: string; anchorX: number; anchorY: number; layer: number; measuredScale: number }>): void {
    const byId = new Map<string, SlotComponent>();
    for (const node of tree.nodes) for (const slot of node.slots) byId.set(slot.runtimeId, slot);
    for (const entry of anchors) {
        const slot = byId.get(entry.id);
        if (!slot) continue;
        slot.anchor = new Anchor(entry.anchorX, entry.anchorY, entry.layer);
        slot.measuredScale = entry.measuredScale;
    }
}

export function createRuntimeComponentId(): string {
    return Math.random().toString(16).slice(2) + Date.now().toString(16);
}

export function isWorkflowComponent(value: unknown): value is WorkflowComponent {
    return value instanceof WorkflowComponent;
}
