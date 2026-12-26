import { SlotViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';

const template = await loadViewTemplate(
    new URL('./TemplateClass.html', import.meta.url),
    new URL('./TemplateClass.css', import.meta.url));

export class TemplateClass extends SlotViewBase {
    createElement(): HTMLElement {
        return template.content.firstElementChild!.cloneNode(true) as HTMLElement;
    }

    render(): void {
        const el = (this as any).element as HTMLElement | null;
        const model = (this as any).model as any;
        if (!el || !model) return;
        const role = model.portRole ?? '';
        el.dataset.veloxdevSlotId = model.runtimeId ?? '';
        el.dataset.veloxdevNodeId = model.parent?.runtimeId ?? '';
        el.dataset.veloxdevPortRole = role;
        el.classList.toggle('input', role === 'input');
        el.classList.toggle('output', role === 'output');
    }

    applyAnchor(anchor: any, zoom = 1): void {
        const el = (this as any).element as HTMLElement | null;
        if (!el) return;
        if (!Number.isFinite(anchor.horizontal) || !Number.isFinite(anchor.vertical)) {
            el.style.display = 'none';
            return;
        }
        el.style.display = '';
        el.style.left = `${anchor.horizontal}px`;
        el.style.top = `${anchor.vertical}px`;
        el.style.transformOrigin = 'center';
        el.style.transform = `translate(-50%,-50%) scale(${zoom})`;
    }
}
