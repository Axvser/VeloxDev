// Real-browser verification of the Core.WebAssembly backend commands exposed through the TypeScript SDK.
import {
    Anchor, Size, SlotChannel, TreeComponent, NodeComponent, SlotComponent,
    SurfaceViewBase,
} from '@veloxdev/core-webassembly';
import { createJsExportClient } from '../src/host.js';

interface RuntimeTestResult { name: string; ok: boolean; detail: string; }

async function run(): Promise<void> {
    const results: RuntimeTestResult[] = [];
    const check = (name: string, ok: boolean, detail = ''): void => {
        results.push({ name, ok, detail });
    };
    const assert = (name: string, condition: boolean, detail = ''): void => {
        check(name, condition, condition ? detail : `assertion failed${detail ? ': ' + detail : ''}`);
    };
    const sleep = (ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms));
    try {
        const client = await createJsExportClient('/wasm');
        const session = `runtime-${Date.now()}`;

        class ProbeSurface extends SurfaceViewBase {
            constructor() {
                super(client, session);
                this.rulerReserve = 24;
                this.viewportWidth = 800;
                this.viewportHeight = 600;
            }
        }

        const tree = new TreeComponent();
        tree.initializeWorkflow();
        const addNode = (x: number, y: number, w: number, h: number) => {
            const node = new NodeComponent();
            node.anchor = new Anchor(x, y, 0);
            node.size = new Size(w, h);
            return node;
        };
        const addSlot = (node: NodeComponent, x: number, y: number, channel: SlotChannel) => {
            const slot = new SlotComponent();
            slot.anchor = new Anchor(x, y, 0);
            slot.channel = channel;
            slot.parent = node;
            node.slots.add(slot);
            return slot;
        };
        const n1 = addNode(100, 80, 200, 120);
        const n2 = addNode(420, 220, 180, 100);
        const n3 = addNode(700, 220, 180, 100);
        const s1 = addSlot(n1, 200, 140, SlotChannel.OneTarget);
        const s1b = addSlot(n1, 220, 140, SlotChannel.OneBoth);
        const s2 = addSlot(n2, 420, 220, SlotChannel.OneSource);
        const s3 = addSlot(n3, 700, 220, SlotChannel.OneTarget);
        for (const node of [n1, n2, n3]) {
            node.parent = tree;
            tree.nodes.add(node);
            node.initializeWorkflow();
        }
        const link = tree.connect(s1, s2);
        const surface = new ProbeSurface();
        surface.bindTree(tree);
        await surface.syncModel(800, 600);

        // Core SlotHitTestEx / LinkHitTestEx through the real WASM backend.
        const slotHit = await surface.hitTestSlot(201, 141);
        assert('hitTestSlot nearest hit and owner node', slotHit.slotId === s1.runtimeId && slotHit.nodeId === n1.runtimeId,
            JSON.stringify(slotHit));
        const slotMiss = await surface.hitTestSlot(0, 0);
        assert('hitTestSlot miss serializes explicit null', slotMiss.slotId === null && slotMiss.nodeId === null,
            JSON.stringify(slotMiss));
        const linkHit = await surface.hitTestLink(310, 180, 12);
        assert('hitTestLink uses published Core curve', linkHit.linkId === link.runtimeId, JSON.stringify(linkHit));
        const linkMiss = await surface.hitTestLink(100, 500);
        assert('hitTestLink miss serializes explicit null', linkMiss.linkId === null, JSON.stringify(linkMiss));

        // Syncing new geometry changes the next hit test (wrapper sync ordering).
        s1.anchor = new Anchor(300, 300, 0);
        const movedMiss = await surface.hitTestSlot(201, 141);
        const movedHit = await surface.hitTestSlot(300, 300);
        assert('surface sync precedes hit test', movedMiss.slotId === null && movedHit.slotId === s1.runtimeId,
            JSON.stringify({ movedMiss, movedHit }));
        s1.anchor = new Anchor(200, 140, 0);

        // Core connection capability and same-node check.
        const validCheck = await surface.connectionCheck(s1b.runtimeId, s2.runtimeId);
        assert('connectionCheck valid pair', validCheck.valid && validCheck.reasonName === 'None', JSON.stringify(validCheck));
        const duplicateCheck = await surface.connectionCheck(s1.runtimeId, s2.runtimeId);
        assert('connectionCheck duplicate pair rejected by rule',
            !duplicateCheck.valid && duplicateCheck.reason === 4 && duplicateCheck.reasonName === 'RejectedByRule',
            JSON.stringify(duplicateCheck));
        const sameNode = await surface.connectionCheck(s1.runtimeId, s1b.runtimeId);
        assert('connectionCheck same node reason', !sameNode.valid && sameNode.reason === 3 && sameNode.reasonName === 'SameNode',
            JSON.stringify(sameNode));
        const cannotReceive = await surface.connectionCheck(s1.runtimeId, s3.runtimeId);
        assert('connectionCheck receiver capability', !cannotReceive.valid && cannotReceive.reasonName === 'ReceiverCannotReceive',
            JSON.stringify(cannotReceive));
        const cannotSend = await surface.connectionCheck(s2.runtimeId, s1b.runtimeId);
        assert('connectionCheck sender capability', !cannotSend.valid && cannotSend.reasonName === 'SenderCannotSend',
            JSON.stringify(cannotSend));

        // Core NodeGroup bounds and fork plan.
        const bounds = await surface.groupBounds({ nodeIds: [n1.runtimeId, n2.runtimeId], margin: 5 });
        assert('groupBounds with margin',
            bounds.count === 2 && Math.abs(bounds.x - 95) < 1e-6 && Math.abs(bounds.y - 75) < 1e-6
            && Math.abs(bounds.width - 510) < 1e-6 && Math.abs(bounds.height - 250) < 1e-6,
            JSON.stringify(bounds));
        const plan = await surface.forkPlan({ nodeIds: [n1.runtimeId, n2.runtimeId], offsetX: 30, offsetY: 40 });
        assert('forkPlan selects nodes in tree order and internal links',
            plan.nodeIds.length === 2 && plan.nodeIds[0] === n1.runtimeId && plan.nodeIds[1] === n2.runtimeId
            && plan.linkIds.length === 1 && plan.linkIds[0] === link.runtimeId
            && plan.offsetX === 30 && plan.offsetY === 40,
            JSON.stringify(plan));

        // Core minimap fit/mapping/navigation.
        const minimap = await surface.minimapMap({
            width: 200, height: 140, availableRight: 800, availableTop: 24, availableBottom: 600,
            scrollX: 24, scrollY: 24, x: 80, y: 60,
        });
        assert('minimap placement and nodes',
            Math.abs(minimap.minimapX - 588) < 1e-6 && Math.abs(minimap.minimapY - 36) < 1e-6
            && minimap.nodes.length === 3 && minimap.scale > 0,
            JSON.stringify({ x: minimap.minimapX, y: minimap.minimapY, nodes: minimap.nodes.length, scale: minimap.scale }));
        assert('minimap viewport mapping and navigation',
            minimap.mappedViewportWidth > 0 && minimap.localX !== null && minimap.localY !== null
            && minimap.scrollX !== null && minimap.scrollY !== null && minimap.scrollX >= 0 && minimap.scrollY >= 0,
            JSON.stringify({ vp: minimap.mappedViewportWidth, localX: minimap.localX, scrollX: minimap.scrollX }));
        assert('minimap hides selection frame before group selection', minimap.hasSelectionFrame === false,
            JSON.stringify({ hasSelectionFrame: minimap.hasSelectionFrame }));
        await surface.setSelection([n1.runtimeId, n2.runtimeId]);
        const minimapSelected = await surface.minimapMap({
            width: 200, height: 140, availableRight: 800, availableTop: 24, availableBottom: 600,
        });
        assert('minimap maps the group selection frame',
            minimapSelected.hasSelectionFrame === true
            && minimapSelected.selectionX === 88 && minimapSelected.selectionY === 68
            && minimapSelected.selectionWidth === 524 && minimapSelected.selectionHeight === 264
            && minimapSelected.mappedSelectionWidth > 0 && minimapSelected.mappedSelectionHeight > 0,
            JSON.stringify({
                has: minimapSelected.hasSelectionFrame,
                bounds: [minimapSelected.selectionX, minimapSelected.selectionY,
                    minimapSelected.selectionWidth, minimapSelected.selectionHeight],
                mapped: [minimapSelected.mappedSelectionWidth, minimapSelected.mappedSelectionHeight],
            }));
        await surface.clearSelection();

        // Real Core overflow ticker: command response resolves before queued browser-frame events, then frames advance monotonically.
        const order: string[] = [];
        const overflowEvents: Array<{ scrollX: number; frameId: number; at: number }> = [];
        const unsubscribe = client.on('surface.overflow', (payload: any) => {
            order.push('event');
            overflowEvents.push({
                scrollX: Number(payload?.scrollX ?? 0),
                frameId: Number(payload?.frame?.frameId ?? 0),
                at: performance.now(),
            });
        });
        const started = performance.now();
        const overflowResponse = await surface.overflow({ x: 1000, y: 0, width: 100, height: 50 }, 3);
        order.push('response');
        const responseFrameId = overflowResponse.frame?.frameId ?? 0;
        const deadline = performance.now() + 600;
        while (overflowEvents.length < 2 && performance.now() < deadline) await sleep(16);
        await surface.clearOverflowRequest();
        unsubscribe();
        assert('overflow response precedes queued frame events', order[0] === 'response',
            JSON.stringify(order.slice(0, 4)));
        // The immediate step's OverflowStepped event is queued during the command (frameId 1) and delivered on the
        // next browser frame after the response (frameId 2); later ticker frames must keep advancing monotonically.
        assert('overflow ticker emits ordered advancing frames after response', overflowEvents.length >= 2
            && overflowEvents.some(e => e.frameId > responseFrameId)
            && overflowEvents.every((e, i) => i === 0 || e.frameId > overflowEvents[i - 1].frameId)
            && overflowEvents.every((e, i) => i === 0 || e.scrollX >= overflowEvents[i - 1].scrollX),
            JSON.stringify({ responseFrameId, events: overflowEvents.slice(0, 4), elapsed: Math.round(performance.now() - started) }));

        await client.disposeSurface(session).catch(() => undefined);
    } catch (error) {
        check('runtime test harness completed without exception', false,
            error instanceof Error ? `${error.message}\n${error.stack ?? ''}` : String(error));
    }
    (window as any).__runtimeTestResult = { done: true, results };
    const out = document.getElementById('out');
    if (out) out.textContent = JSON.stringify({ done: true, results }, null, 2);
}

void run();
