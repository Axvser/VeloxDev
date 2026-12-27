// Tickable channels mirroring VeloxDev.Core.TimeLine.TickManager: one active frame driver per channel,
// single pump, Awake/Start/Update/LateUpdate/FixedUpdate/FixedBatch/Exit lifecycle, order, statistics,
// frame budget and zero steady-state per-frame allocation. JavaScript is single-threaded, so Owner and
// Background dispatch synchronously on the same host frame callback; ThreadMode is carried for API parity.
// One host frame is one pump wake: Step mode delivers up to maxStepsPerCall owed steps per wake and leaves
// the rest owed for later wakes; Batch mode delivers every owed step of one wake as one FixedBatch call.

import type { FrameEventArgs } from './workflow.js';
import { scheduleFrame, cancelFrame } from './bridge.js';

export const DEFAULT_TICK_CHANNEL = 'default';

export enum TickThreadMode {
    Owner = 0,
    Background = 1,
}

export enum TickFixedMode {
    Step = 0,
    Batch = 1,
}

/** Host-owned render or vsync frame source that replaces a channel's built-in timer driver. */
export interface ITickFrameDriver {
    attach(onFrame: (timestampMs: number) => void): void;
    detach(): void;
}

/**
 * Fixed-step delivery event. Inherited `deltaTime` is the whole batch span (`steps` times `fixedStep`),
 * inherited `totalTime` is the virtual time after the batch, `fixedStepIndex` is the last step ordinal,
 * and `fixedPendingSteps` is zero because the wake delivered every owed step.
 */
export interface FixedBatchEventArgs extends FrameEventArgs {
    /** 1-based ordinal of the first fixed step in this batch. */
    firstStepIndex: number;
    /** Number of fixed steps delivered by this batch; at least one. */
    steps: number;
}

export interface RunnableModule {
    invokeAwake?(): void;
    invokeStart?(): void;
    invokeUpdate?(e: FrameEventArgs): void;
    invokeLateUpdate?(e: FrameEventArgs): void;
    invokeFixedUpdate?(e: FrameEventArgs): void;
    invokeFixedBatch?(e: FixedBatchEventArgs): void;
    invokeExit?(): void;
    /** Optional ordering key; lower values run first and equal values keep registration order. */
    order?: number;
}

export interface TickChannelStatistics {
    readonly currentFPS: number;
    readonly targetFPS: number;
    readonly totalFrames: number;
    readonly averageFrameMilliseconds: number;
    readonly p50FrameMilliseconds: number;
    readonly p95FrameMilliseconds: number;
    readonly p99FrameMilliseconds: number;
    readonly maxFrameMilliseconds: number;
    readonly fixedPendingSteps: number;
    readonly fixedSkippedSteps: number;
    readonly longFrameCount: number;
    readonly frameBudgetMilliseconds: number;
}

export interface TickRegistrationOptions {
    order?: number;
    threadMode?: TickThreadMode;
    weak?: boolean;
}

const INTERVAL_WINDOW_SIZE = 256;

function nowMs(): number {
    const perf = (globalThis as { performance?: { now?: () => number } }).performance;
    return perf?.now ? perf.now() : Date.now();
}

function formatTimeSpan(ms: number): string {
    const totalSeconds = ms / 1000;
    const hours = Math.floor(totalSeconds / 3600);
    const minutes = Math.floor((totalSeconds % 3600) / 60);
    const seconds = totalSeconds % 60;
    return `${String(hours).padStart(2, '0')}:${String(minutes).padStart(2, '0')}:${seconds.toFixed(7).padStart(10, '0')}`;
}

class ReusableFrameEventArgs implements FrameEventArgs {
    deltaMs = 0;
    totalMs = 0;
    currentFps = 0;
    targetFps = 60;
    handled = false;
    fixedInterpolationAlpha = 0;
    fixedStepIndex = 0;
    fixedEarnedSteps = 0;
    fixedPendingSteps = 0;
    fixedStepMs = 0;
    fixedAccumulatorFraction = 0;
    fixedEpoch = 0;
    fixedSkippedSteps = 0;

    get deltaTime(): string { return formatTimeSpan(this.deltaMs); }
    get totalTime(): string { return formatTimeSpan(this.totalMs); }
    get fixedStep(): string { return formatTimeSpan(this.fixedStepMs); }
}

class ReusableFixedBatchEventArgs extends ReusableFrameEventArgs implements FixedBatchEventArgs {
    firstStepIndex = 0;
    steps = 0;
}

class BrowserFrameDriver implements ITickFrameDriver {
    private callback: ((timestampMs: number) => void) | null = null;
    private handle = 0;
    private timer: ReturnType<typeof setTimeout> | null = null;
    private readonly onAnimationFrame = (timestampMs: number): void => { this.handle = 0; this.invoke(timestampMs); };
    private readonly onTimer = (): void => { this.timer = null; this.invoke(nowMs()); };

    attach(onFrame: (timestampMs: number) => void): void {
        this.callback = onFrame;
        this.schedule();
    }

    detach(): void {
        this.callback = null;
        if (this.handle) {
            cancelFrame(this.handle);
            this.handle = 0;
        }
        if (this.timer !== null) {
            clearTimeout(this.timer);
            this.timer = null;
        }
    }

    private invoke(timestampMs: number): void {
        const callback = this.callback;
        if (!callback) return;
        try {
            callback(timestampMs);
        } catch {
            // A callback fault must not stop the browser frame driver.
        }
        if (this.callback) this.schedule();
    }

    private schedule(): void {
        if (typeof requestAnimationFrame === 'function') {
            this.handle = scheduleFrame(this.onAnimationFrame);
        } else {
            this.timer = setTimeout(this.onTimer, 16);
        }
    }
}

interface BehaviorWrapper {
    behavior: RunnableModule | null;
    weak: { deref(): RunnableModule | undefined } | null;
    order: number;
    sequence: number;
    active: boolean;
    startPending: boolean;
    threadMode: TickThreadMode;
}

interface TickOperation {
    add: boolean;
    behavior: RunnableModule;
    order: number;
    threadMode: TickThreadMode;
    weak: boolean;
}

class TickChannel {
    readonly name: string;
    private readonly strong = new Map<RunnableModule, BehaviorWrapper>();
    private readonly weakMap = new WeakMap<object, BehaviorWrapper>();
    private weakWrappers: BehaviorWrapper[] = [];
    private wrappers: BehaviorWrapper[] = [];
    private wrappersDirty = false;
    private hasPendingStarts = false;
    private sequence = 0;
    private operations: TickOperation[] = [];
    private running = false;
    private paused = false;
    private generation = 0;
    private iterationRunning = false;
    private targetFps = 60;
    private fixedIntervalMs = 16;
    private maxStepsPerCall = 8;
    private frameBudgetMs = 0;
    private timeScale = 1;
    private nextUpdateDeadlineMs = 0;
    private lastTimestampMs: number | null = null;
    private fixedAccumulatorMs = 0;
    private fixedEarnedSteps = 0;
    private fixedDeliveredSteps = 0;
    private fixedSkippedSteps = 0;
    private fixedEpoch = 0;
    private fixedMode: TickFixedMode = TickFixedMode.Step;
    private fixedModeBound = false;
    private pendingSkipFixedSteps = 0;
    private removed = false;
    private virtualTotalMs = 0;
    private totalFrames = 0;
    private currentFps = 0;
    private fpsCounter = 0;
    private fpsLastUpdateMs = 0;
    private lastProducedFrameAt: number | null = null;
    private longFrameCount = 0;
    private readonly frameIntervals: number[] = [];
    private frameIntervalNext = 0;
    private readonly updateArgs = new ReusableFrameEventArgs();
    private readonly fixedArgs = new ReusableFrameEventArgs();
    private readonly batchArgs = new ReusableFixedBatchEventArgs();
    private configuredDriver: ITickFrameDriver | null = null;
    private activeDriver: ITickFrameDriver | null = null;
    private defaultDriver: ITickFrameDriver | null = null;

    constructor(name: string) {
        this.name = name;
    }

    get isRunning(): boolean { return this.running; }
    get isPaused(): boolean { return this.paused; }
    get targetFPS(): number { return this.targetFps; }
    get currentFPS(): number { return this.currentFps; }
    get totalFramesProduced(): number { return this.totalFrames; }
    get totalTimeMs(): number { return this.virtualTotalMs; }
    get timeScaleValue(): number { return this.timeScale; }
    get frameDriver(): ITickFrameDriver | null { return this.configuredDriver; }

    register(behavior: RunnableModule, threadMode = TickThreadMode.Owner, order = 0, weak = false): void {
        this.operations.push({ add: true, behavior, order, threadMode, weak });
    }

    unregister(behavior: RunnableModule): void {
        this.operations.push({ add: false, behavior, order: 0, threadMode: TickThreadMode.Owner, weak: false });
    }

    setTargetFPS(fps: number): void {
        if (!Number.isFinite(fps) || fps < 1 || fps > 1000) return;
        this.targetFps = Math.trunc(fps);
    }

    setFixedUpdateInterval(intervalMs: number): void {
        if (!Number.isFinite(intervalMs) || intervalMs < 1 || intervalMs > 1000) return;
        this.fixedIntervalMs = intervalMs;
        this.fixedAccumulatorMs = 0;
    }

    setFixedUpdateMaxSteps(maxStepsPerCall: number): void {
        if (!Number.isFinite(maxStepsPerCall) || maxStepsPerCall < 1) return;
        this.maxStepsPerCall = Math.trunc(maxStepsPerCall);
    }

    setFixedUpdateMode(mode: TickFixedMode): void {
        if (this.removed) return;
        const normalized = mode === TickFixedMode.Batch ? TickFixedMode.Batch : TickFixedMode.Step;
        if (!this.fixedModeBound) {
            this.fixedMode = normalized;
            this.fixedModeBound = true;
            return;
        }
        if (this.fixedMode !== normalized) {
            // The TS SDK has no OnBehaviorError channel; report conflicts and keep the bound mode.
            if (typeof console !== 'undefined') {
                console.error(
                    `[${this.name}] FixedMode error: Channel '${this.name}' is already bound to fixed mode `
                    + `${TickFixedMode[this.fixedMode]} and cannot switch to ${TickFixedMode[normalized]}.`);
            }
        }
    }

    skipFixedSteps(steps: number): void {
        if (!Number.isFinite(steps) || steps <= 0) return;
        const amount = Math.trunc(steps);
        if (amount <= 0) return;
        const next = this.pendingSkipFixedSteps + amount;
        this.pendingSkipFixedSteps = next > Number.MAX_SAFE_INTEGER ? Number.MAX_SAFE_INTEGER : next;
    }

    setFrameBudget(budgetMs: number): void {
        this.frameBudgetMs = Number.isFinite(budgetMs) && budgetMs > 0 ? budgetMs : 0;
    }

    setTimeScale(scale: number): void {
        if (!Number.isFinite(scale) || scale < 0) return;
        if (this.timeScale === scale) return;
        this.timeScale = scale;
        // A rate change rebases the time source, so owed debt and the sub-step remainder are discarded.
        this.rebaseFixedClock();
    }

    setFrameDriver(driver: ITickFrameDriver | null): void {
        if (this.configuredDriver === driver) return;
        this.configuredDriver = driver;
        if (!this.running) return;
        this.detachActiveDriver();
        this.generation++;
        this.lastTimestampMs = null;
        this.nextUpdateDeadlineMs = 0;
        this.attachActiveDriver();
    }

    start(): boolean {
        if (this.removed) return false;
        if (this.running) return true;
        this.running = true;
        this.paused = false;
        this.generation++;
        this.iterationRunning = false;
        this.lastTimestampMs = null;
        this.nextUpdateDeadlineMs = 0;
        this.resetFixedClock();
        this.virtualTotalMs = 0;
        this.totalFrames = 0;
        this.currentFps = 0;
        this.fpsCounter = 0;
        this.fpsLastUpdateMs = nowMs();
        this.lastProducedFrameAt = null;
        this.longFrameCount = 0;
        this.frameIntervals.length = 0;
        this.frameIntervalNext = 0;
        this.wrappersDirty = true;
        this.rebuildWrappers();
        if (!this.attachActiveDriver()) {
            this.running = false;
            return false;
        }
        return true;
    }

    stop(): boolean {
        if (!this.running) return true;
        this.running = false;
        this.generation++;
        this.detachActiveDriver();
        this.operations.length = 0;
        this.resetFixedClock();
        this.virtualTotalMs = 0;
        this.totalFrames = 0;
        this.currentFps = 0;
        this.fpsCounter = 0;
        this.longFrameCount = 0;
        this.frameIntervals.length = 0;
        this.frameIntervalNext = 0;
        this.lastProducedFrameAt = null;
        this.paused = false;
        return true;
    }

    pause(): void {
        if (!this.running || this.paused) return;
        this.paused = true;
        this.rebaseFixedClock();
    }

    resume(): void {
        if (!this.running || !this.paused) return;
        this.paused = false;
        this.lastTimestampMs = null;
        this.rebaseFixedClock();
    }

    remove(): boolean {
        if (this.running) return false;
        this.removed = true;
        this.pendingSkipFixedSteps = 0;
        const wrappers = this.getWrappers();
        for (let i = 0; i < wrappers.length; i++) {
            const wrapper = wrappers[i];
            if (!wrapper.active) continue;
            const behavior = this.resolve(wrapper);
            if (behavior?.invokeExit) {
                try { behavior.invokeExit(); } catch { /* errors are isolated per hook */ }
            }
            wrapper.active = false;
        }
        this.strong.clear();
        this.weakWrappers.length = 0;
        this.wrappers = [];
        this.operations.length = 0;
        this.configuredDriver = null;
        return true;
    }

    getStatistics(): TickChannelStatistics {
        const sorted = this.frameIntervals.slice().sort((a, b) => a - b);
        const count = sorted.length;
        let sum = 0;
        for (let i = 0; i < count; i++) sum += sorted[i];
        const percentile = (p: number): number => {
            if (count === 0) return 0;
            const rank = Math.ceil((p / 100) * count);
            return sorted[Math.max(0, Math.min(count - 1, rank - 1))];
        };
        return {
            currentFPS: this.currentFps,
            targetFPS: this.targetFps,
            totalFrames: this.totalFrames,
            averageFrameMilliseconds: count > 0 ? sum / count : 0,
            p50FrameMilliseconds: percentile(50),
            p95FrameMilliseconds: percentile(95),
            p99FrameMilliseconds: percentile(99),
            maxFrameMilliseconds: count > 0 ? sorted[count - 1] : 0,
            fixedPendingSteps: this.pendingFixedSteps(),
            fixedSkippedSteps: this.fixedSkippedSteps,
            longFrameCount: this.longFrameCount,
            frameBudgetMilliseconds: this.frameBudgetMs,
        };
    }

    private attachActiveDriver(): boolean {
        const driver = this.configuredDriver ?? (this.defaultDriver ??= new BrowserFrameDriver());
        const generation = this.generation;
        try {
            driver.attach(timestampMs => {
                if (this.running && this.generation === generation) this.handleHostFrame(timestampMs);
            });
            this.activeDriver = driver;
            return true;
        } catch {
            this.activeDriver = null;
            return false;
        }
    }

    private detachActiveDriver(): void {
        const driver = this.activeDriver;
        this.activeDriver = null;
        if (!driver) return;
        try { driver.detach(); } catch { /* detach must not throw into the channel */ }
    }

    private handleHostFrame(timestampMs: number): void {
        if (!this.running || this.iterationRunning) return;
        const now = Number.isFinite(timestampMs) ? timestampMs : nowMs();
        if (this.paused || this.timeScale <= 0) {
            this.lastTimestampMs = now;
            return;
        }
        this.iterationRunning = true;
        try {
            this.processOperations();
            const wrappers = this.getWrappers();
            const deltaMs = this.lastTimestampMs === null ? 0 : Math.max(0, now - this.lastTimestampMs);
            this.lastTimestampMs = now;

            this.invokePendingStarts(wrappers);

            const virtualDeltaMs = deltaMs * this.timeScale;
            this.virtualTotalMs += virtualDeltaMs;
            this.accumulateFixedTime(virtualDeltaMs);

            if (this.fixedMode === TickFixedMode.Batch) this.runFixedBatchStage(wrappers);
            else this.runFixedStepsStage(wrappers);

            const period = 1000 / this.targetFps;
            const updateDue = this.nextUpdateDeadlineMs === 0 || now >= this.nextUpdateDeadlineMs;
            if (updateDue) {
                const pendingAfterSteps = this.pendingFixedSteps();
                const alpha = pendingAfterSteps > 0 ? 0 : this.accumulatorFraction();
                this.prepareArgs(this.updateArgs, deltaMs, this.virtualTotalMs, alpha);
                this.fillFixedMetadata(this.updateArgs, this.fixedDeliveredSteps, this.fixedEarnedSteps, pendingAfterSteps);
                this.dispatchStage(wrappers, this.updateArgs, 'update');
                if (!this.updateArgs.handled) this.dispatchStage(wrappers, this.updateArgs, 'late');
                this.recordProducedFrame(now, deltaMs);
                if (this.nextUpdateDeadlineMs === 0) {
                    this.nextUpdateDeadlineMs = now + period;
                } else {
                    this.nextUpdateDeadlineMs += period;
                    if (now - this.nextUpdateDeadlineMs >= period) this.nextUpdateDeadlineMs = now;
                }
            }
        } finally {
            this.iterationRunning = false;
        }
    }

    private resetFixedClock(): void {
        this.fixedEpoch++;
        this.fixedAccumulatorMs = 0;
        this.fixedEarnedSteps = 0;
        this.fixedDeliveredSteps = 0;
        this.fixedSkippedSteps = 0;
        this.pendingSkipFixedSteps = 0;
    }

    // Same as the C# sampler's epoch rebase: drop the remainder and owed debt, keep the skipped total.
    private rebaseFixedClock(): void {
        this.fixedEpoch++;
        this.fixedAccumulatorMs = 0;
        this.fixedEarnedSteps = this.fixedDeliveredSteps;
    }

    private accumulateFixedTime(virtualDeltaMs: number): void {
        if (!(virtualDeltaMs > 0)) return;
        this.fixedAccumulatorMs += virtualDeltaMs;
        const whole = Math.floor(this.fixedAccumulatorMs / this.fixedIntervalMs);
        if (whole > 0) {
            this.fixedEarnedSteps += whole;
            this.fixedAccumulatorMs -= whole * this.fixedIntervalMs;
            if (this.fixedAccumulatorMs < 0) this.fixedAccumulatorMs = 0;
        }
    }

    private pendingFixedSteps(): number {
        const pending = this.fixedEarnedSteps - this.fixedDeliveredSteps;
        return pending > 0 ? pending : 0;
    }

    private accumulatorFraction(): number {
        if (this.fixedIntervalMs <= 0) return 0;
        const fraction = this.fixedAccumulatorMs / this.fixedIntervalMs;
        if (!(fraction > 0)) return 0;
        return fraction >= 1 ? 1 - Number.EPSILON : fraction;
    }

    // Step mode: one wake delivers up to maxStepsPerCall owed steps; the rest stays owed for later wakes.
    private runFixedStepsStage(wrappers: BehaviorWrapper[]): void {
        const earned = this.fixedEarnedSteps;
        const pending = this.pendingFixedSteps();
        const count = pending > 0 ? Math.min(pending, this.maxStepsPerCall) : 0;
        const skippedBeforeAdvance = this.fixedSkippedSteps;
        const deliveredAfterAdvance = this.fixedDeliveredSteps + count;
        this.fixedDeliveredSteps = deliveredAfterAdvance;
        this.consumePendingSkip();
        if (count <= 0) return;

        const stepDurationMs = this.fixedIntervalMs;
        const firstStep = deliveredAfterAdvance - count + 1;
        for (let i = 0; i < count; i++) {
            const currentStep = firstStep + i;
            const skippedSinceAdvance = this.fixedSkippedSteps - skippedBeforeAdvance;
            let pendingAfter = earned - currentStep - skippedSinceAdvance;
            if (pendingAfter < 0) pendingAfter = 0;
            this.prepareArgs(this.fixedArgs, stepDurationMs, currentStep * stepDurationMs, 0);
            this.fillFixedMetadata(this.fixedArgs, currentStep, earned, pendingAfter);
            this.dispatchStage(wrappers, this.fixedArgs, 'fixed');
            // A skip requested inside a fixed hook applies between steps of the current slice.
            this.consumePendingSkip();
        }
    }

    // Batch mode: one wake drains every owed step as one pooled event shared by all behaviours of that wake.
    private runFixedBatchStage(wrappers: BehaviorWrapper[]): void {
        const steps = this.pendingFixedSteps();
        const deliveredAfterAdvance = this.fixedDeliveredSteps + steps;
        this.fixedDeliveredSteps = deliveredAfterAdvance;
        this.consumePendingSkip();
        if (steps <= 0) return;

        const stepDurationMs = this.fixedIntervalMs;
        const lastStep = deliveredAfterAdvance;
        const firstStep = lastStep - steps + 1;
        const earned = this.fixedEarnedSteps;
        const pending = this.pendingFixedSteps();
        const accumulatorFraction = this.accumulatorFraction();
        this.prepareArgs(this.batchArgs, steps * stepDurationMs, lastStep * stepDurationMs, accumulatorFraction);
        this.batchArgs.firstStepIndex = firstStep;
        this.batchArgs.steps = steps;
        this.fillFixedMetadata(this.batchArgs, lastStep, earned, pending);
        this.dispatchStage(wrappers, this.batchArgs, 'batch');
    }

    private consumePendingSkip(): void {
        const request = this.pendingSkipFixedSteps;
        if (request <= 0) return;
        this.pendingSkipFixedSteps = 0;
        const pending = this.pendingFixedSteps();
        if (pending <= 0) return;
        const skipped = Math.min(request, pending);
        this.fixedDeliveredSteps += skipped;
        this.fixedSkippedSteps += skipped;
    }

    private prepareArgs(args: ReusableFrameEventArgs, deltaMs: number, totalMs: number, alpha: number): void {
        args.deltaMs = deltaMs;
        args.totalMs = totalMs;
        args.currentFps = this.currentFps;
        args.targetFps = this.targetFps;
        args.handled = false;
        args.fixedInterpolationAlpha = alpha;
        args.fixedStepIndex = 0;
        args.fixedEarnedSteps = 0;
        args.fixedPendingSteps = 0;
        args.fixedStepMs = 0;
        args.fixedAccumulatorFraction = 0;
        args.fixedEpoch = 0;
        args.fixedSkippedSteps = 0;
    }

    private fillFixedMetadata(
        args: ReusableFrameEventArgs,
        stepIndex: number,
        earnedSteps: number,
        pendingSteps: number): void {
        args.fixedStepIndex = stepIndex;
        args.fixedEarnedSteps = earnedSteps;
        args.fixedPendingSteps = pendingSteps;
        args.fixedStepMs = this.fixedIntervalMs;
        args.fixedAccumulatorFraction = this.accumulatorFraction();
        args.fixedEpoch = this.fixedEpoch;
        args.fixedSkippedSteps = this.fixedSkippedSteps;
    }

    private recordProducedFrame(now: number, deltaMs: number): void {
        if (this.lastProducedFrameAt !== null) {
            const interval = now - this.lastProducedFrameAt;
            if (interval > 0) {
                this.frameIntervals[this.frameIntervalNext] = interval;
                this.frameIntervalNext = (this.frameIntervalNext + 1) % INTERVAL_WINDOW_SIZE;
                if (this.frameIntervals.length > INTERVAL_WINDOW_SIZE) {
                    this.frameIntervals.length = INTERVAL_WINDOW_SIZE;
                    this.frameIntervalNext = 0;
                }
                if (this.frameBudgetMs > 0 && interval > this.frameBudgetMs) this.longFrameCount++;
            }
        }
        this.lastProducedFrameAt = now;
        this.totalFrames++;
        this.fpsCounter++;
        const elapsed = now - this.fpsLastUpdateMs;
        if (elapsed >= 1000) {
            this.currentFps = Math.round((this.fpsCounter * 1000) / elapsed);
            this.fpsCounter = 0;
            this.fpsLastUpdateMs = now;
        }
        void deltaMs;
    }

    private processOperations(): void {
        const ops = this.operations;
        if (ops.length === 0) return;
        for (let i = 0; i < ops.length; i++) {
            const op = ops[i];
            if (!op.add) {
                const wrapper = this.findWrapper(op.behavior);
                if (!wrapper) continue;
                const behavior = this.resolve(wrapper);
                if (behavior?.invokeExit) {
                    try { behavior.invokeExit(); } catch { /* hook errors are isolated */ }
                }
                wrapper.active = false;
                if (this.strong.get(op.behavior) === wrapper) this.strong.delete(op.behavior);
                else this.weakMap.delete(op.behavior);
                this.wrappersDirty = true;
                continue;
            }
            if (this.findWrapper(op.behavior)) continue;
            const wrapper: BehaviorWrapper = {
                behavior: op.weak ? null : op.behavior,
                weak: op.weak ? this.createWeakRef(op.behavior) : null,
                order: op.order,
                sequence: ++this.sequence,
                active: true,
                startPending: true,
                threadMode: op.threadMode,
            };
            if (op.weak && !wrapper.weak) wrapper.behavior = op.behavior;
            if (op.weak) {
                this.weakMap.set(op.behavior, wrapper);
                this.weakWrappers.push(wrapper);
            } else {
                this.strong.set(op.behavior, wrapper);
            }
            this.wrappersDirty = true;
            this.hasPendingStarts = true;
            if (op.behavior.invokeAwake) {
                try { op.behavior.invokeAwake(); } catch { /* hook errors are isolated */ }
            }
        }
        ops.length = 0;
    }

    private createWeakRef(value: RunnableModule): { deref(): RunnableModule | undefined } | null {
        const ctor = (globalThis as unknown as { WeakRef?: new (target: object) => { deref(): object | undefined } }).WeakRef;
        if (typeof ctor !== 'function') return null;
        const ref = new ctor(value as object);
        return { deref: () => ref.deref() as RunnableModule | undefined };
    }

    private findWrapper(behavior: RunnableModule): BehaviorWrapper | null {
        const strong = this.strong.get(behavior);
        if (strong && strong.active) return strong;
        const weak = this.weakMap.get(behavior);
        return weak && weak.active ? weak : null;
    }

    private resolve(wrapper: BehaviorWrapper): RunnableModule | null {
        if (wrapper.behavior !== null) return wrapper.behavior;
        const resolved = wrapper.weak?.deref() ?? null;
        if (resolved === null) this.wrappersDirty = true;
        return resolved;
    }

    private getWrappers(): BehaviorWrapper[] {
        if (this.wrappersDirty) this.rebuildWrappers();
        return this.wrappers;
    }

    private rebuildWrappers(): void {
        const list: BehaviorWrapper[] = [];
        for (const wrapper of this.strong.values()) {
            if (wrapper.active && this.resolve(wrapper) !== null) list.push(wrapper);
        }
        if (this.weakWrappers.length > 0) {
            const alive: BehaviorWrapper[] = [];
            for (const wrapper of this.weakWrappers) {
                if (!wrapper.active) continue;
                if (this.resolve(wrapper) === null) {
                    wrapper.active = false;
                    continue;
                }
                alive.push(wrapper);
                list.push(wrapper);
            }
            this.weakWrappers = alive;
        }
        list.sort((a, b) => a.order !== b.order ? a.order - b.order : a.sequence - b.sequence);
        this.wrappers = list;
        this.wrappersDirty = false;
    }

    private invokePendingStarts(wrappers: BehaviorWrapper[]): void {
        if (!this.hasPendingStarts) return;
        let anyPending = false;
        for (let i = 0; i < wrappers.length; i++) {
            const wrapper = wrappers[i];
            if (!wrapper.startPending) continue;
            const behavior = this.resolve(wrapper);
            if (!behavior) continue;
            wrapper.startPending = false;
            if (behavior.invokeStart) {
                try { behavior.invokeStart(); } catch { /* hook errors are isolated */ }
            }
            if (wrapper.startPending) anyPending = true;
        }
        if (!anyPending) {
            this.hasPendingStarts = false;
            for (let i = 0; i < wrappers.length; i++) if (wrappers[i].startPending) { this.hasPendingStarts = true; break; }
        }
    }

    private dispatchStage(
        wrappers: BehaviorWrapper[],
        args: ReusableFrameEventArgs,
        stage: 'update' | 'late' | 'fixed' | 'batch'): void {
        for (let i = 0; i < wrappers.length; i++) {
            if (args.handled) break;
            const wrapper = wrappers[i];
            if (!wrapper.active) continue;
            const behavior = this.resolve(wrapper);
            if (!behavior) continue;
            try {
                if (stage === 'fixed') behavior.invokeFixedUpdate?.(args);
                else if (stage === 'batch') behavior.invokeFixedBatch?.(args as ReusableFixedBatchEventArgs);
                else if (stage === 'update') behavior.invokeUpdate?.(args);
                else behavior.invokeLateUpdate?.(args);
            } catch {
                // Hook errors must not stop the channel or the remaining behaviours.
            }
        }
    }
}

export class TickManager {
    private static readonly channels = new Map<string, TickChannel>();

    static channel(name = DEFAULT_TICK_CHANNEL): TickChannel {
        let channel = this.channels.get(name);
        if (!channel) {
            channel = new TickChannel(name);
            this.channels.set(name, channel);
        }
        return channel;
    }

    static start(name = DEFAULT_TICK_CHANNEL): void { this.channel(name).start(); }
    static stop(name = DEFAULT_TICK_CHANNEL): void { this.channel(name).stop(); }
    static stopAsync(name = DEFAULT_TICK_CHANNEL): Promise<boolean> { return Promise.resolve(this.channel(name).stop()); }
    static tryStopAsync(name = DEFAULT_TICK_CHANNEL): Promise<boolean> {
        const channel = this.channels.get(name);
        return Promise.resolve(channel ? channel.stop() : true);
    }
    static isRunning(name = DEFAULT_TICK_CHANNEL): boolean {
        const channel = this.channels.get(name);
        return channel ? channel.isRunning : false;
    }
    static isPaused(name = DEFAULT_TICK_CHANNEL): boolean {
        const channel = this.channels.get(name);
        return channel ? channel.isPaused : false;
    }
    static pause(name = DEFAULT_TICK_CHANNEL): void { this.channel(name).pause(); }
    static resume(name = DEFAULT_TICK_CHANNEL): void { this.channel(name).resume(); }
    static setTimeScale(scale: number, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setTimeScale(scale); }
    static timeScale(name = DEFAULT_TICK_CHANNEL): number {
        const channel = this.channels.get(name);
        return channel ? channel.timeScaleValue : 1;
    }
    static setTargetFPS(fps: number, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setTargetFPS(fps); }
    static targetFPS(name = DEFAULT_TICK_CHANNEL): number {
        const channel = this.channels.get(name);
        return channel ? channel.targetFPS : 60;
    }
    static currentFPS(name = DEFAULT_TICK_CHANNEL): number {
        const channel = this.channels.get(name);
        return channel ? channel.currentFPS : 0;
    }
    static totalFrames(name = DEFAULT_TICK_CHANNEL): number {
        const channel = this.channels.get(name);
        return channel ? channel.totalFramesProduced : 0;
    }
    static totalTime(name = DEFAULT_TICK_CHANNEL): number {
        const channel = this.channels.get(name);
        return channel ? channel.totalTimeMs : 0;
    }
    static setFixedUpdateInterval(ms: number, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setFixedUpdateInterval(ms); }
    static setFixedUpdateMaxSteps(maxSteps: number, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setFixedUpdateMaxSteps(maxSteps); }
    static setFixedUpdateMode(mode: TickFixedMode, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setFixedUpdateMode(mode); }
    static skipFixedSteps(steps: number, name = DEFAULT_TICK_CHANNEL): void {
        if (!Number.isFinite(steps) || steps <= 0) return;
        const channel = this.channels.get(name);
        if (channel) channel.skipFixedSteps(steps);
    }
    static setFrameBudget(budgetMs: number, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setFrameBudget(budgetMs); }
    static setFrameDriver(driver: ITickFrameDriver | null, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setFrameDriver(driver); }
    static getFrameDriver(name = DEFAULT_TICK_CHANNEL): ITickFrameDriver | null {
        const channel = this.channels.get(name);
        return channel ? channel.frameDriver : null;
    }
    static getStatistics(name = DEFAULT_TICK_CHANNEL): TickChannelStatistics | null {
        const channel = this.channels.get(name);
        return channel ? channel.getStatistics() : null;
    }
    static removeChannel(name: string): boolean {
        const channel = this.channels.get(name);
        if (!channel || channel.isRunning) return false;
        if (!channel.remove()) return false;
        this.channels.delete(name);
        return true;
    }

    static registerBehaviour(behaviour: RunnableModule, name = DEFAULT_TICK_CHANNEL, options: TickRegistrationOptions = {}): void {
        this.channel(name).register(
            behaviour,
            options.threadMode ?? TickThreadMode.Owner,
            options.order ?? (behaviour.order ?? 0),
            options.weak ?? false);
    }

    static registerGeneratedBehaviour(behaviour: RunnableModule, name: string, threadMode = TickThreadMode.Owner, order = 0): void {
        this.channel(name).register(behaviour, threadMode, order, false);
    }

    static registerGeneratedBehaviourWeak(behaviour: RunnableModule, name: string, threadMode = TickThreadMode.Owner, order = 0): void {
        this.channel(name).register(behaviour, threadMode, order, true);
    }

    static unregisterBehaviour(behaviour: RunnableModule, name = DEFAULT_TICK_CHANNEL): void {
        this.channel(name).unregister(behaviour);
    }

    static unregisterGeneratedBehaviour(behaviour: RunnableModule, name = DEFAULT_TICK_CHANNEL): void {
        this.channel(name).unregister(behaviour);
    }

    static initializeTickable(
        behaviour: RunnableModule,
        channel = DEFAULT_TICK_CHANNEL,
        fps = -1,
        order = 0,
        threadMode = TickThreadMode.Owner,
        weak = false,
        fixedMode = TickFixedMode.Step): void {
        this.setFixedUpdateMode(fixedMode, channel);
        if (fps >= 1) this.setTargetFPS(fps, channel);
        if (weak) this.registerGeneratedBehaviourWeak(behaviour, channel, threadMode, order);
        else this.registerGeneratedBehaviour(behaviour, channel, threadMode, order);
    }

    static closeTickable(behaviour: RunnableModule, channel = DEFAULT_TICK_CHANNEL): void {
        this.unregisterGeneratedBehaviour(behaviour, channel);
    }

    static reset(): void {
        for (const channel of this.channels.values()) channel.stop();
        this.channels.clear();
    }
}
