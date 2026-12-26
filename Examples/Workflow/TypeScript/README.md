# VeloxDev Workflow — TypeScript (full demo)

Vite + TypeScript demo consuming `@veloxdev/core-webassembly`. Views are HTML/CSS/TS triples under `src/` (`WorkflowX.html` markup, `WorkflowX.css` styles, `WorkflowX.ts` behavior fetching the markup through `loadViewTemplate`).

## Prerequisites / run

```bash
# build the JSExport WASM host (outside this JS project) and copy runtime assets to public/wasm
dotnet build Src/Core/VeloxDev.Core.WebAssembly/VeloxDev.Core.WebAssembly.csproj -c Debug

npm install
npm run dev      # http://localhost:5173
npm run build    # tsc --noEmit + vite build
```

With `public/wasm` already populated (and Vite available) tests can run directly:

```bash
npm run test:e2e -- full http://127.0.0.1:5173
```

## Feature parity matrix (Blazor Workflow full demo → TypeScript demo)

| Area | Blazor full | TypeScript |
|---|---|---|
| Top bar menus | 文件/编辑/视图/帮助 + command search | Implemented same menus, 330px command centre (Ctrl+Shift+P), save/load/reset/undo/redo/delete/fork, view switching (explorer/run/mcp, properties/agent, output), fit/zoom reset/minimap |
| Activity bar + sidebar panels | Explorer / Run / MCP / Output; bottom properties/agent | Implemented same icons/classes: 资源管理器 (toolbox groups + minimap switch + element list Locate/Delete) / 运行任务 (task rows with pause/resume/stop/start/remove) / MCP 服务器 (local server list + reload) / 执行输出 |
| Node toolbox | grouped tools, drag ghost/drop | Implemented grouped Web API tools with pointer drag ghost (`.wf-tool-ghost` card follows pointer, selected row/status) and drop-to-create at the pointer world position; release outside canvas cancels |
| Element list | Node/Slot/Link tabs | Implemented tabs + select + delete rows |
| Inspector | 属性 / AI 助手 | Implemented 属性 (selected element card with Locate/Delete + compiled structure rows) + local AI 助手 chat panel |
| Canvas interactions | drag, pan, zoom, Alt marquee, group frame, link connect, link menu | Implemented: header-only single-node drag, plain background/middle/Space pan, wheel scroll, Ctrl+wheel zoom, **Alt+drag marquee** with `.wf-selection-marquee`/blocker, persistent `.wf-selection-frame` (12px padding) + frame blocker dragging the whole group, non-selected nodes/slots pointer-blocked, group right-click `.wf-layout-menu` (delete/Fork), slot connect drag with visible virtual link, wf-link-menu, Delete/Escape; dark grid 40px + 28px rulers, top-right 180×120 minimap, six-line info HUD, animated flow links, dark card slots |
| Editing | undo/redo, save/load | Implemented local history undo/redo, localStorage save/load, Fork selected, element Locate/Delete |
| Shortcuts | Ctrl+Shift+P, Ctrl+S/O/Z/Y, Ctrl+Shift+Z, Delete, Escape | Implemented same global shortcut map (editable inputs ignored except Ctrl+Shift+P); outside click closes topbar menus |
| Run tasks | run all / tasks list | Implemented run single/all/selected with task states (running/paused/completed/failed/stopped), pause/resume/stop/start/remove/clear finished, output follow |
| Minimap / grid / fit | grid + minimap + fit | Implemented grid decorator, minimap click navigation + toggle, fit, zoom HUD |
| Trimmed mirror | minimal canvas | `Examples/Workflow/TypeScript Trimmed`: 4-quadrant sample, 260×180 white template cards, 18/14px slot circles with enum labels, 40px grid + 28px rulers, white 2px links, top-right minimap, six-line info overlay, drag/pan/zoom/slot connect/context menus |
| Server-only features | AI agent, MCP server, Python nodes, compiled C# backend | Not applicable to browser-only TS demo (no C# orchestration server); local equivalents are the Web API nodes |

## Tests

- `tests/e2e.mjs`: real Chrome CDP interaction regression (47 checks for full, 23 for trimmed): run nodes, run all, menu/panels, palette, undo/redo, save/load, inspector editing, drag, marquee, zoom/reset/fit, minimap toggle, slot connect, context-menu delete, fork/Delete keys, console error check.
