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


class FakeTickDriver {
    constructor() { this.current = null; this.last = null; this.attachCount = 0; this.detachCount = 0; }
    attach(callback) { this.current = callback; this.last = callback; this.attachCount++; }
    detach() { this.current = null; this.detachCount++; }
    fire(timestampMs) { if (!this.current) return false; this.current(timestampMs); return true; }
    fireStale(timestampMs) { if (!this.last) return false; this.last(timestampMs); return true; }
}

test('TS tick channel uses one host-driven pump with lifecycle and stage ordering', () => {
    const channel = `ts-tick-order-${Math.random()}`;
    const driver = new FakeTickDriver();
    const events = [];
    const probe = (name, order, handledUpdate = false) => ({
        order,
        invokeAwake() { events.push(`awake:${name}`); },
        invokeStart() { events.push(`start:${name}`); },
        invokeFixedUpdate() { events.push(`fixed:${name}`); },
        invokeUpdate(e) { events.push(`update:${name}`); if (handledUpdate) e.handled = true; },
        invokeLateUpdate() { events.push(`late:${name}`); },
        invokeExit() { events.push(`exit:${name}`); },
    });
    const a = probe('a', 2);
    const b = probe('b', 1, true);
    try {
        sdk.TickManager.setTargetFPS(60, channel);
        sdk.TickManager.setFixedUpdateInterval(5, channel);
        sdk.TickManager.setFrameDriver(driver, channel);
        sdk.TickManager.registerBehaviour(a, channel, { order: 2 });
        sdk.TickManager.registerBehaviour(b, channel, { order: 1 });
        sdk.TickManager.start(channel);
        assert.equal(sdk.TickManager.isRunning(channel), true);
        assert.equal(driver.attachCount, 1);
        assert.deepEqual(events, [], 'registration and Start settle on the first host frame');

        // First frame has no fixed step: Awake (registration order), then Start in ordered dispatch order,
        // then Update; b sets handled so a's late update is skipped.
        driver.fire(1000);
        assert.deepEqual(events, [
            'awake:a', 'awake:b',
            'start:b', 'start:a',
            'update:b',
        ]);

        events.length = 0;
        driver.fire(1006); // 6 virtual ms: one 5ms fixed step; update deadline (16.7ms) not due yet
        assert.deepEqual(events, ['fixed:b', 'fixed:a']);

        events.length = 0;
        driver.fire(1020); // 14ms more; update is due, b still sets handled
        assert.equal(events[0], 'fixed:b');
        assert.equal(events[1], 'fixed:a');
        assert.ok(events.includes('update:b'));
        assert.ok(!events.includes('late:b'));
        assert.ok(!events.includes('late:a'));

        events.length = 0;
        sdk.TickManager.unregisterBehaviour(b, channel);
        driver.fire(1040);
        assert.equal(events[0], 'exit:b', 'removal settlement runs Exit before leaving');
        events.length = 0;
        driver.fire(1060);
        assert.ok(!events.includes('update:b'), 'unregistered behaviour is gone');

        sdk.TickManager.setFrameDriver(driver, channel);
        assert.equal(driver.attachCount, 1, 'setting the same driver is a no-op');
        sdk.TickManager.setFrameDriver(null, channel);
        assert.equal(driver.detachCount, 1);
        assert.equal(sdk.TickManager.getFrameDriver(channel), null);
    } finally {
        sdk.TickManager.stop(channel);
        sdk.TickManager.removeChannel(channel);
    }
});

test('TS tick channel supports hot swap, stale driver callbacks, pause, interpolation and statistics', () => {
    const channel = `ts-tick-driver-${Math.random()}`;
    const first = new FakeTickDriver();
    const second = new FakeTickDriver();
    let updates = 0;
    let alphas = [];
    const behaviour = {
        invokeUpdate(e) { updates++; alphas.push(e.fixedInterpolationAlpha); },
    };
    try {
        sdk.TickManager.setTargetFPS(1000, channel);
        sdk.TickManager.setFixedUpdateInterval(20, channel);
        sdk.TickManager.setFrameBudget(10, channel);
        sdk.TickManager.setFrameDriver(first, channel);
        sdk.TickManager.registerBehaviour(behaviour, channel);
        sdk.TickManager.start(channel);
        first.fire(0);
        assert.equal(updates, 1);
        assert.equal(sdk.TickManager.totalFrames(channel), 1);
        assert.equal(alphas[0], 0);

        first.fire(12);
        assert.equal(updates, 2);
        assert.ok(Math.abs(alphas[1] - 0.6) < 1e-9, `expected alpha 0.6, got ${alphas[1]}`);
        assert.equal(sdk.TickManager.getStatistics(channel).longFrameCount, 1);

        sdk.TickManager.setFrameDriver(second, channel);
        assert.equal(first.detachCount, 1);
        assert.equal(second.attachCount, 1);
        const beforeStale = updates;
        first.fireStale(30);
        assert.equal(updates, beforeStale, 'a stale callback from the replaced driver must be ignored');
        second.fire(30);
        assert.equal(updates, beforeStale + 1);

        sdk.TickManager.pause(channel);
        const beforePause = updates;
        second.fire(50);
        assert.equal(updates, beforePause, 'paused channel does not run hooks');
        sdk.TickManager.resume(channel);
        second.fire(70);
        assert.equal(updates, beforePause + 1);

        const stats = sdk.TickManager.getStatistics(channel);
        assert.equal(stats.targetFPS, 1000);
        assert.equal(stats.totalFrames, 4);
        assert.ok(stats.averageFrameMilliseconds > 0);
        assert.ok(stats.maxFrameMilliseconds >= stats.p50FrameMilliseconds);
        assert.equal(stats.frameBudgetMilliseconds, 10);

        sdk.TickManager.stop(channel);
        sdk.TickManager.stop(channel);
        assert.equal(second.detachCount, 1);
        sdk.TickManager.removeChannel(channel);
        assert.equal(sdk.TickManager.getStatistics(channel), null);
    } finally {
        sdk.TickManager.stop(channel);
        sdk.TickManager.removeChannel(channel);
    }
});

test('TS tickable component hooks use the generated InitializeTickable and CloseTickable path', () => {
    const channel = `ts-tick-component-${Math.random()}`;
    const driver = new FakeTickDriver();
    const log = [];
    class ProbeNode extends sdk.NodeComponent {
        get tickChannel() { return channel; }
        get tickOrder() { return 3; }
        get tickThreadMode() { return sdk.TickThreadMode.Background; }
        awake() { log.push('awake'); }
        start() { log.push('start'); }
        update(e) { log.push(`update:${e.fixedInterpolationAlpha}`); }
        lateUpdate() { log.push('late'); }
        fixedUpdate() { log.push('fixed'); }
        exit() { log.push('exit'); }
    }
    const node = new ProbeNode();
    try {
        sdk.TickManager.setTargetFPS(1000, channel);
        sdk.TickManager.setFixedUpdateInterval(5, channel);
        sdk.TickManager.setFrameDriver(driver, channel);
        node.initializeTickable();
        sdk.TickManager.start(channel);
        driver.fire(0);
        assert.deepEqual(log, ['awake', 'start', 'update:0', 'late']);
        log.length = 0;
        node.closeTickable();
        driver.fire(10);
        assert.equal(log[0], 'exit');
        assert.ok(!log.includes('update:0.5'));
    } finally {
        sdk.TickManager.stop(channel);
        sdk.TickManager.removeChannel(channel);
    }
});

const captureFrame = e => ({
    fixedStepIndex: e.fixedStepIndex,
    fixedEarnedSteps: e.fixedEarnedSteps,
    fixedPendingSteps: e.fixedPendingSteps,
    fixedStep: e.fixedStep,
    fixedAccumulatorFraction: e.fixedAccumulatorFraction,
    fixedEpoch: e.fixedEpoch,
    fixedSkippedSteps: e.fixedSkippedSteps,
    deltaTime: e.deltaTime,
    totalTime: e.totalTime,
    fixedInterpolationAlpha: e.fixedInterpolationAlpha,
});

test('TS fixed Step mode retains owed steps, fills metadata and accounts skip requests', () => {
    const channel = `ts-tick-step-${Math.random()}`;
    const driver = new FakeTickDriver();
    const steps = [];
    const updates = [];
    const probe = {
        invokeFixedUpdate(e) { steps.push(captureFrame(e)); },
        invokeUpdate(e) { updates.push(captureFrame(e)); },
    };
    try {
        sdk.TickManager.setTargetFPS(1000, channel);
        sdk.TickManager.setFixedUpdateInterval(10, channel);
        sdk.TickManager.setFixedUpdateMaxSteps(3, channel);
        sdk.TickManager.setFixedUpdateMode(sdk.TickFixedMode.Step, channel);
        sdk.TickManager.setFrameDriver(driver, channel);
        sdk.TickManager.registerBehaviour(probe, channel);
        sdk.TickManager.start(channel);
        driver.fire(0);
        steps.length = 0;
        updates.length = 0;

        driver.fire(125);
        assert.equal(steps.length, 3, 'one wake delivers at most maxStepsPerCall steps');
        assert.deepEqual(steps.map(s => s.fixedStepIndex), [1, 2, 3]);
        assert.equal(steps[0].fixedEarnedSteps, 12);
        assert.equal(steps[0].fixedPendingSteps, 11, 'pending reports what is still owed after this step');
        assert.equal(steps[2].fixedPendingSteps, 9);
        assert.equal(steps[0].fixedStep, '00:00:00.0100000');
        assert.equal(steps[0].deltaTime, '00:00:00.0100000');
        assert.equal(steps[0].fixedAccumulatorFraction, 0.5);
        assert.equal(steps[0].fixedInterpolationAlpha, 0);
        assert.equal(steps[0].fixedSkippedSteps, 0);
        assert.equal(updates[0].fixedStepIndex, 3, 'Update reports the latest delivered step');
        assert.equal(updates[0].fixedEarnedSteps, 12);
        assert.equal(updates[0].fixedPendingSteps, 9);
        assert.equal(updates[0].fixedInterpolationAlpha, 0, 'alpha stays zero while debt is owed');
        assert.equal(updates[0].fixedEpoch, steps[0].fixedEpoch);
        assert.equal(sdk.TickManager.getStatistics(channel).fixedPendingSteps, 9);
        assert.equal(sdk.TickManager.getStatistics(channel).fixedSkippedSteps, 0);

        sdk.TickManager.skipFixedSteps(1_000_000, channel);
        assert.equal(sdk.TickManager.getStatistics(channel).fixedPendingSteps, 9,
            'skip requests are consumed by the pump, not by the caller');
        driver.fire(125);
        assert.equal(steps.length, 6, 'current per-call slice still delivers');
        assert.deepEqual(steps.slice(3).map(s => s.fixedStepIndex), [4, 5, 6]);
        assert.equal(steps[3].fixedSkippedSteps, 6);
        assert.equal(steps[5].fixedPendingSteps, 0);
        assert.equal(sdk.TickManager.getStatistics(channel).fixedPendingSteps, 0);
        assert.equal(sdk.TickManager.getStatistics(channel).fixedSkippedSteps, 6);

        driver.fire(145);
        assert.equal(steps[6].fixedStepIndex, 13, 'numbering continues after accounted skips');
        assert.equal(steps[6].fixedEarnedSteps, 14);
    } finally {
        sdk.TickManager.stop(channel);
        sdk.TickManager.removeChannel(channel);
    }
});

test('TS fixed Batch mode drains every owed step in one callback and honours Handled', () => {
    const channel = `ts-tick-batch-${Math.random()}`;
    const driver = new FakeTickDriver();
    const events = [];
    const snapshots = [];
    const updates = [];
    let stepCalls = 0;
    let handledOnce = false;
    const low = {
        order: -5,
        invokeFixedUpdate() { stepCalls++; },
        invokeFixedBatch(e) {
            events.push('low');
            snapshots.push({ ...captureFrame(e), firstStepIndex: e.firstStepIndex, steps: e.steps });
            if (!handledOnce) {
                handledOnce = true;
                e.handled = true;
            }
        },
    };
    const high = {
        order: 5,
        invokeFixedUpdate() { stepCalls++; },
        invokeFixedBatch() { events.push('high'); },
    };
    try {
        sdk.TickManager.setTargetFPS(1000, channel);
        sdk.TickManager.setFixedUpdateInterval(10, channel);
        sdk.TickManager.setFixedUpdateMaxSteps(2, channel);
        sdk.TickManager.setFixedUpdateMode(sdk.TickFixedMode.Batch, channel);
        sdk.TickManager.setFrameDriver(driver, channel);
        sdk.TickManager.registerBehaviour(low, channel);
        sdk.TickManager.registerBehaviour(high, channel);
        const probe = { invokeUpdate(e) { updates.push(captureFrame(e)); } };
        sdk.TickManager.registerBehaviour(probe, channel);
        sdk.TickManager.start(channel);
        driver.fire(0);
        updates.length = 0;

        driver.fire(65);
        assert.equal(stepCalls, 0);
        assert.deepEqual(events, ['low'], 'Handled stops the remaining batch behaviours');
        assert.equal(snapshots.length, 1);
        const batch = snapshots[0];
        assert.equal(batch.firstStepIndex, 1);
        assert.equal(batch.steps, 6, 'batch drains more steps than maxStepsPerCall');
        assert.equal(batch.fixedStepIndex, 6);
        assert.equal(batch.fixedEarnedSteps, 6);
        assert.equal(batch.fixedPendingSteps, 0);
        assert.equal(batch.fixedStep, '00:00:00.0100000');
        assert.equal(batch.deltaTime, '00:00:00.0600000');
        assert.equal(batch.totalTime, '00:00:00.0600000');
        assert.equal(batch.fixedAccumulatorFraction, 0.5);
        assert.equal(batch.fixedInterpolationAlpha, 0.5);
        assert.equal(batch.fixedSkippedSteps, 0);
        assert.equal(updates[0].fixedStepIndex, 6);
        assert.equal(updates[0].fixedPendingSteps, 0);
        assert.equal(updates[0].fixedInterpolationAlpha, 0.5);

        driver.fire(95);
        assert.deepEqual(events, ['low', 'low', 'high'], 'Handled resets for the next batch');
    } finally {
        sdk.TickManager.stop(channel);
        sdk.TickManager.removeChannel(channel);
    }
});

test('TS tickable component binds channel fixed mode and routes to FixedBatch', () => {
    const channel = `ts-tick-batch-component-${Math.random()}`;
    const driver = new FakeTickDriver();
    const log = [];
    class ProbeNode extends sdk.NodeComponent {
        get tickChannel() { return channel; }
        get tickFixedMode() { return sdk.TickFixedMode.Batch; }
        update() { log.push('update'); }
        fixedUpdate() { log.push('fixed'); }
        fixedBatch(e) { log.push(`batch:${e.steps}`); }
    }
    const node = new ProbeNode();
    try {
        sdk.TickManager.setTargetFPS(1000, channel);
        sdk.TickManager.setFixedUpdateInterval(10, channel);
        sdk.TickManager.setFrameDriver(driver, channel);
        node.initializeTickable();
        sdk.TickManager.start(channel);
        driver.fire(0);
        log.length = 0;
        driver.fire(35);
        assert.deepEqual(log, ['batch:3', 'update']);
    } finally {
        sdk.TickManager.stop(channel);
        sdk.TickManager.removeChannel(channel);
    }
});

test('TS fixed mode binds once, reports conflicts and skip does not create channels', () => {
    const channel = `ts-tick-mode-${Math.random()}`;
    const absent = `ts-tick-absent-${Math.random()}`;
    const errors = [];
    const originalError = console.error;
    console.error = (...args) => { errors.push(args.join(' ')); };
    try {
        sdk.TickManager.skipFixedSteps(5, absent);
        assert.equal(sdk.TickManager.getStatistics(absent), null, 'skip must not create an absent channel');

        sdk.TickManager.setFixedUpdateInterval(10, channel);
        sdk.TickManager.setFixedUpdateMode(sdk.TickFixedMode.Batch, channel);
        sdk.TickManager.setFixedUpdateMode(sdk.TickFixedMode.Batch, channel);
        assert.equal(errors.length, 0, 'binding the same mode again is a no-op');
        sdk.TickManager.setFixedUpdateMode(sdk.TickFixedMode.Step, channel);
        assert.equal(errors.length, 1);
        assert.match(errors[0], /FixedMode/);
        sdk.TickManager.setFixedUpdateMode(99, channel);
        assert.equal(errors.length, 2, 'unknown mode normalizes to Step and conflicts with Batch');
    } finally {
        console.error = originalError;
        sdk.TickManager.removeChannel(channel);
    }
});
