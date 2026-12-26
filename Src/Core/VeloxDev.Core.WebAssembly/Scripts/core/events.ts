// Allocation-conscious event, property-notification and collection primitives shared by the TS model layer.

export interface VeloxDisposable {
    dispose(): void;
}

export type VeloxEventHandler<T> = (args: T) => void;

/** Copy-on-write handler list: emitting allocates nothing; adding/removing allocates once. */
export class EventEmitter<T> {
    private handlers: VeloxEventHandler<T>[] = [];

    constructor(readonly owner: unknown = null) { }

    get count(): number {
        return this.handlers.length;
    }

    hasListeners(): boolean {
        return this.handlers.length > 0;
    }

    add(handler: VeloxEventHandler<T>): VeloxDisposable {
        if (typeof handler !== 'function') {
            throw new TypeError('Event handler must be a function.');
        }
        const next = this.handlers.slice();
        next.push(handler);
        this.handlers = next;
        return {
            dispose: () => this.remove(handler),
        };
    }

    remove(handler: VeloxEventHandler<T>): void {
        const index = this.handlers.indexOf(handler);
        if (index < 0) return;
        const next = this.handlers.slice();
        next.splice(index, 1);
        this.handlers = next;
    }

    emit(args: T): void {
        const list = this.handlers;
        for (let i = 0; i < list.length; i++) {
            list[i](args);
        }
    }

    clear(): void {
        this.handlers = [];
    }
}

export interface PropertyChange {
    readonly sender: ObservableObject;
    readonly propertyName: string;
    readonly oldValue: unknown;
    readonly newValue: unknown;
}

export class PropertyChangeArgs implements PropertyChange {
    constructor(
        readonly sender: ObservableObject,
        readonly propertyName: string,
        readonly oldValue: unknown,
        readonly newValue: unknown) { }
}

/**
 * OOP base for every observable VeloxDev model.
 *
 * Setter protocol mirrors the generated C# setters:
 *   PropertyChanging event -> generic onPropertyChanging hook -> specific on<Prop>Changing hook ->
 *   field assignment -> specific on<Prop>Changed hook -> generic onPropertyChanged hook -> PropertyChanged event.
 * A setter returns immediately when the old value equals the new value (same guard as the C# models).
 */
export class ObservableObject {
    readonly propertyChanging = new EventEmitter<PropertyChangeArgs>(this);
    readonly propertyChanged = new EventEmitter<PropertyChangeArgs>(this);

    /** Raises the pre-change event and generic pre-change hook. */
    protected raisePropertyChanging(propertyName: string, oldValue?: unknown, newValue?: unknown): void {
        if (this.propertyChanging.hasListeners()) {
            this.propertyChanging.emit(new PropertyChangeArgs(this, propertyName, oldValue, newValue));
        }
        this.onPropertyChanging(propertyName, oldValue, newValue);
    }

    /** Raises the generic post-change hook and the post-change event. */
    protected raisePropertyChanged(propertyName: string, oldValue?: unknown, newValue?: unknown): void {
        this.onPropertyChanged(propertyName, oldValue, newValue);
        if (this.propertyChanged.hasListeners()) {
            this.propertyChanged.emit(new PropertyChangeArgs(this, propertyName, oldValue, newValue));
        }
    }

    /** Public invalidation matching C# `OnPropertyChanging(string)`: never mutates a field. */
    notifyPropertyChanging(propertyName: string, oldValue?: unknown, newValue?: unknown): void {
        this.raisePropertyChanging(propertyName, oldValue, newValue);
    }

    /** Public invalidation matching C# `OnPropertyChanged(string)`: raises only the generic hook and event. */
    notifyPropertyChanged(propertyName: string, oldValue?: unknown, newValue?: unknown): void {
        this.raisePropertyChanged(propertyName, oldValue, newValue);
    }

    protected onPropertyChanging(_propertyName: string, _oldValue?: unknown, _newValue?: unknown): void { }

    protected onPropertyChanged(_propertyName: string, _oldValue?: unknown, _newValue?: unknown): void { }
}

export type CollectionChangeAction = 'add' | 'remove' | 'replace' | 'reset';

export interface CollectionChangedArgs<T> {
    readonly sender: ObservableCollection<T>;
    readonly action: CollectionChangeAction;
    readonly newItems: readonly T[];
    readonly oldItems: readonly T[];
    readonly newStartingIndex: number;
    readonly oldStartingIndex: number;
}

/** Observable collection with the same notification vocabulary as C# ObservableCollection. */
export class ObservableCollection<T> implements Iterable<T> {
    private items: T[];
    readonly collectionChanged = new EventEmitter<CollectionChangedArgs<T>>(this);

    constructor(items?: readonly T[]) {
        this.items = items ? items.slice() : [];
    }

    get count(): number {
        return this.items.length;
    }

    get(index: number): T {
        return this.items[index];
    }

    set(index: number, value: T): void {
        const old = this.items[index];
        if (Object.is(old, value)) return;
        const next = this.items.slice();
        next[index] = value;
        this.items = next;
        this.emit('replace', [value], [old], index, index);
    }

    add(value: T): void {
        const next = this.items.slice();
        next.push(value);
        this.items = next;
        this.emit('add', [value], [], next.length - 1, -1);
    }

    insert(index: number, value: T): void {
        if (index < 0 || index > this.items.length) {
            throw new RangeError(`Index ${index} is out of range.`);
        }
        const next = this.items.slice();
        next.splice(index, 0, value);
        this.items = next;
        this.emit('add', [value], [], index, -1);
    }

    remove(value: T): boolean {
        const index = this.items.indexOf(value);
        if (index < 0) return false;
        this.removeAt(index);
        return true;
    }

    removeAt(index: number): void {
        if (index < 0 || index >= this.items.length) {
            throw new RangeError(`Index ${index} is out of range.`);
        }
        const next = this.items.slice();
        const removed = next.splice(index, 1);
        this.items = next;
        this.emit('remove', [], removed, -1, index);
    }

    clear(): void {
        if (this.items.length === 0) return;
        const removed = this.items;
        this.items = [];
        this.emit('reset', [], removed, -1, -1);
    }

    contains(value: T): boolean {
        return this.items.indexOf(value) >= 0;
    }

    indexOf(value: T): number {
        return this.items.indexOf(value);
    }

    /** Snapshot; callers that iterate while mutations are possible use this instead of the live array. */
    toArray(): T[] {
        return this.items.slice();
    }

    forEach(callback: (value: T, index: number) => void): void {
        const snapshot = this.items;
        for (let i = 0; i < snapshot.length; i++) callback(snapshot[i], i);
    }

    [Symbol.iterator](): Iterator<T> {
        return this.items[Symbol.iterator]();
    }

    private emit(
        action: CollectionChangeAction,
        newItems: T[],
        oldItems: T[],
        newIndex: number,
        oldIndex: number): void {
        if (!this.collectionChanged.hasListeners()) return;
        this.collectionChanged.emit({
            sender: this,
            action,
            newItems,
            oldItems,
            newStartingIndex: newIndex,
            oldStartingIndex: oldIndex,
        });
    }
}

/** Small LIFO pool; `release` resets the item before storing it and drops overflow beyond capacity. */
export class ObjectPool<T> {
    private readonly stack: T[] = [];

    constructor(
        private readonly factory: () => T,
        private readonly reset?: (item: T) => void,
        readonly capacity = 32) { }

    acquire(): T {
        const item = this.stack.pop();
        return item !== undefined ? item : this.factory();
    }

    release(item: T): void {
        this.reset?.(item);
        if (this.stack.length < this.capacity) this.stack.push(item);
    }

    get available(): number {
        return this.stack.length;
    }

    clear(): void {
        this.stack.length = 0;
    }
}

export function clamp(value: number, min: number, max: number): number {
    return value < min ? min : value > max ? max : value;
}

export function isFiniteNumber(value: number): boolean {
    return !Number.isNaN(value) && Number.isFinite(value);
}
