import './style.css';

type SiteEvent = {
  kind: string;
  runId?: string | null;
  node?: string | null;
  attempt?: number;
  detail?: string | null;
  outcome?: string | null;
  elapsedMs?: number;
  message?: string;
  phase?: string;
  order?: number;
  ok?: boolean;
  nodes?: { id: string; label: string }[];
  edges?: { from: string; to: string }[];
  at?: string;
};

type NodeStat = {
  name: string;
  started: number;
  succeeded: number;
  failed: number;
  totalMs: number;
  samples: number;
};

const app = document.querySelector<HTMLDivElement>('#app')!;
app.innerHTML = `
  <div class="shell">
    <header>
      <div>
        <div class="eyebrow">VELOXDEV / WORKFLOW RUNTIME</div>
        <h1>Chaos <span>Observatory</span></h1>
        <div class="sub">128-node DI workflow · retries · redirects · checkpoints · compensation</div>
      </div>
      <div class="controls">
        <div class="conn"><span id="dot" class="dot"></span><span id="conn">connecting…</span></div>
      </div>
    </header>

    <section class="kpis" id="kpis"></section>

    <section class="grid-top">
      <div class="panel">
        <div class="panel-head"><h2>Run timeline</h2><span id="session" class="muted"></span></div>
        <div class="current" id="current"></div>
        <div class="spark-wrap">
          <div><div class="spark-label">Runs / 2s</div><svg id="runs-spark" viewBox="0 0 240 56" preserveAspectRatio="none"></svg></div>
          <div><div class="spark-label">Failures / retries / 2s</div><svg id="fault-spark" viewBox="0 0 240 56" preserveAspectRatio="none"></svg></div>
        </div>
      </div>
      <div class="panel">
        <div class="panel-head"><h2>Hot nodes</h2><span class="muted">slowest · failure hotspots</span></div>
        <div id="nodes" class="node-table"></div>
      </div>
    </section>

    <section class="panel events">
      <div class="panel-head">
        <h2>Event stream</h2>
        <div class="filters">
          <input id="search" placeholder="filter node / run / detail…" />
          <select id="kind">
            <option value="">all events</option>
            <option value="NodeStarted">node started</option>
            <option value="NodeSucceeded">node succeeded</option>
            <option value="NodeFailed">node failed</option>
            <option value="NodeRetried">node retried</option>
            <option value="error">errors</option>
            <option value="checkpoint">checkpoint</option>
            <option value="compensation">compensation</option>
            <option value="RunStarted">run started</option>
            <option value="RunEnded">run ended</option>
          </select>
        </div>
      </div>
      <div id="timeline" class="timeline"><div class="empty">waiting for the .NET host…</div></div>
    </section>
  </div>`;

const el = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;
const kpis = el<HTMLDivElement>('kpis');
const current = el<HTMLDivElement>('current');
const timeline = el<HTMLDivElement>('timeline');
const nodeTable = el<HTMLDivElement>('nodes');
const session = el<HTMLSpanElement>('session');
const dot = el<HTMLSpanElement>('dot');
const conn = el<HTMLSpanElement>('conn');
const search = el<HTMLInputElement>('search');
const kind = el<HTMLSelectElement>('kind');

const events: SiteEvent[] = [];
const nodeStats = new Map<string, NodeStat>();
const runDurations: number[] = [];
const runStarts = new Map<string, number>();
const runOutcomes = { completed: 0, failed: 0, timedOut: 0, cancelled: 0 };
let activeRuns = 0;
let completedRuns = 0;
let failedRuns = 0;
let timedOutRuns = 0;
let cancelledRuns = 0;
let retries = 0;
let nodeStarts = 0;
let checkpointOk = 0;
let checkpointFail = 0;
let compensations = 0;
let branchCount = 0;
let nodeCount = 0;
let firstEventAt = 0;
let currentRun: { id: string; attempt: number; startedAt: number } | null = null;
let lastOutcome = '—';
let lastEventAt = 0;

const now = () => Date.now();
const parseAt = (event: SiteEvent) => event.at ? Date.parse(event.at) : now();

function bump(map: Map<string, NodeStat>, name: string): NodeStat {
  let stat = map.get(name);
  if (!stat) {
    stat = { name, started: 0, succeeded: 0, failed: 0, totalMs: 0, samples: 0 };
    map.set(name, stat);
  }
  return stat;
}

function percentile(values: number[], p: number): number {
  if (values.length === 0) return 0;
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.min(sorted.length - 1, Math.floor((sorted.length - 1) * p))];
}

function fmtMs(ms: number): string {
  if (!Number.isFinite(ms) || ms < 0) return '—';
  return `${ms < 10 ? ms.toFixed(2) : ms.toFixed(1)} ms`;
}

function formatTime(timestamp: number): string {
  const d = new Date(timestamp);
  return `${d.toLocaleTimeString([], { hour12: false })}.${String(d.getMilliseconds()).padStart(3, '0')}`;
}

function handle(event: SiteEvent): void {
  events.push(event);
  lastEventAt = parseAt(event);
  if (events.length > 4000) events.shift();
  if (!firstEventAt) firstEventAt = parseAt(event);

  if (event.kind === 'graph') {
    nodeCount = event.nodes?.length ?? 0;
    return;
  }
  if (event.kind === 'RunStarted') {
    activeRuns++;
    if (event.runId) {
      runStarts.set(event.runId, parseAt(event));
      currentRun = { id: event.runId, attempt: event.attempt ?? 1, startedAt: parseAt(event) };
    }
    return;
  }
  if (event.kind === 'RunEnded') {
    activeRuns = Math.max(0, activeRuns - 1);
    completedRuns++;
    const outcome = event.outcome ?? 'Unknown';
    lastOutcome = outcome;
    if (outcome === 'Completed') runOutcomes.completed++;
    else if (outcome === 'Failed') { runOutcomes.failed++; failedRuns++; }
    else if (outcome === 'TimedOut') { runOutcomes.timedOut++; timedOutRuns++; }
    else if (outcome === 'Cancelled') { runOutcomes.cancelled++; cancelledRuns++; }
    const start = event.runId ? runStarts.get(event.runId) : undefined;
    const duration = event.elapsedMs && event.elapsedMs > 0 ? event.elapsedMs : start ? parseAt(event) - start : 0;
    if (duration > 0) runDurations.push(duration);
    return;
  }
  if (event.kind === 'BranchStarted') branchCount++;
  if (event.kind === 'checkpoint') { if (event.ok) checkpointOk++; else checkpointFail++; }
  if (event.kind === 'compensation') compensations++;
  if (!event.node) return;

  const stat = bump(nodeStats, event.node);
  switch (event.kind) {
    case 'NodeStarted':
      nodeStarts++;
      stat.started++;
      break;
    case 'NodeSucceeded':
      stat.succeeded++;
      if (event.elapsedMs) { stat.totalMs += event.elapsedMs; stat.samples++; }
      break;
    case 'NodeFailed':
      stat.failed++;
      break;
    case 'NodeRetried':
      retries++;
      break;
  }
}

function smooth(values: number[], window = 3): number[] {
  if (values.length < 3) return values;
  return values.map((_, i) => {
    let sum = 0;
    let count = 0;
    for (let offset = -window; offset <= window; offset++) {
      const value = values[i + offset];
      if (value === undefined) continue;
      sum += value;
      count++;
    }
    return count === 0 ? 0 : sum / count;
  });
}

function sparkline(id: string, values: number[], color: string): void {
  const svg = document.getElementById(id) as unknown as SVGSVGElement;
  if (!svg) return;
  const width = 240;
  const height = 56;
  const max = Math.max(1, ...values);
  const display = smooth(values, 2);
  const points = display.map((v, i) => {
    const x = display.length <= 1 ? 0 : (i / (display.length - 1)) * width;
    const y = height - 12 - (v / max) * (height - 20);
    return `${x.toFixed(1)},${y.toFixed(1)}`;
  }).join(' ');
  svg.replaceChildren();

  for (const fraction of [0.25, 0.5, 0.75]) {
    const grid = document.createElementNS('http://www.w3.org/2000/svg', 'line');
    grid.setAttribute('x1', '0');
    grid.setAttribute('x2', String(width));
    grid.setAttribute('y1', String((height - 12) * fraction));
    grid.setAttribute('y2', String((height - 12) * fraction));
    grid.setAttribute('stroke', '#2a4168');
    grid.setAttribute('stroke-opacity', '0.22');
    grid.setAttribute('stroke-width', '0.5');
    grid.setAttribute('vector-effect', 'non-scaling-stroke');
    svg.append(grid);
  }

  const area = document.createElementNS('http://www.w3.org/2000/svg', 'polyline');
  area.setAttribute('points', `0,${height - 12} ${points} ${width},${height - 12}`);
  area.setAttribute('fill', `${color}18`);
  area.setAttribute('stroke', 'none');
  const line = document.createElementNS('http://www.w3.org/2000/svg', 'polyline');
  line.setAttribute('points', points);
  line.setAttribute('fill', 'none');
  line.setAttribute('stroke', color);
  line.setAttribute('stroke-width', '1.1');
  line.setAttribute('stroke-linejoin', 'round');
  line.setAttribute('stroke-linecap', 'round');
  line.setAttribute('vector-effect', 'non-scaling-stroke');
  svg.append(area, line);

  const maxLabel = document.createElementNS('http://www.w3.org/2000/svg', 'text');
  maxLabel.setAttribute('x', '2');
  maxLabel.setAttribute('y', '10');
  maxLabel.setAttribute('fill', '#586c8a');
  maxLabel.setAttribute('font-size', '7');
  maxLabel.textContent = String(max);
  const zeroLabel = document.createElementNS('http://www.w3.org/2000/svg', 'text');
  zeroLabel.setAttribute('x', '2');
  zeroLabel.setAttribute('y', String(height - 2));
  zeroLabel.setAttribute('fill', '#586c8a');
  zeroLabel.setAttribute('font-size', '7');
  zeroLabel.textContent = '0';
  svg.append(maxLabel, zeroLabel);
}

function buckets(seconds = 1): { runs: number[]; faults: number[] } {
  const nowMs = now();
  const span = 60_000;
  const count = Math.ceil(span / (seconds * 1000));
  const runs = Array(count).fill(0);
  const faults = Array(count).fill(0);
  for (const event of events) {
    const age = nowMs - parseAt(event);
    if (age < 0 || age > span) continue;
    const index = count - 1 - Math.floor(age / (seconds * 1000));
    if (index < 0) continue;
    if (event.kind === 'RunEnded') runs[index]++;
    if (event.kind === 'NodeFailed' || event.kind === 'NodeRetried') faults[index]++;
  }
  return { runs, faults };
}

function render(): void {
  const p50 = percentile(runDurations, 0.5);
  const p95 = percentile(runDurations, 0.95);
  const minutes = Math.max(1 / 60, (now() - (firstEventAt || now())) / 60_000);
  const throughput = completedRuns / minutes;
  const retryRate = nodeStarts === 0 ? 0 : (retries / nodeStarts) * 100;
  const recent = events.filter((e) => now() - parseAt(e) <= 5000).length / 5;
  const run = currentRun;
  const kpi = (label: string, value: string, tone = '') => `<div class="kpi ${tone}"><b>${value}</b><span>${label}</span></div>`;
  kpis.innerHTML = [
    kpi('active / completed', `${activeRuns} / ${completedRuns}`, activeRuns ? 'accent' : ''),
    kpi('failed / timed out', `${failedRuns} / ${timedOutRuns}`, failedRuns + timedOutRuns ? 'danger' : 'ok'),
    kpi('throughput', `${throughput.toFixed(1)}/min`),
    kpi('p50 / p95', `${fmtMs(p50)} / ${fmtMs(p95)}`),
    kpi('retry rate', `${retryRate.toFixed(1)}%`, retryRate > 10 ? 'warn' : ''),
    kpi('checkpoint ok / fail', `${checkpointOk} / ${checkpointFail}`, checkpointFail ? 'warn' : 'ok'),
    kpi('compensations', String(compensations), compensations ? 'warn' : ''),
    kpi('branches / nodes', `${branchCount} / ${nodeCount}`),
    kpi('event rate', `${recent.toFixed(1)}/s`),
  ].join('');

  const elapsed = run ? now() - run.startedAt : 0;
  const age = lastEventAt ? now() - lastEventAt : 0;
  current.innerHTML = run
    ? `<div><span>current run</span><b>${run.id.slice(0, 12)}</b></div><div><span>attempt</span><b>${run.attempt}</b></div><div><span>elapsed</span><b>${fmtMs(elapsed)}</b></div><div><span>last event age</span><b>${fmtMs(age)}</b></div><div><span>last outcome</span><b>${lastOutcome}</b></div>`
    : `<div><span>current run</span><b>idle</b></div><div><span>last event age</span><b>${fmtMs(age)}</b></div><div><span>last outcome</span><b>${lastOutcome}</b></div>`;
  session.textContent = `${completedRuns} runs · ${events.length} events`;

  const stats = [...nodeStats.values()]
    .sort((a, b) => (b.totalMs / Math.max(1, b.samples) + b.failed * 100) - (a.totalMs / Math.max(1, a.samples) + a.failed * 100))
    .slice(0, 12);
  nodeTable.innerHTML = stats.length === 0
    ? '<div class="empty">no node events yet</div>'
    : `<div class="node-row head"><span>node</span><span>avg</span><span>ok</span><span>fail</span></div>` +
      stats.map((stat) => `<div class="node-row"><span title="${stat.name}">${stat.name}</span><span>${fmtMs(stat.totalMs / Math.max(1, stat.samples))}</span><span class="ok">${stat.succeeded}</span><span class="${stat.failed ? 'bad' : ''}">${stat.failed}</span></div>`).join('');

  const series = buckets(1);
  sparkline('runs-spark', series.runs, '#5b8cff');
  sparkline('fault-spark', series.faults, '#ff5d73');
  renderTimeline();
}

function renderTimeline(): void {
  const query = search.value.trim().toLowerCase();
  const selected = kind.value;
  const visible = events
    .filter((e) => (!selected || e.kind === selected) && (!query || [e.node, e.runId, e.detail, e.message, e.kind].some((v) => (v ?? '').toLowerCase().includes(query))))
    .slice(-120)
    .reverse();
  timeline.replaceChildren();
  if (visible.length === 0) {
    timeline.innerHTML = '<div class="empty">no matching events</div>';
    return;
  }
  for (const event of visible) {
    const row = document.createElement('div');
    row.className = `event ${event.kind}`;
    const time = document.createElement('time');
    time.textContent = formatTime(parseAt(event));
    const body = document.createElement('div');
    const title = document.createElement('b');
    title.textContent = event.node ? `${event.kind} · ${event.node}` : event.kind;
    const detail = document.createElement('small');
    detail.textContent = [
      event.outcome ? `outcome=${event.outcome}` : '',
      event.attempt !== undefined ? `attempt=${event.attempt}` : '',
      event.elapsedMs ? `${Math.round(event.elapsedMs)}ms` : '',
      event.ok !== undefined ? (event.ok ? 'saved' : 'failed') : '',
      event.detail ?? '',
      event.message ?? '',
    ].filter(Boolean).join(' · ');
    body.append(title, detail);
    row.append(time, body);
    timeline.append(row);
  }
}

search.oninput = renderTimeline;
kind.onchange = renderTimeline;

const stream = new EventSource('/api/stream');
stream.onopen = () => { dot.classList.add('on'); conn.textContent = 'live'; };
stream.onerror = () => { dot.classList.remove('on'); conn.textContent = 'reconnecting…'; };
stream.onmessage = (message) => {
  try { handle(JSON.parse(message.data) as SiteEvent); render(); }
  catch { /* malformed event */ }
};

setInterval(render, 1000);
render();
