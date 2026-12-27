// Trimmed TypeScript demo: mirrors the generated item templates (260×180 cards, 18/14px slots,
// white cubic links, 40px grid with 28px rulers), the four-quadrant sample tree and info overlay.

import './styles.css';
import { TreeComponent, NodeComponent, SlotComponent, Anchor, Size, Offset, SlotChannel } from '@veloxdev/core-webassembly';
import { WorkflowTreeView } from './WorkflowTreeView.js';
import { createJsExportClient } from './host.js';

type Any = any;

interface NodeSpec {
    name: string; x: number; y: number; outputs: string[]; inputChannel: number;
}

const SAMPLE: NodeSpec[] = [
    { name: 'Lower-right (+x,+y)', x: 140, y: 140, outputs: ['False', 'True'], inputChannel: SlotChannel.OneSource },
    { name: 'Lower-left  (-x,+y)', x: -140, y: 140, outputs: ['Low', 'Zero', 'High'], inputChannel: SlotChannel.MultipleSources },
    { name: 'Upper-left  (-x,-y)', x: -140, y: -140, outputs: ['OpenAI', 'Ollama', 'Azure'], inputChannel: SlotChannel.OneSource },
    { name: 'Upper-right (+x,-y)', x: 140, y: -140, outputs: [], inputChannel: SlotChannel.MultipleBoth },
];

const fmt = (value: number): string => {
    const abs = Math.abs(value);
    if (!Number.isFinite(value)) return '0';
    if (abs < 10000) return String(Math.round(value));
    if (abs < 1000000) return `${Math.round(value / 1000 * 10) / 10}K`;
    return `${Math.round(value / 1000000 * 10) / 10}M`;
};

let cleanup: (() => void) | null = null;

export async function start(): Promise<void> {
    stop();
    const root = document.getElementById('velox-demo');
    if (!root) throw new Error('Missing #velox-demo root.');
    root.innerHTML = '';
    const page = document.createElement('div');
    page.className = 'veloxdev-ts-trim-shell';
    page.innerHTML = `
<header class="wf-topbar"><span class="wf-topbar-title">VeloxDev Workflow — TypeScript Trimmed Demo</span></header>
<main class="wf-body">
  <div class="wf-page">
    <div class="wf-canvas">
      <div class="veloxdev-ts-trim-surface" id="veloxdev-ts-trim-stage" tabindex="0"></div>
      <div class="veloxdev-wf-info">
        <div data-info="0"></div>
        <div data-info="1"></div>
        <div data-info="2"></div>
        <div data-info="3"></div>
        <div data-info="4"></div>
        <div data-info="5"></div>
        <button class="veloxdev-wf-info-copy" id="veloxdev-ts-trim-copy">复制</button>
      </div>
    </div>
  </div>
</main>`;
    root.appendChild(page);

    const stage = page.querySelector('#veloxdev-ts-trim-stage') as HTMLElement;
    const copyBtn = page.querySelector('#veloxdev-ts-trim-copy') as HTMLButtonElement;
    const infoLines = Array.from(page.querySelectorAll('[data-info]')) as HTMLElement[];
    const treeView = new WorkflowTreeView(stage, await createJsExportClient(), 'ts-trimmed');
    (treeView as Any).rulerReserve = 28;
    const tree = new TreeComponent();
    tree.initializeWorkflow();
    tree.layout.negativeOffset = new Offset(320, 260);

    let contextMenu: HTMLElement | null = null;
    const dismissMenu = (): void => { contextMenu?.remove(); contextMenu = null; };
    const showMenu = (x: number, y: number, items: { label: string; action: () => void; danger?: boolean }[]): void => {
        dismissMenu();
        const menu = document.createElement('div');
        menu.className = 'veloxdev-ts-context-menu';
        menu.style.left = `${x}px`;
        menu.style.top = `${y}px`;
        for (const item of items) {
            const btn = document.createElement('button');
            btn.textContent = item.label;
            if (item.danger) btn.className = 'danger';
            btn.addEventListener('click', () => { dismissMenu(); item.action(); });
            menu.appendChild(btn);
        }
        document.body.appendChild(menu);
        contextMenu = menu;
    };

    const refreshAfterStructureChange = async (): Promise<void> => {
        treeView.reconcileStructure();
        await treeView.sync(treeView.viewW, treeView.viewH);
        await treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes: true, includeLinks: true });
        updateInfo();
    };

    const deleteLink = async (link: Any): Promise<void> => {
        if (!link) return;
        link.getHelper().delete();
        treeView.clearLinkSelection();
        await refreshAfterStructureChange();
    };

    const deleteNode = async (node: Any): Promise<void> => {
        if (!node) return;
        node.getHelper().delete();
        await treeView.clearSelection();
        await refreshAfterStructureChange();
    };

    const deleteSelection = async (): Promise<void> => {
        const hovered = treeView.hoveredLinkId ? treeView.linkModels.get(treeView.hoveredLinkId) : null;
        if (hovered) { await deleteLink(hovered); return; }
        const selectedLink = treeView.selectedLinkId ? treeView.linkModels.get(treeView.selectedLinkId) : null;
        if (selectedLink) { await deleteLink(selectedLink); return; }
        const nodes = Array.from(treeView.selectedNodeIds)
            .map(id => treeView.nodeModels.get(id))
            .filter((node): node is Any => !!node);
        if (nodes.length === 0) return;
        const group = tree.selectGroup(nodes);
        if (group.count === 0) return;
        group.delete();
        await treeView.clearSelection();
        await refreshAfterStructureChange();
    };

    const historyStep = async (redo: boolean): Promise<void> => {
        try {
            await (redo ? tree.redoCommand : tree.undoCommand).execute();
        } catch {
            return;
        }
        await refreshAfterStructureChange();
    };

    let infoText = '';
    const updateInfo = (): void => {
        const frame = treeView.lastFrame as Any;
        const layout = tree.layout as Any;
        const scale = treeView.scaleX;
        const zoomPercent = scale > 0 ? 100 / scale : 100;
        const actual = layout.actualSize ?? { width: 0, height: 0 };
        const offset = layout.actualOffset ?? { horizontal: 0, vertical: 0 };
        const sx = treeView.scrollLeft, sy = treeView.scrollTop;
        const vw = treeView.viewW, vh = treeView.viewH;
        const visibleNodes = frame?.nodes?.length ?? tree.nodes.count;
        const visibleLinks = frame?.links?.length ?? tree.links.count;
        const lines = [
            `画布 ${fmt(actual.width)} × ${fmt(actual.height)}`,
            `视口(画布) ${fmt(sx)}, ${fmt(sy)}  ${fmt(vw)}×${fmt(vh)}`,
            `视口(世界) ${fmt(sx * scale)}, ${fmt(sy * scale)}  ${fmt(vw * scale)}×${fmt(vh * scale)}`,
            `缩放 ${Math.round(zoomPercent)}%  ·  Scale ${scale.toFixed(2)}`,
            `原点 ${fmt(offset.horizontal)}, ${fmt(offset.vertical)}`,
            `元素 节点 ${visibleNodes}/${tree.nodes.count} · 连线 ${visibleLinks}/${tree.links.count}`,
        ];
        for (let i = 0; i < infoLines.length; i++) infoLines[i].textContent = lines[i] ?? '';
        infoText = lines.join('\n');
    };

    for (const spec of SAMPLE) {
        const node = new NodeComponent() as Any;
        node.title = spec.name;
        node.outputNames = spec.outputs;
        node.anchor = new Anchor(spec.x, spec.y, 0);
        node.size = new Size(260, 180);
        node.designWidth = 260;
        node.designHeight = 180;
        node.parent = tree;
        tree.nodes.add(node);
        node.initializeWorkflow();

        const input = new SlotComponent() as Any;
        input.parent = node;
        input.portRole = 'input';
        input.channel = spec.inputChannel;
        input.anchor = new Anchor(spec.x + 11, spec.y + 108, 0);
        node.slots.add(input);
        input.initializeWorkflow();
        treeView.registerSlot(input);

        const count = spec.outputs.length;
        for (let i = 0; i < count; i++) {
            const output = new SlotComponent() as Any;
            output.parent = node;
            output.portRole = 'output';
            output.channel = SlotChannel.MultipleBoth;
            const y = 108 + (i - (count - 1) / 2) * 21;
            output.anchor = new Anchor(spec.x + 241, spec.y + y, 0);
            node.slots.add(output);
            output.initializeWorkflow();
            treeView.registerSlot(output);
        }
        treeView.registerNode(node, null);
    }

    treeView.onLinkContextMenu = (link, event) => {
        treeView.selectLink(link.runtimeId);
        showMenu(event.clientX, event.clientY, [{ label: 'Delete', danger: true, action: () => { void deleteLink(link); } }]);
    };
    treeView.onNodeContextMenu = (node, event) => {
        treeView.selectNode(node.runtimeId);
        showMenu(event.clientX, event.clientY, [{ label: 'Delete', danger: true, action: () => { void deleteNode(node); } }]);
    };
    treeView.onSlotPointerDown = (event, slot) => {
        if (event.button !== 0 || slot.portRole !== 'output') return;
        const source = slot;
        treeView.beginLinkPreview(source, event.clientX, event.clientY);
        const movePreview = (e: PointerEvent): void => {
            treeView.updateLinkPreview(source, e.clientX, e.clientY);
            for (const el of Array.from(stage.querySelectorAll('.veloxdev-ts-slot.drop-target'))) el.classList.remove('drop-target');
            const target = treeView.hitTestSlot(e.clientX, e.clientY);
            if (target && target.portRole === 'input' && target.parent !== source.parent) {
                treeView.slotViews.get(target.runtimeId)?.element?.classList.add('drop-target');
            }
        };
        const upPreview = (e: PointerEvent): void => {
            window.removeEventListener('pointermove', movePreview);
            window.removeEventListener('pointerup', upPreview);
            window.removeEventListener('pointercancel', upPreview);
            treeView.endLinkPreview();
            const target = treeView.hitTestSlot(e.clientX, e.clientY);
            if (!target || target.portRole !== 'input' || target.parent === source.parent) return;
            const existing = Array.from(tree.links as Iterable<any>).some(l => l.sender === source && l.receiver === target);
            if (existing) return;
            const helper = tree.getHelper();
            helper.sendConnection(source);
            helper.receiveConnection(target);
            void refreshAfterStructureChange();
        };
        window.addEventListener('pointermove', movePreview);
        window.addEventListener('pointerup', upPreview);
        window.addEventListener('pointercancel', upPreview);
    };

    treeView.bind(tree);
    treeView.onFrame = () => updateInfo();
    treeView.onSelectionChange = () => updateInfo();
    await treeView.sync(treeView.viewW, treeView.viewH);
    await treeView.refresh({ scrollX: 0, scrollY: 0, includeNodes: true, includeLinks: true });
    updateInfo();

    copyBtn.addEventListener('click', () => {
        void navigator.clipboard?.writeText?.(infoText);
        copyBtn.textContent = '已复制';
        window.setTimeout(() => { copyBtn.textContent = '复制'; }, 1200);
    });

    let drag: { node: Any; lastX: number; lastY: number } | null = null;
    let pan: { lastX: number; lastY: number } | null = null;
    const move = (e: PointerEvent): void => {
        if (drag) {
            const dx = e.clientX - drag.lastX;
            const dy = e.clientY - drag.lastY;
            drag.lastX = e.clientX;
            drag.lastY = e.clientY;
            const scale = tree.layout.scale;
            const world = drag.node.anchor.expand(scale);
            drag.node.anchor = new Anchor(world.horizontal + dx * scale.horizontal, world.vertical + dy * scale.vertical, world.layer);
            for (const slot of drag.node.slots as any[]) {
                const anchor = slot.anchor;
                slot.anchor = new Anchor(anchor.horizontal + dx, anchor.vertical + dy, anchor.layer);
                treeView.applySlotAnchor(slot.runtimeId, slot.anchor);
            }
            void treeView.sync(treeView.viewW, treeView.viewH)
                .then(() => treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes: true, includeLinks: true }));
            return;
        }
        if (pan) {
            const dx = e.clientX - pan.lastX;
            const dy = e.clientY - pan.lastY;
            pan.lastX = e.clientX;
            pan.lastY = e.clientY;
            void treeView.panBy(-dx, -dy, treeView.scrollLeft, treeView.scrollTop);
        }
    };
    const up = (): void => { drag = null; pan = null; stage.classList.remove('panning'); };
    treeView.onNodeDragStart = (event, node) => {
        drag = { node, lastX: event.clientX, lastY: event.clientY };
        (event.currentTarget as HTMLElement | null)?.setPointerCapture?.(event.pointerId);
    };
    let lastBlankDown: { time: number; x: number; y: number } | null = null;
    const stageDown = (e: PointerEvent): void => {
        dismissMenu();
        const target = e.target as HTMLElement;
        if (target.closest('.veloxdev-ts-trim-node') || target.closest('.veloxdev-ts-slot') || target.closest('button')) return;
        const blank = target === stage || target.classList.contains('veloxdev-ts-grid')
            || target.classList.contains('veloxdev-ts-grid-pattern') || target.classList.contains('veloxdev-ts-ruler');
        if (blank && (e.button === 0 || e.button === 2)) {
            const now = performance.now();
            const isDouble = !!lastBlankDown && now - lastBlankDown.time <= 450
                && Math.abs(e.clientX - lastBlankDown.x) <= 6 && Math.abs(e.clientY - lastBlankDown.y) <= 6;
            if (isDouble) {
                lastBlankDown = null;
                e.preventDefault();
                e.stopPropagation();
                void treeView.clearSelection();
                return;
            }
            lastBlankDown = { time: now, x: e.clientX, y: e.clientY };
        }
        if (e.button === 1 || (e.button === 0 && blank)) {
            e.preventDefault();
            pan = { lastX: e.clientX, lastY: e.clientY };
            stage.classList.add('panning');
            stage.focus({ preventScroll: true });
        }
    };
    const wheel = (e: WheelEvent): void => {
        e.preventDefault();
        if (e.ctrlKey || e.metaKey) void treeView.zoomBy(e.deltaY > 0 ? -120 : 120, treeView.scrollLeft, treeView.scrollTop, treeView.viewW, treeView.viewH);
        else if (e.shiftKey) void treeView.wheelBy(-e.deltaY, 0, treeView.scrollLeft, treeView.scrollTop);
        else void treeView.wheelBy(e.deltaX, -e.deltaY, treeView.scrollLeft, treeView.scrollTop);
    };
    const keydown = (e: KeyboardEvent): void => {
        if (e.key === 'Escape') {
            if (contextMenu) { dismissMenu(); return; }
            e.preventDefault();
            void treeView.escape().then(result => {
                if (result.action !== 1) treeView.clearLinkSelection();
            }).catch(() => undefined);
            return;
        }
        const target = e.target as HTMLElement | null;
        if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.tagName === 'SELECT' || target.isContentEditable)) return;
        if ((e.ctrlKey || e.metaKey) && !e.altKey) {
            const key = e.key.toLowerCase();
            if (key === 'z') { e.preventDefault(); void historyStep(e.shiftKey); return; }
            if (key === 'y' && !e.shiftKey) { e.preventDefault(); void historyStep(true); return; }
        }
        if (e.key === 'Delete' || e.key === 'Backspace') {
            e.preventDefault();
            void deleteSelection();
        }
    };
    const dismissOnClick = (e: MouseEvent): void => {
        if (contextMenu && !(e.target as HTMLElement).closest('.veloxdev-ts-context-menu')) dismissMenu();
    };
    window.addEventListener('click', dismissOnClick, true);
    window.addEventListener('keydown', keydown);
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
    window.addEventListener('pointercancel', up);
    stage.addEventListener('pointerdown', stageDown);
    stage.addEventListener('wheel', wheel, { passive: false });

    const resizeObserver = new ResizeObserver(() => {
        void treeView.sync(Math.max(1, stage.clientWidth), Math.max(1, stage.clientHeight))
            .then(() => treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes: false, includeLinks: false }));
    });
    resizeObserver.observe(stage);

    cleanup = () => {
        dismissMenu();
        window.removeEventListener('click', dismissOnClick, true);
        window.removeEventListener('keydown', keydown);
        window.removeEventListener('pointermove', move);
        window.removeEventListener('pointerup', up);
        window.removeEventListener('pointercancel', up);
        stage.removeEventListener('pointerdown', stageDown);
        stage.removeEventListener('wheel', wheel);
        resizeObserver.disconnect();
        treeView.dispose();
    };
}

export function stop(): void { cleanup?.(); cleanup = null; }

void start();
if ((import.meta as any).hot) (import.meta as any).hot.dispose(() => stop());
