// One workflow component per file: the item-template minimap overlay (top-right, 180×120).
// Mapping and click/drag navigation mirror Core's MinimapPipelineCore / WorkflowSurfaceMath.
import { OverlayViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';

const template = await loadViewTemplate(
    new URL('./WorkflowMinimapOverlay.html', import.meta.url),
    new URL('./WorkflowMinimapOverlay.css', import.meta.url));

interface Fit { left: number; top: number; scale: number; ox: number; oy: number; }

export class WorkflowMinimapOverlay extends OverlayViewBase {
    onNavigate: ((x: number, y: number) => void) | null = null;
    private canvas: HTMLCanvasElement | null = null;
    private fit: Fit | null = null;
    private dragging = false;

    createElement(): HTMLElement {
        const wrap = template.content.firstElementChild!.cloneNode(true) as HTMLElement;
        const canvas = wrap.querySelector<HTMLCanvasElement>('canvas')!;
        this.canvas = canvas;
        canvas.addEventListener('pointerdown', e => {
            if (e.button !== 0) return;
            e.preventDefault();
            e.stopPropagation();
            this.dragging = true;
            try { canvas.setPointerCapture(e.pointerId); } catch { }
            this.navigate(e);
        });
        canvas.addEventListener('pointermove', e => {
            if (!this.dragging) return;
            e.preventDefault();
            this.navigate(e);
        });
        const end = (e: PointerEvent): void => {
            if (!this.dragging) return;
            this.dragging = false;
            try { canvas.releasePointerCapture(e.pointerId); } catch { }
        };
        canvas.addEventListener('pointerup', end);
        canvas.addEventListener('pointercancel', end);
        return wrap;
    }

    render(): void { }
    setVisible(visible: boolean): void {
        const el = (this as any).element as HTMLElement | null;
        if (el) el.style.display = visible ? '' : 'none';
    }

    private navigate(e: PointerEvent): void {
        const canvas = this.canvas;
        const fit = this.fit;
        if (!canvas || !fit || fit.scale <= 0) return;
        const rect = canvas.getBoundingClientRect();
        if (rect.width <= 0 || rect.height <= 0) return;
        const mmX = ((e.clientX - rect.left) / rect.width) * canvas.width;
        const mmY = ((e.clientY - rect.top) / rect.height) * canvas.height;
        const localX = (mmX - fit.ox) / fit.scale + fit.left;
        const localY = (mmY - fit.oy) / fit.scale + fit.top;
        this.onNavigate?.(localX, localY);
    }

    update(frame: any, nodeGeo: Map<string, { left: number; top: number; width: number; height: number }>,
        _scaleX: number, _selectedKind: any, _selectedId: any, viewW: number, viewH: number, scrollX: number, scrollY: number,
        selectionFrame: { left: number; top: number; width: number; height: number } | null = null): void {
        const canvas = this.canvas;
        const ctx = canvas?.getContext('2d');
        if (!canvas || !ctx) return;
        const w = canvas.width, h = canvas.height, pad = 2;
        ctx.clearRect(0, 0, w, h);
        let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
        for (const g of nodeGeo.values()) {
            left = Math.min(left, g.left);
            top = Math.min(top, g.top);
            right = Math.max(right, g.left + g.width);
            bottom = Math.max(bottom, g.top + g.height);
        }
        if (!Number.isFinite(left)) {
            this.fit = null;
            return;
        }
        const contentW = Math.max(1, right - left), contentH = Math.max(1, bottom - top);
        const scale = Math.min((w - pad * 2) / contentW, (h - pad * 2) / contentH);
        const ox = pad + (w - pad * 2 - contentW * scale) / 2;
        const oy = pad + (h - pad * 2 - contentH * scale) / 2;
        this.fit = { left, top, scale, ox, oy };

        ctx.fillStyle = 'rgba(56,189,248,0.86)';
        for (const g of nodeGeo.values()) {
            const x = ox + (g.left - left) * scale;
            const y = oy + (g.top - top) * scale;
            const nw = Math.max(2, g.width * scale);
            const nh = Math.max(2, g.height * scale);
            if (typeof (ctx as any).roundRect === 'function') {
                ctx.beginPath();
                (ctx as any).roundRect(x, y, nw, nh, 1);
                ctx.fill();
            } else {
                ctx.fillRect(x, y, nw, nh);
            }
        }
        if (frame) {
            const vpLeft = (frame.scrollX ?? scrollX) - (frame.translateX ?? 0);
            const vpTop = (frame.scrollY ?? scrollY) - (frame.translateY ?? 0);
            const vpW = frame.viewportWidth ?? viewW;
            const vpH = frame.viewportHeight ?? viewH;
            const rw = Math.min(w, Math.max(2, vpW * scale));
            const rh = Math.min(h, Math.max(2, vpH * scale));
            let rx = ox + (vpLeft - left) * scale;
            let ry = oy + (vpTop - top) * scale;
            rx = Math.max(0, Math.min(w - rw, rx));
            ry = Math.max(0, Math.min(h - rh, ry));
            ctx.strokeStyle = 'rgba(255,255,255,0.94)';
            ctx.lineWidth = 1;
            ctx.strokeRect(rx, ry, rw, rh);
        }
        if (selectionFrame) {
            const sx = ox + (selectionFrame.left - left) * scale;
            const sy = oy + (selectionFrame.top - top) * scale;
            const sw = Math.max(2, selectionFrame.width * scale);
            const sh = Math.max(2, selectionFrame.height * scale);
            ctx.save();
            ctx.beginPath();
            if (typeof (ctx as any).roundRect === 'function') (ctx as any).roundRect(sx, sy, sw, sh, 1);
            else ctx.rect(sx, sy, sw, sh);
            ctx.fillStyle = 'rgba(79,193,255,0.08)';
            ctx.fill();
            ctx.strokeStyle = 'rgba(79,193,255,0.8)';
            ctx.lineWidth = 1.5;
            ctx.stroke();
            ctx.restore();
        }
    }
}
