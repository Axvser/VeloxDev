// One workflow component per file: the full-demo cubic link with halo + animated flow + hit stroke.
import { LinkViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';

const template = await loadViewTemplate(
    new URL('./WorkflowLinkView.html', import.meta.url),
    new URL('./WorkflowLinkView.css', import.meta.url));

export class WorkflowLinkView extends LinkViewBase {
    onSelect: ((link: any) => void) | null = null;
    onContextMenu: ((link: any, event: MouseEvent) => void) | null = null;
    private hit: SVGPathElement | null = null;
    private body: SVGPathElement | null = null;

    createElement(): HTMLElement {
        const svg = template.content.firstElementChild!.cloneNode(true) as unknown as SVGSVGElement;
        this.body = svg.querySelector<SVGPathElement>('.veloxdev-ts-link-path');
        this.hit = svg.querySelector<SVGPathElement>('.veloxdev-ts-link-hit');
        svg.addEventListener('pointerenter', () => svg.classList.add('hover'));
        svg.addEventListener('pointerleave', () => svg.classList.remove('hover'));
        this.hit!.addEventListener('pointerdown', e => e.stopPropagation());
        this.hit!.addEventListener('click', e => {
            e.stopPropagation();
            const model = (this as any).model;
            if (model) this.onSelect?.(model);
        });
        this.hit!.addEventListener('contextmenu', e => {
            e.preventDefault();
            e.stopPropagation();
            const model = (this as any).model;
            if (model) this.onContextMenu?.(model, e);
        });
        return svg as unknown as HTMLElement;
    }

    setSelected(selected: boolean): void {
        ((this as any).element as Element | null)?.classList.toggle('selected', selected);
    }
    render(): void { }

    applyGeometry(g: any): void {
        const d = g.cubicPath || g.polylinePath;
        const el = (this as any).element as SVGSVGElement | null;
        if (!el || !d) return;
        for (const p of Array.from(el.querySelectorAll('path'))) p.setAttribute('d', d);
    }
}
