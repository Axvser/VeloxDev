// One workflow component per file: the generated item-template node card (260×180 design card).
import { NodeViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';

const template = await loadViewTemplate(
    new URL('./WorkflowNodeView.html', import.meta.url),
    new URL('./WorkflowNodeView.css', import.meta.url));

export interface TrimmedNodeData { title?: string; outputNames?: string[]; }

export class WorkflowNodeView extends NodeViewBase {
    onPointerDown: ((event: PointerEvent, node: any) => void) | null = null;
    private titleEl: HTMLElement | null = null;
    private outputsEl: HTMLElement | null = null;

    createElement(): HTMLElement {
        const card = template.content.firstElementChild!.cloneNode(true) as HTMLElement;
        this.titleEl = card.querySelector<HTMLElement>('.veloxdev-wf-node-header');
        this.outputsEl = card.querySelector<HTMLElement>('.veloxdev-wf-node-output-labels');
        card.addEventListener('pointerdown', e => {
            e.stopPropagation();
            if ((this as any).model) this.onPointerDown?.(e, (this as any).model);
        });
        return card;
    }

    setRunnable(_handler: ((node: any) => void) | null): void { }
    setSelected(_selected: boolean): void { }

    render(): void {
        const model = (this as any).model as any;
        if (!model || !this.titleEl) return;
        const el = (this as any).element as HTMLElement | null;
        if (el) el.dataset.veloxdevNodeId = model.runtimeId ?? '';
        this.titleEl.textContent = model.title ?? 'Node';
        if (this.outputsEl) {
            this.outputsEl.innerHTML = '';
            const names: string[] = model.outputNames ?? [];
            const count = names.length;
            for (let i = 0; i < count; i++) {
                const label = document.createElement('span');
                label.className = 'veloxdev-wf-node-output-label';
                label.textContent = names[i];
                const y = 108 + (i - (count - 1) / 2) * 21;
                label.style.top = `${y - 9}px`;
                this.outputsEl.appendChild(label);
            }
        }
    }

    applyGeometry(g: any): void {
        const el = (this as any).element as HTMLElement | null;
        if (!el) return;
        const model = (this as any).model as any;
        const width = model?.designWidth ?? 260;
        const height = model?.designHeight ?? 180;
        el.style.left = `${g.left}px`;
        el.style.top = `${g.top}px`;
        el.style.width = `${width}px`;
        el.style.height = `${height}px`;
        el.style.transform = `scale(${g.cardScale ?? 1})`;
    }
}
