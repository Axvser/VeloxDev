import test from 'node:test';
import assert from 'node:assert/strict';
import { pathToFileURL } from 'node:url';
import path from 'node:path';

const moduleUrl = pathToFileURL(path.resolve(
    path.dirname(new URL(import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1')),
    '../../../../../Core/VeloxDev.Core.WebAssembly/wwwroot/veloxdev.webassembly.js')).href;

const sdk = await import(moduleUrl);

test('geometry collapse and expand are inverse for a normal scale', () => {
    const anchor = new sdk.Anchor(100, 50, 2);
    const scale = new sdk.Scale(0.5, 0.5);
    const collapsed = anchor.collapse(scale);
    assert.deepEqual([collapsed.horizontal, collapsed.vertical, collapsed.layer], [200, 100, 2]);
    const restored = collapsed.expand(scale);
    assert.deepEqual([restored.horizontal, restored.vertical], [100, 50]);
    assert.equal(scale.horizontal, 0.5);
});

test('CanvasLayout recomputes actual size and raises hooks in C# order', () => {
    const layout = new sdk.CanvasLayout();
    const events = [];
    layout.onScaleChanging = () => events.push('changing');
    layout.onScaleChanged = () => events.push('changed');
    layout.propertyChanging.add(a => events.push(`event:${a.propertyName}`));
    layout.propertyChanged.add(a => events.push(`event:${a.propertyName}:actual=${layout.actualSize.width}`));

    layout.negativeOffset = new sdk.Offset(100, 0);
    layout.scale = new sdk.Scale(0.5, 0.5);

    assert.equal(layout.actualSize.width, (1920 + 100) * 2);
    assert.deepEqual(events, [
        'event:NegativeOffset',
        'event:ActualOffset',
        'event:ActualOffset:actual=2020',
        'event:ActualSize:actual=2020',
        'event:NegativeOffset:actual=2020',
        'event:Scale',
        'changing',
        'changed',
        'event:ActualSize:actual=4040',
        'event:Scale:actual=4040',
    ]);
});

test('ObservableObject property protocol and no-op equality guard', () => {
    class Subject extends sdk.ObservableObject {
        #value = 1;
        get value() { return this.#value; }
        set value(next) {
            if (this.#value === next) return;
            const old = this.#value;
            this.raisePropertyChanging('Value', old, next);
            this.onValueChanging(old, next);
            this.#value = next;
            this.onValueChanged(old, next);
            this.raisePropertyChanged('Value', old, next);
        }
        onValueChanging() { this.log.push('generic-changing'); }
        onValueChanged() { this.log.push('generic-changed'); }
        log = [];
        onValueChangingHook() { }
        onValueChangedHook() { }
    }
    class Hooks extends Subject {
        onValueChanging() { this.onValueChangingHook(); }
        onValueChanged() { this.onValueChangedHook(); }
    }
    const subject = new Hooks();
    const log = [];
    subject.onValueChangingHook = () => log.push('specific-changing');
    subject.onValueChangedHook = () => log.push('specific-changed');
    subject.propertyChanging.add(a => log.push(`event-changing:${a.oldValue}->${a.newValue}`));
    subject.propertyChanged.add(a => log.push(`event-changed:${a.newValue}`));

    subject.value = 1;
    assert.deepEqual(log, [], 'equal assignment must not raise anything');

    subject.value = 2;
    assert.deepEqual(log, [
        'event-changing:1->2',
        'specific-changing',
        'specific-changed',
        'event-changed:2',
    ]);
});

test('NodeComponent hooks, collapse getter, helpers and idempotent initialization', () => {
    class ProbeNode extends sdk.NodeComponent {
        hooks = [];
        coreRuns = 0;
        initializeWorkflowCore() { this.coreRuns++; }
        onAnchorChanging() { this.hooks.push('anchor-changing'); }
        onAnchorChanged() { this.hooks.push('anchor-changed'); }
    }

    const tree = new sdk.TreeComponent();
    const node = new ProbeNode();
    node.parent = tree;
    node.initializeWorkflow();
    node.initializeWorkflow();
    assert.equal(node.coreRuns, 1);

    tree.layout.scale = new sdk.Scale(0.5, 0.5);
    node.anchor = new sdk.Anchor(100, 50, 0);
    assert.equal(node.anchor.horizontal, 200, 'view anchor is world / scale');
    assert.deepEqual(node.hooks, ['anchor-changing', 'anchor-changed']);

    tree.layout.scale = new sdk.Scale(1, 1);
    assert.equal(node.anchor.horizontal, 100, 'stored world anchor survives scale changes');

    let installed = 0;
    class CustomHelper extends sdk.NodeHelper {
        onInstall() { installed++; }
    }
    const helper = new CustomHelper();
    node.setHelper(helper);
    assert.equal(node.getHelper(), helper);
    assert.equal(installed, 1);
    node.setHelper(helper);
    assert.equal(installed, 1, 'installing the same helper is a no-op');
});

test('tree, slots, links, virtual link and undo/redo helpers preserve model semantics', async () => {
    class ProbeSlot extends sdk.SlotComponent {
        createRuns = 0;
        initializeWorkflowCore() { this.createRuns++; }
    }

    const tree = new sdk.TreeComponent();
    tree.initializeWorkflow();
    const a = new sdk.NodeComponent();
    const b = new sdk.NodeComponent();
    const slotA = new ProbeSlot();
    slotA.parent = a;
    a.slots.add(slotA);
    const slotB = new ProbeSlot();
    slotB.parent = b;
    b.slots.add(slotB);
    await tree.createNodeCommand.executeAsync(a);
    await tree.createNodeCommand.executeAsync(b);
    assert.equal(tree.nodes.count, 2);
    assert.equal(a.parent, tree);

    a.slots.get(0).channel = sdk.SlotChannel.MultipleBoth;
    b.slots.get(0).channel = sdk.SlotChannel.MultipleBoth;
    await tree.sendConnectionCommand.executeAsync(a.slots.get(0));
    assert.ok(tree.virtualLink?.sender);
    await tree.receiveConnectionCommand.executeAsync(b.slots.get(0));
    assert.equal(tree.links.count, 1);
    assert.equal(a.slots.get(0).targets.count, 1);
    assert.equal(b.slots.get(0).sources.count, 1);

    const removed = tree.links.get(0);
    await removed.deleteCommand.executeAsync();
    assert.equal(tree.links.count, 0);
    assert.equal(a.slots.get(0).targets.count, 0);

    const undoLog = [];
    await tree.submitCommand.executeAsync({ redo: () => undoLog.push('redo'), undo: () => undoLog.push('undo') });
    await tree.undoCommand.executeAsync();
    await tree.redoCommand.executeAsync();
    assert.deepEqual(undoLog, ['redo', 'undo', 'redo'], 'submit runs redo immediately, matching Core StandardSubmit');
});

test('VeloxCommand bounds concurrency and reports lifecycle events', async () => {
    const events = [];
    let release;
    const gate = new Promise(resolve => { release = resolve; });
    const command = new sdk.VeloxCommand(async (parameter) => {
        events.push(`run:${parameter}`);
        if (parameter === 1) await gate;
    }, null, 1);
    command.started.add(a => events.push(`started:${a.parameter}`));
    command.completed.add(a => events.push(`completed:${a.parameter}`));
    command.enqueued.add(a => events.push(`enqueued:${a.parameter}`));
    command.dequeued.add(a => events.push(`dequeued:${a.parameter}`));
    command.exited.add(a => events.push(`exited:${a.parameter}`));

    const first = command.executeAsync(1);
    const second = command.executeAsync(2);
    assert.equal(command.activeCount, 1);
    assert.equal(command.queuedCount, 1);
    release();
    await Promise.all([first, second]);
    assert.deepEqual(events, [
        'started:1', 'run:1', 'enqueued:2',
        'completed:1', 'exited:1', 'dequeued:2', 'started:2',
        'run:2', 'completed:2', 'exited:2',
    ]);
});

test('snapshotSurface serializes layout, world geometry, slots and visible links', () => {
    const tree = new sdk.TreeComponent();
    tree.initializeWorkflow();
    tree.layout.scale = new sdk.Scale(0.5, 0.5);
    const node = new sdk.NodeComponent();
    node.anchor = new sdk.Anchor(100, 20, 0);
    node.size = new sdk.Size(200, 100);
    node.slots.add(new sdk.SlotComponent());
    const other = new sdk.NodeComponent();
    other.slots.add(new sdk.SlotComponent());
    tree.nodes.add(node);
    tree.nodes.add(other);
    node.parent = tree;
    other.parent = tree;
    const link = tree.connect(node.slots.get(0), other.slots.get(0));

    const snapshot = sdk.snapshotSurface(tree, { viewportWidth: 800, viewportHeight: 600, rulerReserve: 28 });
    assert.equal(snapshot.nodes.length, 2);
    assert.equal(snapshot.nodes[0].anchorX, 100, 'snapshot carries world anchor, backend applies scale');
    assert.equal(snapshot.nodes[0].width, 200);
    assert.equal(snapshot.nodes[0].slots.length, 1);
    assert.equal(snapshot.links.length, 1);
    assert.equal(snapshot.links[0].id, link.runtimeId);
});

test('InMemoryTransport, WebAssemblyClient and event subscriptions work without a browser', async () => {
    const transport = new sdk.InMemoryTransport()
        .register('runtime.info', () => ({ name: 'VeloxDev.Core.WebAssembly', version: 'test', events: true }))
        .register('echo', payload => payload);
    const client = sdk.WebAssemblyClient.attach(transport);
    const info = await client.info();
    assert.equal(info.name, 'VeloxDev.Core.WebAssembly');
    assert.deepEqual(await client.call('echo', { value: 3 }), { value: 3 });

    const received = [];
    const dispose = client.on('tick', payload => received.push(payload));
    sdk.dispatchToTs('tick', JSON.stringify({ n: 1 }));
    dispose();
    sdk.dispatchToTs('tick', JSON.stringify({ n: 2 }));
    assert.deepEqual(received, [{ n: 1 }]);
});

test('ViewComponent lifecycle hooks run in order and dispose releases listeners', () => {
    const log = [];
    class ProbeView extends sdk.ViewComponent {
        onInitialized() { log.push('initialized'); }
        render() { log.push('render'); }
        onAfterRender(first) { log.push(`after:${first}`); }
        onBeforeDispose() { log.push('before-dispose'); }
        onDispose() { log.push('dispose'); }
    }
    const view = new ProbeView();
    view.initialize();
    view.initialize();
    assert.deepEqual(log, ['initialized', 'render', 'after:true']);
    view.dispose();
    assert.deepEqual(log, ['initialized', 'render', 'after:true', 'before-dispose', 'dispose']);
    assert.equal(view.isDisposed, true);
});

test('GC: unchanged properties allocate nothing in the hot path', () => {
    if (typeof global.gc !== 'function') return;
    const node = new sdk.NodeComponent();
    const anchor = new sdk.Anchor(10, 20, 0);
    node.anchor = anchor;
    const size = new sdk.Size(100, 50);
    node.size = size;
    const pool = new sdk.ObjectPool(() => ({ marker: 0 }), item => { item.marker = 0; }, 4);
    const item = pool.acquire();
    global.gc();
    const before = process.memoryUsage().heapUsed;
    for (let i = 0; i < 50_000; i++) {
        node.anchor = anchor;
        node.size = size;
        pool.release(item);
        pool.acquire();
    }
    global.gc();
    const after = process.memoryUsage().heapUsed;
    assert.ok(after - before < 256 * 1024, `expected bounded allocation, got ${after - before} bytes`);
});


function makeSlotNode(tree, x = 0, y = 0) {
    const node = new sdk.NodeComponent();
    node.anchor = new sdk.Anchor(x, y, 0);
    node.size = new sdk.Size(100, 80);
    const slot = new sdk.SlotComponent();
    slot.anchor = new sdk.Anchor(10, 10, 0);
    slot.channel = sdk.SlotChannel.MultipleBoth;
    node.slots.add(slot);
    slot.parent = node;
    tree.nodes.add(node);
    node.parent = tree;
    return { node, slot };
}

test('connection preview follows Core capabilities, checks, vetoes and event order', async () => {
    const tree = new sdk.TreeComponent();
    tree.initializeWorkflow();
    const a = makeSlotNode(tree, 0, 0);
    const b = makeSlotNode(tree, 300, 0);
    const c = makeSlotNode(tree, 600, 0);
    const helper = tree.getHelper();
    const log = [];
    helper.previewChanged.add(e => log.push(`preview:${e.state}:${e.receiver === null ? 'null' : e.receiver === b.slot ? 'b' : e.receiver === c.slot ? 'c' : '?'}:${e.check?.reasonName ?? 'null'}`));
    helper.previewValidating.add(e => { log.push(`validating:${e.receiver === b.slot ? 'b' : 'c'}`); });

    a.slot.channel = sdk.SlotChannel.MultipleSources; // cannot send
    await tree.sendConnectionCommand.executeAsync(a.slot);
    assert.equal(helper.connectionSender, null);
    assert.equal(helper.previewState, sdk.ConnectionPreviewState.None);

    a.slot.channel = sdk.SlotChannel.OneTarget;
    await tree.sendConnectionCommand.executeAsync(a.slot);
    assert.equal(helper.connectionSender, a.slot);
    assert.equal(helper.previewState, sdk.ConnectionPreviewState.Started);
    assert.equal(a.slot.state & sdk.SlotState.PreviewSender, sdk.SlotState.PreviewSender);
    assert.equal(tree.virtualLink?.isVisible, true);

    const aOther = new sdk.SlotComponent();
    aOther.channel = sdk.SlotChannel.MultipleBoth;
    a.node.slots.add(aOther);
    aOther.parent = a.node;
    helper.setPreviewReceiver(aOther); // same node candidate
    assert.equal(helper.previewState, sdk.ConnectionPreviewState.InvalidTarget);
    assert.equal(helper.previewCheck.reasonName, 'SameNode');

    helper.setPreviewReceiver(b.slot);
    assert.equal(helper.previewState, sdk.ConnectionPreviewState.ValidTarget);
    assert.equal(b.slot.state & sdk.SlotState.PreviewReceiver, sdk.SlotState.PreviewReceiver);
    assert.equal(a.slot.state & sdk.SlotState.PreviewReceiver, 0);
    helper.setPreviewReceiver(b.slot); // same candidate is a no-op
    assert.deepEqual(log, [
        'preview:1:null:null',
        'preview:3:?:SameNode',
        'validating:b',
        'preview:2:b:None',
    ]);
    log.length = 0;

    // PreviewValidating can reject a framework-valid candidate for preview only.
    const stopVeto = helper.previewValidating.add(e => {
        if (e.receiver === c.slot) {
            e.check = { valid: false, reason: sdk.ConnectionRejectReason.RejectedByHost, reasonName: 'RejectedByHost', message: 'async check' };
        }
    });
    helper.setPreviewReceiver(c.slot);
    assert.equal(helper.previewState, sdk.ConnectionPreviewState.InvalidTarget);
    assert.equal(helper.previewCheck.reasonName, 'RejectedByHost');
    stopVeto.dispose();

    // Release veto leaves the click unconnected and resets the preview.
    const stopConnecting = helper.connecting.add(e => { e.handle.preventDefault = true; });
    await tree.receiveConnectionCommand.executeAsync(b.slot);
    assert.equal(tree.links.count, 0);
    assert.equal(helper.connectionSender, null);
    assert.equal(helper.previewState, sdk.ConnectionPreviewState.None);
    stopConnecting.dispose();

    // Successful receive: LinkAdded then Connected then preview None, matching Core StandardReceiveConnection.
    const flow = [];
    helper.linkAdded.add(l => flow.push(`linkAdded:${l.runtimeId}`));
    helper.connected.add(() => flow.push('connected'));
    helper.previewChanged.add(e => { if (e.state === sdk.ConnectionPreviewState.None) flow.push('preview:none'); });
    await tree.sendConnectionCommand.executeAsync(a.slot);
    helper.setPreviewReceiver(b.slot);
    await tree.receiveConnectionCommand.executeAsync(b.slot);
    assert.equal(tree.links.count, 1);
    assert.deepEqual(flow, [
        `linkAdded:${tree.links.get(0).runtimeId}`,
        'connected',
        'preview:none',
    ]);
    assert.equal(a.slot.state & sdk.SlotState.PreviewSender, 0);
    assert.equal(b.slot.state & sdk.SlotState.PreviewReceiver, 0);
    assert.equal(a.slot.targets.count, 1);
    assert.equal(b.slot.sources.count, 1);
});

test('smart cleanup, channel change and undo keep Core operation ordering', async () => {
    const tree = new sdk.TreeComponent();
    tree.initializeWorkflow();
    const a = makeSlotNode(tree, 0, 0);
    const b = makeSlotNode(tree, 300, 0);
    const c = makeSlotNode(tree, 600, 0);
    a.slot.channel = sdk.SlotChannel.OneTarget;
    b.slot.channel = sdk.SlotChannel.OneSource;
    c.slot.channel = sdk.SlotChannel.MultipleBoth;
    const oldLink = tree.connect(a.slot, b.slot);
    const helper = tree.getHelper();
    const log = [];
    helper.linkRemoved.add(l => log.push(l === oldLink ? 'removed:old' : 'removed:new'));
    helper.linkAdded.add(l => log.push(l === oldLink ? 'added:old' : 'added:new'));
    helper.connected.add(() => log.push('connected'));

    await tree.sendConnectionCommand.executeAsync(a.slot);
    helper.setPreviewReceiver(c.slot);
    log.length = 0;
    await tree.receiveConnectionCommand.executeAsync(c.slot);
    assert.deepEqual(log, ['removed:old', 'added:new', 'connected']);
    const newLink = tree.links.get(0);
    assert.notEqual(newLink, oldLink);
    assert.equal(a.slot.targets.count, 1);
    assert.equal(b.slot.sources.count, 0);
    assert.equal(c.slot.sources.count, 1);
    assert.equal(oldLink.isVisible, false);
    assert.equal(newLink.isVisible, true);

    log.length = 0;
    await tree.undoCommand.executeAsync();
    assert.deepEqual(log, ['removed:new', 'added:old']);
    assert.equal(tree.links.count, 1);
    assert.equal(tree.links.get(0), oldLink);

    log.length = 0;
    await tree.redoCommand.executeAsync();
    assert.deepEqual(log, ['removed:old', 'added:new']);
    assert.equal(tree.links.get(0), newLink);

    // Channel change tears down connections and is one undoable step.
    const channelLog = [];
    a.slot.getHelper().channelChanged.add(e => channelLog.push(`${e.from}->${e.to}`));
    log.length = 0;
    await a.slot.setChannelCommand.executeAsync(sdk.SlotChannel.OneSource);
    assert.equal(tree.links.count, 0);
    assert.equal(a.slot.targets.count, 0);
    assert.equal(newLink.isVisible, false);
    assert.deepEqual(channelLog, [`${sdk.SlotChannel.OneTarget}->${sdk.SlotChannel.OneSource}`]);
    await tree.undoCommand.executeAsync();
    assert.equal(a.slot.channel, sdk.SlotChannel.OneTarget);
    assert.equal(tree.links.count, 1);
    assert.equal(tree.links.get(0), newLink);
});

test('node group bounds, move scale, delete and NodeMoveGesture are atomic and ordered', async () => {
    const tree = new sdk.TreeComponent();
    tree.initializeWorkflow();
    tree.layout.scale = new sdk.Scale(0.5, 0.5);
    const a = makeSlotNode(tree, 100, 50);
    const b = makeSlotNode(tree, 400, 250);
    const outside = makeSlotNode(tree, 2000, 2000);
    a.slot.channel = sdk.SlotChannel.MultipleBoth;
    b.slot.channel = sdk.SlotChannel.MultipleBoth;

    const link = tree.connect(a.slot, b.slot);
    const group = tree.selectGroup([a.node, b.node], 10);
    assert.equal(group.count, 2);
    assert.deepEqual(
        [group.bounds.horizontal, group.bounds.vertical, group.bounds.width, group.bounds.height],
        [190, 90, 820, 580]);

    const viewport = new sdk.Viewport(0, 0, 1200, 1000);
    assert.deepEqual(tree.selectGroup(viewport).nodes, [a.node, b.node]);
    assert.deepEqual(tree.selectGroup(new sdk.Viewport(200, 100, 100, 100)).nodes, [a.node]);

    // Moving uses canvas-local deltas scaled into world anchors.
    assert.equal(group.move(new sdk.Offset(20, -10)), 2);
    assert.deepEqual([a.node.anchor.horizontal, a.node.anchor.vertical], [220, 90]);
    assert.deepEqual([b.node.anchor.horizontal, b.node.anchor.vertical], [820, 490]);

    const gesture = sdk.NodeMoveGesture.begin(tree, [a.node]);
    a.node.getHelper().move(new sdk.Offset(10, 10));
    assert.equal(gesture.commit(), true);
    assert.equal(a.node.anchor.horizontal, 230);
    await tree.undoCommand.executeAsync();
    assert.equal(a.node.anchor.horizontal, 220);
    await tree.redoCommand.executeAsync();
    assert.equal(a.node.anchor.horizontal, 230);

    const order = [];
    tree.getHelper().linkRemoved.add(() => order.push('linkRemoved'));
    a.node.getHelper().deleted.add(() => order.push('nodeDeleted'));
    b.node.getHelper().deleted.add(() => order.push('nodeDeleted'));
    const removed = group.delete();
    assert.equal(removed, 2);
    assert.equal(tree.nodes.count, 1);
    assert.equal(tree.links.count, 0);
    assert.deepEqual(order, ['linkRemoved', 'nodeDeleted', 'nodeDeleted']);
    assert.equal(link.isVisible, false);

    await tree.undoCommand.executeAsync();
    assert.equal(tree.nodes.count, 3);
    assert.deepEqual(tree.nodes.toArray().map(n => n === a.node ? 'a' : n === b.node ? 'b' : 'outside'), ['a', 'b', 'outside']);
    assert.equal(tree.links.count, 1);
    assert.equal(tree.links.get(0), link);
    assert.equal(link.isVisible, true);
    assert.equal(a.slot.parent, a.node);
    assert.equal(b.slot.parent, b.node);
});

test('single node/slot/link deletion undo is atomic and keeps preview state bits', async () => {
    const tree = new sdk.TreeComponent();
    tree.initializeWorkflow();
    const a = makeSlotNode(tree, 0, 0);
    const b = makeSlotNode(tree, 300, 0);
    const c = makeSlotNode(tree, 600, 0);
    const link = tree.connect(a.slot, b.slot);

    await b.slot.deleteCommand.executeAsync();
    assert.equal(tree.links.count, 0);
    assert.equal(b.node.slots.count, 0);
    await tree.undoCommand.executeAsync();
    assert.equal(b.node.slots.count, 1);
    assert.equal(tree.links.count, 1);
    assert.equal(tree.links.get(0), link);

    // Preview bits survive UpdateState while connection endpoints add Sender/Receiver.
    b.slot.state = b.slot.state | sdk.SlotState.PreviewSender;
    b.slot.getHelper().updateState();
    assert.equal(b.slot.state & sdk.SlotState.PreviewSender, sdk.SlotState.PreviewSender);
    assert.equal(b.slot.state & sdk.SlotState.Receiver, sdk.SlotState.Receiver);

    await link.deleteCommand.executeAsync();
    assert.equal(tree.links.count, 0);
    assert.equal(link.isVisible, false);
    await tree.undoCommand.executeAsync();
    assert.equal(tree.links.get(0), link);
    assert.equal(link.isVisible, true);

    await a.node.deleteCommand.executeAsync();
    assert.equal(tree.nodes.count, 2);
    assert.equal(tree.links.count, 0);
    await tree.undoCommand.executeAsync();
    assert.equal(tree.nodes.count, 3);
    assert.equal(tree.links.count, 1);
    assert.equal(a.slot.parent, a.node);
});
