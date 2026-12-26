import { NodeViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';

const template = await loadViewTemplate(
    new URL('./WorkflowNodeView.html', import.meta.url),
    new URL('./WorkflowNodeView.css', import.meta.url));
// One workflow component per file: the node card view.

export interface WorkflowNodeData {
    title?: string; color?: string; icon?: string; desc?: string; endpoint?: string;
    status?: string; statusKind?: 'idle' | 'running' | 'ok' | 'error';
}

export class WorkflowNodeView extends NodeViewBase {
    onPointerDown: ((event: PointerEvent, node: any) => void) | null = null;
    private runHandler: ((node: any) => void) | null = null;
    private accentEl: HTMLElement | null = null;
    private titleEl: HTMLElement | null = null;
    private pillEl: HTMLElement | null = null;
    private descEl: HTMLElement | null = null;
    private endpointEl: HTMLElement | null = null;
    private statusEl: HTMLElement | null = null;
    private buttonEl: HTMLButtonElement | null = null;

    createElement(): HTMLElement {
        const card = template.content.firstElementChild!.cloneNode(true) as HTMLElement;
        this.accentEl = card.querySelector<HTMLElement>('.wf-card-accent');
        this.titleEl = card.querySelector<HTMLElement>('.wf-card-title');
        this.pillEl = card.querySelector<HTMLElement>('.wf-card-pill');
        this.descEl = card.querySelector<HTMLElement>('.veloxdev-ts-node-desc');
        this.endpointEl = card.querySelector<HTMLElement>('.veloxdev-ts-node-endpoint');
        this.statusEl = card.querySelector<HTMLElement>('.veloxdev-ts-node-status');
        this.buttonEl = card.querySelector<HTMLButtonElement>('.veloxdev-ts-run');
        this.buttonEl!.addEventListener('pointerdown', e => e.stopPropagation());
        this.buttonEl!.addEventListener('click', e => {
            e.stopPropagation();
            if ((this as any).model) this.runHandler?.((this as any).model);
        });
        card.addEventListener('pointerdown', e => {
            if ((this as any).model) this.onPointerDown?.(e, (this as any).model);
        });
        return card;
    }

    setRunnable(handler: ((node: any) => void) | null): void {
        this.runHandler = handler;
        if (this.buttonEl) this.buttonEl.style.display = handler ? '' : 'none';
    }

    setSelected(selected: boolean): void {
        const el = (this as any).element as HTMLElement | null;
        el?.classList.toggle('node-selected', selected);
    }

    render(): void {
        const model = (this as any).model as any;
        if (!model || !this.titleEl) return;
        const el0 = (this as any).element as HTMLElement | null;
        if (el0) el0.dataset.veloxdevNodeId = model.runtimeId ?? '';
        const data = model as WorkflowNodeData;
        this.titleEl.textContent = data.title ?? 'Node';
        if (this.accentEl) this.accentEl.style.background = data.color ?? 'var(--wf-accent-fallback)';
        const kind = data.statusKind ?? 'idle';
        if (this.pillEl) {
            this.pillEl.textContent = kind;
            this.pillEl.className = `wf-card-pill ${kind === 'running' ? 'wf-card-pill-running' : ''}`;
            this.pillEl.style.color = kind === 'ok' ? 'var(--wf-success)' : kind === 'error' ? 'var(--wf-danger)' : kind === 'running' ? 'var(--wf-warning)' : '';
        }
        if (this.descEl) this.descEl.textContent = data.desc ?? '';
        if (this.endpointEl) {
            this.endpointEl.textContent = data.endpoint ?? '';
            this.endpointEl.style.display = data.endpoint ? '' : 'none';
        }
        if (this.statusEl) {
            const last = (model as any).lastResult;
            this.statusEl.textContent = last && last !== '尚未执行' ? String(last) : (data.statusKind === 'running' ? (data.status ?? 'running…') : '');
            this.statusEl.className = `veloxdev-ts-node-status ${kind}`;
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
        el.style.transformOrigin = 'top left';
        el.style.transform = `scale(${g.cardScale ?? 1})`;
    }
}
