// Geometry value types and CanvasLayout mirrored from VeloxDev.Core (WorkflowSystem/GUI/GeometryModels).
// The collapse/expand math matches Core so zoom behaviour is identical on both sides of the bridge.

import { ObservableObject } from './events.js';

export enum ZoomCenter {
    WorldOrigin = 0,
    ViewportCenter = 1,
}

export enum SlotChannel {
    None = 0,
    OneTarget = 1,
    OneSource = 2,
    OneBoth = 3,
    MultipleTargets = 4,
    MultipleSources = 8,
    MultipleBoth = 12,
}

export enum SlotState {
    StandBy = 1,
    PreviewSender = 2,
    PreviewReceiver = 4,
    Sender = 8,
    Receiver = 16,
}

export class Anchor {
    constructor(
        public horizontal = 0,
        public vertical = 0,
        public layer = 0) { }

    equals(other: Anchor | null | undefined): boolean {
        return other != null
            && this.horizontal === other.horizontal
            && this.vertical === other.vertical
            && this.layer === other.layer;
    }

    clone(): Anchor {
        return new Anchor(this.horizontal, this.vertical, this.layer);
    }

    collapse(scale: Scale | null | undefined): Anchor {
        if (!scale || (scale.horizontal === 1 && scale.vertical === 1)) return this;
        const sx = scale.horizontal === 0 ? 1 : 1 / scale.horizontal;
        const sy = scale.vertical === 0 ? 1 : 1 / scale.vertical;
        if (sx === 1 && sy === 1) return this;
        return new Anchor(this.horizontal * sx, this.vertical * sy, this.layer);
    }

    expand(scale: Scale | null | undefined): Anchor {
        if (!scale || (scale.horizontal === 1 && scale.vertical === 1)) return this;
        const sx = scale.horizontal === 0 ? 1 : scale.horizontal;
        const sy = scale.vertical === 0 ? 1 : scale.vertical;
        if (sx === 1 && sy === 1) return this;
        return new Anchor(this.horizontal * sx, this.vertical * sy, this.layer);
    }

    toString(): string {
        return `Anchor(${this.horizontal},${this.vertical},${this.layer})`;
    }
}

export class Size {
    constructor(public width = 0, public height = 0) { }

    equals(other: Size | null | undefined): boolean {
        return other != null && this.width === other.width && this.height === other.height;
    }

    clone(): Size {
        return new Size(this.width, this.height);
    }

    collapse(scale: Scale | null | undefined): Size {
        if (!scale || (scale.horizontal === 1 && scale.vertical === 1)) return this;
        const sx = scale.horizontal === 0 ? 1 : 1 / scale.horizontal;
        const sy = scale.vertical === 0 ? 1 : 1 / scale.vertical;
        if (sx === 1 && sy === 1) return this;
        return new Size(this.width * sx, this.height * sy);
    }

    expand(scale: Scale | null | undefined): Size {
        if (!scale || (scale.horizontal === 1 && scale.vertical === 1)) return this;
        const sx = scale.horizontal === 0 ? 1 : scale.horizontal;
        const sy = scale.vertical === 0 ? 1 : scale.vertical;
        if (sx === 1 && sy === 1) return this;
        return new Size(this.width * sx, this.height * sy);
    }

    toString(): string {
        return `Size(${this.width},${this.height})`;
    }
}

export class Offset {
    constructor(public horizontal = 0, public vertical = 0) { }

    equals(other: Offset | null | undefined): boolean {
        return other != null && this.horizontal === other.horizontal && this.vertical === other.vertical;
    }

    clone(): Offset {
        return new Offset(this.horizontal, this.vertical);
    }

    toString(): string {
        return `Offset(${this.horizontal},${this.vertical})`;
    }
}

export class Scale {
    constructor(public horizontal = 1, public vertical = 1) { }

    equals(other: Scale | null | undefined): boolean {
        return other != null && this.horizontal === other.horizontal && this.vertical === other.vertical;
    }

    clone(): Scale {
        return new Scale(this.horizontal, this.vertical);
    }

    toString(): string {
        return `Scale(${this.horizontal},${this.vertical})`;
    }
}

export class Viewport {
    constructor(
        public readonly horizontal = 0,
        public readonly vertical = 0,
        public readonly width = 0,
        public readonly height = 0) { }

    static readonly empty = new Viewport();

    get right(): number { return this.horizontal + this.width; }
    get bottom(): number { return this.vertical + this.height; }
    get isEmpty(): boolean { return this.width <= 0 || this.height <= 0; }

    intersectsWith(left: number, top: number, width: number, height: number): boolean {
        return left < this.right && left + width > this.horizontal
            && top < this.bottom && top + height > this.vertical;
    }

    contains(x: number, y: number): boolean {
        return x >= this.horizontal && x < this.right && y >= this.vertical && y < this.bottom;
    }

    static union(a: Viewport, b: Viewport): Viewport {
        if (a.isEmpty) return b;
        if (b.isEmpty) return a;
        const left = Math.min(a.horizontal, b.horizontal);
        const top = Math.min(a.vertical, b.vertical);
        const right = Math.max(a.right, b.right);
        const bottom = Math.max(a.bottom, b.bottom);
        return new Viewport(left, top, right - left, bottom - top);
    }
}

/** Canvas geometry with the same derived-field rules and hooks as Core's CanvasLayout. */
export class CanvasLayout extends ObservableObject {
    private _originSize: Size = new Size(1920, 1080);
    private _positiveOffset: Offset = new Offset(0, 0);
    private _negativeOffset: Offset = new Offset(0, 0);
    private _scale: Scale = new Scale(1, 1);
    private readonly _actualSize: Size = new Size(1920, 1080);
    private _actualOffset: Offset = new Offset(0, 0);
    private _viewportOffset: Offset = new Offset(0, 0);
    private _zoomCenter: ZoomCenter = ZoomCenter.ViewportCenter;
    private _collapsePivot: Anchor = new Anchor(0, 0, 0);

    get originSize(): Size { return this._originSize; }
    set originSize(value: Size) {
        if (this._originSize.equals(value)) return;
        const old = this._originSize;
        this.raisePropertyChanging('OriginSize', old, value);
        this.onOriginSizeChanging(old, value);
        this._originSize = value;
        this.onOriginSizeChanged(old, value);
        this.update();
        this.raisePropertyChanged('OriginSize', old, value);
    }

    get positiveOffset(): Offset { return this._positiveOffset; }
    set positiveOffset(value: Offset) {
        if (this._positiveOffset.equals(value)) return;
        const old = this._positiveOffset;
        this.raisePropertyChanging('PositiveOffset', old, value);
        this.onPositiveOffsetChanging(old, value);
        this._positiveOffset = value;
        this.onPositiveOffsetChanged(old, value);
        this.update();
        this.raisePropertyChanged('PositiveOffset', old, value);
    }

    get negativeOffset(): Offset { return this._negativeOffset; }
    set negativeOffset(value: Offset) {
        if (this._negativeOffset.equals(value)) return;
        const old = this._negativeOffset;
        this.raisePropertyChanging('NegativeOffset', old, value);
        this.onNegativeOffsetChanging(old, value);
        this._negativeOffset = value;
        this.onNegativeOffsetChanged(old, value);
        this.update();
        this.raisePropertyChanged('NegativeOffset', old, value);
    }

    get scale(): Scale { return this._scale; }
    set scale(value: Scale) {
        if (this._scale.equals(value)) return;
        const old = this._scale;
        this.raisePropertyChanging('Scale', old, value);
        this.onScaleChanging(old, value);
        this._scale = value;
        this.onScaleChanged(old, value);
        this.update();
        this.raisePropertyChanged('Scale', old, value);
    }

    get actualSize(): Size { return this._actualSize; }
    private setActualOffset(value: Offset): void {
        if (this._actualOffset.equals(value)) return;
        const old = this._actualOffset;
        this.raisePropertyChanging('ActualOffset', old, value);
        this.onActualOffsetChanging(old, value);
        this._actualOffset = value;
        this.onActualOffsetChanged(old, value);
        this.raisePropertyChanged('ActualOffset', old, value);
    }
    get actualOffset(): Offset { return this._actualOffset; }

    get viewportOffset(): Offset { return this._viewportOffset; }
    set viewportOffset(value: Offset) {
        if (this._viewportOffset.equals(value)) return;
        const old = this._viewportOffset;
        this.raisePropertyChanging('ViewportOffset', old, value);
        this.onViewportOffsetChanging(old, value);
        this._viewportOffset = value;
        this.onViewportOffsetChanged(old, value);
        this.raisePropertyChanged('ViewportOffset', old, value);
    }

    get zoomCenter(): ZoomCenter { return this._zoomCenter; }
    set zoomCenter(value: ZoomCenter) {
        if (this._zoomCenter === value) return;
        const old = this._zoomCenter;
        this.raisePropertyChanging('ZoomCenter', old, value);
        this.onZoomCenterChanging(old, value);
        this._zoomCenter = value;
        this.onZoomCenterChanged(old, value);
        this.raisePropertyChanged('ZoomCenter', old, value);
    }

    get collapsePivot(): Anchor { return this._collapsePivot; }
    set collapsePivot(value: Anchor) {
        if (this._collapsePivot.equals(value)) return;
        const old = this._collapsePivot;
        this.raisePropertyChanging('CollapsePivot', old, value);
        this.onCollapsePivotChanging(old, value);
        this._collapsePivot = value;
        this.onCollapsePivotChanged(old, value);
        this.raisePropertyChanged('CollapsePivot', old, value);
    }

    /** Recomputes ActualSize / ActualOffset. Only this method writes them (same rule as Core). */
    update(): void {
        const baseWidth = this._originSize.width + this._positiveOffset.horizontal + this._negativeOffset.horizontal;
        const baseHeight = this._originSize.height + this._positiveOffset.vertical + this._negativeOffset.vertical;
        const sx = this._scale.horizontal > 0 && this._scale.horizontal < 1 ? 1 / this._scale.horizontal : 1;
        const sy = this._scale.vertical > 0 && this._scale.vertical < 1 ? 1 / this._scale.vertical : 1;

        this._actualSize.width = baseWidth * sx;
        this._actualSize.height = baseHeight * sy;
        this.setActualOffset(new Offset(this._negativeOffset.horizontal, this._negativeOffset.vertical));
        this.notifyPropertyChanged('ActualSize', null, this._actualSize);
    }

    clone(): CanvasLayout {
        const copy = new CanvasLayout();
        copy._originSize = this._originSize.clone();
        copy._positiveOffset = this._positiveOffset.clone();
        copy._negativeOffset = this._negativeOffset.clone();
        copy._scale = this._scale.clone();
        copy._zoomCenter = this._zoomCenter;
        copy._collapsePivot = this._collapsePivot.clone();
        copy.update();
        return copy;
    }

    protected onOriginSizeChanging(_old: Size, _next: Size): void { }
    protected onOriginSizeChanged(_old: Size, _next: Size): void { }
    protected onPositiveOffsetChanging(_old: Offset, _next: Offset): void { }
    protected onPositiveOffsetChanged(_old: Offset, _next: Offset): void { }
    protected onNegativeOffsetChanging(_old: Offset, _next: Offset): void { }
    protected onNegativeOffsetChanged(_old: Offset, _next: Offset): void { }
    protected onScaleChanging(_old: Scale, _next: Scale): void { }
    protected onScaleChanged(_old: Scale, _next: Scale): void { }
    protected onActualOffsetChanging(_old: Offset, _next: Offset): void { }
    protected onActualOffsetChanged(_old: Offset, _next: Offset): void { }
    protected onViewportOffsetChanging(_old: Offset, _next: Offset): void { }
    protected onViewportOffsetChanged(_old: Offset, _next: Offset): void { }
    protected onZoomCenterChanging(_old: ZoomCenter, _next: ZoomCenter): void { }
    protected onZoomCenterChanged(_old: ZoomCenter, _next: ZoomCenter): void { }
    protected onCollapsePivotChanging(_old: Anchor, _next: Anchor): void { }
    protected onCollapsePivotChanged(_old: Anchor, _next: Anchor): void { }
}
