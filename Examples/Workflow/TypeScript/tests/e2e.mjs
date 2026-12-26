// Real-browser interaction regression for the TypeScript demos via Chrome DevTools Protocol.
// Usage: node tests/e2e.mjs [full|trimmed] [baseUrl]
import { spawn } from 'node:child_process';
import { mkdtempSync, rmSync, existsSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const mode = process.argv[2] === 'trimmed' ? 'trimmed' : 'full';
const baseUrl = process.argv[3] || (mode === 'trimmed' ? 'http://127.0.0.1:5176' : 'http://127.0.0.1:5175');
const chromeCandidates = [
  process.env.CHROME_PATH,
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
].filter(Boolean);
const chromePath = chromeCandidates.find(p => existsSync(p));
if (!chromePath) throw new Error('No Chrome/Edge binary found; set CHROME_PATH.');

const profile = mkdtempSync(join(tmpdir(), 'velox-ts-e2e-'));
const port = 9300 + Math.floor(Math.random() * 400);
const chrome = spawn(chromePath, [
  '--headless=new', '--disable-gpu', '--no-sandbox', '--disable-dev-shm-usage',
  '--window-size=2200,1100', `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`, 'about:blank',
], { stdio: 'ignore' });

const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok, detail });
  console.log(`${ok ? 'PASS' : 'FAIL'} ${name}${detail ? ' — ' + detail : ''}`);
};
const sleep = ms => new Promise(r => setTimeout(r, ms));

let ws;
let nextId = 1;
const pending = new Map();
const consoleErrors = [];

async function waitForDebugger() {
  for (let i = 0; i < 100; i++) {
    try {
      const res = await fetch(`http://127.0.0.1:${port}/json/version`);
      if (res.ok) return;
    } catch { /* retry */ }
    await sleep(150);
  }
  throw new Error('Chrome debugging port did not open.');
}
function send(method, params = {}) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    ws.send(JSON.stringify({ id, method, params }));
  });
}
function connect(wsUrl) {
  return new Promise((resolve, reject) => {
    ws = new WebSocket(wsUrl);
    ws.addEventListener('open', () => resolve());
    ws.addEventListener('error', e => reject(new Error('CDP websocket error')));
    ws.addEventListener('message', ev => {
      const msg = JSON.parse(String(ev.data));
      if (msg.id && pending.has(msg.id)) {
        const p = pending.get(msg.id);
        pending.delete(msg.id);
        if (msg.error) p.reject(new Error(`${msg.error.code}: ${msg.error.message}`));
        else p.resolve(msg.result);
      } else if (msg.method === 'Runtime.exceptionThrown') {
        consoleErrors.push(msg.params.exceptionDetails?.exception?.description || msg.params.exceptionDetails?.text || 'exception');
      } else if (msg.method === 'Runtime.consoleAPICalled' && msg.params.type === 'error') {
        consoleErrors.push(msg.params.args.map(a => a.value ?? a.description ?? '').join(' '));
      }
    });
  });
}
async function evaluate(expression) {
  const res = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
  if (res.exceptionDetails) throw new Error(res.exceptionDetails.exception?.description || res.exceptionDetails.text);
  return res.result?.value;
}
async function waitFor(expression, timeoutMs = 20000, desc = expression) {
  const started = Date.now();
  while (Date.now() - started < timeoutMs) {
    const value = await evaluate(expression);
    if (value) return value;
    await sleep(120);
  }
  throw new Error(`Timed out waiting for: ${desc}`);
}
async function clickSelector(selector, index = 0) {
  return evaluate(`(() => { const el = document.querySelectorAll(${JSON.stringify(selector)})[${index}]; if (!el) return false; el.click(); return true; })()`);
}
async function mouse(type, x, y, extra = {}) {
  await send('Input.dispatchMouseEvent', { type, x, y, button: 'left', buttons: type === 'mouseMoved' ? 1 : type === 'mousePressed' ? 1 : 0, clickCount: 1, ...extra });
}
async function drag(x1, y1, x2, y2, steps = 6, button = 'left', buttons = 1, modifiers = 0) {
  await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: x1, y: y1, button, buttons: 1, clickCount: 1, modifiers });
  for (let i = 1; i <= steps; i++) {
    const x = x1 + ((x2 - x1) * i) / steps;
    const y = y1 + ((y2 - y1) * i) / steps;
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, button, buttons, modifiers });
    await sleep(30);
  }
  await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: x2, y: y2, button, buttons: 0, clickCount: 1, modifiers });
}
const rectExpr = (selector, index = 0) => `(() => { const el = document.querySelectorAll(${JSON.stringify(selector)})[${index}]; if (!el) return null; const r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2, w: r.width, h: r.height, left: r.left, top: r.top, right: r.right, bottom: r.bottom }; })()`;

async function waitReady() {
  if (mode === 'trimmed') {
    await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 4 && [...document.querySelectorAll('.veloxdev-ts-node .veloxdev-wf-node-header')].filter(e => e.textContent.trim().length > 0).length === 4`, 60000, 'trimmed nodes rendered');
  } else {
    await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6 && document.querySelectorAll('.veloxdev-ts-node .wf-card-title').length === 6`, 60000, 'nodes rendered');
  }
  await sleep(500);
}

async function runFullTests() {
  // 1. Run single node.
  const runBtnExpr = `(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Fetch API'); const b = card?.querySelector('.veloxdev-ts-run'); if (!b) return false; b.click(); return true; })()`;
  check('run single Fetch node button exists', await evaluate(runBtnExpr));
  await waitFor(`[...document.querySelectorAll('#veloxdev-ts-output-body .wf-log-line')].some(x => x.textContent.includes('Fetch API') && x.textContent.includes('200'))`, 15000, 'Fetch node completes');
  const fetchResult = await evaluate(`[...document.querySelectorAll('#veloxdev-ts-output-body .wf-log-line')].find(x => x.textContent.includes('Fetch API') && x.textContent.includes('200'))?.textContent || ''`);
  check('Fetch API returns HTTP result', /200/.test(fetchResult) && /bytes/.test(fetchResult), fetchResult);

  // 2. Run all through menu action.
  await evaluate(`(() => { const b = [...document.querySelectorAll('[data-act="run-all"]')][0]; b?.click(); return !!b; })()`);
  await waitFor(`document.querySelectorAll('#veloxdev-ts-runs .wf-run-row').length >= 6`, 25000, 'run all completes six tasks');
  const runCount = await evaluate(`document.querySelectorAll('#veloxdev-ts-runs .wf-run-row').length`);
  check('Run all records six task rows', runCount >= 6, `rows=${runCount}`);
  const nodeKinds = await evaluate(`[...document.querySelectorAll('.veloxdev-ts-node .wf-card-pill')].map(p => p.textContent).join(',')`);
  check('all nodes leave idle after run all', !nodeKinds.includes('idle'), nodeKinds);

  // 3. Sidebar panel switches + inspector tab switch + output tab.
  await clickSelector('[data-panel="run"]');
  check('activity bar switches to run panel', await evaluate(`!document.querySelector('[data-side-panel="run"]').classList.contains('veloxdev-ts-hidden') && document.querySelectorAll('#veloxdev-ts-runs .wf-run-row').length >= 6`));
  await clickSelector('.wf-panel-tab[data-itab="agent"]');
  check('inspector switches to AI assistant tab', await evaluate(`!document.querySelector('[data-inspector-panel="agent"]').classList.contains('veloxdev-ts-hidden') && !!document.querySelector('#veloxdev-ts-agent-input')`));
  await clickSelector('.wf-panel-tab[data-itab="properties"]');
  await clickSelector('[data-tab="output"]');
  check('main tab switches to output console', await evaluate(`!document.querySelector('[data-main-view="output"]').classList.contains('veloxdev-ts-hidden') && document.querySelectorAll('.wf-log-line').length >= 6`));
  await clickSelector('[data-tab="canvas"]');
  await clickSelector('[data-panel="explorer"]');

  // 4. Element tabs / list selection.
  await clickSelector('[data-etab="links"]');
  const linkRows = await evaluate(`document.querySelectorAll('#veloxdev-ts-elements .wf-element-row').length`);
  check('element list shows links', linkRows === 4, `links=${linkRows}`);
  await clickSelector('[data-etab="nodes"]');

  // 5. Drag a toolbox row onto the canvas (ghost follows pointer, node created at drop point), undo/redo.
  const paletteRect = await evaluate(rectExpr('.wf-tool-row', 0));
  const stageDrop = await evaluate(`(() => { const r = document.querySelector('#veloxdev-ts-stage').getBoundingClientRect(); return { x: r.left + r.width * 0.55, y: r.top + r.height * 0.62 }; })()`);
  await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: paletteRect.x, y: paletteRect.y, button: 'left', buttons: 1, clickCount: 1 });
  await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: (paletteRect.x + stageDrop.x) / 2, y: (paletteRect.y + stageDrop.y) / 2, button: 'left', buttons: 1 });
  await sleep(200);
  const ghostInfo = await evaluate(`(() => { const g = document.querySelector('.wf-tool-ghost'); const c = document.querySelector('.wf-tool-ghost-card'); return g ? { title: g.querySelector('.wf-tool-ghost-title')?.textContent, w: c?.getBoundingClientRect().width, h: c?.getBoundingClientRect().height, rowSelected: !!document.querySelector('.wf-tool-row.selected') } : null; })()`);
  check('toolbox drag shows ghost card following the pointer', !!ghostInfo && ghostInfo.title === 'Fetch API' && ghostInfo.w > 100 && ghostInfo.h > 80 && ghostInfo.rowSelected, JSON.stringify(ghostInfo));
  await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: stageDrop.x, y: stageDrop.y, button: 'left', buttons: 1 });
  await sleep(120);
  await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: stageDrop.x, y: stageDrop.y, button: 'left', buttons: 0, clickCount: 1 });
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 7`, 10000, 'toolbox drag adds node');
  const droppedRect = await evaluate(`(() => { const cards = [...document.querySelectorAll('.veloxdev-ts-node')]; const card = cards.find(n => n.getBoundingClientRect().left < ${stageDrop.x} && n.getBoundingClientRect().right > ${stageDrop.x} && n.getBoundingClientRect().top < ${stageDrop.y} && n.getBoundingClientRect().bottom > ${stageDrop.y}); const g = document.querySelector('.wf-tool-ghost'); return card ? { title: card.querySelector('.wf-card-title')?.textContent, ghostGone: !g } : null; })()`);
  check('toolbox drop creates node at the drop point and clears ghost', !!droppedRect && droppedRect.title === 'Fetch API' && droppedRect.ghostGone, JSON.stringify(droppedRect));
  await evaluate(`document.querySelector('[data-act="undo"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 10000, 'undo removes added node');
  check('undo restores 6 nodes', true);
  await evaluate(`document.querySelector('[data-act="redo"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 7`, 10000, 'redo restores 7 nodes');
  check('redo restores added node', true);

  // 6. Save / load and reset.
  await evaluate(`document.querySelector('[data-act="save"]').click()`);
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset restores sample');
  await evaluate(`document.querySelector('[data-act="load"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 7`, 15000, 'load restores saved workflow');
  check('save/reset/load round-trips workflow', true);
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset after load');

  // 7. Select node through the element list, edit property.
  await evaluate(`(() => { const row = [...document.querySelectorAll('#veloxdev-ts-elements .wf-element-row')].find(r => r.querySelector('.wf-element-label')?.textContent === 'Fetch API'); row?.click(); return !!row; })()`);
  await waitFor(`!!document.querySelector('#veloxdev-ts-selected-card .wf-text-primary')`, 5000, 'inspector shows selected element');
  const selectedTitle = await evaluate(`document.querySelector('#veloxdev-ts-selected-card .wf-text-primary')?.textContent || ''`);
  const selectedKind = await evaluate(`document.querySelector('#veloxdev-ts-selected-card .wf-row-between .wf-muted')?.textContent || ''`);
  check('selecting a node in the element list shows it in the inspector', selectedTitle === 'Fetch API' && selectedKind === '节点', `${selectedTitle} / ${selectedKind}`);
  await clickSelector('[data-act="locate-selected"]');
  await waitFor(`(document.querySelector('#veloxdev-ts-status-main')?.textContent || '').includes('已定位')`, 5000, 'locate selected updates status');
  check('locate selected button centers the selected node', true);
  const compiledRows = await evaluate(`document.querySelectorAll('#veloxdev-ts-compiled-card .wf-compiled-row').length`);
  check('compiled structure lists nodes and links', compiledRows === 10, `rows=${compiledRows}`);

  // 8. Drag a node.
  const before = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(before.x, before.top + 16, before.x + 80, before.top + 46);
  await sleep(600);
  const after = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('drag moves the selected node from the header', Math.abs(after.left - before.left) > 30 || Math.abs(after.top - before.top) > 20, `${before.left},${before.top} -> ${after.left},${after.top}`);
  const bodyBefore = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(bodyBefore.left + 100, bodyBefore.top + 112, bodyBefore.left + 160, bodyBefore.top + 150);
  await sleep(500);
  const bodyAfter = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('body drag does not move the node', Math.abs(bodyAfter.left - bodyBefore.left) < 2 && Math.abs(bodyAfter.top - bodyBefore.top) < 2, `${bodyBefore.left},${bodyBefore.top} -> ${bodyAfter.left},${bodyAfter.top}`);

  // 9. Marquee selection.
  const stageRect = await evaluate(rectExpr('#veloxdev-ts-stage'));
  const r0 = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(stageRect.left + 5, stageRect.top + 5, r0.right + 2, r0.bottom + 2, 6, 'left', 1, 1);
  await sleep(450);
  const selectedCount = await evaluate(`document.querySelectorAll('.veloxdev-ts-node.node-selected').length`);
  check('Alt+drag marquee selects intersecting nodes', selectedCount >= 1, `selected=${selectedCount}`);
  if (selectedCount >= 2) {
    const frameInfo = await evaluate(`(() => { const f = document.querySelector('.wf-selection-frame'); const b = document.querySelector('.wf-selection-frame-blocker'); return f && b ? { visible: getComputedStyle(f).display !== 'none', w: f.getBoundingClientRect().width, h: f.getBoundingClientRect().height, blockerZ: getComputedStyle(b).zIndex } : null; })()`);
    check('group selection shows the padded frame and frame blocker', !!frameInfo && frameInfo.visible && frameInfo.w > 100 && Number(frameInfo.blockerZ) > 20, JSON.stringify(frameInfo));
    const selectedRects = `(() => [...document.querySelectorAll('.veloxdev-ts-node.node-selected')].map(n => { const r = n.getBoundingClientRect(); return { l: r.left, t: r.top }; }))()`;
    const groupBefore = await evaluate(selectedRects);
    const fb = await evaluate(rectExpr('.wf-selection-frame-blocker'));
    const fRect = await evaluate(rectExpr('.wf-selection-frame'));
    await drag(fRect.left + 5, fRect.top + 5, fRect.left + 50, fRect.top + 35);
    await sleep(700);
    const groupAfter = await evaluate(selectedRects);
    const movedAll = groupBefore.length === groupAfter.length && groupAfter.every((p, i) => Math.abs((p.l - groupBefore[i].l) - 45) < 4 || Math.abs((p.t - groupBefore[i].t) - 30) < 4);
    check('dragging the group frame moves every selected node', movedAll, `${JSON.stringify(groupBefore)} -> ${JSON.stringify(groupAfter)}`);
    await evaluate(`document.querySelector('.wf-selection-frame-blocker').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: ${fb.x}, clientY: ${fb.y} }))`);
    await waitFor(`!!document.querySelector('.wf-layout-menu')`, 3000, 'group context menu opens');
    const groupMenu = await evaluate(`[...document.querySelectorAll('.wf-layout-menu button')].map(b => b.textContent)`);
    check('group context menu offers delete and fork', groupMenu.length >= 2 && groupMenu.some(x => x.includes('删除')) && groupMenu.some(x => x.includes('Fork')), JSON.stringify(groupMenu));
    await evaluate(`document.querySelector('.wf-layout-menu-backdrop')?.click()`);
    await sleep(200);
  } else {
    check('group selection shows the padded frame and blocks non-selected nodes', false, 'need at least two selected nodes');
  }

  // 10. Zoom wheel + reset zoom + fit + minimap toggle + scroll.
  const zoomBefore = await evaluate(`document.querySelector('#veloxdev-ts-status-zoom').textContent`);
  const scaleSnap = `(() => { const n = document.querySelector('.veloxdev-ts-node'); const nid = n.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot')].find(x => x.dataset.veloxdevNodeId === nid); const nr = n.getBoundingClientRect(); const sr = s.getBoundingClientRect(); return { nw: nr.width, nh: nr.height, sw: sr.width, sh: sr.height, rx: (sr.left + sr.width / 2 - nr.left) / nr.width, ry: (sr.top + sr.height / 2 - nr.top) / nr.height }; })()`;
  const beforeScale = await evaluate(scaleSnap);
  const gridBefore = await evaluate(`getComputedStyle(document.querySelector('.veloxdev-ts-grid-pattern')).backgroundSize`);
  await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: -120, modifiers: 2 });
  await sleep(500);
  const zoomAfter = await evaluate(`document.querySelector('#veloxdev-ts-status-zoom').textContent`);
  check('Ctrl+wheel changes zoom', zoomAfter !== zoomBefore, `${zoomBefore} -> ${zoomAfter}`);
  const afterScale = await evaluate(scaleSnap);
  const gridAfter = await evaluate(`getComputedStyle(document.querySelector('.veloxdev-ts-grid-pattern')).backgroundSize`);
  const gb = parseFloat(gridBefore), ga = parseFloat(gridAfter);
  check('grid cells grow when zooming in', ga > gb * 1.03, `${gridBefore} -> ${gridAfter}`);
  const scaleRatio = afterScale.nw / beforeScale.nw;
  check('node and slot glyph scale together on zoom', scaleRatio > 1.03 && Math.abs((afterScale.sw / beforeScale.sw) - scaleRatio) < 0.03 && Math.abs(afterScale.rx - beforeScale.rx) < 0.01 && Math.abs(afterScale.ry - beforeScale.ry) < 0.01, `${JSON.stringify(beforeScale)} -> ${JSON.stringify(afterScale)}`);
  await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: 160 });
  await sleep(400);
  await evaluate(`document.querySelector('[data-act="zoom-reset"]').click()`);
  await sleep(1200);
  const zoomReset = await evaluate(`document.querySelector('#veloxdev-ts-status-zoom').textContent`);
  check('zoom reset reaches 100%', zoomReset === '缩放 100%', zoomReset);
  await evaluate(`document.querySelector('[data-act="fit"]').click()`);
  await sleep(400);
  await evaluate(`document.querySelector('[data-act="minimap"]').click()`);
  check('minimap hides on toggle', await evaluate(`document.querySelector('.veloxdev-ts-minimap').style.display === 'none'`));
  await evaluate(`document.querySelector('[data-act="minimap"]').click()`);
  check('minimap shows again', await evaluate(`document.querySelector('.veloxdev-ts-minimap').style.display !== 'none'`));

  // 10b. Minimap drag navigates the viewport; link layer stays under nodes inside content stacking context.
  for (let i = 0; i < 3; i++) {
    await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: -120, modifiers: 2 });
    await sleep(180);
  }
  await sleep(500);
  const fullBeforeMm = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  const fullMm = await evaluate(`(() => { const c = document.querySelector('.veloxdev-ts-minimap canvas'); const r = c.getBoundingClientRect(); return { cx: r.left + r.width / 2, cy: r.top + r.height / 2, right: r.right - 12, bottom: r.bottom - 12 }; })()`);
  await drag(fullMm.cx, fullMm.cy, fullMm.right, fullMm.bottom, 8);
  await sleep(700);
  const fullAfterMm = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('full minimap drag pans the viewport', Math.abs(fullAfterMm.left - fullBeforeMm.left) > 5 || Math.abs(fullAfterMm.top - fullBeforeMm.top) > 5, `${fullBeforeMm.left},${fullBeforeMm.top} -> ${fullAfterMm.left},${fullAfterMm.top}`);
  const fullLayer = await evaluate(`(() => { const content = document.querySelector('.veloxdev-ts-content'); const kids = [...content.children]; const links = document.querySelector('.veloxdev-ts-links-layer'); const nodes = content.querySelector('.veloxdev-ts-layer:not(.veloxdev-ts-links-layer)'); const node = document.querySelector('.veloxdev-ts-node'); return { linksIndex: kids.indexOf(links), nodesIndex: kids.indexOf(nodes), contentZ: getComputedStyle(content).zIndex, linksZ: getComputedStyle(links).zIndex, nodeZ: getComputedStyle(node).zIndex }; })()`);
  check('full link layer sits under nodes inside content stacking context', fullLayer.linksIndex < fullLayer.nodesIndex && fullLayer.contentZ === '1' && fullLayer.linksZ === '0' && Number(fullLayer.nodeZ) >= 2, JSON.stringify(fullLayer));
  // 11. Link creation gesture (drag between free output and input slots).
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before slot drag');
  await sleep(700);
  const sourceRect = await evaluate(`(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Timer'); const id = card?.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot.output')].find(x => x.dataset.veloxdevNodeId === id); if (!s) return null; const r = s.getBoundingClientRect(); return { x: r.left + r.width/2, y: r.top + r.height/2 }; })()`);
  const targetRect = await evaluate(`(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Clipboard'); const id = card?.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot.input')].find(x => x.dataset.veloxdevNodeId === id); if (!s) return null; const r = s.getBoundingClientRect(); return { x: r.left + r.width/2, y: r.top + r.height/2 }; })()`);
  const linksBefore = await evaluate(`document.querySelectorAll('.veloxdev-ts-link-svg:not(.veloxdev-ts-links-layer) .veloxdev-ts-link-hit').length || document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  let dragDetail = '';
  if (sourceRect && targetRect) {
    const midX = (sourceRect.x + targetRect.x) / 2, midY = (sourceRect.y + targetRect.y) / 2;
    await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: sourceRect.x, y: sourceRect.y, button: 'left', buttons: 1, clickCount: 1 });
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: midX, y: midY, button: 'left', buttons: 1 });
    await sleep(250);
    const preview = await evaluate(`(() => { const p = document.querySelector('.veloxdev-ts-link-preview-path'); if (!p) return null; const r = p.getBoundingClientRect(); const s = p.closest('svg'); return { d: p.getAttribute('d') || '', w: r.width, h: r.height, inContent: !!p.closest('.veloxdev-ts-content'), stroke: getComputedStyle(p).stroke, svgW: s?.getBoundingClientRect().width ?? 0 }; })()`);
    check('virtual link preview is visible inside content layer', !!preview && preview.d.length > 10 && preview.inContent && preview.w > 10 && preview.svgW > 10, JSON.stringify(preview));
    await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: midX, y: midY, button: 'left', buttons: 0, clickCount: 1 });
    await sleep(250);
    check('virtual link preview clears after release', await evaluate(`!document.querySelector('.veloxdev-ts-link-preview-path')`));
    const hitSource = await evaluate(`(() => { const el = document.elementFromPoint(${sourceRect.x}, ${sourceRect.y}); return el ? el.className.baseVal ?? el.className : null; })()`);
    const hitTarget = await evaluate(`(() => { const el = document.elementFromPoint(${targetRect.x}, ${targetRect.y}); return el ? el.className.baseVal ?? el.className : null; })()`);
    dragDetail = `source=${JSON.stringify(sourceRect)} hit=${hitSource} target=${JSON.stringify(targetRect)} thit=${hitTarget}`;
    await drag(sourceRect.x, sourceRect.y, targetRect.x, targetRect.y, 8);
    await sleep(700);
  } else dragDetail = `source=${JSON.stringify(sourceRect)} target=${JSON.stringify(targetRect)}`;
  const linksAfter = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  check('slot drag creates a new link', linksAfter === linksBefore + 1, `${linksBefore} -> ${linksAfter} ${dragDetail}`);

  // 12. Link context menu delete.
  const linkHitRect = await evaluate(`(() => { const el = document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit'); if (!el) return null; const r = el.getBoundingClientRect(); return { x: r.left + r.width/2, y: r.top + r.height/2 }; })()`);
  if (linkHitRect) {
    await mouse('mousePressed', linkHitRect.x, linkHitRect.y, { button: 'right', buttons: 2 });
    await mouse('mouseReleased', linkHitRect.x, linkHitRect.y, { button: 'right', buttons: 0 });
    await sleep(400);
    const menuVisible = await evaluate(`!!document.querySelector('.wf-link-menu')`);
    if (!menuVisible) {
      await evaluate(`document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: ${linkHitRect.x}, clientY: ${linkHitRect.y} }))`);
    }
    await waitFor(`!!document.querySelector('.wf-link-menu')`, 3000, 'link context menu opens');
    await evaluate(`document.querySelector('.wf-link-menu .wf-link-menu-item').click()`);
    await sleep(700);
    const afterDelete = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
    check('link context menu deletes the link', afterDelete === linksAfter - 1, `${linksAfter} -> ${afterDelete}`);
  } else {
    check('link context menu deletes the link', false, 'no link hit element');
  }

  // 13. Fork selection and keyboard delete.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before fork');
  await evaluate(`(() => { const row = [...document.querySelectorAll('#veloxdev-ts-elements .wf-element-row')].find(r => r.querySelector('.wf-element-label')?.textContent === 'Fetch API'); row?.click(); return !!row; })()`);
  await sleep(200);
  await evaluate(`document.querySelector('[data-act="fork"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 7`, 10000, 'fork adds node');
  check('fork duplicates selected node', true);
  const forkedSlots = await evaluate(`(() => { const n = document.querySelector('.veloxdev-ts-node.node-selected'); const id = n?.dataset.veloxdevNodeId; return id ? [...document.querySelectorAll('.veloxdev-ts-slot')].filter(s => s.dataset.veloxdevNodeId === id).length : -1; })()`);
  check('forked node keeps its slots', forkedSlots === 2, `slots=${forkedSlots}`);
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 10000, 'Delete key removes selection');
  check('Delete key removes selected node', true);

  // 13b. Right-click Fork on a group keeps the whole selection (slots and internal links copied).
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before right-click group fork');
  {
    const sr = await evaluate(rectExpr('#veloxdev-ts-stage'));
    const jsonCard = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'JSON'); const r = n.getBoundingClientRect(); return { right: r.right, bottom: r.bottom }; })()`);
    await drag(sr.left + 5, sr.top + 5, jsonCard.right + 20, jsonCard.bottom + 20, 6, 'left', 1, 1);
    await sleep(450);
    const selectedBefore = await evaluate(`document.querySelectorAll('.veloxdev-ts-node.node-selected').length`);
    const target = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'Fetch API'); const h = n.querySelector('.wf-card-header'); const r = h.getBoundingClientRect(); return { x: r.left + 40, y: r.top + r.height / 2 }; })()`);
    await mouse('mousePressed', target.x, target.y, { button: 'right', buttons: 2 });
    await mouse('mouseReleased', target.x, target.y, { button: 'right', buttons: 0 });
    await waitFor(`!!document.querySelector('.wf-layout-menu')`, 3000, 'node context menu opens');
    const selectedAfter = await evaluate(`document.querySelectorAll('.veloxdev-ts-node.node-selected').length`);
    check('right-click keeps the group selection', selectedBefore === 4 && selectedAfter === selectedBefore, `${selectedBefore} -> ${selectedAfter}`);
    await evaluate(`[...document.querySelectorAll('.wf-layout-menu button')].find(b => b.textContent.includes('Fork')).click()`);
    await sleep(700);
    const groupFork = await evaluate(`({ nodes: document.querySelectorAll('.veloxdev-ts-node').length, slots: document.querySelectorAll('.veloxdev-ts-slot').length, links: document.querySelectorAll('.veloxdev-ts-links-layer > .veloxdev-ts-link-svg').length })`);
    check('group fork copies nodes, slots and internal links', groupFork.nodes === 10 && groupFork.slots === 20 && groupFork.links === 7, JSON.stringify(groupFork));
  }

  // 13c. Undo keeps the current zoom.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before undo zoom');
  const zoomCenter = await evaluate(rectExpr('#veloxdev-ts-stage'));
  await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: zoomCenter.x, y: zoomCenter.y, deltaX: 0, deltaY: -120, modifiers: 2 });
  await sleep(400);
  const zoomBeforeUndo = await evaluate(`document.querySelector('#veloxdev-ts-status-zoom').textContent`);
  const slotRelExpr = `(() => [...document.querySelectorAll('.veloxdev-ts-slot')].map(s => { const c = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.dataset.veloxdevNodeId === s.dataset.veloxdevNodeId); if (!c) return ''; const sr = s.getBoundingClientRect(); const cr = c.getBoundingClientRect(); return Math.round((sr.left + sr.width / 2 - cr.left) / cr.width * 1000) + ',' + Math.round((sr.top + sr.height / 2 - cr.top) / cr.height * 1000); }))()`;
  const slotsBeforeUndo = await evaluate(slotRelExpr);
  const undoNode = await evaluate(rectExpr('.veloxdev-ts-node'));
  await drag(undoNode.x, undoNode.top + 16, undoNode.x + 60, undoNode.top + 36);
  await sleep(500);
  await evaluate(`document.querySelector('[data-act="undo"]').click()`);
  await sleep(800);
  const zoomAfterUndo = await evaluate(`document.querySelector('#veloxdev-ts-status-zoom').textContent`);
  check('undo keeps the current zoom', zoomBeforeUndo !== '缩放 100%' && zoomAfterUndo === zoomBeforeUndo, `${zoomBeforeUndo} -> ${zoomAfterUndo}`);
  const slotsAfterUndo = await evaluate(slotRelExpr);
  check('undo keeps slots aligned with their nodes', JSON.stringify(slotsAfterUndo) === JSON.stringify(slotsBeforeUndo), `${slotsBeforeUndo.slice(0, 2)} -> ${slotsAfterUndo.slice(0, 2)}`);

  // 14. Escape closes context menu / clears selection.
  await evaluate(`document.querySelector('[data-act="clear-log"]').click()`);
  check('clear log empties execution output', await evaluate(`document.querySelectorAll('#veloxdev-ts-output-body .wf-log-line').length === 0`));

  // 15. Reference workbench chrome: command centre, MCP page, minimap switch, agent chat, run task clearing.
  const topbarInfo = await evaluate(`({ menus: [...document.querySelectorAll('.wf-topbar-menus summary')].map(x => x.textContent.trim()), command: !!document.querySelector('.wf-command summary'), meta: document.querySelector('.wf-topbar-meta')?.textContent || '', sidebarPanel: !!document.querySelector('.wf-sidebar-panel'), inspector: !!document.querySelector('.wf-inspector'), status: !!document.querySelector('.wf-statusbar .wf-status-left') })`);
  check('topbar menus, command centre and workbench shell match reference', topbarInfo.menus.join(',') === '文件,编辑,视图,帮助' && topbarInfo.command && topbarInfo.sidebarPanel && topbarInfo.inspector && topbarInfo.status, JSON.stringify(topbarInfo));
  await evaluate(`document.querySelector('[data-act="toggle-output"]').click()`);
  await clickSelector('[data-panel="mcp"]');
  await waitFor(`document.querySelectorAll('#veloxdev-ts-mcp-list .wf-log-entry').length === 3`, 4000, 'MCP page lists services');
  await evaluate(`document.querySelector('[data-act="reload-mcp"]').click()`);
  check('MCP page lists services and reloads', await evaluate(`document.querySelectorAll('#veloxdev-ts-mcp-list .wf-log-entry').length === 3 && document.querySelector('#veloxdev-ts-status-main')?.textContent === 'MCP 服务已重载'`));
  await clickSelector('[data-panel="explorer"]');
  await evaluate(`(() => { const el = document.querySelector('#veloxdev-ts-minimap-toggle'); el.click(); return el.checked; })()`);
  check('sidebar minimap switch hides minimap', await evaluate(`document.querySelector('.veloxdev-ts-minimap').style.display === 'none'`));
  await evaluate(`document.querySelector('#veloxdev-ts-minimap-toggle').click()`);
  check('sidebar minimap switch shows minimap again', await evaluate(`document.querySelector('.veloxdev-ts-minimap').style.display !== 'none'`));
  await clickSelector('.wf-panel-tab[data-itab="agent"]');
  await evaluate(`(() => { const i = document.querySelector('#veloxdev-ts-agent-input'); i.value = '现在有多少节点？'; i.dispatchEvent(new Event('input', { bubbles: true })); document.querySelector('[data-act="agent-send"]').click(); return true; })()`);
  const agentReply = await evaluate(`[...document.querySelectorAll('.wf-agent-log .wf-chat-line')].map(x => x.textContent).join(' | ')`);
  check('agent panel replies from current canvas state', agentReply.includes('当前共') && agentReply.includes('节点'), agentReply.slice(-120));
  await clickSelector('[data-panel="run"]');
  await evaluate(`document.querySelector('[data-act="clear-runs"]').click()`);
  check('clear finished run tasks empties the run panel', await evaluate(`document.querySelectorAll('#veloxdev-ts-runs .wf-run-row').length === 0`));
  // 16. Global shortcuts match the Blazor demo: Ctrl+Shift+P opens the command centre, Ctrl+S saves.
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'P', code: 'KeyP', windowsVirtualKeyCode: 80, modifiers: 10 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'P', code: 'KeyP', windowsVirtualKeyCode: 80, modifiers: 10 });
  await sleep(200);
  check('Ctrl+Shift+P opens the command centre', await evaluate(`document.querySelector('.wf-command')?.open === true`));
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
  await sleep(150);
  await evaluate(`localStorage.removeItem('${'veloxdev-typescript-workflow'}')`);
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 's', code: 'KeyS', windowsVirtualKeyCode: 83, modifiers: 2 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 's', code: 'KeyS', windowsVirtualKeyCode: 83, modifiers: 2 });
  await sleep(200);
  check('Ctrl+S saves through the shortcut', await evaluate(`!!localStorage.getItem('veloxdev-typescript-workflow')`));
  const infoLineText = await evaluate(`[...document.querySelectorAll('[data-info]')].map(x => x.textContent).join('\\n')`);
  check('full info HUD shows six standard lines', infoLineText.includes('画布 ') && infoLineText.includes('视口(画布)') && infoLineText.includes('缩放 ') && infoLineText.includes('元素 节点'), infoLineText.replace(/\n/g, ' | '));

  // 17. Workbench splitters and canvas scrollbars.
  const layoutExpr = `(() => ({ sidebar: Math.round(document.querySelector('.wf-sidebar-panel').getBoundingClientRect().width), main: Math.round(document.querySelector('.wf-main').getBoundingClientRect().width), inspector: Math.round(document.querySelector('.wf-inspector').getBoundingClientRect().width) }))()`;
  const layout0 = await evaluate(layoutExpr);
  const scrollbarsVisible = await evaluate(`getComputedStyle(document.querySelector('#veloxdev-ts-scrollbar-v')).display !== 'none' && getComputedStyle(document.querySelector('#veloxdev-ts-scrollbar-h')).display !== 'none'`);
  check('workbench uses default panel widths and shows both canvas scrollbars', layout0.sidebar === 272 && layout0.inspector === 348 && scrollbarsVisible, JSON.stringify(layout0));
  const leftSplit = await evaluate(rectExpr('.wf-splitter-left'));
  await drag(leftSplit.x, leftSplit.y, leftSplit.x + 60, leftSplit.y);
  await sleep(500);
  const layout1 = await evaluate(layoutExpr);
  check('dragging left splitter shifts width between sidebar and canvas', layout1.sidebar === layout0.sidebar + 60 && layout1.main === layout0.main - 60, `${JSON.stringify(layout0)} -> ${JSON.stringify(layout1)}`);
  const rightSplit = await evaluate(rectExpr('.wf-splitter-right'));
  await drag(rightSplit.x, rightSplit.y, rightSplit.x - 50, rightSplit.y);
  await sleep(500);
  const layout2 = await evaluate(layoutExpr);
  check('dragging right splitter shifts width between canvas and inspector', layout2.inspector === layout1.inspector + 50 && layout2.main === layout1.main - 50, `${JSON.stringify(layout1)} -> ${JSON.stringify(layout2)}`);
  const vThumb = await evaluate(rectExpr('#veloxdev-ts-scrollbar-v .veloxdev-ts-scrollbar-thumb'));
  const scrollBefore = await evaluate(`document.querySelector('#veloxdev-ts-info [data-info="1"]').textContent`);
  await drag(vThumb.x, vThumb.y, vThumb.x, vThumb.y + 30);
  await sleep(500);
  const scrollAfter = await evaluate(`document.querySelector('#veloxdev-ts-info [data-info="1"]').textContent`);
  check('dragging the vertical canvas scrollbar scrolls the surface', scrollAfter !== scrollBefore, `${scrollBefore} -> ${scrollAfter}`);

  // 18. Arrange is one undoable step; a zero-net drag records nothing.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before arrange');
  const rectsByTitle = `(() => [...document.querySelectorAll('.veloxdev-ts-node')].map(n => { const t = n.querySelector('.wf-card-title')?.textContent || ''; const r = n.getBoundingClientRect(); return [t, Math.round(r.left), Math.round(r.top)]; }).sort())()`;
  const arrangeBefore = await evaluate(rectsByTitle);
  const arrangeTarget = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'Fetch API'); const h = n.querySelector('.wf-card-header'); const r = h.getBoundingClientRect(); return { x: r.left + 40, y: r.top + r.height / 2 }; })()`);
  await mouse('mousePressed', arrangeTarget.x, arrangeTarget.y, { button: 'right', buttons: 2 });
  await mouse('mouseReleased', arrangeTarget.x, arrangeTarget.y, { button: 'right', buttons: 0 });
  await waitFor(`!!document.querySelector('.wf-layout-menu')`, 3000, 'node context menu opens for arrange');
  await evaluate(`[...document.querySelectorAll('.wf-layout-menu button')].find(b => b.textContent.includes('自动布局（下游）')).click()`);
  await waitFor(`(document.querySelector('#veloxdev-ts-status-main')?.textContent || '').includes('自动布局完成')`, 10000, 'arrange completes');
  const arrangeAfter = await evaluate(rectsByTitle);
  check('arrange moves nodes from the node menu', JSON.stringify(arrangeAfter) !== JSON.stringify(arrangeBefore), `${JSON.stringify(arrangeBefore)} -> ${JSON.stringify(arrangeAfter)}`);
  await evaluate(`document.querySelector('[data-act="undo"]').click()`);
  await sleep(800);
  const arrangeUndone = await evaluate(rectsByTitle);
  check('one undo restores every node moved by arrange', JSON.stringify(arrangeUndone) === JSON.stringify(arrangeBefore), JSON.stringify(arrangeUndone));
  const zeroDragTarget = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'Fetch API'); const h = n.querySelector('.wf-card-header'); const r = h.getBoundingClientRect(); return { x: r.left + 40, y: r.top + r.height / 2 }; })()`);
  await mouse('mousePressed', zeroDragTarget.x, zeroDragTarget.y);
  await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: zeroDragTarget.x + 50, y: zeroDragTarget.y + 30, button: 'left', buttons: 1 });
  await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: zeroDragTarget.x, y: zeroDragTarget.y, button: 'left', buttons: 1 });
  await mouse('mouseReleased', zeroDragTarget.x, zeroDragTarget.y);
  await sleep(400);
  await evaluate(`document.querySelector('[data-act="undo"]').click()`);
  await sleep(250);
  const zeroDragStatus = await evaluate(`document.querySelector('#veloxdev-ts-status-main')?.textContent || ''`);
  check('zero-net node drag adds no undo step', zeroDragStatus.includes('没有可撤销的操作'), zeroDragStatus);

  // 19. Group-selection channel semantics: click/link retention, double blank click, Escape preset, overflow scroll.
  const selectedCountExpr = `document.querySelectorAll('.veloxdev-ts-node.node-selected').length`;
  const selectAllByMarquee = async () => {
    const sr = await evaluate(rectExpr('#veloxdev-ts-stage'));
    const bounds = await evaluate(`(() => { let r = 0, b = 0; for (const n of document.querySelectorAll('.veloxdev-ts-node')) { const q = n.getBoundingClientRect(); r = Math.max(r, q.right); b = Math.max(b, q.bottom); } return { r, b }; })()`);
    await drag(sr.left + 5, sr.top + 5, Math.min(sr.right - 20, bounds.r + 20), Math.min(sr.bottom - 20, bounds.b + 20), 6, 'left', 1, 1);
    await sleep(450);
  };
  const escapeKey = async () => {
    await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
    await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Escape', code: 'Escape', windowsVirtualKeyCode: 27 });
  };

  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before selection semantics');
  await selectAllByMarquee();
  const groupBeforeLink = await evaluate(selectedCountExpr);
  check('marquee selects a multi-node group for semantics checks', groupBeforeLink >= 2, `selected=${groupBeforeLink}`);
  await evaluate(`document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit')?.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }))`);
  await sleep(200);
  check('selecting a link keeps the node group selection', await evaluate(`${selectedCountExpr} === ${groupBeforeLink} && !!document.querySelector('.veloxdev-ts-link-svg.selected')`));
  const selectedHeader = await evaluate(`(() => { const n = document.querySelector('.veloxdev-ts-node.node-selected'); const h = n.querySelector('.wf-card-header'); const r = h.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
  await mouse('mousePressed', selectedHeader.x, selectedHeader.y);
  await mouse('mouseReleased', selectedHeader.x, selectedHeader.y);
  await sleep(200);
  check('clicking a selected node keeps the group selection', await evaluate(`${selectedCountExpr} === ${groupBeforeLink}`));
  const blankPoint = await evaluate(`(() => { const st = document.querySelector('#veloxdev-ts-stage').getBoundingClientRect(); for (let y = st.bottom - 60; y > st.top + 80; y -= 50) for (let x = st.right - 60; x > st.left + 80; x -= 50) { const el = document.elementFromPoint(x, y); if (el && !el.closest('.veloxdev-ts-node,.veloxdev-ts-slot,button,.veloxdev-ts-minimap,.wf-selection-frame-blocker,.veloxdev-ts-link-hit')) return { x, y }; } return null; })()`);
  if (blankPoint) {
    await mouse('mousePressed', blankPoint.x, blankPoint.y);
    await mouse('mouseReleased', blankPoint.x, blankPoint.y);
    await sleep(200);
    check('single click on blank canvas keeps the group selection', await evaluate(`${selectedCountExpr} === ${groupBeforeLink}`));
    await mouse('mousePressed', blankPoint.x, blankPoint.y, { button: 'right', buttons: 2 });
    await mouse('mouseReleased', blankPoint.x, blankPoint.y, { button: 'right', buttons: 0 });
    await sleep(70);
    await mouse('mousePressed', blankPoint.x, blankPoint.y, { button: 'right', buttons: 2 });
    await mouse('mouseReleased', blankPoint.x, blankPoint.y, { button: 'right', buttons: 0 });
    await waitFor(`${selectedCountExpr} === 0`, 3000, 'right double-click blank clears group selection');
    check('double-click on blank canvas cancels group selection regardless of button', true);
  } else {
    check('single click on blank canvas keeps the group selection', false, 'no blank point');
    check('double-click on blank canvas cancels group selection regardless of button', false, 'no blank point');
  }

  // Escape preset: first cancels the open menu, second clears the group selection through Core.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before escape preset');
  await selectAllByMarquee();
  const groupBeforeEscape = await evaluate(selectedCountExpr);
  const menuTarget = await evaluate(`(() => { const n = document.querySelector('.veloxdev-ts-node.node-selected'); const h = n.querySelector('.wf-card-header'); const r = h.getBoundingClientRect(); return { x: r.left + 40, y: r.top + r.height / 2 }; })()`);
  await mouse('mousePressed', menuTarget.x, menuTarget.y, { button: 'right', buttons: 2 });
  await mouse('mouseReleased', menuTarget.x, menuTarget.y, { button: 'right', buttons: 0 });
  await waitFor(`!!document.querySelector('.wf-layout-menu')`, 3000, 'node context menu before escape');
  await escapeKey();
  await sleep(250);
  check('first Escape closes the active menu but keeps the group selection',
    await evaluate(`!document.querySelector('.wf-layout-menu') && ${selectedCountExpr} === ${groupBeforeEscape}`));
  await escapeKey();
  await waitFor(`${selectedCountExpr} === 0`, 3000, 'second Escape clears group selection');
  check('second Escape clears the group selection through the Core channel', true);

  // Escape during a group drag commits moved positions as one undo step (cancel is not rollback).
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before escape drag');
  await selectAllByMarquee();
  const dragRectsExpr = `(() => [...document.querySelectorAll('.veloxdev-ts-node')].map(n => { const r = n.getBoundingClientRect(); return [n.querySelector('.wf-card-title')?.textContent || '', Math.round(r.left), Math.round(r.top)]; }).sort())()`;
  const cancelBefore = await evaluate(dragRectsExpr);
  const cancelBlocker = await evaluate(rectExpr('.wf-selection-frame-blocker'));
  const cancelStart = { x: cancelBlocker.left + 8, y: cancelBlocker.top + 8 };
  await mouse('mousePressed', cancelStart.x, cancelStart.y);
  for (let i = 1; i <= 4; i++) {
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: cancelStart.x + i * 12, y: cancelStart.y + i * 6, button: 'left', buttons: 1 });
    await sleep(30);
  }
  await escapeKey();
  await sleep(600);
  await mouse('mouseReleased', cancelStart.x + 48, cancelStart.y + 24);
  await sleep(300);
  const cancelAfter = await evaluate(dragRectsExpr);
  const cancelStatus = await evaluate(`document.querySelector('#veloxdev-ts-status-main')?.textContent || ''`);
  check('Escape cancels a group drag without rolling back its movement',
    JSON.stringify(cancelAfter) !== JSON.stringify(cancelBefore) && cancelStatus.includes('已移动选中组'),
    `${JSON.stringify(cancelBefore)} -> ${JSON.stringify(cancelAfter)} / ${cancelStatus}`);
  await evaluate(`document.querySelector('[data-act="undo"]').click()`);
  await sleep(900);
  const cancelUndone = await evaluate(dragRectsExpr);
  check('cancelled group drag is recorded as one atomic undo step',
    JSON.stringify(cancelUndone) === JSON.stringify(cancelBefore), JSON.stringify(cancelUndone));

  // Group drag overflow asks the Core pipeline to expand/scroll so the selection frame stays visible.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before overflow drag');
  await selectAllByMarquee();
  const scrollXExpr = `(() => { const t = document.querySelector('[data-info="1"]')?.textContent || ''; const part = (t.split(')')[1] || '').trim().split(',')[0]; const n = Number(part); return Number.isFinite(n) ? n : -1; })()`;
  const overflowBefore = await evaluate(scrollXExpr);
  const overflowBlocker = await evaluate(rectExpr('.wf-selection-frame-blocker'));
  const overflowStage = await evaluate(rectExpr('#veloxdev-ts-stage'));
  const overflowStart = { x: overflowBlocker.left + 5, y: overflowBlocker.top + 5 };
  const overflowEndX = overflowStage.right - 25;
  await mouse('mousePressed', overflowStart.x, overflowStart.y);
  for (let i = 1; i <= 20; i++) {
    await send('Input.dispatchMouseEvent', {
      type: 'mouseMoved', button: 'left', buttons: 1,
      x: overflowStart.x + ((overflowEndX - overflowStart.x) * i) / 20, y: overflowStart.y,
    });
    await sleep(20);
  }
  const overflowAfterMove = await evaluate(scrollXExpr);
  const overflowAlignment = await evaluate(`(() => {
    const frame = document.querySelector('.wf-selection-frame')?.getBoundingClientRect();
    const nodes = [...document.querySelectorAll('.veloxdev-ts-node.node-selected')].map(n => n.getBoundingClientRect());
    if (!frame || nodes.length === 0) return null;
    const left = Math.min(...nodes.map(r => r.left)), top = Math.min(...nodes.map(r => r.top));
    return { dx: left - frame.left, dy: top - frame.top };
  })()`);
  await sleep(350);
  const overflowWhileHeld = await evaluate(scrollXExpr);
  await mouse('mouseReleased', overflowEndX, overflowStart.y);
  await sleep(180);
  const overflowAfterRelease = await evaluate(scrollXExpr);
  await sleep(250);
  const overflowSettled = await evaluate(scrollXExpr);
  check('group drag past the viewport signals Core overflow and scrolls the surface smoothly',
    Number.isFinite(overflowBefore) && Number.isFinite(overflowAfterMove)
      && overflowAfterMove > overflowBefore + 10 && overflowAfterMove - overflowBefore < 1200,
    `${overflowBefore} -> ${overflowAfterMove}`);
  check('group frame stays aligned with following nodes during overflow scroll',
    !!overflowAlignment && Math.abs(overflowAlignment.dx - 12) < 1.5 && Math.abs(overflowAlignment.dy - 12) < 1.5,
    JSON.stringify(overflowAlignment));
  check('FixedUpdate keeps driving overflow scroll while the pointer holds in the region',
    Number.isFinite(overflowWhileHeld) && overflowWhileHeld > overflowAfterMove + 5,
    `${overflowAfterMove} -> ${overflowWhileHeld}`);
  check('releasing the pointer stops the FixedUpdate overflow driver',
    Number.isFinite(overflowAfterRelease) && Number.isFinite(overflowSettled)
      && Math.abs(overflowSettled - overflowAfterRelease) < 1.5,
    `${overflowAfterRelease} -> ${overflowSettled}`);

  // Pressing an unselected node does not enter group selection; dragging it drives Core overflow.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before node-drag semantics');
  const nodePressTarget = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'Fetch API'); const h = n.querySelector('.wf-card-header').getBoundingClientRect(); return { x: h.left + 40, y: h.top + h.height / 2 }; })()`);
  await mouse('mousePressed', nodePressTarget.x, nodePressTarget.y);
  await sleep(120);
  const selectedOnPress = await evaluate(selectedCountExpr);
  await mouse('mouseReleased', nodePressTarget.x, nodePressTarget.y);
  await sleep(120);
  const selectedAfterClick = await evaluate(selectedCountExpr);
  check('pressing an unselected node does not enter the group selection channel', selectedOnPress === 0 && selectedAfterClick === 0, `${selectedOnPress}/${selectedAfterClick}`);

  const nodeScrollBefore = await evaluate(scrollXExpr);
  const nodeOverflowStage = await evaluate(rectExpr('#veloxdev-ts-stage'));
  const nodeOverflowHandle = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'Fetch API'); const h = n.querySelector('.wf-card-header').getBoundingClientRect(); return { x: h.left + 40, y: h.top + h.height / 2 }; })()`);
  const nodeOverflowEndX = nodeOverflowStage.right - 25;
  await mouse('mousePressed', nodeOverflowHandle.x, nodeOverflowHandle.y);
  for (let i = 1; i <= 20; i++) {
    await send('Input.dispatchMouseEvent', {
      type: 'mouseMoved',
      x: nodeOverflowHandle.x + ((nodeOverflowEndX - nodeOverflowHandle.x) * i) / 20,
      y: nodeOverflowHandle.y, button: 'left', buttons: 1,
    });
    await sleep(20);
  }
  const nodeScrollAfterMove = await evaluate(scrollXExpr);
  await sleep(360);
  const nodeScrollWhileHeld = await evaluate(scrollXExpr);
  await mouse('mouseReleased', nodeOverflowEndX, nodeOverflowHandle.y);
  await sleep(120);
  const nodeScrollAfterRelease = await evaluate(scrollXExpr);
  await sleep(360);
  const nodeScrollSettled = await evaluate(scrollXExpr);
  check('node drag past the viewport drives Core overflow and keeps scrolling while held',
    Number.isFinite(nodeScrollBefore) && Number.isFinite(nodeScrollAfterMove) && Number.isFinite(nodeScrollWhileHeld)
      && nodeScrollAfterMove > nodeScrollBefore + 10 && nodeScrollWhileHeld > nodeScrollAfterMove + 5,
    `${nodeScrollBefore} -> ${nodeScrollAfterMove} -> ${nodeScrollWhileHeld}`);
  check('releasing the dragged node stops the overflow driver',
    Number.isFinite(nodeScrollAfterRelease) && Number.isFinite(nodeScrollSettled)
      && Math.abs(nodeScrollSettled - nodeScrollAfterRelease) < 1.5,
    `${nodeScrollAfterRelease} -> ${nodeScrollSettled}`);

  // 14b. Double-clicking the frame body clears the group selection.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before frame double-click');
  {
    const sr = await evaluate(rectExpr('#veloxdev-ts-stage'));
    const jsonCard = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'JSON'); const r = n.getBoundingClientRect(); return { right: r.right, bottom: r.bottom }; })()`);
    await drag(sr.left + 5, sr.top + 5, jsonCard.right + 20, jsonCard.bottom + 20, 6, 'left', 1, 1);
    await sleep(450);
    const frameRect = await evaluate(rectExpr('.wf-selection-frame'));
    const point = frameRect ? { x: frameRect.left + 5, y: frameRect.top + 5 } : null;
    if (point) {
      await mouse('mousePressed', point.x, point.y);
      await sleep(35);
      await mouse('mouseReleased', point.x, point.y);
      await sleep(65);
      await mouse('mousePressed', point.x, point.y);
      await sleep(35);
      await mouse('mouseReleased', point.x, point.y);
    }
    await sleep(450);
    const cleared = await evaluate(`document.querySelectorAll('.veloxdev-ts-node.node-selected').length === 0 && getComputedStyle(document.querySelector('.wf-selection-frame')).display === 'none'`);
    check('double-clicking the frame body clears the group selection', !!point && cleared);
  }

  // 15. Selected-node slot drag into an unselected node's slot.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before selected slot drag');
  await clickSelector('[data-etab="nodes"]');
  await evaluate(`(() => { const row = [...document.querySelectorAll('#veloxdev-ts-elements .wf-element-row')].find(r => r.querySelector('.wf-element-label')?.textContent === 'Timer'); row?.click(); return !!row; })()`);
  await sleep(250);
  const selectedSlotSource = await evaluate(`(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Timer'); const id = card?.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot.output')].find(x => x.dataset.veloxdevNodeId === id); if (!s) return null; const r = s.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
  const unselectedSlotTarget = await evaluate(`(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Clipboard'); const id = card?.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot.input')].find(x => x.dataset.veloxdevNodeId === id); if (!s) return null; const r = s.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
  const selectedDragLinksBefore = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  if (selectedSlotSource && unselectedSlotTarget) {
    await drag(selectedSlotSource.x, selectedSlotSource.y, unselectedSlotTarget.x, unselectedSlotTarget.y, 8);
    await sleep(700);
  }
  const selectedDragLinksAfter = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  check('slot drag from a selected node connects to an unselected node slot',
    !!selectedSlotSource && !!unselectedSlotTarget && selectedDragLinksAfter === selectedDragLinksBefore + 1,
    `${selectedDragLinksBefore} -> ${selectedDragLinksAfter}`);

  // 16. Deleting a link while a group is selected removes only the link.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before group link delete');
  {
    const sr = await evaluate(rectExpr('#veloxdev-ts-stage'));
    const jsonCard = await evaluate(`(() => { const n = [...document.querySelectorAll('.veloxdev-ts-node')].find(x => x.querySelector('.wf-card-title')?.textContent === 'JSON'); const r = n.getBoundingClientRect(); return { right: r.right, bottom: r.bottom }; })()`);
    await drag(sr.left + 5, sr.top + 5, jsonCard.right + 20, jsonCard.bottom + 20, 6, 'left', 1, 1);
    await sleep(450);
    const groupBefore = await evaluate(`document.querySelectorAll('.veloxdev-ts-node.node-selected').length`);
    const linkCountBefore = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
    await clickSelector('[data-etab="links"]');
    const selectedLinkRow = await evaluate(`(() => { const row = document.querySelector('#veloxdev-ts-elements .wf-element-row'); row?.click(); return !!row; })()`);
    await sleep(200);
    const linkSelected = await evaluate(`!!document.querySelector('.veloxdev-ts-link-svg.selected')`);
    await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
    await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
    await sleep(700);
    const nodesAfter = await evaluate(`document.querySelectorAll('.veloxdev-ts-node').length`);
    const linksAfter = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
    const groupAfter = await evaluate(`document.querySelectorAll('.veloxdev-ts-node.node-selected').length`);
    check('Delete with a selected link removes only the link and keeps the group selection',
      selectedLinkRow && linkSelected && groupBefore >= 2 && nodesAfter === 6 && linksAfter === linkCountBefore - 1 && groupAfter === groupBefore,
      `nodes=${nodesAfter} links=${linkCountBefore}->${linksAfter} group=${groupBefore}->${groupAfter}`);
    await clickSelector('[data-etab="nodes"]');
  }
}


async function runTrimmedTests() {
  const titles = await evaluate(`[...document.querySelectorAll('.veloxdev-ts-node .veloxdev-wf-node-header')].map(e => e.textContent.trim())`);
  check('trimmed demo renders four quadrant template nodes',
    titles.length === 4 && titles[0].startsWith('Lower-right') && titles[1].startsWith('Lower-left')
      && titles[2].startsWith('Upper-left') && titles[3].startsWith('Upper-right'),
    JSON.stringify(titles));
  const slots = await evaluate(`({ inputs: document.querySelectorAll('.veloxdev-ts-slot.input').length, outputs: document.querySelectorAll('.veloxdev-ts-slot.output').length })`);
  check('trimmed demo renders node slots from sample channels', slots.inputs === 4 && slots.outputs === 8, JSON.stringify(slots));

  const dragHeader = await evaluate(`(() => { const card = document.querySelector('.veloxdev-ts-node'); const h = card.querySelector('.veloxdev-wf-node-header'); const r = h.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
  const before = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(dragHeader.x, dragHeader.y, dragHeader.x + 70, dragHeader.y + 25);
  await sleep(600);
  const after = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('trimmed node drag moves node', Math.abs(after.left - before.left) > 25 || Math.abs(after.top - before.top) > 15,
    `${before.left},${before.top} -> ${after.left},${after.top}`);

  const linkCountBefore = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  const endpoints = await evaluate(`(() => {
    const cards = [...document.querySelectorAll('.veloxdev-ts-node')];
    const nodeId = prefix => cards.find(n => n.querySelector('.veloxdev-wf-node-header')?.textContent.trim().startsWith(prefix))?.dataset.veloxdevNodeId;
    const center = el => { const r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; };
    const sourceNode = nodeId('Lower-right');
    const targetNode = nodeId('Upper-left');
    const source = [...document.querySelectorAll('.veloxdev-ts-slot.output')].find(s => s.dataset.veloxdevNodeId === sourceNode);
    const target = [...document.querySelectorAll('.veloxdev-ts-slot.input')].find(s => s.dataset.veloxdevNodeId === targetNode);
    return source && target ? { source: center(source), target: center(target) } : null;
  })()`);
  check('trimmed demo exposes output/input slot endpoints', !!endpoints, JSON.stringify(endpoints));
  if (endpoints) {
    await drag(endpoints.source.x, endpoints.source.y, endpoints.target.x, endpoints.target.y, 8);
    await waitFor(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length === ${linkCountBefore + 1}`, 5000, 'trimmed slot drag creates link');
    const created = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length > 0 && [...document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit')].every(p => (p.getAttribute('d') || '').startsWith('M'))`);
    check('trimmed slot drag creates link', created, `${linkCountBefore} -> ${linkCountBefore + 1}`);
    const linkRect = await evaluate(`(() => { const el = document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit'); const r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
    await evaluate(`document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: ${linkRect.x}, clientY: ${linkRect.y} }))`);
    await waitFor(`!!document.querySelector('.veloxdev-ts-context-menu')`, 3000, 'trimmed link context menu');
    await evaluate(`document.querySelector('.veloxdev-ts-context-menu button').click()`);
    await waitFor(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length === ${linkCountBefore}`, 5000, 'trimmed link deleted');
    check('trimmed link context menu deletes link', true, `${linkCountBefore + 1} -> ${linkCountBefore}`);
  } else {
    check('trimmed slot drag creates link', false, 'missing source/target slots');
    check('trimmed link context menu deletes link', false, 'missing source/target slots');
  }

  const zoomBefore = await evaluate(`document.querySelector('[data-info="3"]')?.textContent || ''`);
  const stageRect = await evaluate(`(() => { const r = document.querySelector('.veloxdev-ts-stage').getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
  await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: -120, modifiers: 2 });
  await sleep(500);
  const zoomAfter = await evaluate(`document.querySelector('[data-info="3"]')?.textContent || ''`);
  check('trimmed Ctrl+wheel zooms', zoomBefore.includes('100%') && zoomAfter !== zoomBefore, `${zoomBefore} -> ${zoomAfter}`);
}

try {
  await waitForDebugger();
  const target = await (await fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' })).json();
  await connect(target.webSocketDebuggerUrl);
  await send('Runtime.enable');
  await send('Page.enable');
  await send('Page.navigate', { url: baseUrl });
  await waitReady();
  if (mode === 'trimmed') await runTrimmedTests();
  else await runFullTests();
  check('no uncaught browser errors', consoleErrors.length === 0, consoleErrors.slice(0, 3).join(' | '));
} catch (err) {
  check('test harness', false, err instanceof Error ? err.stack || err.message : String(err));
} finally {
  try { ws?.close(); } catch { }
  try { chrome.kill(); } catch { }
  await sleep(300);
  try { rmSync(profile, { recursive: true, force: true }); } catch { }
}
const failed = results.filter(r => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed (${mode})`);
process.exit(failed.length ? 1 : 0);
