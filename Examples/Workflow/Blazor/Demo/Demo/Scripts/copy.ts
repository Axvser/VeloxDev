// Copies text via a hidden textarea + execCommand so it works from a Blazor Server
// button click (which is not a synchronous browser user gesture for the async Clipboard API).
window.copyWorkflowInfo = function (text: unknown): boolean {
    var ta = document.createElement('textarea');
    ta.value = String(text ?? '');
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    ta.style.pointerEvents = 'none';
    document.body.appendChild(ta);
    ta.select();
    ta.setSelectionRange(0, ta.value.length);
    var ok = false;
    try { ok = document.execCommand('copy'); }
    catch (e) { ok = false; }
    document.body.removeChild(ta);
    return ok;
};

// Called after the output pane (or the Agent conversation) renders a new line. Plain
// scrollTop rather than scrollIntoView: the latter also moves the page itself on a
// narrow viewport.
window.scrollElementToEnd = function (id: string): void {
    var el = document.getElementById(id);
    if (el) el.scrollTop = el.scrollHeight;
};

// Reports whether a context-menu click landed on blank canvas inside the persistent selection frame.
window.workflowCanvasContext = function (canvasId: string, clientX: number, clientY: number, frameLeft: number, frameTop: number, frameWidth: number, frameHeight: number): boolean {
    var canvasEl = document.getElementById(canvasId);
    if (!canvasEl) return false;
    var hit = document.elementFromPoint(clientX, clientY);
    if (hit && hit.closest && hit.closest('.wf-card, .veloxdev-wf-links')) return false;
    var rect = canvasEl.getBoundingClientRect();
    var content = canvasEl.querySelector('.veloxdev-wf-canvas-content') as HTMLElement | null;
    var x = clientX - rect.left - (content ? content.offsetLeft : 0);
    var y = clientY - rect.top - (content ? content.offsetTop : 0);
    return x >= frameLeft && x <= frameLeft + frameWidth && y >= frameTop && y <= frameTop + frameHeight;
};

// Title-strip menus close on an outside click, and the Avalonia-style global shortcuts click the
// hidden command targets the workflow page renders. Kept here rather than in a component so the
// listeners exist exactly once per browser document.
(function () {
    function closeWorkbenchMenus(): void {
        document.querySelectorAll('.wf-topbar details[open]').forEach(function (d) {
            d.removeAttribute('open');
        });
    }

    window.closeWorkbenchMenus = closeWorkbenchMenus;

    document.addEventListener('click', function (e) {
        if (!(e.target as Element).closest('.wf-topbar details')) closeWorkbenchMenus();
    });

    document.addEventListener('keydown', function (e) {
        if (!(e.ctrlKey || e.metaKey)) return;

        var key = (e.key || '').toLowerCase();
        var target = e.target as HTMLElement | null;
        var editable = target && (target.isContentEditable ||
            /^(input|textarea|select)$/i.test(target.tagName));

        if (e.shiftKey && key === 'p') {
            e.preventDefault();
            var command = document.querySelector('.wf-command') as HTMLDetailsElement | null;
            if (command) command.open = true;
            return;
        }

        if (e.shiftKey && key === 'z' && !editable) {
            e.preventDefault();
            var redoShift = document.getElementById('wf-shortcut-redo');
            if (redoShift) redoShift.click();
            return;
        }

        if (e.shiftKey || editable) return;

        var id = key === 's' ? 'wf-shortcut-save'
            : key === 'o' ? 'wf-shortcut-load'
            : key === 'z' ? 'wf-shortcut-undo'
            : key === 'y' ? 'wf-shortcut-redo'
            : null;
        if (!id) return;

        var button = document.getElementById(id);
        if (button) {
            e.preventDefault();
            button.click();
        }
    });
})();
