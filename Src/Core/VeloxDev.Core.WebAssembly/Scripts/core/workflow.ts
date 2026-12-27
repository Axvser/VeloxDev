// TypeScript object model mirroring VeloxDev.Core.WorkflowSystem: OOP inheritance and virtual hooks replace
// the C# source-generated [WorkflowBuilder.*] model while keeping the same notification/command/lifecycle order.

import { EventEmitter, ObservableCollection, ObservableObject } from './events.js';
import { Anchor, CanvasLayout, Offset, Scale, Size, SlotChannel, SlotState, Viewport } from './geometry.js';
import { CancellationLike, VeloxCommand } from './commands.js';
import { TickFixedMode, TickManager, TickThreadMode } from './tick.js';
import type { FixedBatchEventArgs } from './tick.js';

export type { FixedBatchEventArgs } from './tick.js';

/** Frame event args; step counts, step indexes and the epoch are integral JS numbers. */
export interface FrameEventArgs {
    deltaTime: string;
    totalTime: string;
    currentFps: number;
    targetFps: number;
    handled: boolean;
    fixedInterpolationAlpha: number;
    /** 1-based ordinal of the last fixed step delivered, or 0 when none has been delivered. */
    fixedStepIndex: number;
    /** Total fixed steps earned from elapsed time since the sampler was reset. */
    fixedEarnedSteps: number;
    /** Fixed steps still owed after the work delivered by this callback. */
    fixedPendingSteps: number;
    /** Nominal fixed step duration as a TimeSpan string, or zero when unset. */
    fixedStep: string;
    /** Sub-step remainder as a fraction of fixedStep, in [0, 1). */
    fixedAccumulatorFraction: number;
    /** Time-source epoch the fixed-step sampler is anchored to. */
    fixedEpoch: number;
    /** Cumulative fixed steps accounted without callbacks since the sampler was reset. */
    fixedSkippedSteps: number;
}

export interface ActionPair {
    redo(): void;
    undo(): void;
}

export abstract class WorkflowHelper {
    closing(): void { }
    closeAsync(): Promise<void> { return Promise.resolve(); }
    closed(): void { }
}

/** Base contract of any workflow component. */
export abstract class WorkflowComponent extends ObservableObject {
    readonly runtimeId = createRuntimeId();
    private _closeCommand: VeloxCommand | null = null;

    get closeCommand(): VeloxCommand {
        return this._closeCommand ??= new VeloxCommand(async () => {
            const helper = this.currentHelper();
            helper.closing();
            await helper.closeAsync();
            helper.closed();
        });
    }

    abstract initializeWorkflow(): void;
    abstract getHelper(): WorkflowHelper;
    abstract setHelper(helper: WorkflowHelper): void;
    protected abstract currentHelper(): WorkflowHelper;

    // Tickable hooks (mirrors [Tickable] generated partials: Awake/Start/Update/LateUpdate/FixedUpdate/FixedBatch/Exit).
    protected get tickChannel(): string { return 'default'; }
    protected get tickTargetFPS(): number { return -1; }
    protected get tickWeak(): boolean { return false; }
    protected get tickOrder(): number { return 0; }
    protected get tickThreadMode(): TickThreadMode { return TickThreadMode.Owner; }
    protected get tickFixedMode(): TickFixedMode { return TickFixedMode.Step; }

    protected awake(): void { }
    protected start(): void { }
    protected update(_e: FrameEventArgs): void { }
    protected lateUpdate(_e: FrameEventArgs): void { }
    protected fixedUpdate(_e: FrameEventArgs): void { }
    protected fixedBatch(_e: FixedBatchEventArgs): void { }
    protected exit(): void { }

    invokeAwake(): void { this.awake(); }
    invokeStart(): void { this.start(); }
    invokeUpdate(e: FrameEventArgs): void { this.update(e); }
    invokeLateUpdate(e: FrameEventArgs): void { this.lateUpdate(e); }
    invokeFixedUpdate(e: FrameEventArgs): void { this.fixedUpdate(e); }
    invokeFixedBatch(e: FixedBatchEventArgs): void { this.fixedBatch(e); }
    invokeExit(): void { this.exit(); }

    /** Mirrors generated InitializeTickable(): binds the channel fixed mode, applies optional target FPS, and registers. */
    initializeTickable(): void {
        TickManager.initializeTickable(
            this, this.tickChannel, this.tickTargetFPS, this.tickOrder,
            this.tickThreadMode, this.tickWeak, this.tickFixedMode);
    }

    /** Mirrors generated CloseTickable(). */
    closeTickable(): void {
        TickManager.closeTickable(this, this.tickChannel);
    }
}

export abstract class WorkflowHelperBase<TComponent extends WorkflowComponent> extends WorkflowHelper {
    protected component: TComponent | null = null;
    protected onInstall(_component: TComponent): void { }
    protected onUninstall(_component: TComponent): void { }

    install(component: TComponent): void {
        if (this.component === component) return;
        if (this.component) this.onUninstall(this.component);
        this.component = component;
        this.onInstall(component);
    }

    uninstall(component: TComponent): void {
        if (this.component !== component) return;
        this.onUninstall(component);
        this.component = null;
    }
}

export enum ConnectionPreviewState {
    None = 0,
    Started = 1,
    ValidTarget = 2,
    InvalidTarget = 3,
}

export enum ConnectionRejectReason {
    None = 0,
    SenderCannotSend = 1,
    ReceiverCannotReceive = 2,
    SameNode = 3,
    RejectedByRule = 4,
    RejectedByHost = 5,
}

export interface ConnectionCheck {
    valid: boolean;
    reason: ConnectionRejectReason;
    reasonName: string;
    message: string | null;
}

export interface WorkflowEventHandle {
    preventDefault: boolean;
    stopPropagation: boolean;
}

export interface ConnectionEventArgs {
    sender: SlotComponent;
    receiver: SlotComponent;
    handle: WorkflowEventHandle;
}

export interface ConnectionPreviewEventArgs {
    sender: SlotComponent | null;
    receiver: SlotComponent | null;
    state: ConnectionPreviewState;
    check: ConnectionCheck | null;
}

export interface ConnectionPreviewValidatingEventArgs {
    sender: SlotComponent;
    receiver: SlotComponent;
    check: ConnectionCheck;
}

export interface NodeMoveEventArgs {
    node: NodeComponent;
    from: Anchor;
    to: Anchor;
    handle: WorkflowEventHandle;
}

function validConnectionCheck(): ConnectionCheck {
    return { valid: true, reason: ConnectionRejectReason.None, reasonName: 'None', message: null };
}

function rejectedConnectionCheck(reason: ConnectionRejectReason, message: string | null = null): ConnectionCheck {
    return { valid: false, reason, reasonName: ConnectionRejectReason[reason], message };
}

function sameConnectionCheck(left: ConnectionCheck | null, right: ConnectionCheck | null): boolean {
    if (left === right) return true;
    if (!left || !right) return false;
    return left.valid === right.valid && left.reason === right.reason && left.message === right.message;
}

export class TreeHelper extends WorkflowHelperBase<TreeComponent> {
    readonly nodeAdded = new EventEmitter<NodeComponent>(this);
    readonly nodeRemoved = new EventEmitter<NodeComponent>(this);
    readonly linkAdded = new EventEmitter<WorkflowLink>(this);
    readonly linkRemoved = new EventEmitter<WorkflowLink>(this);
    readonly visibleItemAdded = new EventEmitter<WorkflowComponent>(this);
    readonly visibleItemRemoved = new EventEmitter<WorkflowComponent>(this);
    readonly connecting = new EventEmitter<ConnectionEventArgs>(this);
    readonly connected = new EventEmitter<ConnectionEventArgs>(this);
    readonly previewChanged = new EventEmitter<ConnectionPreviewEventArgs>(this);
    readonly previewValidating = new EventEmitter<ConnectionPreviewValidatingEventArgs>(this);
    readonly visibleItems = new ObservableCollection<WorkflowComponent>();
    viewport: Viewport = Viewport.empty;
    private readonly undoStack: ActionPair[] = [];
    private readonly redoStack: ActionPair[] = [];
    private _connectionSender: SlotComponent | null = null;
    private _previewReceiver: SlotComponent | null = null;
    private _previewState: ConnectionPreviewState = ConnectionPreviewState.None;
    private _previewCheck: ConnectionCheck | null = null;

    get connectionSender(): SlotComponent | null { return this._connectionSender; }
    get previewReceiver(): SlotComponent | null { return this._previewReceiver; }
    get previewState(): ConnectionPreviewState { return this._previewState; }
    get previewCheck(): ConnectionCheck | null { return this._previewCheck; }

    protected onCreateNode(node: NodeComponent): void {
        node.parent = this.component;
        this.component?.nodes.add(node);
        node.initializeWorkflow();
        this.nodeAdded.emit(node);
        this.markDirty();
    }

    createNode(node: NodeComponent): void {
        this.onCreateNode(node);
    }

    protected onCreateLink(sender: SlotComponent, receiver: SlotComponent): WorkflowLink {
        const link = new WorkflowLink();
        link.sender = sender;
        link.receiver = receiver;
        link.isVisible = true;
        return link;
    }

    /** Creates an unattached link using the Core helper shape; attachment is performed by the caller. */
    createLink(sender: SlotComponent, receiver: SlotComponent): WorkflowLink {
        return this.onCreateLink(sender, receiver);
    }

    createVirtualLink(): WorkflowLink {
        const virtualLink = new WorkflowLink();
        virtualLink.isVisible = false;
        this.component!.virtualLink = virtualLink;
        return virtualLink;
    }

    setPointer(anchor: Anchor): void {
        const receiver = this.component?.virtualLink?.receiver;
        if (receiver) receiver.anchor = anchor;
    }

    canBeSender(slot: SlotComponent): boolean {
        const channel = slot.channel;
        return channel === SlotChannel.OneTarget
            || channel === SlotChannel.MultipleTargets
            || channel === SlotChannel.OneBoth
            || channel === SlotChannel.MultipleBoth;
    }

    canBeReceiver(slot: SlotComponent): boolean {
        const channel = slot.channel;
        return channel === SlotChannel.OneSource
            || channel === SlotChannel.MultipleSources
            || channel === SlotChannel.OneBoth
            || channel === SlotChannel.MultipleBoth;
    }

    validateConnection(sender: SlotComponent, receiver: SlotComponent): boolean {
        if (!sender || !receiver || sender === receiver) return false;
        if (!sender.parent || !receiver.parent || sender.parent === receiver.parent) return false;
        if (this.component?.linksMap.get(sender)?.has(receiver)) return false;
        return true;
    }

    checkConnection(sender: SlotComponent, receiver: SlotComponent): ConnectionCheck {
        return this.checkConnectionCore(sender, receiver, true);
    }

    private checkConnectionCore(sender: SlotComponent, receiver: SlotComponent, checkSender: boolean): ConnectionCheck {
        if (checkSender && !this.canBeSender(sender)) {
            return rejectedConnectionCheck(ConnectionRejectReason.SenderCannotSend);
        }
        if (!this.canBeReceiver(receiver)) {
            return rejectedConnectionCheck(ConnectionRejectReason.ReceiverCannotReceive);
        }
        if (sender.parent === receiver.parent) {
            return rejectedConnectionCheck(ConnectionRejectReason.SameNode);
        }
        return this.validateConnection(sender, receiver)
            ? validConnectionCheck()
            : rejectedConnectionCheck(ConnectionRejectReason.RejectedByRule);
    }

    sendConnection(slot: SlotComponent): void {
        if (!slot.parent?.parent) {
            throw new Error('The slot is not attached to a tree; it cannot send a connection.');
        }
        if (!this.canBeSender(slot)) {
            this.resetVirtualLink();
            return;
        }

        const tree = this.component!;
        const link = tree.virtualLink ?? this.createVirtualLink();
        if (!link.receiver) link.receiver = new SlotComponent();
        link.sender = slot;
        link.receiver.anchor = slot.anchor.clone();
        link.isVisible = true;
        slot.state = SlotState.PreviewSender;
        slot.getHelper().updateState();
        this.setConnectionSender(slot);
    }

    setPreviewReceiver(slot: SlotComponent | null, force = false): void {
        const sender = this._connectionSender;
        if (!sender) {
            this.clearConnectionPreview();
            return;
        }
        if (slot === sender) slot = null;
        if (!force && slot === this._previewReceiver) return;
        let check = slot === null
            ? validConnectionCheck()
            : this.checkConnectionCore(sender, slot, true);
        if (slot !== null && check.valid) {
            const args: ConnectionPreviewValidatingEventArgs = { sender, receiver: slot, check };
            this.previewValidating.emit(args);
            check = args.check;
        }
        this.setConnectionPreview(slot, check);
    }

    refreshConnectionPreview(): void {
        if (!this._connectionSender) {
            this.clearConnectionPreview();
            return;
        }
        this.setPreviewReceiver(this._previewReceiver, true);
    }

    private setConnectionSender(sender: SlotComponent | null): void {
        if (!sender) {
            this.clearConnectionPreview();
            return;
        }
        if (this._connectionSender === sender) return;
        this.clearConnectionSenderBit();
        this.clearPreviewReceiverBit();
        this._connectionSender = sender;
        this._previewReceiver = null;
        this._previewCheck = null;
        this._previewState = ConnectionPreviewState.Started;
        this.previewChanged.emit({
            sender: this._connectionSender,
            receiver: null,
            state: this._previewState,
            check: null,
        });
    }

    private setConnectionPreview(receiver: SlotComponent | null, check: ConnectionCheck): void {
        if (!this._connectionSender) {
            this.clearConnectionPreview();
            return;
        }
        const nextCheck = receiver === null ? null : check;
        const nextState = receiver === null
            ? ConnectionPreviewState.Started
            : check.valid ? ConnectionPreviewState.ValidTarget : ConnectionPreviewState.InvalidTarget;
        if (this._previewReceiver === receiver
            && this._previewState === nextState
            && sameConnectionCheck(this._previewCheck, nextCheck)) {
            return;
        }
        this.clearPreviewReceiverBit();
        this._previewReceiver = receiver;
        this._previewCheck = nextCheck;
        if (receiver !== null) {
            receiver.state |= SlotState.PreviewReceiver;
            receiver.getHelper().updateState();
        }
        this._previewState = nextState;
        this.previewChanged.emit({
            sender: this._connectionSender,
            receiver,
            state: nextState,
            check: nextCheck,
        });
    }

    clearConnectionPreview(): void {
        if (!this._connectionSender && !this._previewReceiver && this._previewState === ConnectionPreviewState.None) {
            return;
        }
        this.clearConnectionSenderBit();
        this.clearPreviewReceiverBit();
        this._previewCheck = null;
        this._previewState = ConnectionPreviewState.None;
        this.previewChanged.emit({
            sender: null,
            receiver: null,
            state: ConnectionPreviewState.None,
            check: null,
        });
    }

    private clearConnectionSenderBit(): void {
        if (!this._connectionSender) return;
        this._connectionSender.state &= ~SlotState.PreviewSender;
        this._connectionSender.getHelper().updateState();
        this._connectionSender = null;
    }

    private clearPreviewReceiverBit(): void {
        if (!this._previewReceiver) return;
        this._previewReceiver.state &= ~SlotState.PreviewReceiver;
        this._previewReceiver.getHelper().updateState();
        this._previewReceiver = null;
    }

    receiveConnection(slot: SlotComponent): void {
        const sender = this._connectionSender;
        if (!sender) return;
        if (!this.canBeReceiver(slot)) {
            this.resetVirtualLink();
            return;
        }
        const handle: WorkflowEventHandle = { preventDefault: false, stopPropagation: false };
        const connectingArgs: ConnectionEventArgs = { sender, receiver: slot, handle };
        this.connecting.emit(connectingArgs);
        if (handle.preventDefault) {
            this.resetVirtualLink();
            return;
        }
        if (!this.checkConnectionCore(sender, slot, false).valid) {
            this.resetVirtualLink();
            return;
        }

        const tree = this.component!;
        const exists = tree.linksMap.get(sender)?.has(slot) ?? false;
        if (!exists) {
            const cleanup = this.collectConnectionCleanup(sender, slot);
            const newLink = this.createLink(sender, slot);
            const pair: ActionPair = {
                redo: () => {
                    for (const link of cleanup) tree.detachLink(link);
                    tree.attachLink(newLink);
                },
                undo: () => {
                    tree.detachLink(newLink);
                    for (let i = cleanup.length - 1; i >= 0; i--) tree.attachLink(cleanup[i]);
                },
            };
            this.submit(pair);
        }

        if (!handle.stopPropagation) {
            this.connected.emit({ sender, receiver: slot, handle });
        }
        this.resetVirtualLink();
    }

    private collectConnectionCleanup(sender: SlotComponent, receiver: SlotComponent): WorkflowLink[] {
        const tree = this.component;
        if (!tree) return [];
        const candidates: WorkflowLink[] = [];

        const senderCollected: WorkflowLink[] = [];
        const senderOutgoing = tree.linksMap.get(sender);
        if (senderOutgoing) {
            for (const link of senderOutgoing.values()) senderCollected.push(link);
        }
        if (sender.channel === SlotChannel.OneBoth) {
            for (const map of tree.linksMap.values()) {
                const link = map.get(sender);
                if (link) senderCollected.push(link);
            }
        }
        if (this.shouldCleanupConnections(sender.channel, true, senderCollected.length)) {
            candidates.push(...senderCollected);
        }

        const senderNode = sender.parent;
        const receiverNode = receiver.parent;
        if (senderNode && receiverNode) {
            for (const potentialSender of senderNode.slots) {
                const targets = tree.linksMap.get(potentialSender);
                if (!targets) continue;
                for (const potentialReceiver of receiverNode.slots) {
                    const existing = targets.get(potentialReceiver);
                    if (existing && !(potentialSender === sender && potentialReceiver === receiver)) {
                        candidates.push(existing);
                    }
                }
            }
        }

        const receiverCollected: WorkflowLink[] = [];
        for (const map of tree.linksMap.values()) {
            const link = map.get(receiver);
            if (link) receiverCollected.push(link);
        }
        if (receiver.channel === SlotChannel.OneBoth) {
            const receiverOutgoing = tree.linksMap.get(receiver);
            if (receiverOutgoing) {
                for (const link of receiverOutgoing.values()) receiverCollected.push(link);
            }
        }
        if (this.shouldCleanupConnections(receiver.channel, false, receiverCollected.length)) {
            candidates.push(...receiverCollected);
        }

        const seen = new Set<WorkflowLink>();
        const result: WorkflowLink[] = [];
        for (const link of candidates) {
            if (seen.has(link)) continue;
            seen.add(link);
            result.push(link);
        }
        return result;
    }

    private shouldCleanupConnections(channel: SlotChannel, isSender: boolean, existingConnections: number): boolean {
        if (channel === SlotChannel.None) return false;
        if (isSender) {
            return (channel === SlotChannel.OneTarget || channel === SlotChannel.OneBoth)
                && existingConnections > 0;
        }
        return (channel === SlotChannel.OneSource || channel === SlotChannel.OneBoth)
            && existingConnections > 0;
    }

    resetVirtualLink(): void {
        const link = this.component?.virtualLink;
        if (link) {
            link.isVisible = false;
            link.sender = null;
            link.receiver = null;
        }
        this.clearConnectionPreview();
    }

    virtualize(viewport: Viewport): void {
        this.viewport = viewport;
        const next = new Set<WorkflowComponent>();
        const tree = this.component;
        if (!tree) return;
        for (const node of tree.nodes) {
            const anchor = node.anchor;
            const size = node.size;
            if (viewport.intersectsWith(anchor.horizontal, anchor.vertical, size.width, size.height)) next.add(node);
        }
        for (const link of tree.links) {
            if (link.sender?.parent && link.receiver?.parent
                && next.has(link.sender.parent) && next.has(link.receiver.parent)) next.add(link);
        }
        for (let i = this.visibleItems.count - 1; i >= 0; i--) {
            const item = this.visibleItems.get(i);
            if (next.delete(item)) continue;
            this.visibleItems.removeAt(i);
            this.visibleItemRemoved.emit(item);
        }
        for (const item of next) {
            this.visibleItems.add(item);
            this.visibleItemAdded.emit(item);
        }
    }

    submit(pair: ActionPair): void {
        pair.redo();
        this.redoStack.length = 0;
        this.undoStack.push(pair);
    }

    redo(): void {
        const pair = this.redoStack[this.redoStack.length - 1];
        if (!pair) return;
        pair.redo();
        this.redoStack.pop();
        this.undoStack.push(pair);
    }

    undo(): void {
        const pair = this.undoStack[this.undoStack.length - 1];
        if (!pair) return;
        pair.undo();
        this.undoStack.pop();
        this.redoStack.push(pair);
    }

    clearHistory(): void {
        this.undoStack.length = 0;
        this.redoStack.length = 0;
    }

    markDirty(): void { this.component?.markDirty(); }
}

export class NodeHelper extends WorkflowHelperBase<NodeComponent> {
    readonly slotAdded = new EventEmitter<SlotComponent>(this);
    readonly slotRemoved = new EventEmitter<SlotComponent>(this);
    readonly deleting = new EventEmitter<{ node: NodeComponent; handle: WorkflowEventHandle }>(this);
    readonly deleted = new EventEmitter<{ node: NodeComponent; handle: WorkflowEventHandle }>(this);
    readonly moving = new EventEmitter<NodeMoveEventArgs>(this);
    readonly moved = new EventEmitter<NodeMoveEventArgs>(this);

    protected onCreateSlot(slot: SlotComponent): void {
        slot.parent = this.component;
        this.component?.slots.add(slot);
        slot.initializeWorkflow();
        this.slotAdded.emit(slot);
    }

    createSlot(slot: SlotComponent): void {
        const node = this.component;
        if (!node || !slot) return;
        if (node.slots.contains(slot)) return;
        const oldParent = slot.parent;
        const tree = node.parent;
        if (!tree) {
            slot.parent = node;
            node.slots.add(slot);
            slot.initializeWorkflow();
            this.slotAdded.emit(slot);
            return;
        }
        tree.getHelper().submit({
            redo: () => {
                slot.parent = node;
                if (!node.slots.contains(slot)) {
                    node.slots.add(slot);
                    slot.initializeWorkflow();
                    this.slotAdded.emit(slot);
                }
            },
            undo: () => {
                node.slots.remove(slot);
                slot.parent = oldParent;
                this.slotRemoved.emit(slot);
            },
        });
    }

    move(offset: Offset): void {
        const node = this.component;
        if (!node) return;
        const scale = node.parent?.layout.scale;
        const collapsed = node.anchor;
        const from = collapsed.expand(scale);
        const to = new Anchor(
            (collapsed.horizontal + offset.horizontal) * (scale?.horizontal || 1),
            (collapsed.vertical + offset.vertical) * (scale?.vertical || 1),
            collapsed.layer);
        const handle: WorkflowEventHandle = { preventDefault: false, stopPropagation: false };
        this.moving.emit({ node, from, to, handle });
        if (handle.preventDefault) return;
        node.anchor = to;
        if (!handle.stopPropagation) this.moved.emit({ node, from, to, handle });
    }

    setAnchor(value: Anchor): void { if (this.component) this.component.anchor = value; }
    setSize(value: Size): void { if (this.component) this.component.size = value; }

    receiveAsync(_context: unknown, _ct: CancellationLike): Promise<unknown> { return Promise.resolve(null); }
    broadcastAsync(_parameter: unknown, _ct: CancellationLike): Promise<void> { return Promise.resolve(); }
    reverseBroadcastAsync(_parameter: unknown, _ct: CancellationLike): Promise<void> { return Promise.resolve(); }

    delete(): void {
        const node = this.component;
        const tree = node?.parent;
        if (!node) return;
        if (!tree) throw new Error('The node is not attached to a tree; deletion cannot be performed.');

        const handle: WorkflowEventHandle = { preventDefault: false, stopPropagation: false };
        this.deleting.emit({ node, handle });
        if (handle.preventDefault) return;

        const connections: WorkflowLink[] = [];
        const seen = new Set<WorkflowLink>();
        for (const slot of node.slots) {
            for (const target of slot.targets) {
                if (target.parent?.parent === tree) {
                    const link = tree.linksMap.get(slot)?.get(target);
                    if (link && !seen.has(link)) {
                        seen.add(link);
                        connections.push(link);
                    }
                }
            }
            for (const source of slot.sources) {
                if (source.parent?.parent === tree) {
                    const link = tree.linksMap.get(source)?.get(slot);
                    if (link && !seen.has(link)) {
                        seen.add(link);
                        connections.push(link);
                    }
                }
            }
        }

        const slots = node.slots.toArray();
        const oldParent = tree;
        tree.getHelper().submit({
            redo: () => {
                for (const link of connections) tree.detachLink(link);
                for (const slot of slots) slot.parent = null;
                tree.nodes.remove(node);
                node.parent = null;
                for (const slot of slots) slot.getHelper().updateState();
                for (const link of connections) {
                    link.sender?.getHelper().updateState();
                    link.receiver?.getHelper().updateState();
                }
            },
            undo: () => {
                node.parent = oldParent;
                if (!tree.nodes.contains(node)) tree.nodes.add(node);
                for (const slot of slots) slot.parent = node;
                for (const link of connections) tree.attachLink(link);
                for (const slot of slots) slot.getHelper().updateState();
                node.notifyPropertyChanged('Slots', node.slots, node.slots);
                for (const slot of slots) {
                    slot.notifyPropertyChanged('Targets', slot.targets, slot.targets);
                    slot.notifyPropertyChanged('Sources', slot.sources, slot.sources);
                    slot.getHelper().updateState();
                }
            },
        });
        if (!handle.stopPropagation) this.deleted.emit({ node, handle });
    }
}

export class SlotHelper extends WorkflowHelperBase<SlotComponent> {
    readonly targetAdded = new EventEmitter<SlotComponent>(this);
    readonly targetRemoved = new EventEmitter<SlotComponent>(this);
    readonly sourceAdded = new EventEmitter<SlotComponent>(this);
    readonly sourceRemoved = new EventEmitter<SlotComponent>(this);
    readonly channelChanging = new EventEmitter<{ slot: SlotComponent; from: SlotChannel; to: SlotChannel; handle: WorkflowEventHandle }>(this);
    readonly channelChanged = new EventEmitter<{ slot: SlotComponent; from: SlotChannel; to: SlotChannel; handle: WorkflowEventHandle }>(this);

    setChannel(channel: SlotChannel): void {
        const slot = this.component;
        if (!slot) return;
        const tree = slot.parent?.parent;
        if (!tree) throw new Error('The slot is not attached to a tree; SetChannel cannot clean up existing connections.');
        const from = slot.channel;
        const handle: WorkflowEventHandle = { preventDefault: false, stopPropagation: false };
        this.channelChanging.emit({ slot, from, to: channel, handle });
        if (handle.preventDefault) return;

        const linksToRemove: WorkflowLink[] = [];
        const seen = new Set<WorkflowLink>();
        const allowsTargets = channel === SlotChannel.OneTarget
            || channel === SlotChannel.OneBoth
            || channel === SlotChannel.MultipleTargets
            || channel === SlotChannel.MultipleBoth;
        const allowsSources = channel === SlotChannel.OneSource
            || channel === SlotChannel.OneBoth
            || channel === SlotChannel.MultipleSources
            || channel === SlotChannel.MultipleBoth;
        if (!allowsTargets) {
            const outgoing = tree.linksMap.get(slot);
            if (outgoing) {
                for (const link of outgoing.values()) {
                    if (!seen.has(link)) { seen.add(link); linksToRemove.push(link); }
                }
            }
        }
        if (!allowsSources) {
            for (const map of tree.linksMap.values()) {
                const link = map.get(slot);
                if (link && !seen.has(link)) { seen.add(link); linksToRemove.push(link); }
            }
        }

        if (linksToRemove.length === 0) {
            slot.channel = channel;
            if (!handle.stopPropagation) this.channelChanged.emit({ slot, from, to: channel, handle });
            return;
        }

        const removal = linksToRemove.slice();
        tree.getHelper().submit({
            redo: () => {
                slot.channel = channel;
                for (const link of removal) tree.detachLink(link);
            },
            undo: () => {
                slot.channel = from;
                for (let i = removal.length - 1; i >= 0; i--) tree.attachLink(removal[i]);
            },
        });
        if (!handle.stopPropagation) this.channelChanged.emit({ slot, from, to: channel, handle });
    }

    updateState(): void {
        const slot = this.component;
        if (!slot) return;
        const preview = slot.state & (SlotState.PreviewSender | SlotState.PreviewReceiver);
        const hasOutgoing = slot.targets.count > 0;
        const hasIncoming = slot.sources.count > 0;
        let state = preview;
        if (hasOutgoing && hasIncoming) state |= SlotState.Sender | SlotState.Receiver;
        else if (hasOutgoing) state |= SlotState.Sender;
        else if (hasIncoming) state |= SlotState.Receiver;
        else state |= SlotState.StandBy;
        slot.state = state;
    }

    sendConnection(): void {
        const tree = this.component?.parent?.parent;
        if (tree?.getHelper() instanceof TreeHelper && this.component) tree.getHelper().sendConnection(this.component);
    }

    receiveConnection(): void {
        const tree = this.component?.parent?.parent;
        if (tree?.getHelper() instanceof TreeHelper && this.component) tree.getHelper().receiveConnection(this.component);
    }

    delete(): void {
        const slot = this.component;
        const node = slot?.parent;
        if (!slot || !node) return;
        const tree = node.parent;
        const links: WorkflowLink[] = [];
        const seen = new Set<WorkflowLink>();
        for (const target of slot.targets) {
            const targetTree = target.parent?.parent;
            const link = targetTree?.linksMap.get(slot)?.get(target);
            if (link && targetTree === tree && !seen.has(link)) { seen.add(link); links.push(link); }
        }
        for (const source of slot.sources) {
            const sourceTree = source.parent?.parent;
            const link = sourceTree?.linksMap.get(source)?.get(slot);
            if (link && sourceTree === tree && !seen.has(link)) { seen.add(link); links.push(link); }
        }
        if (!tree) {
            node.slots.remove(slot);
            slot.parent = null;
            return;
        }
        const oldParent = node;
        tree.getHelper().submit({
            redo: () => {
                for (const link of links) tree.detachLink(link);
                oldParent.slots.remove(slot);
                slot.parent = null;
            },
            undo: () => {
                oldParent.slots.add(slot);
                slot.parent = oldParent;
                for (const link of links) tree.attachLink(link);
            },
        });
    }
}

export class LinkHelper extends WorkflowHelperBase<WorkflowLink> {
    delete(): void {
        const link = this.component;
        const sender = link?.sender;
        const receiver = link?.receiver;
        const tree = sender?.parent?.parent;
        if (!link || !sender || !receiver || !tree) throw new Error('The link is not attached to a tree; deletion cannot be performed.');
        if (tree.linksMap.get(sender)?.get(receiver) !== link) return;
        tree.getHelper().submit({
            redo: () => tree.detachLink(link),
            undo: () => tree.attachLink(link),
        });
    }
}

export class TreeComponent extends WorkflowComponent {
    private _helper = new TreeHelper();
    private _layout = new CanvasLayout();
    private _virtualLink: WorkflowLink | null = null;
    private _nodes = new ObservableCollection<NodeComponent>();
    private _links = new ObservableCollection<WorkflowLink>();
    private _linksMap = new Map<SlotComponent, Map<SlotComponent, WorkflowLink>>();
    private _initStarted = false;
    private _helperInstalled = false;
    private _coreInitialized = false;
    private _dirty = false;
    private readonly _commands: { [key: string]: VeloxCommand } = {};

    constructor() {
        super();
        this._helper.install(this);
        this._helperInstalled = true;
    }

    get layout(): CanvasLayout { return this._layout; }
    set layout(value: CanvasLayout) {
        if (this._layout === value) return;
        const old = this._layout;
        this.raisePropertyChanging('Layout', old, value);
        this.onLayoutChanging(old, value);
        this._layout = value;
        this.onLayoutChanged(old, value);
        this.raisePropertyChanged('Layout', old, value);
    }

    get virtualLink(): WorkflowLink | null { return this._virtualLink; }
    set virtualLink(value: WorkflowLink | null) {
        if (this._virtualLink === value) return;
        const old = this._virtualLink;
        this.raisePropertyChanging('VirtualLink', old, value);
        this.onVirtualLinkChanging(old, value);
        this._virtualLink = value;
        this.onVirtualLinkChanged(old, value);
        this.raisePropertyChanged('VirtualLink', old, value);
    }

    get nodes(): ObservableCollection<NodeComponent> { return this._nodes; }
    set nodes(value: ObservableCollection<NodeComponent>) {
        if (this._nodes === value) return;
        const old = this._nodes;
        this.raisePropertyChanging('Nodes', old, value);
        this.onNodesChanging(old, value);
        this._nodes = value;
        this.onNodesChanged(old, value);
        this.raisePropertyChanged('Nodes', old, value);
    }

    get links(): ObservableCollection<WorkflowLink> { return this._links; }
    set links(value: ObservableCollection<WorkflowLink>) {
        if (this._links === value) return;
        const old = this._links;
        this.raisePropertyChanging('Links', old, value);
        this.onLinksChanging(old, value);
        this._links = value;
        this.onLinksChanged(old, value);
        this.raisePropertyChanged('Links', old, value);
    }

    get linksMap(): Map<SlotComponent, Map<SlotComponent, WorkflowLink>> { return this._linksMap; }

    get createNodeCommand(): VeloxCommand {
        return this._commands.createNode ??= new VeloxCommand((p) => { if (p instanceof NodeComponent) this._helper.createNode(p); });
    }
    get setPointerCommand(): VeloxCommand {
        return this._commands.setPointer ??= new VeloxCommand((p) => { if (p instanceof Anchor) this._helper.setPointer(p); });
    }
    get resetVirtualLinkCommand(): VeloxCommand {
        return this._commands.resetVirtualLink ??= new VeloxCommand(() => this._helper.resetVirtualLink());
    }
    get sendConnectionCommand(): VeloxCommand {
        return this._commands.sendConnection ??= new VeloxCommand((p) => { if (p instanceof SlotComponent) this._helper.sendConnection(p); });
    }
    get receiveConnectionCommand(): VeloxCommand {
        return this._commands.receiveConnection ??= new VeloxCommand((p) => { if (p instanceof SlotComponent) this._helper.receiveConnection(p); });
    }
    get submitCommand(): VeloxCommand {
        return this._commands.submit ??= new VeloxCommand((p) => { if (isActionPair(p)) this._helper.submit(p); });
    }
    get redoCommand(): VeloxCommand { return this._commands.redo ??= new VeloxCommand(() => this._helper.redo()); }
    get undoCommand(): VeloxCommand { return this._commands.undo ??= new VeloxCommand(() => this._helper.undo()); }

    getHelper(): TreeHelper { return this._helper; }
    setHelper(helper: WorkflowHelper): void {
        if (!(helper instanceof TreeHelper) || this._helper === helper) return;
        this._helper.uninstall(this);
        this._helper = helper;
        this._helper.install(this);
    }
    protected currentHelper(): WorkflowHelper { return this._helper; }

    initializeWorkflow(): void {
        if (!this._initStarted) { this._initStarted = true; }
        if (!this._helperInstalled) { this._helper.install(this); this._helperInstalled = true; }
        if (!this._coreInitialized) { this._coreInitialized = true; this.initializeWorkflowCore(); }
    }

    protected initializeWorkflowCore(): void { }

    connect(sender: SlotComponent, receiver: SlotComponent): WorkflowLink {
        const link = new WorkflowLink();
        link.sender = sender;
        link.receiver = receiver;
        link.isVisible = true;
        this.attachLink(link);
        return link;
    }

    /** Attaches an existing link to the tree, mirroring Core's RestoreLinkToTree ordering. */
    attachLink(link: WorkflowLink, visible = true): void {
        const sender = link.sender;
        const receiver = link.receiver;
        if (!sender || !receiver) return;
        if (!sender.targets.contains(receiver)) sender.targets.add(receiver);
        if (!receiver.sources.contains(sender)) receiver.sources.add(sender);
        let map = this._linksMap.get(sender);
        if (!map) { map = new Map(); this._linksMap.set(sender, map); }
        map.set(receiver, link);
        if (!this._links.contains(link)) this._links.add(link);
        link.initializeWorkflow();
        this._helper.linkAdded.emit(link);
        link.isVisible = visible;
        sender.getHelper().updateState();
        receiver.getHelper().updateState();
    }

    /** Detaches a link from the tree, mirroring Core's RemoveLinkFromTree ordering. */
    detachLink(link: WorkflowLink): void {
        const sender = link.sender;
        const receiver = link.receiver;
        if (!sender || !receiver) return;
        if (sender.targets.contains(receiver)) sender.targets.remove(receiver);
        if (receiver.sources.contains(sender)) receiver.sources.remove(sender);
        const map = this._linksMap.get(sender);
        if (map && map.get(receiver) === link) {
            map.delete(receiver);
            if (map.size === 0) this._linksMap.delete(sender);
        }
        if (this._links.contains(link)) this._links.remove(link);
        link.isVisible = false;
        this._helper.linkRemoved.emit(link);
        sender.getHelper().updateState();
        receiver.getHelper().updateState();
    }

    removeLink(sender: SlotComponent, receiver: SlotComponent): void {
        const link = this._linksMap.get(sender)?.get(receiver);
        if (!link) return;
        this.detachLink(link);
    }

    virtualize(viewport: Viewport): void { this._helper.virtualize(viewport); }

    /** Creates a NodeGroup snapshot from the nodes intersecting viewport, or from an explicit node list. */
    selectGroup(source: Viewport | readonly NodeComponent[], margin = 0): NodeGroup {
        if (!Number.isFinite(margin) || margin < 0) throw new RangeError('Margin must be finite and non-negative.');
        const wanted = new Set<NodeComponent>();
        if (source instanceof Viewport) {
            for (const node of this._nodes) {
                const anchor = node.anchor;
                const size = node.size;
                if (!Number.isFinite(anchor.horizontal) || !Number.isFinite(anchor.vertical)
                    || !Number.isFinite(size.width) || !Number.isFinite(size.height)) continue;
                if (source.intersectsWith(anchor.horizontal, anchor.vertical, size.width, size.height)) wanted.add(node);
            }
        } else {
            for (const node of source) if (node instanceof NodeComponent) wanted.add(node);
        }
        const selected: NodeComponent[] = [];
        const seen = new Set<NodeComponent>();
        for (const node of this._nodes) {
            if (wanted.has(node) && seen.add(node)) selected.push(node);
        }
        return new NodeGroup(this, selected, margin);
    }

    markDirty(): void { this._dirty = true; }
    consumeDirty(): boolean { const d = this._dirty; this._dirty = false; return d; }

    protected onLayoutChanging(_old: CanvasLayout, _next: CanvasLayout): void { }
    protected onLayoutChanged(_old: CanvasLayout, _next: CanvasLayout): void { }
    protected onVirtualLinkChanging(_old: WorkflowLink | null, _next: WorkflowLink | null): void { }
    protected onVirtualLinkChanged(_old: WorkflowLink | null, _next: WorkflowLink | null): void { }
    protected onNodesChanging(_old: ObservableCollection<NodeComponent>, _next: ObservableCollection<NodeComponent>): void { }
    protected onNodesChanged(_old: ObservableCollection<NodeComponent>, _next: ObservableCollection<NodeComponent>): void { }
    protected onLinksChanging(_old: ObservableCollection<WorkflowLink>, _next: ObservableCollection<WorkflowLink>): void { }
    protected onLinksChanged(_old: ObservableCollection<WorkflowLink>, _next: ObservableCollection<WorkflowLink>): void { }
}

export class NodeComponent extends WorkflowComponent {
    private _helper = new NodeHelper();
    private _parent: TreeComponent | null = null;
    private _anchor = new Anchor();
    private _size = new Size();
    private _slots = new ObservableCollection<SlotComponent>();
    private _initStarted = false;
    private _helperInstalled = false;
    private _coreInitialized = false;
    private readonly _commands: { [key: string]: VeloxCommand } = {};

    constructor() {
        super();
        this._helper.install(this);
        this._helperInstalled = true;
    }

    get parent(): TreeComponent | null { return this._parent; }
    set parent(value: TreeComponent | null) {
        if (this._parent === value) return;
        const old = this._parent;
        this.raisePropertyChanging('Parent', old, value);
        this.onParentChanging(old, value);
        this._parent = value;
        this.onParentChanged(old, value);
        this.raisePropertyChanged('Parent', old, value);
    }

    /** Returns the stored world anchor (the value the setter accepts). */
    getWorldAnchor(): Anchor { return this.anchor.expand(this._parent?.layout?.scale); }

    /** Returns the stored world size (the value the setter accepts). */
    getWorldSize(): Size { return this.size.expand(this._parent?.layout?.scale); }

    /** Collapsed view value: world anchor divided by the parent layout's scale (matches Core). */
    get anchor(): Anchor { return this._anchor.collapse(this._parent?.layout?.scale); }
    set anchor(value: Anchor) {
        if (this._anchor.equals(value)) return;
        const old = this._anchor;
        this.raisePropertyChanging('Anchor', old, value);
        this.onAnchorChanging(old, value);
        this._anchor = value;
        this.onAnchorChanged(old, value);
        this.raisePropertyChanged('Anchor', old, value);
    }

    get size(): Size { return this._size.collapse(this._parent?.layout?.scale); }
    set size(value: Size) {
        if (this._size.equals(value)) return;
        const old = this._size;
        this.raisePropertyChanging('Size', old, value);
        this.onSizeChanging(old, value);
        this._size = value;
        this.onSizeChanged(old, value);
        this.raisePropertyChanged('Size', old, value);
    }

    get slots(): ObservableCollection<SlotComponent> { return this._slots; }
    set slots(value: ObservableCollection<SlotComponent>) {
        if (this._slots === value) return;
        const old = this._slots;
        this.raisePropertyChanging('Slots', old, value);
        this.onSlotsChanging(old, value);
        this._slots = value;
        this.onSlotsChanged(old, value);
        this.raisePropertyChanged('Slots', old, value);
    }

    get moveCommand(): VeloxCommand { return this._commands.move ??= new VeloxCommand((p) => { if (p instanceof Offset) this._helper.move(p); }); }
    get setAnchorCommand(): VeloxCommand { return this._commands.setAnchor ??= new VeloxCommand((p) => { if (p instanceof Anchor) this._helper.setAnchor(p); }); }
    get setSizeCommand(): VeloxCommand { return this._commands.setSize ??= new VeloxCommand((p) => { if (p instanceof Size) this._helper.setSize(p); }); }
    get createSlotCommand(): VeloxCommand { return this._commands.createSlot ??= new VeloxCommand((p) => { if (p instanceof SlotComponent) this._helper.createSlot(p); }); }
    get deleteCommand(): VeloxCommand { return this._commands.delete ??= new VeloxCommand(() => this._helper.delete()); }
    get receiveCommand(): VeloxCommand {
        return this._commands.receive ??= new VeloxCommand(async (p, ct) => { await this._helper.receiveAsync(p, ct); });
    }
    get broadcastCommand(): VeloxCommand {
        return this._commands.broadcast ??= new VeloxCommand((p, ct) => this._helper.broadcastAsync(p, ct));
    }
    get reverseBroadcastCommand(): VeloxCommand {
        return this._commands.reverse ??= new VeloxCommand((p, ct) => this._helper.reverseBroadcastAsync(p, ct));
    }

    getHelper(): NodeHelper { return this._helper; }
    setHelper(helper: WorkflowHelper): void {
        if (!(helper instanceof NodeHelper) || this._helper === helper) return;
        this._helper.uninstall(this);
        this._helper = helper;
        this._helper.install(this);
    }
    protected currentHelper(): WorkflowHelper { return this._helper; }

    initializeWorkflow(): void {
        if (!this._initStarted) this._initStarted = true;
        if (!this._helperInstalled) { this._helper.install(this); this._helperInstalled = true; }
        if (!this._coreInitialized) { this._coreInitialized = true; this.initializeWorkflowCore(); }
    }

    protected initializeWorkflowCore(): void { }

    /** Factory hook; subclasses override to create their own slot type polymorphically. */
    createSlotComponent<T extends SlotComponent>(factory: () => T): T {
        return factory();
    }

    protected onParentChanging(_old: TreeComponent | null, _next: TreeComponent | null): void { }
    protected onParentChanged(_old: TreeComponent | null, _next: TreeComponent | null): void { }
    protected onAnchorChanging(_old: Anchor, _next: Anchor): void { }
    protected onAnchorChanged(_old: Anchor, _next: Anchor): void { }
    protected onSizeChanging(_old: Size, _next: Size): void { }
    protected onSizeChanged(_old: Size, _next: Size): void { }
    protected onSlotsChanging(_old: ObservableCollection<SlotComponent>, _next: ObservableCollection<SlotComponent>): void { }
    protected onSlotsChanged(_old: ObservableCollection<SlotComponent>, _next: ObservableCollection<SlotComponent>): void { }
}

export class SlotComponent extends WorkflowComponent {
    private _helper = new SlotHelper();
    private _targets = new ObservableCollection<SlotComponent>();
    private _sources = new ObservableCollection<SlotComponent>();
    private _parent: NodeComponent | null = null;
    private _channel: SlotChannel = SlotChannel.MultipleBoth;
    private _state: SlotState = SlotState.StandBy;
    private _anchor = new Anchor(Number.NaN, Number.NaN, 0);
    private _initStarted = false;
    private _helperInstalled = false;
    private _coreInitialized = false;
    private readonly _commands: { [key: string]: VeloxCommand } = {};

    constructor() {
        super();
        this._helper.install(this);
        this._helperInstalled = true;
    }

    get targets(): ObservableCollection<SlotComponent> { return this._targets; }
    get sources(): ObservableCollection<SlotComponent> { return this._sources; }
    get parent(): NodeComponent | null { return this._parent; }
    set parent(value: NodeComponent | null) {
        if (this._parent === value) return;
        const old = this._parent;
        this.raisePropertyChanging('Parent', old, value);
        this.onParentChanging(old, value);
        this._parent = value;
        this.onParentChanged(old, value);
        this.raisePropertyChanged('Parent', old, value);
    }

    get channel(): SlotChannel { return this._channel; }
    set channel(value: SlotChannel) {
        if (this._channel === value) return;
        const old = this._channel;
        this.raisePropertyChanging('Channel', old, value);
        this.onChannelChanging(old, value);
        this._channel = value;
        this.onChannelChanged(old, value);
        this.raisePropertyChanged('Channel', old, value);
    }

    get state(): SlotState { return this._state; }
    set state(value: SlotState) {
        if (this._state === value) return;
        const old = this._state;
        this.raisePropertyChanging('State', old, value);
        this.onStateChanging(old, value);
        this._state = value;
        this.onStateChanged(old, value);
        this.raisePropertyChanged('State', old, value);
    }

    get anchor(): Anchor { return this._anchor; }
    set anchor(value: Anchor) {
        if (this._anchor.equals(value)) return;
        const old = this._anchor;
        this.raisePropertyChanging('Anchor', old, value);
        this.onAnchorChanging(old, value);
        this._anchor = value;
        this.onAnchorChanged(old, value);
        this.raisePropertyChanged('Anchor', old, value);
    }

    /** The scale at which this anchor was last measured; used by zoom prediction (same role as RecordSlotAnchorScale). */
    measuredScale = 0;

    get setChannelCommand(): VeloxCommand {
        return this._commands.setChannel ??= new VeloxCommand((p) => { if (typeof p === 'number') this._helper.setChannel(p as SlotChannel); });
    }
    get sendConnectionCommand(): VeloxCommand { return this._commands.send ??= new VeloxCommand(() => this._helper.sendConnection()); }
    get receiveConnectionCommand(): VeloxCommand { return this._commands.receive ??= new VeloxCommand(() => this._helper.receiveConnection()); }
    get deleteCommand(): VeloxCommand { return this._commands.delete ??= new VeloxCommand(() => this._helper.delete()); }

    getHelper(): SlotHelper { return this._helper; }
    setHelper(helper: WorkflowHelper): void {
        if (!(helper instanceof SlotHelper) || this._helper === helper) return;
        this._helper.uninstall(this);
        this._helper = helper;
        this._helper.install(this);
    }
    protected currentHelper(): WorkflowHelper { return this._helper; }

    initializeWorkflow(): void {
        if (!this._initStarted) this._initStarted = true;
        if (!this._helperInstalled) { this._helper.install(this); this._helperInstalled = true; }
        if (!this._coreInitialized) { this._coreInitialized = true; this.initializeWorkflowCore(); }
    }

    protected initializeWorkflowCore(): void { }
    protected onParentChanging(_old: NodeComponent | null, _next: NodeComponent | null): void { }
    protected onParentChanged(_old: NodeComponent | null, _next: NodeComponent | null): void { }
    protected onChannelChanging(_old: SlotChannel, _next: SlotChannel): void { }
    protected onChannelChanged(_old: SlotChannel, _next: SlotChannel): void { }
    protected onStateChanging(_old: SlotState, _next: SlotState): void { }
    protected onStateChanged(_old: SlotState, _next: SlotState): void { }
    protected onAnchorChanging(_old: Anchor, _next: Anchor): void { }
    protected onAnchorChanged(_old: Anchor, _next: Anchor): void { }
}

export class WorkflowLink extends WorkflowComponent {
    private _helper = new LinkHelper();
    private _sender: SlotComponent | null = null;
    private _receiver: SlotComponent | null = null;
    private _isVisible = true;
    private _initStarted = false;
    private _helperInstalled = false;
    private _coreInitialized = false;
    private readonly _commands: { [key: string]: VeloxCommand } = {};

    constructor() {
        super();
        this._helper.install(this);
        this._helperInstalled = true;
    }

    get sender(): SlotComponent | null { return this._sender; }
    set sender(value: SlotComponent | null) {
        if (this._sender === value) return;
        const old = this._sender;
        this.raisePropertyChanging('Sender', old, value);
        this.onSenderChanging(old, value);
        this._sender = value;
        this.onSenderChanged(old, value);
        this.raisePropertyChanged('Sender', old, value);
    }

    get receiver(): SlotComponent | null { return this._receiver; }
    set receiver(value: SlotComponent | null) {
        if (this._receiver === value) return;
        const old = this._receiver;
        this.raisePropertyChanging('Receiver', old, value);
        this.onReceiverChanging(old, value);
        this._receiver = value;
        this.onReceiverChanged(old, value);
        this.raisePropertyChanged('Receiver', old, value);
    }

    get isVisible(): boolean { return this._isVisible; }
    set isVisible(value: boolean) {
        if (this._isVisible === value) return;
        const old = this._isVisible;
        this.raisePropertyChanging('IsVisible', old, value);
        this.onIsVisibleChanging(old, value);
        this._isVisible = value;
        this.onIsVisibleChanged(old, value);
        this.raisePropertyChanged('IsVisible', old, value);
    }

    get deleteCommand(): VeloxCommand { return this._commands.delete ??= new VeloxCommand(() => this._helper.delete()); }

    getHelper(): LinkHelper { return this._helper; }
    setHelper(helper: WorkflowHelper): void {
        if (!(helper instanceof LinkHelper) || this._helper === helper) return;
        this._helper.uninstall(this);
        this._helper = helper;
        this._helper.install(this);
    }
    protected currentHelper(): WorkflowHelper { return this._helper; }

    initializeWorkflow(): void {
        if (!this._initStarted) this._initStarted = true;
        if (!this._helperInstalled) { this._helper.install(this); this._helperInstalled = true; }
        if (!this._coreInitialized) { this._coreInitialized = true; this.initializeWorkflowCore(); }
    }

    protected initializeWorkflowCore(): void { }
    protected onSenderChanging(_old: SlotComponent | null, _next: SlotComponent | null): void { }
    protected onSenderChanged(_old: SlotComponent | null, _next: SlotComponent | null): void { }
    protected onReceiverChanging(_old: SlotComponent | null, _next: SlotComponent | null): void { }
    protected onReceiverChanged(_old: SlotComponent | null, _next: SlotComponent | null): void { }
    protected onIsVisibleChanging(_old: boolean, _next: boolean): void { }
    protected onIsVisibleChanged(_old: boolean, _next: boolean): void { }
}

/** Captures node world anchors at pointer down and submits the net displacement as one undoable step. */
export class NodeMoveGesture {
    private closed = false;

    private constructor(
        private readonly tree: TreeComponent,
        private readonly entries: Array<{ node: NodeComponent; from: Anchor; to: Anchor }>) { }

    static begin(tree: TreeComponent, nodes: NodeComponent | Iterable<NodeComponent> | null): NodeMoveGesture | null {
        if (!(tree instanceof TreeComponent)) throw new TypeError('tree must be a TreeComponent.');
        const list = nodes instanceof NodeComponent ? [nodes] : nodes ? Array.from(nodes) : [];
        const seen = new Set<NodeComponent>();
        const entries: Array<{ node: NodeComponent; from: Anchor; to: Anchor }> = [];
        for (const node of list) {
            if (!(node instanceof NodeComponent) || node.parent !== tree || seen.has(node)) continue;
            seen.add(node);
            const world = node.getWorldAnchor();
            const snapshot = new Anchor(world.horizontal, world.vertical, world.layer);
            entries.push({ node, from: snapshot, to: snapshot });
        }
        return entries.length === 0 ? null : new NodeMoveGesture(tree, entries);
    }

    commit(): boolean {
        if (this.closed) return false;
        this.closed = true;
        const changed = this.entries.filter(entry => {
            if (entry.node.parent !== this.tree || !this.tree.nodes.contains(entry.node)) return false;
            const current = entry.node.getWorldAnchor();
            if (current.horizontal === entry.from.horizontal
                && current.vertical === entry.from.vertical
                && current.layer === entry.from.layer) return false;
            entry.to = current;
            return true;
        });
        if (changed.length === 0) return false;
        const moves = changed.slice();
        this.tree.getHelper().submit({
            redo: () => {
                for (const move of moves) {
                    move.node.anchor = new Anchor(move.to.horizontal, move.to.vertical, move.to.layer);
                }
            },
            undo: () => {
                for (const move of moves) {
                    move.node.anchor = new Anchor(move.from.horizontal, move.from.vertical, move.from.layer);
                }
            },
        });
        return true;
    }

    abandon(): void { this.closed = true; }
}

/** Snapshot of selected nodes with a fixed canvas-local margin, mirroring Core's NodeGroup. */
export class NodeGroup {
    constructor(
        readonly tree: TreeComponent,
        readonly nodes: readonly NodeComponent[],
        readonly margin: number) { }

    get count(): number { return this.nodes.length; }

    get bounds(): Viewport {
        let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
        let found = false;
        for (const node of this.nodes) {
            if (node.parent !== this.tree) continue;
            const anchor = node.anchor;
            const size = node.size;
            if (!Number.isFinite(anchor.horizontal) || !Number.isFinite(anchor.vertical)
                || !Number.isFinite(size.width) || !Number.isFinite(size.height)) continue;
            found = true;
            minX = Math.min(minX, anchor.horizontal);
            minY = Math.min(minY, anchor.vertical);
            maxX = Math.max(maxX, anchor.horizontal + size.width);
            maxY = Math.max(maxY, anchor.vertical + size.height);
        }
        if (!found) return Viewport.empty;
        return new Viewport(minX - this.margin, minY - this.margin,
            maxX - minX + this.margin * 2, maxY - minY + this.margin * 2);
    }

    /** Moves every attached group node by the canvas-local offset; not undoable, matching Core. */
    move(offset: Offset): number {
        if (!Number.isFinite(offset.horizontal) || !Number.isFinite(offset.vertical)) {
            throw new RangeError('Offset components must be finite.');
        }
        let moved = 0;
        for (const node of this.nodes) {
            if (node.parent !== this.tree) continue;
            const before = node.getWorldAnchor();
            node.getHelper().move(offset);
            const after = node.getWorldAnchor();
            if (before.horizontal !== after.horizontal || before.vertical !== after.vertical) moved++;
        }
        return moved;
    }

    /** Deletes every attached group node and its touching links as one undoable step. */
    delete(): number {
        if (this.count === 0) return 0;
        const tree = this.tree;
        const wanted = new Set(this.nodes);
        const deleteNodes: NodeComponent[] = [];
        const originalIndices = new Map<NodeComponent, number>();
        const deletedHandles: Array<{ node: NodeComponent; handle: WorkflowEventHandle }> = [];
        for (let index = 0; index < tree.nodes.count; index++) {
            const node = tree.nodes.get(index);
            if (!wanted.has(node) || originalIndices.has(node)) continue;
            const handle: WorkflowEventHandle = { preventDefault: false, stopPropagation: false };
            node.getHelper().deleting.emit({ node, handle });
            if (handle.preventDefault) continue;
            originalIndices.set(node, index);
            deleteNodes.push(node);
            deletedHandles.push({ node, handle });
        }
        if (deleteNodes.length === 0) return 0;

        const linkSet = new Set<WorkflowLink>();
        for (const node of deleteNodes) {
            for (const slot of node.slots) {
                for (const target of slot.targets) {
                    if (target.parent?.parent === tree) {
                        const link = tree.linksMap.get(slot)?.get(target);
                        if (link) linkSet.add(link);
                    }
                }
                for (const source of slot.sources) {
                    if (source.parent?.parent === tree) {
                        const link = tree.linksMap.get(source)?.get(slot);
                        if (link) linkSet.add(link);
                    }
                }
            }
        }
        const removedLinks: WorkflowLink[] = [];
        for (const link of tree.links) if (linkSet.has(link)) removedLinks.push(link);

        const affectedSlots: SlotComponent[] = [];
        const affectedSet = new Set<SlotComponent>();
        for (const node of deleteNodes) {
            for (const slot of node.slots) if (affectedSet.add(slot)) affectedSlots.push(slot);
        }
        for (const link of removedLinks) {
            if (link.sender && affectedSet.add(link.sender)) affectedSlots.push(link.sender);
            if (link.receiver && affectedSet.add(link.receiver)) affectedSlots.push(link.receiver);
        }

        const restoreOrder = deleteNodes.slice().sort((a, b) => (originalIndices.get(a) ?? 0) - (originalIndices.get(b) ?? 0));
        const snapshotLinks = removedLinks.slice();
        tree.getHelper().submit({
            redo: () => {
                for (const link of snapshotLinks) tree.detachLink(link);
                for (const node of deleteNodes) {
                    for (const slot of node.slots) slot.parent = null;
                    tree.nodes.remove(node);
                    node.parent = null;
                }
                for (const slot of affectedSlots) slot.getHelper().updateState();
            },
            undo: () => {
                for (const node of restoreOrder) {
                    node.parent = tree;
                    if (!tree.nodes.contains(node)) {
                        const index = Math.min(originalIndices.get(node) ?? tree.nodes.count, tree.nodes.count);
                        tree.nodes.insert(Math.max(0, index), node);
                    }
                    for (const slot of node.slots) slot.parent = node;
                }
                for (const link of snapshotLinks) tree.attachLink(link);
                for (const slot of affectedSlots) slot.getHelper().updateState();
                for (const node of restoreOrder) {
                    node.notifyPropertyChanged('Slots', node.slots, node.slots);
                    for (const slot of node.slots) {
                        slot.notifyPropertyChanged('Targets', slot.targets, slot.targets);
                        slot.notifyPropertyChanged('Sources', slot.sources, slot.sources);
                        slot.getHelper().updateState();
                    }
                }
            },
        });
        for (const { node, handle } of deletedHandles) {
            if (!handle.stopPropagation) node.getHelper().deleted.emit({ node, handle });
        }
        return deleteNodes.length;
    }
}

function createRuntimeId(): string {
    const cryptoObj = (globalThis as { crypto?: { randomUUID?: () => string } }).crypto;
    if (cryptoObj?.randomUUID) return cryptoObj.randomUUID().replace(/-/g, '');
    return Math.random().toString(16).slice(2) + Date.now().toString(16);
}

function isActionPair(value: unknown): value is ActionPair {
    return typeof value === 'object' && value !== null
        && typeof (value as ActionPair).redo === 'function'
        && typeof (value as ActionPair).undo === 'function';
}
