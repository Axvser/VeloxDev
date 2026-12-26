// One workflow component per file: the full-demo grid decorator (40px grid, 28px rulers, dark palette).
import { OverlayViewBase, loadViewTemplate } from '@veloxdev/core-webassembly';

const template = await loadViewTemplate(
    new URL('./WorkflowGridDecorator.html', import.meta.url),
    new URL('./WorkflowGridDecorator.css', import.meta.url));

const RULER = 28;
const MINOR = 40;
const MAJOR_EVERY = 5;

export class WorkflowGridDecorator extends OverlayViewBase {
    private root: HTMLElement | null = null;
    private pattern: HTMLElement | null = null;
    private topRuler: HTMLElement | null = null;
    private leftRuler: HTMLElement | null = null;

    createElement(): HTMLElement {
        const root = template.content.firstElementChild!.cloneNode(true) as HTMLElement;
        this.pattern = root.querySelector<HTMLElement>('.veloxdev-ts-grid-pattern');
        this.topRuler = root.querySelector<HTMLElement>('.veloxdev-ts-ruler-top');
        this.leftRuler = root.querySelector<HTMLElement>('.veloxdev-ts-ruler-left');
        this.root = root;
        return root;
    }

    render(): void { }

    applyFrame(frame: any, scaleX: number): void {
        if (!this.root || !this.pattern || !this.topRuler || !this.leftRuler) return;
        const scale = Math.max(0.05, scaleX);
        const tx = frame.translateX - (frame.scrollX ?? 0);
        const ty = frame.translateY - (frame.scrollY ?? 0);
        const minor = MINOR / scale;
        const major = minor * MAJOR_EVERY;
        this.pattern.style.backgroundImage = [
            'linear-gradient(to right, #2E2E2E 1px, transparent 1px)',
            'linear-gradient(to bottom, #2E2E2E 1px, transparent 1px)',
            'linear-gradient(to right, #232323 1px, transparent 1px)',
            'linear-gradient(to bottom, #232323 1px, transparent 1px)',
        ].join(',');
        this.pattern.style.backgroundSize = `${major}px ${major}px, ${major}px ${major}px, ${minor}px ${minor}px, ${minor}px ${minor}px`;
        this.pattern.style.backgroundPosition = `${tx}px ${ty}px, ${tx}px ${ty}px, ${tx}px ${ty}px, ${tx}px ${ty}px`;

        const width = this.root.clientWidth || 800;
        const height = this.root.clientHeight || 600;
        const top = this.topRuler;
        const left = this.leftRuler;
        top.innerHTML = '';
        left.innerHTML = '';
        const addTicks = (axis: 'top' | 'left', offset: number, extent: number): void => {
            const host = axis === 'top' ? top : left;
            const firstK = Math.floor((RULER - offset) / minor) - 1;
            const lastK = Math.ceil((extent - offset) / minor) + 1;
            for (let k = firstK; k <= lastK; k++) {
                const pos = offset + k * minor;
                if (pos < RULER || pos > extent) continue;
                const major = k % MAJOR_EVERY === 0;
                const tick = document.createElement('span');
                tick.className = `veloxdev-ts-ruler-tick ${major ? 'major' : ''} ${k === 0 ? 'zero' : ''}`;
                if (axis === 'top') tick.style.left = `${pos - RULER}px`;
                else tick.style.top = `${pos - RULER}px`;
                host.appendChild(tick);
                if (major) {
                    const label = document.createElement('span');
                    label.className = 'veloxdev-ts-ruler-label';
                    if (axis === 'top') label.style.left = `${pos - RULER}px`;
                    else label.style.top = `${pos - RULER}px`;
                    label.textContent = `${k * MINOR}`;
                    host.appendChild(label);
                }
            }
        };
        addTicks('top', tx, width);
        addTicks('left', ty, height);
    }
}
