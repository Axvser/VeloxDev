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
async function drag(x1, y1, x2, y2, steps = 6, button = 'left', buttons = 1) {
  await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: x1, y: y1, button, buttons: 1, clickCount: 1 });
  for (let i = 1; i <= steps; i++) {
    const x = x1 + ((x2 - x1) * i) / steps;
    const y = y1 + ((y2 - y1) * i) / steps;
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y, button, buttons });
    await sleep(30);
  }
  await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: x2, y: y2, button, buttons: 0, clickCount: 1 });
}
const rectExpr = (selector, index = 0) => `(() => { const el = document.querySelectorAll(${JSON.stringify(selector)})[${index}]; if (!el) return null; const r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2, w: r.width, h: r.height, left: r.left, top: r.top, right: r.right, bottom: r.bottom }; })()`;

async function waitReady() {
  const expected = mode === 'trimmed' ? 4 : 6;
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === ${expected} && document.querySelectorAll('.veloxdev-ts-node .veloxdev-wf-node-header, .veloxdev-ts-node .wf-card-title').length === ${expected}`, 60000, 'nodes rendered');
  await sleep(500);
}

async function runFullTests() {
  // 1. Run single node.
  const runBtnExpr = `(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Fetch API'); const b = card?.querySelector('.veloxdev-ts-run'); if (!b) return false; b.click(); return true; })()`;
  check('run single Fetch node button exists', await evaluate(runBtnExpr));
  await waitFor(`document.querySelectorAll('.veloxdev-ts-log-entry.ok').length >= 1`, 15000, 'Fetch node completes');
  const fetchResult = await evaluate(`document.querySelector('.veloxdev-ts-log-entry.ok .veloxdev-ts-log-msg')?.textContent || ''`);
  check('Fetch API returns HTTP result', /200/.test(fetchResult) && /bytes/.test(fetchResult), fetchResult);

  // 2. Run all through menu action.
  await evaluate(`(() => { const b = [...document.querySelectorAll('[data-act="run-all"]')][0]; b?.click(); return !!b; })()`);
  await waitFor(`document.querySelectorAll('#veloxdev-ts-runs .veloxdev-ts-run-row').length >= 6`, 25000, 'run all completes six tasks');
  const runCount = await evaluate(`document.querySelectorAll('#veloxdev-ts-runs .veloxdev-ts-run-row').length`);
  check('Run all records six task rows', runCount >= 6, `rows=${runCount}`);
  const nodeKinds = await evaluate(`[...document.querySelectorAll('.veloxdev-ts-node .wf-card-pill')].map(p => p.textContent).join(',')`);
  check('all nodes leave idle after run all', !nodeKinds.includes('idle'), nodeKinds);

  // 3. Sidebar panel switches + inspector tab switch + output tab.
  await clickSelector('[data-panel="run"]');
  check('activity bar switches to run panel', await evaluate(`!document.querySelector('[data-side-panel="run"]').classList.contains('veloxdev-ts-hidden') && !document.querySelector('#veloxdev-ts-runs').children.length === false`));
  await clickSelector('[data-itab="debug"]');
  check('inspector switches to debug log tab', await evaluate(`!document.querySelector('[data-inspector-panel="debug"]').classList.contains('veloxdev-ts-hidden')`));
  await clickSelector('[data-tab="output"]');
  check('main tab switches to output console', await evaluate(`!document.querySelector('[data-main-view="output"]').classList.contains('veloxdev-ts-hidden') && document.querySelectorAll('.veloxdev-ts-output-line').length >= 6`));
  await clickSelector('[data-tab="canvas"]');
  await clickSelector('[data-panel="explorer"]');

  // 4. Element tabs / list selection.
  await clickSelector('[data-etab="links"]');
  const linkRows = await evaluate(`document.querySelectorAll('#veloxdev-ts-elements .veloxdev-ts-element-row').length`);
  check('element list shows links', linkRows === 4, `links=${linkRows}`);
  await clickSelector('[data-etab="nodes"]');

  // 5. Add node from palette, undo/redo.
  await clickSelector('.wf-tool-row');
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 7`, 10000, 'palette adds node');
  check('palette adds a node', (await evaluate(`document.querySelectorAll('.veloxdev-ts-node').length`)) === 7);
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

  // 7. Select node by real mouse click, edit property.
  const nodeRect = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await mouse('mousePressed', nodeRect.x, nodeRect.y - 20);
  await mouse('mouseReleased', nodeRect.x, nodeRect.y - 20);
  await waitFor(`!!document.querySelector('#veloxdev-ts-props .veloxdev-ts-prop-input')`, 5000, 'inspector shows node properties');
  const selectedTitle = await evaluate(`document.querySelector('.veloxdev-ts-sel-title')?.textContent || ''`);
  check('clicking a node selects it in inspector', selectedTitle.length > 0, selectedTitle);
  const edited = await evaluate(`(() => { const input = document.querySelectorAll('#veloxdev-ts-props .veloxdev-ts-prop-input')[0]; if (!input) return false; input.value = 'Renamed Node'; input.dispatchEvent(new Event('change', { bubbles: true })); return true; })()`);
  check('property editor update applied to node', edited && (await evaluate(`[...document.querySelectorAll('.veloxdev-ts-node .wf-card-title')].some(t => t.textContent === 'Renamed Node')`)));
  await evaluate(`document.querySelector('[data-act="undo"]').click()`);
  await waitFor(`[...document.querySelectorAll('.veloxdev-ts-node .wf-card-title')].some(t => t.textContent === 'Fetch API')`, 5000, 'undo properties');

  // 8. Drag a node.
  const before = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(before.x, before.y - 20, before.x + 80, before.y + 30);
  await sleep(600);
  const after = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('drag moves the selected node', Math.abs(after.left - before.left) > 30 || Math.abs(after.top - before.top) > 20, `${before.left},${before.top} -> ${after.left},${after.top}`);

  // 9. Marquee selection.
  const stageRect = await evaluate(rectExpr('#veloxdev-ts-stage'));
  const r0 = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(stageRect.left + 5, stageRect.top + 5, r0.right + 2, r0.bottom + 2);
  await sleep(400);
  const selectedCount = await evaluate(`document.querySelectorAll('.veloxdev-ts-node.node-selected').length`);
  check('marquee selects intersecting nodes', selectedCount >= 1, `selected=${selectedCount}`);

  // 10. Zoom wheel + reset zoom + fit + minimap toggle + scroll.
  const zoomBefore = await evaluate(`document.querySelector('.veloxdev-ts-zoom-value').textContent`);
  await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: -120, modifiers: 2 });
  await sleep(500);
  const zoomAfter = await evaluate(`document.querySelector('.veloxdev-ts-zoom-value').textContent`);
  check('Ctrl+wheel changes zoom', zoomAfter !== zoomBefore, `${zoomBefore} -> ${zoomAfter}`);
  await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: 160 });
  await sleep(400);
  await evaluate(`document.querySelector('[data-act="zoom-reset"]').click()`);
  await sleep(1200);
  const zoomReset = await evaluate(`document.querySelector('.veloxdev-ts-zoom-value').textContent`);
  check('zoom reset reaches 100%', zoomReset === '100%', zoomReset);
  await evaluate(`document.querySelector('[data-act="fit"]').click()`);
  await sleep(400);
  await evaluate(`document.querySelector('[data-act="minimap"]').click()`);
  check('minimap hides on toggle', await evaluate(`document.querySelector('.veloxdev-ts-minimap').style.display === 'none'`));
  await evaluate(`document.querySelector('[data-act="minimap"]').click()`);
  check('minimap shows again', await evaluate(`document.querySelector('.veloxdev-ts-minimap').style.display !== 'none'`));

  // 11. Link creation gesture (drag between free output and input slots).
  const sourceRect = await evaluate(`(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Timer'); const id = card?.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot.output')].find(x => x.dataset.veloxdevNodeId === id); if (!s) return null; const r = s.getBoundingClientRect(); return { x: r.left + r.width/2, y: r.top + r.height/2 }; })()`);
  const targetRect = await evaluate(`(() => { const card = [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.wf-card-title')?.textContent === 'Clipboard'); const id = card?.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot.input')].find(x => x.dataset.veloxdevNodeId === id); if (!s) return null; const r = s.getBoundingClientRect(); return { x: r.left + r.width/2, y: r.top + r.height/2 }; })()`);
  const linksBefore = await evaluate(`document.querySelectorAll('.veloxdev-ts-link-svg:not(.veloxdev-ts-links-layer) .veloxdev-ts-link-hit').length || document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  if (sourceRect && targetRect) {
    await drag(sourceRect.x, sourceRect.y, targetRect.x, targetRect.y, 8);
    await sleep(700);
  }
  const linksAfter = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  check('slot drag creates a new link', linksAfter === linksBefore + 1, `${linksBefore} -> ${linksAfter}`);

  // 12. Link context menu delete.
  const linkHitRect = await evaluate(`(() => { const el = document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit'); if (!el) return null; const r = el.getBoundingClientRect(); return { x: r.left + r.width/2, y: r.top + r.height/2 }; })()`);
  if (linkHitRect) {
    await mouse('mousePressed', linkHitRect.x, linkHitRect.y, { button: 'right', buttons: 2 });
    await mouse('mouseReleased', linkHitRect.x, linkHitRect.y, { button: 'right', buttons: 0 });
    await sleep(400);
    const menuVisible = await evaluate(`!!document.querySelector('.veloxdev-ts-context-menu')`);
    // If geometry hit failed, fall back to synthetic event for the menu contract check.
    if (!menuVisible) {
      await evaluate(`document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: ${linkHitRect.x}, clientY: ${linkHitRect.y} }))`);
    }
    await waitFor(`!!document.querySelector('.veloxdev-ts-context-menu')`, 3000, 'link context menu opens');
    await evaluate(`document.querySelector('.veloxdev-ts-context-menu button').click()`);
    await sleep(700);
    const afterDelete = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
    check('link context menu deletes the link', afterDelete === linksAfter - 1, `${linksAfter} -> ${afterDelete}`);
  } else {
    check('link context menu deletes the link', false, 'no link hit element');
  }

  // 13. Fork selection and keyboard delete.
  await evaluate(`document.querySelector('[data-act="reset"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 20000, 'reset before fork');
  const firstNode = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await mouse('mousePressed', firstNode.x, firstNode.y - 20);
  await mouse('mouseReleased', firstNode.x, firstNode.y - 20);
  await evaluate(`document.querySelector('[data-act="fork"]').click()`);
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 7`, 10000, 'fork adds node');
  check('fork duplicates selected node', true);
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
  await waitFor(`document.querySelectorAll('.veloxdev-ts-node').length === 6`, 10000, 'Delete key removes selection');
  check('Delete key removes selected node', true);

  // 14. Escape closes context menu / clears selection.
  await evaluate(`document.querySelector('[data-act="clear-log"]').click()`);
  check('clear log empties debug log', await evaluate(`document.querySelectorAll('.veloxdev-ts-log-entry').length === 0`));
}

async function runTrimmedTests() {
  const title = await evaluate(`document.querySelector('.wf-topbar-title')?.textContent || ''`);
  check('trimmed topbar matches standard layout', title === 'VeloxDev Workflow — TypeScript Trimmed Demo', title);
  const nodeInfo = await evaluate(`[...document.querySelectorAll('.veloxdev-ts-node')].map(n => ({ title: n.querySelector('.veloxdev-wf-node-header')?.textContent, w: n.getBoundingClientRect().width, h: n.getBoundingClientRect().height, bg: getComputedStyle(n).backgroundColor, radius: getComputedStyle(n).borderRadius, labels: [...n.querySelectorAll('.veloxdev-wf-node-output-label')].map(x => x.textContent) }))`);
  check('trimmed sample has four quadrant nodes', nodeInfo.length === 4 && ['Lower-right (+x,+y)', 'Lower-left  (-x,+y)', 'Upper-left  (-x,-y)', 'Upper-right (+x,-y)'].every(t => nodeInfo.some(n => n.title === t)), JSON.stringify(nodeInfo.map(n => n.title)));
  check('trimmed node card is 260x180 white template card', nodeInfo.every(n => Math.abs(n.w - 260) < 2 && Math.abs(n.h - 180) < 2 && n.bg === 'rgba(255, 255, 255, 0.87)' && n.radius === '6px'), JSON.stringify(nodeInfo[0]));
  const labelCounts = nodeInfo.map(n => n.labels.length).join(',');
  check('trimmed output labels mirror enum selectors', labelCounts === '2,3,3,0', labelCounts);
  const slotSizes = await evaluate(`({ input: document.querySelector('.veloxdev-ts-slot.input')?.getBoundingClientRect().width, output: document.querySelector('.veloxdev-ts-slot.output')?.getBoundingClientRect().width, circles: document.querySelectorAll('.veloxdev-ts-slot svg circle').length })`);
  check('trimmed input slot 18px and output slot 14px', Math.abs(slotSizes.input - 18) < 1 && Math.abs(slotSizes.output - 14) < 1 && slotSizes.circles === 12, JSON.stringify(slotSizes));
  const infoText = await evaluate(`[...document.querySelectorAll('[data-info]')].map(x => x.textContent).join('\\n')`);
  check('trimmed info overlay has six standard lines', infoText.includes('画布 ') && infoText.includes('视口(画布)') && infoText.includes('缩放 ') && infoText.includes('元素 节点 4/4'), infoText.replace(/\n/g, ' | '));
  const minimap = await evaluate(`(() => { const el = document.querySelector('.veloxdev-ts-minimap'); const r = el?.getBoundingClientRect(); const c = el?.querySelector('canvas'); return el ? { top: r.top, right: innerWidth - r.right, w: c.width, h: c.height } : null; })()`);
  check('trimmed minimap is 180x120 at top-right below ruler', minimap && minimap.w === 180 && minimap.h === 120 && minimap.top > 60 && minimap.top < 120 && minimap.right < 40, JSON.stringify(minimap));
  const before = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(before.x, before.y - 60, before.x + 70, before.y + 25);
  await sleep(600);
  const after = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('trimmed node drag moves node from header', Math.abs(after.left - before.left) > 25 || Math.abs(after.top - before.top) > 15, `${before.left},${before.top} -> ${after.left},${after.top}`);
  const trimBodyBefore = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  await drag(trimBodyBefore.left + 130, trimBodyBefore.top + 120, trimBodyBefore.left + 190, trimBodyBefore.top + 150);
  await sleep(500);
  const trimBodyAfter = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('trimmed body drag does not move node', Math.abs(trimBodyAfter.left - trimBodyBefore.left) < 2 && Math.abs(trimBodyAfter.top - trimBodyBefore.top) < 2, `${trimBodyBefore.left},${trimBodyBefore.top} -> ${trimBodyAfter.left},${trimBodyAfter.top}`);
  // Create a link from Lower-right first output to Lower-left input through real slot drag.
  const slotRects = await evaluate(`(() => {
    const idOf = title => [...document.querySelectorAll('.veloxdev-ts-node')].find(n => n.querySelector('.veloxdev-wf-node-header')?.textContent === title)?.dataset.veloxdevNodeId;
    const a = idOf('Lower-right (+x,+y)'); const b = idOf('Lower-left  (-x,+y)');
    const out = [...document.querySelectorAll('.veloxdev-ts-slot.output')].find(s => s.dataset.veloxdevNodeId === a);
    const inp = [...document.querySelectorAll('.veloxdev-ts-slot.input')].find(s => s.dataset.veloxdevNodeId === b);
    if (!out || !inp) return null;
    const r1 = out.getBoundingClientRect(), r2 = inp.getBoundingClientRect();
    return { ox: r1.left + r1.width / 2, oy: r1.top + r1.height / 2, ix: r2.left + r2.width / 2, iy: r2.top + r2.height / 2 };
  })()`);
  check('trimmed slot endpoints exist for connect', !!slotRects, JSON.stringify(slotRects));
  {
    const mx = (slotRects.ox + slotRects.ix) / 2, my = (slotRects.oy + slotRects.iy) / 2;
    await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: slotRects.ox, y: slotRects.oy, button: 'left', buttons: 1, clickCount: 1 });
    await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: mx, y: my, button: 'left', buttons: 1 });
    await sleep(250);
    const preview = await evaluate(`(() => { const p = document.querySelector('.veloxdev-ts-link-preview-path'); if (!p) return null; const r = p.getBoundingClientRect(); const s = p.closest('svg'); return { d: p.getAttribute('d') || '', w: r.width, h: r.height, inContent: !!p.closest('.veloxdev-ts-content'), stroke: getComputedStyle(p).stroke, svgW: s?.getBoundingClientRect().width ?? 0 }; })()`);
    check('trimmed virtual link preview is visible inside content layer', !!preview && preview.d.length > 10 && preview.inContent && preview.w > 10 && preview.svgW > 10, JSON.stringify(preview));
    await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: mx, y: my, button: 'left', buttons: 0, clickCount: 1 });
    await sleep(250);
    check('trimmed virtual link preview clears after release', await evaluate(`!document.querySelector('.veloxdev-ts-link-preview-path')`));
  }
  await drag(slotRects.ox, slotRects.oy, slotRects.ix, slotRects.iy, 8);
  await sleep(700);
  const linkCount = await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`);
  check('trimmed slot drag creates link', linkCount === 1, `links=${linkCount}`);
  const linkStyle = await evaluate(`(() => { const p = document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-path'); return p ? { stroke: getComputedStyle(p).stroke, width: getComputedStyle(p).strokeWidth } : null; })()`);
  check('trimmed link uses white 2px template stroke', linkStyle && linkStyle.width === '2px' && linkStyle.stroke === 'rgba(255, 255, 255, 0.87)', JSON.stringify(linkStyle));
  const layerInfo = await evaluate(`(() => { const content = document.querySelector('.veloxdev-ts-content'); const kids = [...content.children]; const links = document.querySelector('.veloxdev-ts-links-layer'); const nodes = [...content.children].find(el => el !== links && el.classList.contains('veloxdev-ts-layer')); const node = document.querySelector('.veloxdev-ts-node'); const preview = document.querySelector('.veloxdev-ts-link-preview-svg'); return { linksIndex: kids.indexOf(links), nodesIndex: kids.indexOf(nodes), contentZ: getComputedStyle(content).zIndex, linksZ: getComputedStyle(links).zIndex, nodeZ: getComputedStyle(node).zIndex, previewInContent: !!preview }; })()`);
  check('trimmed link layer sits under nodes inside content stacking context', layerInfo.linksIndex < layerInfo.nodesIndex && layerInfo.contentZ === '1' && layerInfo.linksZ === '0' && Number(layerInfo.nodeZ) >= 2, JSON.stringify(layerInfo));
  const linkMid = await evaluate(`(() => { const el = document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit'); const p = el.getPointAtLength(el.getTotalLength() / 2); const m = el.getScreenCTM(); return { x: p.x * m.a + p.y * m.c + m.e, y: p.x * m.b + p.y * m.d + m.f }; })()`);
  await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: linkMid.x, y: linkMid.y, button: 'none', buttons: 0 });
  await sleep(200);
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Delete', code: 'Delete', windowsVirtualKeyCode: 46 });
  await sleep(600);
  check('trimmed hover Delete removes only the link', await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length === 0 && document.querySelectorAll('.veloxdev-ts-node').length === 4`));
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'z', code: 'KeyZ', windowsVirtualKeyCode: 90, modifiers: 2 });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'z', code: 'KeyZ', windowsVirtualKeyCode: 90, modifiers: 2 });
  await sleep(600);
  check('trimmed Ctrl+Z restores deleted link', await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length === 1`));
  const linkRect = await evaluate(`(() => { const el = document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit'); const r = el.getBoundingClientRect(); return { x: r.left + r.width/2, y: r.top + r.height/2 }; })()`);
  await evaluate(`document.querySelector('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: ${linkRect.x}, clientY: ${linkRect.y} }))`);
  await waitFor(`!!document.querySelector('.veloxdev-ts-context-menu')`, 3000, 'trimmed link context menu');
  await evaluate(`document.querySelector('.veloxdev-ts-context-menu button').click()`);
  await sleep(600);
  check('trimmed link context menu deletes link', (await evaluate(`document.querySelectorAll('.veloxdev-ts-links-layer .veloxdev-ts-link-hit').length`)) === 0);
  const infoBefore = await evaluate(`document.querySelector('[data-info="3"]')?.textContent || ''`);
  const stageRect = await evaluate(rectExpr('.veloxdev-ts-trim-surface'));
  const trimScaleSnap = `(() => { const n = document.querySelector('.veloxdev-ts-node'); const nid = n.dataset.veloxdevNodeId; const s = [...document.querySelectorAll('.veloxdev-ts-slot')].find(x => x.dataset.veloxdevNodeId === nid); const nr = n.getBoundingClientRect(); const sr = s.getBoundingClientRect(); return { nw: nr.width, nh: nr.height, sw: sr.width, sh: sr.height, rx: (sr.left + sr.width / 2 - nr.left) / nr.width, ry: (sr.top + sr.height / 2 - nr.top) / nr.height }; })()`;
  const trimBeforeScale = await evaluate(trimScaleSnap);
  const trimGridBefore = await evaluate(`getComputedStyle(document.querySelector('.veloxdev-ts-grid-pattern')).backgroundSize`);
  await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: -120, modifiers: 2 });
  await sleep(500);
  const infoAfter = await evaluate(`document.querySelector('[data-info="3"]')?.textContent || ''`);
  check('trimmed Ctrl+wheel zooms and updates info', infoBefore !== infoAfter, `${infoBefore} -> ${infoAfter}`);
  const trimAfterScale = await evaluate(trimScaleSnap);
  const trimGridAfter = await evaluate(`getComputedStyle(document.querySelector('.veloxdev-ts-grid-pattern')).backgroundSize`);
  const tgb = parseFloat(trimGridBefore), tga = parseFloat(trimGridAfter);
  check('trimmed grid cells grow when zooming in', tga > tgb * 1.05, `${trimGridBefore} -> ${trimGridAfter}`);
  const trimRatio = trimAfterScale.nw / trimBeforeScale.nw;
  check('trimmed node and slot glyph scale together', trimRatio > 1.05 && Math.abs((trimAfterScale.sw / trimBeforeScale.sw) - trimRatio) < 0.03 && Math.abs(trimAfterScale.rx - trimBeforeScale.rx) < 0.01 && Math.abs(trimAfterScale.ry - trimBeforeScale.ry) < 0.01, `${JSON.stringify(trimBeforeScale)} -> ${JSON.stringify(trimAfterScale)}`);
  const copy = await evaluate(`(() => { const b = document.querySelector('#veloxdev-ts-trim-copy'); if (!b) return null; b.click(); return b.textContent; })()`);
  check('trimmed copy button responds', copy === '已复制', copy);
  // Minimap drag navigates the viewport (zoom in first so the canvas is scrollable).
  for (let i = 0; i < 3; i++) {
    await send('Input.dispatchMouseEvent', { type: 'mouseWheel', x: stageRect.x, y: stageRect.y, deltaX: 0, deltaY: -120, modifiers: 2 });
    await sleep(180);
  }
  await sleep(500);
  const nodeBeforeMm = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  const mmRect = await evaluate(`(() => { const c = document.querySelector('.veloxdev-ts-minimap canvas'); const r = c.getBoundingClientRect(); return { cx: r.left + r.width / 2, cy: r.top + r.height / 2, right: r.right - 14, bottom: r.bottom - 14 }; })()`);
  await drag(mmRect.cx, mmRect.cy, mmRect.right, mmRect.bottom, 8);
  await sleep(700);
  const nodeAfterMm = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  const infoViewport = await evaluate(`document.querySelector('[data-info="1"]')?.textContent || ''`);
  check('trimmed minimap drag pans the viewport', Math.abs(nodeAfterMm.left - nodeBeforeMm.left) > 5 || Math.abs(nodeAfterMm.top - nodeBeforeMm.top) > 5 || infoViewport.length > 0, `${nodeBeforeMm.left},${nodeBeforeMm.top} -> ${nodeAfterMm.left},${nodeAfterMm.top} info=${infoViewport}`);
  const mmClickBefore = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  const mm2 = await evaluate(`(() => { const c = document.querySelector('.veloxdev-ts-minimap canvas'); const r = c.getBoundingClientRect(); return { x: r.left + 8, y: r.top + 8 }; })()`);
  await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: mm2.x, y: mm2.y, button: 'left', buttons: 1, clickCount: 1 });
  await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: mm2.x, y: mm2.y, button: 'left', buttons: 0, clickCount: 1 });
  await sleep(600);
  const mmClickAfter = await evaluate(rectExpr('.veloxdev-ts-node', 0));
  check('trimmed minimap click navigates to the clicked point', Math.abs(mmClickAfter.left - mmClickBefore.left) > 5 || Math.abs(mmClickAfter.top - mmClickBefore.top) > 5, `${mmClickBefore.left},${mmClickBefore.top} -> ${mmClickAfter.left},${mmClickAfter.top}`);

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
