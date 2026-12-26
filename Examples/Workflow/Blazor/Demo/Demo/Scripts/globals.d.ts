// Interop surface shared with the Razor adapter module and the Blazor demo's global scripts.
interface VeloxDotNetRef {
    invokeMethodAsync<T = unknown>(method: string, ...args: unknown[]): Promise<T>;
}

interface VeloxDisposableHandle {
    dispose(): void;
}

interface VeloxSlotLayoutHandle extends VeloxDisposableHandle {
    request(): void;
}

interface PointerHitResult {
    localX: number;
    localY: number;
    targetId: string | null;
    layer: number;
}

interface VeloxWorkflowApi {
    getCanvasTranslate(canvasEl: Element | null): { x: number; y: number };
    toCanvasLocal(scrollerId: string, clientX: number, clientY: number): [number, number] | null;
    initSurface(
        scrollerEl: HTMLElement | null,
        canvasHostEl: HTMLElement | null,
        dotnetRef: VeloxDotNetRef | null,
        epoch: number,
        rulerReserve: number,
        initialFrame: unknown): Promise<VeloxDisposableHandle | null>;
    getViewportSize(scrollerEl: HTMLElement | null): { w: number; h: number };
    scrollToRatio(scrollerId: string, ratioX: number, ratioY: number): void;
    scrollToPosition(scrollerId: string, x: number, y: number): void;
    resolvePointerHit(scrollerId: string, clientX: number, clientY: number): PointerHitResult | null;
    measureMinimapArea(scrollerId: string): [number, number, number, number] | null;
    setNodePosition(nodeEl: HTMLElement | null, x: number, y: number): void;
    setNodeSize(nodeEl: HTMLElement | null, width: number, height: number, designWidth?: number): void;
    setMinimapViewportRect(scrollerId: string, x: number, y: number, w: number, h: number): void;
    refreshMinimapNodes(scrollerId: string): void;
    setMinimapNodeRect(scrollerId: string, index: number, x: number, y: number, w: number, h: number): void;
    applyMinimapNodeRects(
        scrollerId: string, indices: number[], xs: number[], ys: number[], ws: number[], hs: number[]): void;
    scrollByDelta(scrollerId: string, dx: number, dy: number): void;
    scrollSurfaceBy(scrollerId: string, dx: number, dy: number): void;
    applySurfaceFrame(scrollerId: string, frame: unknown): boolean;
    initNodeDrag(nodeEl: HTMLElement | null, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null;
    initSlotConnection(slotEl: HTMLElement | null, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null;
    initSlotLayout(hostEl: Element | null, dotnetRef: VeloxDotNetRef | null, nodeId?: string | null, epochFallback?: number): VeloxSlotLayoutHandle | null;
    initMinimap(minimapEl: HTMLElement | null, scrollerId: string, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null;
    initWheelZoom(scrollerEl: HTMLElement | null, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null;
    initWheelScroll(scrollerEl: HTMLElement | null, dotnetRef: VeloxDotNetRef | null): VeloxDisposableHandle | null;
}

interface VeloxToolbox {
    start(dotnetRef: VeloxDotNetRef, pointerId: number): void;
    stop(): void;
}

interface Window {
    downloadFile(fileName: string, contentType: string, base64: string): void;
    openFileDialog(accept?: string): Promise<string | null>;
    veloxdevWorkflow: VeloxWorkflowApi;
    veloxToolbox: VeloxToolbox;
    copyWorkflowInfo(text: unknown): boolean;
    scrollElementToEnd(id: string): void;
    workflowCanvasContext(
        canvasId: string, clientX: number, clientY: number,
        frameLeft: number, frameTop: number, frameWidth: number, frameHeight: number): boolean;
    closeWorkbenchMenus(): void;
}
