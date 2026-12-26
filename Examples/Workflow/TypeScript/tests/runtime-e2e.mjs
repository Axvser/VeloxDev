// Real-browser TS runtime test for Core.WebAssembly workflow commands.
// Usage: node tests/runtime-e2e.mjs [baseUrl]
import { spawn } from 'node:child_process';
import { mkdtempSync, rmSync, existsSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const baseUrl = process.argv[2] || 'http://127.0.0.1:5173';
const chromeCandidates = [
  process.env.CHROME_PATH,
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
].filter(Boolean);
const chromePath = chromeCandidates.find(p => existsSync(p));
if (!chromePath) throw new Error('No Chrome/Edge binary found; set CHROME_PATH.');
const profile = mkdtempSync(join(tmpdir(), 'velox-ts-runtime-'));
const port = 9700 + Math.floor(Math.random() * 400);
const chrome = spawn(chromePath, [
  '--headless=new', '--disable-gpu', '--no-sandbox', '--disable-dev-shm-usage',
  '--window-size=1400,900', `--remote-debugging-port=${port}`, `--user-data-dir=${profile}`, 'about:blank',
], { stdio: 'ignore' });
const sleep = ms => new Promise(r => setTimeout(r, ms));
let ws; let nextId = 1; const pending = new Map(); const consoleErrors = [];
async function waitForDebugger() {
  for (let i = 0; i < 100; i++) {
    try { const res = await fetch(`http://127.0.0.1:${port}/json/version`); if (res.ok) return; } catch { }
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
    ws.addEventListener('error', () => reject(new Error('CDP websocket error')));
    ws.addEventListener('message', ev => {
      const msg = JSON.parse(String(ev.data));
      if (msg.id && pending.has(msg.id)) {
        const p = pending.get(msg.id); pending.delete(msg.id);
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
let failed = 0;
try {
  await waitForDebugger();
  const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  const page = targets.find(t => t.type === 'page') ?? targets[0];
  await connect(page.webSocketDebuggerUrl);
  await send('Runtime.enable');
  await send('Page.enable');
  await send('Page.navigate', { url: `${baseUrl}/tests/runtime-test.html` });
  let result = null;
  const deadline = Date.now() + 60000;
  while (Date.now() < deadline) {
    result = await evaluate('window.__runtimeTestResult || null');
    if (result?.done) break;
    await sleep(200);
  }
  if (!result?.done) throw new Error('Runtime test page timed out.');
  for (const item of result.results) {
    console.log(`${item.ok ? 'PASS' : 'FAIL'} ${item.name}${item.detail ? ' — ' + item.detail : ''}`);
    if (!item.ok) failed++;
  }
  if (consoleErrors.length) {
    console.log('Console errors:', consoleErrors.join('\n'));
    failed += consoleErrors.length;
  }
  console.log(`${result.results.length - failed}/${result.results.length} runtime TS checks passed`);
} catch (error) {
  console.error(error);
  failed++;
} finally {
  try { ws?.close(); } catch { }
  try { chrome.kill(); } catch { }
  await sleep(300);
  try { rmSync(profile, { recursive: true, force: true }); } catch { }
}
process.exit(failed ? 1 : 0);
