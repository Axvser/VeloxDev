// Window-level pointer tracking for dragging a node tool from the sidebar to the canvas.
// The surface only binds its own pointer events, so the page hands every move/release to .NET
// while a toolbox drag is active. Moves are coalesced to one call per animation frame.
(function () {
    interface ToolboxSession {
        raf: number;
        onMove: (e: PointerEvent) => void;
        onUp: (e: PointerEvent) => void;
        onCancel: (e: PointerEvent) => void;
    }

    var active: ToolboxSession | null = null;

    function stop(): void {
        if (!active) return;
        var session = active;
        active = null;
        window.removeEventListener('pointermove', session.onMove, true);
        window.removeEventListener('pointerup', session.onUp, true);
        window.removeEventListener('pointercancel', session.onCancel, true);
        if (session.raf) cancelAnimationFrame(session.raf);
    }

    function start(dotnetRef: VeloxDotNetRef, pointerId: number): void {
        stop();

        var session: ToolboxSession | null = null;
        var pendingX = 0;
        var pendingY = 0;
        var hasPending = false;
        var busy = false;

        function flush(): void {
            if (session) session.raf = 0;
            if (busy || !hasPending) return;
            hasPending = false;
            busy = true;
            var x = pendingX;
            var y = pendingY;
            Promise.resolve(dotnetRef.invokeMethodAsync('OnToolboxPointerMove', x, y))
                .catch(function () { })
                .then(function () {
                    busy = false;
                    if (hasPending && session && !session.raf) session.raf = requestAnimationFrame(flush);
                });
        }

        function onMove(e: PointerEvent): void {
            if (pointerId >= 0 && e.pointerId !== pointerId) return;
            pendingX = e.clientX;
            pendingY = e.clientY;
            hasPending = true;
            if (session && !session.raf) session.raf = requestAnimationFrame(flush);
        }

        function onUp(e: PointerEvent): void {
            if (pointerId >= 0 && e.pointerId !== pointerId) return;
            var x = e.clientX;
            var y = e.clientY;
            stop();
            Promise.resolve(dotnetRef.invokeMethodAsync('OnToolboxPointerUp', x, y))
                .catch(function () { });
        }

        function onCancel(e: PointerEvent): void {
            if (pointerId >= 0 && e.pointerId !== pointerId) return;
            stop();
            Promise.resolve(dotnetRef.invokeMethodAsync('OnToolboxPointerCancel'))
                .catch(function () { });
        }

        session = {
            raf: 0,
            onMove: onMove,
            onUp: onUp,
            onCancel: onCancel
        };
        active = session;

        // Capturing on the root keeps moves/releases coming when the pointer crosses child elements
        // outside the canvas; the actual pointer id is only valid while the button is down.
        try {
            if (pointerId >= 0) document.documentElement.setPointerCapture(pointerId);
        } catch (e) { }

        window.addEventListener('pointermove', onMove, true);
        window.addEventListener('pointerup', onUp, true);
        window.addEventListener('pointercancel', onCancel, true);
    }

    window.veloxToolbox = { start: start, stop: stop };
})();
