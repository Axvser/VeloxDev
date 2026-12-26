import { TemplateRegistry } from '@veloxdev/core-webassembly';
import { NodeView } from './NodeView.js';
import { SlotView } from './SlotView.js';
import { LinkView } from './LinkView.js';


export class TemplateClass extends TemplateRegistry<any> {
    constructor() {
        super();
        this.register('node', () => new NodeView());
        this.register('slot', () => new SlotView());
        this.register('link', () => new LinkView());
    }

    createNodeView(): NodeView { return new NodeView(); }
    createSlotView(): SlotView { return new SlotView(); }
    createLinkView(): LinkView { return new LinkView(); }
}
