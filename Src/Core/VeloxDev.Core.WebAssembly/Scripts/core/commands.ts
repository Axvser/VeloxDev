// Command pipeline mirroring VeloxDev.Core.MVVM.VeloxCommand's externally observable contract:
// lazy execution, CanExecute validation, bounded concurrency (queue rather than drop), lock/unlock,
// interrupt/clear, and the Created/Started/Completed/Canceled/Failed/Exited/Enqueued/Dequeued event order.

import { EventEmitter } from './events.js';

export interface CancellationLike {
    readonly isCancellationRequested: boolean;
    throwIfCancellationRequested(): void;
    subscribe?(handler: () => void): () => void;
}

export class CancelTokenSource {
    private cancelled = false;
    private readonly listeners = new Set<() => void>();

    readonly token: CancellationLike = {
        isCancellationRequested: false,
        throwIfCancellationRequested: () => {
            if (this.cancelled) throw new CancelledError();
        },
        subscribe: (handler: () => void) => {
            if (this.cancelled) {
                handler();
                return () => { };
            }
            this.listeners.add(handler);
            return () => { this.listeners.delete(handler); };
        },
    };

    cancel(): void {
        if (this.cancelled) return;
        this.cancelled = true;
        (this.token as { isCancellationRequested: boolean }).isCancellationRequested = true;
        for (const listener of Array.from(this.listeners)) listener();
        this.listeners.clear();
    }
}

export class CancelledError extends Error {
    constructor() {
        super('The command execution was cancelled.');
        this.name = 'CancelledError';
    }
}

export interface CommandEventArgs {
    readonly sender: VeloxCommand;
    readonly parameter: unknown;
}

export type CommandBody = (parameter: unknown, cancellation: CancellationLike) => void | Promise<void>;
export type CommandPredicate = (parameter: unknown) => boolean;

interface QueuedExecution {
    parameter: unknown;
    cancellation: CancelTokenSource;
    resolve: () => void;
    reject: (reason: unknown) => void;
}

interface RunningExecution {
    cancellation: CancelTokenSource;
    done: Promise<void>;
}

/** A queueing command with the same acceptance and lifecycle semantics as Core's VeloxCommand. */
export class VeloxCommand {
    readonly created = new EventEmitter<CommandEventArgs>(this);
    readonly started = new EventEmitter<CommandEventArgs>(this);
    readonly completed = new EventEmitter<CommandEventArgs>(this);
    readonly canceled = new EventEmitter<CommandEventArgs>(this);
    readonly failed = new EventEmitter<CommandEventArgs>(this);
    readonly exited = new EventEmitter<CommandEventArgs>(this);
    readonly enqueued = new EventEmitter<CommandEventArgs>(this);
    readonly dequeued = new EventEmitter<CommandEventArgs>(this);
    readonly canExecuteChanged = new EventEmitter<void>(undefined);

    private semaphore: number;
    private locked = false;
    private readonly queue: QueuedExecution[] = [];
    private readonly running = new Set<RunningExecution>();

    constructor(
        private readonly body: CommandBody,
        private readonly predicate: CommandPredicate | null = null,
        semaphore = 1) {
        if (typeof body !== 'function') throw new TypeError('Command body must be a function.');
        this.semaphore = Math.max(1, Math.trunc(semaphore));
    }

    get isLocked(): boolean {
        return this.locked;
    }

    get activeCount(): number {
        return this.running.size;
    }

    get queuedCount(): number {
        return this.queue.length;
    }

    canExecute(parameter?: unknown): boolean {
        return !this.locked && (this.predicate === null || this.predicate(parameter));
    }

    notify(): void {
        this.canExecuteChanged.emit(undefined);
    }

    lock(): void {
        if (this.locked) return;
        this.locked = true;
        this.notify();
    }

    unlock(): void {
        if (!this.locked) return;
        this.locked = false;
        this.notify();
        this.pump();
    }

    continue(): void {
        this.pump();
    }

    changeSemaphore(semaphore: number): void {
        if (!Number.isFinite(semaphore) || semaphore < 1) {
            throw new RangeError('semaphore must be at least 1.');
        }
        this.semaphore = Math.trunc(semaphore);
        this.pump();
    }

    /** Fire-and-forget entry matching ICommand.Execute (the promise is returned for callers that want it). */
    execute(parameter?: unknown): Promise<void> {
        return this.executeAsync(parameter);
    }

    /**
     * Accepts the execution: calls that fit the current slot start immediately, others queue (unless locked,
     * in which case they wait for unlock — matching Core's pipeline).
     */
    executeAsync(parameter?: unknown): Promise<void> {
        if (!this.canExecute(parameter)) return Promise.resolve();
        const cancellation = new CancelTokenSource();
        const args: CommandEventArgs = { sender: this, parameter };
        this.created.emit(args);

        return new Promise<void>((resolve, reject) => {
            const item: QueuedExecution = { parameter, cancellation, resolve, reject };
            if (this.running.size >= this.semaphore || this.locked) {
                this.queue.push(item);
                this.enqueued.emit(args);
                if (this.locked) return;
                return;
            }
            this.start(item);
        });
    }

    /** Cancels running executions and drops queued ones; the cancelled promises settle. */
    clear(): void {
        this.interrupt();
        const queued = this.queue.splice(0, this.queue.length);
        for (const item of queued) {
            this.canceled.emit({ sender: this, parameter: item.parameter });
            item.reject(new CancelledError());
        }
    }

    interrupt(): void {
        const active = Array.from(this.running);
        for (const execution of active) {
            execution.cancellation.cancel();
        }
    }

    private pump(): void {
        if (this.locked) return;
        while (this.queue.length > 0 && this.running.size < this.semaphore) {
            const item = this.queue.shift()!;
            this.dequeued.emit({ sender: this, parameter: item.parameter });
            this.start(item);
        }
    }

    private start(item: QueuedExecution): void {
        const args: CommandEventArgs = { sender: this, parameter: item.parameter };
        this.started.emit(args);
        let done!: () => void;
        const donePromise = new Promise<void>(resolve => { done = resolve; });
        const execution: RunningExecution = { cancellation: item.cancellation, done: donePromise };
        this.running.add(execution);

        let promise: void | Promise<void>;
        try {
            promise = this.body(item.parameter, item.cancellation.token);
        } catch (error) {
            this.finish(execution, item, args, error, true);
            return;
        }

        Promise.resolve(promise).then(
            () => this.finish(execution, item, args, null, false),
            (error: unknown) => this.finish(execution, item, args, error, false));
    }

    private finish(
        execution: RunningExecution,
        item: QueuedExecution,
        args: CommandEventArgs,
        error: unknown,
        synchronousThrow: boolean): void {
        if (error === null) {
            this.completed.emit(args);
            this.exited.emit(args);
            this.running.delete(execution);
            item.resolve();
        } else {
            const cancelled = error instanceof CancelledError || item.cancellation.token.isCancellationRequested;
            if (cancelled) {
                this.canceled.emit(args);
            } else {
                this.failed.emit(args);
            }
            this.exited.emit(args);
            this.running.delete(execution);
            item.reject(cancelled ? new CancelledError() : error);
        }
        void synchronousThrow;
        this.pump();
    }
}

/** Typed helper generating a command from a method closure. */
export function createCommand<T = unknown>(
    body: (parameter: T, cancellation: CancellationLike) => void | Promise<void>,
    predicate?: (parameter: T) => boolean,
    semaphore = 1): VeloxCommand {
    return new VeloxCommand(
        (parameter, cancellation) => body(parameter as T, cancellation),
        predicate ? (parameter) => predicate(parameter as T) : null,
        semaphore);
}
