// One workflow component per file: the generated item-template cubic link (no arrowhead).
import { LinkViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';

const template = await loadViewTemplate(
    new URL('./WorkflowLinkView.html', import.meta.url),
    new URL('./WorkflowLinkView.css', import.meta.url));

export class WorkflowLinkView extends LinkViewBase {
    onSelect: ((link: any) => void) | null = null;
    onHover: ((link: any, hovered: boolean) => void) | null = null;
    onContextMenu: ((link: any, event: MouseEvent) => void) | null = null;
    private path: SVGPathElement | null = null;
    private hit: SVGPathElement | null = null;

    createElement(): HTMLElement {
        const svg = template.content.firstElementChild!.cloneNode(true) as unknown as SVGSVGElement;
        this.hit = svg.querySelector<SVGPathElement>('.veloxdev-ts-link-hit');
        this.path = svg.querySelector<SVGPathElement>('.veloxdev-ts-link-path');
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
        this.hit!.addEventListener('pointerenter', () => {
            const model = (this as any).model;
            if (model) this.onHover?.(model, true);
        });
        this.hit!.addEventListener('pointerleave', () => {
            const model = (this as any).model;
            if (model) this.onHover?.(model, false);
        });
        return svg as unknown as HTMLElement;
    }

    setSelected(_selected: boolean): void { }
    render(): void { }

    applyGeometry(g: any): void {
        if (!this.path || !this.hit) return;
        const d = g.cubicPath || g.polylinePath;
        this.path.setAttribute('d', d);
        this.hit.setAttribute('d', d);
    }
}
