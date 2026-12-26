// Tickable channels mirroring VeloxDev.Core.TimeLine.TickManager's observable lifecycle and hooks.
// Update and FixedUpdate are separate pumps; Update's FrameEventArgs is shared with LateUpdate so a hook
// that sets `handled` skips both the remaining behaviours of the stage and the LateUpdate stage.

import type { FrameEventArgs, RunnableModule } from './workflow.js';
import { scheduleFrame, cancelFrame } from './bridge.js';
import { clamp } from './events.js';

export const DEFAULT_TICK_CHANNEL = 'default';

class TickChannel {
    readonly name: string;
    private readonly behaviours: RunnableModule[] = [];
    private targetFps = 60;
    private fixedIntervalMs = 16;
    private running = false;
    private generation = 0;
    private updateHandle = 0;
    private fixedHandle = 0;
    private lastUpdateMs = 0;
    private accumulatedMs = 0;
    private totalMs = 0;
    private updateDeadlineMs = 0;
    private fixedDeadlineMs = 0;
    private startedBehaviours = new Set<RunnableModule>();
    private currentFps = 0;

    constructor(name: string) {
        this.name = name;
    }

    get isRunning(): boolean { return this.running; }

    register(behaviour: RunnableModule): void {
        if (this.behaviours.indexOf(behaviour) >= 0) return;
        this.behaviours.push(behaviour);
    }

    unregister(behaviour: RunnableModule): void {
        const index = this.behaviours.indexOf(behaviour);
        if (index >= 0) this.behaviours.splice(index, 1);
        this.startedBehaviours.delete(behaviour);
    }

    setTargetFPS(fps: number): void {
        if (!Number.isFinite(fps) || fps < 1 || fps > 1000) return;
        this.targetFps = Math.trunc(fps);
    }

    setFixedUpdateInterval(ms: number): void {
        if (!Number.isFinite(ms) || ms < 1 || ms > 1000) return;
        this.fixedIntervalMs = ms;
    }

    start(): void {
        if (this.running) return;
        this.running = true;
        const generation = ++this.generation;
        this.lastUpdateMs = nowMs();
        this.updateDeadlineMs = this.lastUpdateMs + 1000 / this.targetFps;
        this.fixedDeadlineMs = nowMs() + this.fixedIntervalMs;
        this.pumpUpdate(generation);
        this.pumpFixed(generation);
    }

    stop(): void {
        if (!this.running) return;
        this.running = false;
        this.generation++;
        if (this.updateHandle) cancelFrame(this.updateHandle);
        if (this.fixedHandle) cancelFrame(this.fixedHandle);
        this.updateHandle = 0;
        this.fixedHandle = 0;
        this.startedBehaviours.clear();
    }

    setTimeScale(_scale: number): void {
        // Time scale is applied by the surface host; kept for API parity.
    }

    private pumpUpdate(generation: number): void {
        if (!this.running || generation !== this.generation) return;
        this.updateHandle = scheduleFrame((timestampMs) => {
            this.updateHandle = 0;
            if (!this.running || generation !== this.generation) return;
            const now = timestampMs || nowMs();
            const deltaMs = Math.max(0, now - this.lastUpdateMs);
            this.lastUpdateMs = now;
            this.totalMs += deltaMs;
            this.currentFps = deltaMs > 0 ? Math.round(1000 / deltaMs) : this.currentFps;

            const args: FrameEventArgs = {
                deltaTime: toTimeSpan(deltaMs),
                totalTime: toTimeSpan(this.totalMs),
                currentFps: this.currentFps,
                targetFps: this.targetFps,
                handled: false,
            };

            const snapshot = this.behaviours.slice();
            for (let i = 0; i < snapshot.length; i++) {
                const behaviour = snapshot[i];
                if (this.behaviours.indexOf(behaviour) < 0) continue;
                if (!this.startedBehaviours.has(behaviour)) {
                    this.startedBehaviours.add(behaviour);
                    behaviour.invokeAwake?.();
                    behaviour.invokeStart?.();
                }
                if (args.handled) break;
                behaviour.invokeUpdate?.(args);
            }

            if (!args.handled) {
                for (let i = 0; i < snapshot.length; i++) {
                    const behaviour = snapshot[i];
                    if (this.behaviours.indexOf(behaviour) < 0) continue;
                    behaviour.invokeLateUpdate?.(args);
                    if (args.handled) break;
                }
            }

            const period = 1000 / this.targetFps;
            this.updateDeadlineMs += period;
            if (this.updateDeadlineMs < now) this.updateDeadlineMs = now + period;
            const delay = Math.max(0, this.updateDeadlineMs - now);
            if (delay <= 0.5) {
                this.pumpUpdate(generation);
            } else {
                setTimeout(() => this.pumpUpdate(generation), delay);
            }
        });
    }

    private pumpFixed(generation: number): void {
        if (!this.running || generation !== this.generation) return;
        this.fixedHandle = scheduleFrame((timestampMs) => {
            this.fixedHandle = 0;
            if (!this.running || generation !== this.generation) return;
            const now = timestampMs || nowMs();
            if (this.fixedDeadlineMs < now - this.fixedIntervalMs) {
                this.fixedDeadlineMs = now;
            }

            while (this.fixedDeadlineMs <= now + 0.5) {
                this.fixedDeadlineMs += this.fixedIntervalMs;
                this.accumulatedMs += this.fixedIntervalMs;
                const args: FrameEventArgs = {
                    deltaTime: toTimeSpan(this.fixedIntervalMs),
                    totalTime: toTimeSpan(this.accumulatedMs),
                    currentFps: this.currentFps,
                    targetFps: this.targetFps,
                    handled: false,
                };
                const snapshot = this.behaviours.slice();
                for (let i = 0; i < snapshot.length; i++) {
                    const behaviour = snapshot[i];
                    if (this.behaviours.indexOf(behaviour) < 0) continue;
                    if (args.handled) break;
                    behaviour.invokeFixedUpdate?.(args);
                }
                if (this.fixedDeadlineMs > now + this.fixedIntervalMs) break;
            }

            const delay = clamp(this.fixedDeadlineMs - now, 0, 50);
            if (delay <= 0.5) {
                this.pumpFixed(generation);
            } else {
                setTimeout(() => this.pumpFixed(generation), delay);
            }
        });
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
    static isRunning(name = DEFAULT_TICK_CHANNEL): boolean { return this.channel(name).isRunning; }
    static registerBehaviour(behaviour: RunnableModule, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).register(behaviour); }
    static unregisterBehaviour(behaviour: RunnableModule, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).unregister(behaviour); }
    static setTargetFPS(fps: number, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setTargetFPS(fps); }
    static setFixedUpdateInterval(ms: number, name = DEFAULT_TICK_CHANNEL): void { this.channel(name).setFixedUpdateInterval(ms); }

    /** Mirrors generated InitializeTickable(): optional target FPS then registration on the channel. */
    static initializeTickable(behaviour: RunnableModule, channel = DEFAULT_TICK_CHANNEL, fps = -1): void {
        if (fps >= 1) this.setTargetFPS(fps, channel);
        this.registerBehaviour(behaviour, channel);
    }

    /** Mirrors generated CloseTickable(). */
    static closeTickable(behaviour: RunnableModule, channel = DEFAULT_TICK_CHANNEL): void {
        this.unregisterBehaviour(behaviour, channel);
    }

    static reset(): void {
        for (const channel of this.channels.values()) channel.stop();
        this.channels.clear();
    }
}

function nowMs(): number {
    const perf = (globalThis as { performance?: { now?: () => number } }).performance;
    return perf?.now ? perf.now() : Date.now();
}

function toTimeSpan(ms: number): string {
    const totalSeconds = ms / 1000;
    const hours = Math.floor(totalSeconds / 3600);
    const minutes = Math.floor((totalSeconds % 3600) / 60);
    const seconds = totalSeconds % 60;
    return `${String(hours).padStart(2, '0')}:${String(minutes).padStart(2, '0')}:${seconds.toFixed(7).padStart(10, '0')}`;
}
