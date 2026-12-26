import { TemplateRegistry } from '@veloxdev/core-webassembly';
// One workflow component per file: the template selector resolves a view for each role.
import { WorkflowNodeView } from './WorkflowNodeView.js';
import { WorkflowSlotView } from './WorkflowSlotView.js';
import { WorkflowLinkView } from './WorkflowLinkView.js';


export class WorkflowTemplateSelector extends TemplateRegistry<any> {
    constructor() {
        super();
        this.register('node', () => new WorkflowNodeView());
        this.register('slot', () => new WorkflowSlotView());
        this.register('link', () => new WorkflowLinkView());
    }

    createNodeView(): WorkflowNodeView { return new WorkflowNodeView(); }
    createSlotView(): WorkflowSlotView { return new WorkflowSlotView(); }
    createLinkView(): WorkflowLinkView { return new WorkflowLinkView(); }
}
