import { SurfaceViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';
// One workflow component per file: the tree surface hosts grid, nodes, slots, links and minimap.
import { WorkflowGridDecorator } from './WorkflowGridDecorator.js';
import { WorkflowMinimapOverlay } from './WorkflowMinimapOverlay.js';
import { WorkflowTemplateSelector } from './WorkflowTemplateSelector.js';
import type { WorkflowNodeView } from './WorkflowNodeView.js';
import type { WorkflowSlotView } from './WorkflowSlotView.js';
import type { WorkflowLinkView } from './WorkflowLinkView.js';

const template = await loadViewTemplate(
    new URL('./WorkflowTreeView.html', import.meta.url),
    new URL('./WorkflowTreeView.css', import.meta.url));

type Any = any;

export class WorkflowTreeView extends SurfaceViewBase {
    readonly stage: HTMLElement;
    readonly contentEl: HTMLElement;
    readonly nodesEl: HTMLElement;
    readonly linksEl: SVGSVGElement;
    readonly grid: WorkflowGridDecorator;
    readonly minimap: WorkflowMinimapOverlay;
    readonly selector = new WorkflowTemplateSelector();
    readonly nodeViews = new Map<string, WorkflowNodeView>();
    readonly slotViews = new Map<string, WorkflowSlotView>();
    readonly linkViews = new Map<string, WorkflowLinkView>();
    readonly nodeModels = new Map<string, Any>();
    readonly slotModels = new Map<string, Any>();
    readonly linkModels = new Map<string, Any>();
    readonly selectedNodeIds = new Set<string>();
    selectedLinkId: string | null = null;
    hoveredLinkId: string | null = null;
    readonly nodeGeo = new Map<string, { left: number; top: number; width: number; height: number; color: string }>();
    selectedKind: 'node' | 'link' | null = null;
    selectedId: string | null = null;
    lastFrame: Any = null;
    private selectionSyncSeq = 0;
    private selectionSync: Promise<void> = Promise.resolve();
    onFrame: ((frame: Any, scaleX: number) => void) | null = null;
    onSelectionChange: ((kind: 'node' | 'link' | null, id: string | null) => void) | null = null;
    onNodeDragStart: ((event: PointerEvent, node: Any) => void) | null = null;
    onSlotPointerDown: ((event: PointerEvent, slot: Any) => void) | null = null;
    onNodeContextMenu: ((node: Any, event: MouseEvent) => void) | null = null;
    onLinkContextMenu: ((link: Any, event: MouseEvent) => void) | null = null;

    constructor(stage: HTMLElement, client: Any, sessionId = 'ts-tree') {
        super(client, sessionId);
        this.stage = stage;
        stage.classList.add('veloxdev-ts-stage');
        this.grid = new WorkflowGridDecorator();
        (this.grid as Any).mount(stage);

        const content = template.content.firstElementChild!.cloneNode(true) as HTMLElement;
        this.contentEl = content;
        this.linksEl = content.querySelector<SVGSVGElement>('svg')!;
        this.nodesEl = content.querySelector<HTMLElement>('.veloxdev-ts-layer')!;
        stage.appendChild(content);

        this.minimap = new WorkflowMinimapOverlay();
        (this.minimap as Any).mount(stage);
        this.minimap.onNavigate = (x, y) => { void this.centerOn(x, y); };

        this.nodesEl.addEventListener('contextmenu', e => {
            const target = e.target as HTMLElement;
            const card = target.closest('.veloxdev-ts-node') as HTMLElement | null;
            const id = card?.dataset.veloxdevNodeId;
            if (!id) return;
            const node = this.nodeModels.get(id);
            if (!node) return;
            e.preventDefault();
            e.stopPropagation();
            this.onNodeContextMenu?.(node, e);
        });

        (this as Any).viewportWidth = Math.max(1, stage.clientWidth || 800);
        (this as Any).viewportHeight = Math.max(1, stage.clientHeight || 600);
    }

    get scrollLeft(): number { return (this as Any).scrollX ?? 0; }
    get scrollTop(): number { return (this as Any).scrollY ?? 0; }
    get viewW(): number { return (this as Any).viewportWidth ?? 800; }
    get viewH(): number { return (this as Any).viewportHeight ?? 600; }
    get scaleX(): number { return (this as Any).tree?.layout?.scale?.horizontal ?? 1; }
    get zoomFactor(): number { const s = this.scaleX; return s > 0 ? 1 / s : 1; }

    bind(tree: Any): void { (this as Any).bindTree(tree); (this as Any).initialize(); }
    sync(w: number, h: number): Promise<void> { return (this as Any).syncModel(w, h); }
    refresh(opts: Record<string, unknown>): Promise<any> { return (this as Any).requestFrame(opts); }
    zoomBy(delta: number, x: number, y: number, w: number, h: number): Promise<any> { return (this as Any).zoom(delta, x, y, w, h); }
    wheelBy(dx: number, dy: number, x: number, y: number): Promise<any> { return (this as Any).wheelScroll(dx, dy, x, y); }
    panBy(dx: number, dy: number, x: number, y: number): Promise<any> { return (this as Any).pan(dx, dy, x, y); }
    centerOn(x: number, y: number): Promise<any> { return (this as Any).center(x, y); }

    async fitView(): Promise<void> {
        const f = this.lastFrame;
        if (!f) return;
        await this.centerOn(Math.max(1, f.contentWidth) / 2, Math.max(1, f.contentHeight) / 2);
    }

    applyFrame(frame: Any): void {
        this.lastFrame = frame;
        const scrollX = frame.scrollX ?? this.scrollLeft;
        const scrollY = frame.scrollY ?? this.scrollTop;
        this.contentEl.style.left = `${frame.translateX - scrollX}px`;
        this.contentEl.style.top = `${frame.translateY - scrollY}px`;
        this.linksEl.style.width = `${Math.max(1, frame.contentWidth)}px`;
        this.linksEl.style.height = `${Math.max(1, frame.contentHeight)}px`;
        const scale = Math.max(0.05, this.scaleX);
        this.grid.applyFrame(frame, scale);
        if (frame.nodes) {
            for (const g of frame.nodes) {
                this.nodeViews.get(g.id)?.applyGeometry(g);
                const model = this.nodeModels.get(g.id);
                this.nodeGeo.set(g.id, { left: g.left, top: g.top, width: g.width, height: g.height, color: model?.color ?? '#6E8BFF' });
            }
        }
        if (frame.links) {
            for (const g of frame.links) this.linkViews.get(g.linkId)?.applyGeometry(g);
        }
        this.refreshSlotAnchors();
        this.minimap.update(frame, this.nodeGeo, scale, this.selectedKind, this.selectedId, this.viewW, this.viewH, this.scrollLeft, this.scrollTop, this.selectionFrameBounds());
        this.onFrame?.(frame, scale);
    }

    refreshSlotAnchors(): void {
        const tree = (this as Any).tree;
        if (!tree) return;
        const zoom = this.zoomFactor;
        for (const node of tree.nodes as any[]) {
            for (const slot of node.slots as any[]) this.slotViews.get(slot.runtimeId)?.applyAnchor(slot.anchor, zoom);
        }
    }

    /** Collapsed-canvas bounds of the visible group selection frame (>=2 selected nodes, 12px padding). */
    selectionFrameBounds(): { left: number; top: number; width: number; height: number } | null {
        if (this.selectedNodeIds.size < 2) return null;
        let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
        for (const id of this.selectedNodeIds) {
            const node = this.nodeModels.get(id);
            if (!node) continue;
            const anchor = node.anchor;
            const size = node.size;
            if (!Number.isFinite(anchor.horizontal) || !Number.isFinite(anchor.vertical)
                || !Number.isFinite(size.width) || !Number.isFinite(size.height)) continue;
            left = Math.min(left, anchor.horizontal);
            top = Math.min(top, anchor.vertical);
            right = Math.max(right, anchor.horizontal + size.width);
            bottom = Math.max(bottom, anchor.vertical + size.height);
        }
        if (!Number.isFinite(left)) return null;
        const pad = 12;
        return { left: left - pad, top: top - pad, width: right - left + pad * 2, height: bottom - top + pad * 2 };
    }

    renderNode(id: string): void { this.nodeViews.get(id)?.render(); }
    renderAllNodes(): void { for (const id of this.nodeViews.keys()) this.renderNode(id); }

    registerNode(node: Any, run: ((node: Any) => void) | null): void {
        const view = this.selector.createNodeView();
        (view as Any).setModel(node);
        view.onPointerDown = (event, target) => {
            if (event.button !== 0) return;
            event.stopPropagation();
            if (!this.selectedNodeIds.has(target.runtimeId)) this.select('node', target.runtimeId);
            const handle = (event.target as Element | null)?.closest('[data-veloxdev-drag-handle]');
            if (handle && event.button === 0) this.onNodeDragStart?.(event, target);
        };
        view.setRunnable(run);
        (view as Any).mount(this.nodesEl);
        this.nodeViews.set(node.runtimeId, view);
        this.nodeModels.set(node.runtimeId, node);
        view.render();
    }

    unregisterNode(nodeId: string): void {
        const view = this.nodeViews.get(nodeId);
        if (view) (view as Any).unmount();
        this.nodeViews.delete(nodeId);
        this.nodeModels.delete(nodeId);
        this.nodeGeo.delete(nodeId);
        if (this.selectedNodeIds.delete(nodeId)) this.syncSelection();
    }

    registerSlot(slot: Any): void {
        const view = this.selector.createSlotView();
        (view as Any).setModel(slot);
        (view as Any).mount(this.nodesEl);
        view.applyAnchor(slot.anchor, this.zoomFactor);
        this.slotViews.set(slot.runtimeId, view);
        this.slotModels.set(slot.runtimeId, slot);
        const element = (view as Any).element as HTMLElement | null;
        element?.addEventListener('pointerdown', e => {
            e.stopPropagation();
            if (slot.portRole === 'output') e.preventDefault();
            this.onSlotPointerDown?.(e, slot);
        });
    }

    unregisterSlot(slotId: string): void {
        const view = this.slotViews.get(slotId);
        if (!view) return;
        (view as Any).unmount();
        this.slotViews.delete(slotId);
        this.slotModels.delete(slotId);
    }

    applySlotAnchor(slotId: string, anchor: Any): void { this.slotViews.get(slotId)?.applyAnchor(anchor, this.zoomFactor); }

    registerLink(link: Any): void {
        const view = this.selector.createLinkView();
        (view as Any).setModel(link);
        view.onSelect = target => this.select('link', target.runtimeId);
        view.onHover = (target, hovered) => {
            if (hovered) this.hoveredLinkId = target.runtimeId;
            else if (this.hoveredLinkId === target.runtimeId) this.hoveredLinkId = null;
        };
        view.onContextMenu = (target, event) => this.onLinkContextMenu?.(target, event);
        (view as Any).mount(this.linksEl);
        this.linkViews.set(link.runtimeId, view);
        this.linkModels.set(link.runtimeId, link);
    }

    unregisterLink(linkId: string): void {
        const view = this.linkViews.get(linkId);
        if (!view) return;
        (view as Any).unmount();
        this.linkViews.delete(linkId);
        this.linkModels.delete(linkId);
        if (this.hoveredLinkId === linkId) this.hoveredLinkId = null;
        if (this.selectedLinkId === linkId) this.selectedLinkId = null;
    }

    /** Mirrors helper-driven model changes (create/delete/undo/redo) into the registered DOM views. */
    reconcileStructure(): void {
        const tree = (this as Any).tree;
        if (!tree) return;
        const liveNodes = new Set<string>();
        const liveSlots = new Set<string>();
        for (const node of tree.nodes as Iterable<Any>) {
            liveNodes.add(node.runtimeId);
            if (!this.nodeViews.has(node.runtimeId)) this.registerNode(node, null);
            for (const slot of node.slots as Iterable<Any>) {
                liveSlots.add(slot.runtimeId);
                if (!this.slotViews.has(slot.runtimeId)) this.registerSlot(slot);
            }
        }
        for (const id of Array.from(this.nodeViews.keys())) {
            if (!liveNodes.has(id)) this.unregisterNode(id);
        }
        for (const id of Array.from(this.slotViews.keys())) {
            if (!liveSlots.has(id)) this.unregisterSlot(id);
        }
        const liveLinks = new Set<string>();
        for (const link of tree.links as Iterable<Any>) {
            liveLinks.add(link.runtimeId);
            if (!this.linkViews.has(link.runtimeId)) this.registerLink(link);
        }
        for (const id of Array.from(this.linkViews.keys())) {
            if (!liveLinks.has(id)) this.unregisterLink(id);
        }
        if (this.hoveredLinkId && !liveLinks.has(this.hoveredLinkId)) this.hoveredLinkId = null;
        if (this.selectedLinkId && !liveLinks.has(this.selectedLinkId)) this.selectedLinkId = null;
        for (const id of Array.from(this.selectedNodeIds)) {
            if (!liveNodes.has(id)) this.selectedNodeIds.delete(id);
        }
        this.syncSelection();
    }

    select(kind: 'node' | 'link', id: string): void {
        if (kind === 'link') { this.selectLink(id); return; }
        this.selectedLinkId = null;
        this.selectedNodeIds.clear();
        this.selectedNodeIds.add(id);
        this.syncSelection();
        this.queueSelectionSync('set', Array.from(this.selectedNodeIds));
    }

    selectNode(id: string, additive = false): void {
        if (additive) {
            if (this.selectedNodeIds.has(id)) this.selectedNodeIds.delete(id);
            else this.selectedNodeIds.add(id);
        } else {
            this.selectedNodeIds.clear();
            this.selectedNodeIds.add(id);
        }
        this.selectedLinkId = null;
        this.syncSelection();
        this.queueSelectionSync('set', Array.from(this.selectedNodeIds));
    }

    selectNodes(ids: Iterable<string>): void {
        this.selectedNodeIds.clear();
        this.selectedLinkId = null;
        for (const id of ids) this.selectedNodeIds.add(id);
        this.syncSelection();
        this.queueSelectionSync('set', Array.from(this.selectedNodeIds));
    }

    selectLink(id: string): void {
        // Link 不是组选通道成员：只更新连线自身的选中外观，不改节点选择集合。
        this.selectedLinkId = id;
        this.syncSelection();
    }

    private queueSelectionSync(_op: string, ids: string[]): void {
        const seq = ++this.selectionSyncSeq;
        this.selectionSync = this.selectionSync.catch(() => undefined).then(async () => {
            try {
                await this.syncModel();
                const state = await this.client.selectionSet(this.sessionId, ids);
                if (seq !== this.selectionSyncSeq) return;
                this.applyMirroredSelection(state.nodeIds);
            } catch { /* keep the optimistic selection until the backend answers */ }
        });
    }

    protected override applySelectionState(state: { nodeIds: string[] }): void {
        this.applyMirroredSelection(state.nodeIds);
    }

    private applyMirroredSelection(nodeIds: string[]): void {
        this.selectedNodeIds.clear();
        for (const id of nodeIds) {
            if (this.nodeModels.has(id)) this.selectedNodeIds.add(id);
        }
        this.syncSelection();
    }

    private syncSelection(): void {
        this.selectedKind = this.selectedNodeIds.size > 0 ? 'node' : this.selectedLinkId ? 'link' : null;
        this.selectedId = this.selectedKind === 'node'
            ? (Array.from(this.selectedNodeIds)[this.selectedNodeIds.size - 1] ?? null)
            : this.selectedLinkId;
        for (const [nodeId, view] of this.nodeViews) view.setSelected(this.selectedNodeIds.has(nodeId));
        for (const [linkId, view] of this.linkViews) view.setSelected(linkId === this.selectedLinkId);
        this.onSelectionChange?.(this.selectedKind, this.selectedId);
        if (this.lastFrame) this.minimap.update(this.lastFrame, this.nodeGeo, Math.max(0.05, this.scaleX), this.selectedKind, this.selectedId, this.viewW, this.viewH, this.scrollLeft, this.scrollTop, this.selectionFrameBounds());
    }

    /** Clears the group node selection (and local link selection) through the backend channel. */
    override async clearSelection(): ReturnType<SurfaceViewBase['clearSelection']> {
        this.selectedNodeIds.clear();
        this.selectedLinkId = null;
        this.syncSelection();
        try {
            return await super.clearSelection();
        } catch {
            return { revision: 0, nodeIds: [], boundsX: 0, boundsY: 0, boundsWidth: 0, boundsHeight: 0 };
        }
    }

    /** Clears only the local link selection; the group node selection is untouched. */
    clearLinkSelection(): void {
        if (!this.selectedLinkId) return;
        this.selectedLinkId = null;
        this.syncSelection();
    }

    beginLinkPreview(fromSlot: Any, clientX: number, clientY: number): void {
        let svg = this.contentEl.querySelector('.veloxdev-ts-link-preview-svg') as SVGSVGElement | null;
        if (!svg) {
            svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
            svg.setAttribute('class', 'veloxdev-ts-link-preview-svg');
            svg.style.position = 'absolute';
            svg.style.left = '0';
            svg.style.top = '0';
            svg.style.width = this.linksEl.style.width || `${Math.max(1, this.lastFrame?.contentWidth ?? 1)}px`;
            svg.style.height = this.linksEl.style.height || `${Math.max(1, this.lastFrame?.contentHeight ?? 1)}px`;
            const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
            path.setAttribute('class', 'veloxdev-ts-link-preview-path');
            svg.appendChild(path);
            this.contentEl.insertBefore(svg, this.nodesEl);
        }
        this.updateLinkPreview(fromSlot, clientX, clientY);
    }

    updateLinkPreview(fromSlot: Any, clientX: number, clientY: number): void {
        const svg = this.contentEl.querySelector('.veloxdev-ts-link-preview-svg') as SVGSVGElement | null;
        const path = svg?.querySelector('.veloxdev-ts-link-preview-path') as SVGPathElement | null;
        const el = this.slotViews.get(fromSlot.runtimeId)?.element;
        if (!path || !el) return;
        if (svg) {
            svg.style.width = this.linksEl.style.width || `${Math.max(1, this.lastFrame?.contentWidth ?? 1)}px`;
            svg.style.height = this.linksEl.style.height || `${Math.max(1, this.lastFrame?.contentHeight ?? 1)}px`;
        }
        const contentRect = this.contentEl.getBoundingClientRect();
        const slotRect = el.getBoundingClientRect();
        const x0 = slotRect.left + slotRect.width / 2 - contentRect.left;
        const y0 = slotRect.top + slotRect.height / 2 - contentRect.top;
        const x3 = clientX - contentRect.left;
        const y3 = clientY - contentRect.top;
        const dx = Math.max(40, Math.abs(x3 - x0) * 0.5);
        path.setAttribute('d', `M ${x0} ${y0} C ${x0 + dx} ${y0}, ${x3 - dx} ${y3}, ${x3} ${y3}`);
    }

    endLinkPreview(): void {
        this.contentEl.querySelector('.veloxdev-ts-link-preview-svg')?.remove();
        for (const el of Array.from(this.stage.querySelectorAll('.veloxdev-ts-slot.drop-target'))) el.classList.remove('drop-target');
    }

    hitTestSlot(clientX: number, clientY: number): Any | null {
        const el = document.elementFromPoint(clientX, clientY) as HTMLElement | null;
        const slotEl = el?.closest('.veloxdev-ts-slot') as HTMLElement | null;
        if (!slotEl) return null;
        return this.slotModels.get(slotEl.dataset.veloxdevSlotId ?? '') ?? null;
    }

    setMinimapVisible(visible: boolean): void { this.minimap.setVisible(visible); }

    clearAll(): void {
        for (const view of this.nodeViews.values()) (view as Any).unmount();
        for (const view of this.slotViews.values()) (view as Any).unmount();
        for (const view of this.linkViews.values()) (view as Any).unmount();
        this.nodeViews.clear(); this.slotViews.clear(); this.linkViews.clear();
        this.nodeModels.clear(); this.slotModels.clear(); this.linkModels.clear();
        this.nodeGeo.clear(); this.selectedNodeIds.clear(); this.selectedLinkId = null; this.hoveredLinkId = null;
    }

    dispose(): void {
        for (const view of this.nodeViews.values()) (view as Any).unmount();
        for (const view of this.slotViews.values()) (view as Any).unmount();
        for (const view of this.linkViews.values()) (view as Any).unmount();
        (this.grid as Any).unmount?.();
        (this.minimap as Any).unmount?.();
        (this as Any).superDispose?.();
    }
}
