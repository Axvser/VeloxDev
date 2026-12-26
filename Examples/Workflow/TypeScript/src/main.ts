// Full TypeScript demo: Web API debugging node suite on VeloxDev.Core.WebAssembly.
// Views live in one component per file; this file mirrors the Blazor full workbench (toolbox, elements,
// run tasks, MCP page, properties/agent inspector, output tab, info HUD, status bar) with local logic.

import './styles.css';
import { TreeComponent, NodeComponent, SlotComponent, Anchor, Size, SlotChannel } from '@veloxdev/core-webassembly';
import { WorkflowTreeView } from './WorkflowTreeView.js';
import { createJsExportClient } from './host.js';

type Any = any;

interface ApiDef {
    key: string; title: string; icon: string; color: string; desc: string; endpoint: string; size: string;
    run: (ctx: { tree: Any }) => Promise<string> | string;
}
interface NodeSnapshot {
    title: string; icon: string; color: string; desc: string; endpoint: string;
    status: string; statusKind: string; lastResult: string; latency: number | null; apiKey: string; x: number; y: number;
}
interface WorkflowSnapshot {
    nodes: { key: string; data: NodeSnapshot }[];
    links: { fromKey: string; toKey: string }[];
}
interface RunTask {
    id: string; nodeId: string; title: string; source: string;
    state: 'running' | 'paused' | 'completed' | 'failed' | 'stopped';
    startedAt: number; elapsed: number; progress: string; detail: string;
}
interface LogEntry { time: string; kind: 'ok' | 'error' | 'run' | 'info'; title: string; message: string; nodeId?: string; }

const API_DEFS: ApiDef[] = [
    {
        key: 'fetch', title: 'Fetch API', icon: '⇄', color: '#4FC1FF', desc: '发起 HTTP 请求并读取响应体', endpoint: 'GET ./app.css', size: '260×180',
        run: async () => {
            const started = performance.now();
            const response = await fetch('./app.css', { cache: 'no-store' });
            const body = await response.text();
            return `${response.status} ${response.statusText} · ${body.length} bytes · ${Math.max(1, Math.round(performance.now() - started))}ms`;
        }
    },
    {
        key: 'timer', title: 'Timer', icon: '◷', color: '#7EE787', desc: '基于 setTimeout 的异步等待节点', endpoint: 'setTimeout(150)', size: '260×180',
        run: async () => {
            const started = performance.now();
            await new Promise<void>(resolve => setTimeout(resolve, 150));
            return `fired after ${Math.round(performance.now() - started)}ms`;
        }
    },
    {
        key: 'storage', title: 'Storage', icon: '▤', color: '#D29922', desc: '读写浏览器 localStorage', endpoint: 'localStorage.setItem()', size: '260×180',
        run: () => {
            const stamp = new Date().toISOString();
            localStorage.setItem('velox-ts-demo', stamp);
            return `${localStorage.getItem('velox-ts-demo')}`;
        }
    },
    {
        key: 'crypto', title: 'Crypto', icon: '◇', color: '#C99BFF', desc: '生成密码学安全随机 UUID', endpoint: 'crypto.randomUUID()', size: '260×180',
        run: () => `uuid ${crypto.randomUUID()}`
    },
    {
        key: 'clipboard', title: 'Clipboard', icon: '⎘', color: '#4FC1FF', desc: '写入系统剪贴板', endpoint: 'navigator.clipboard.writeText()', size: '260×180',
        run: async () => {
            const text = `VeloxDev ${new Date().toLocaleTimeString()}`;
            if (navigator.clipboard?.writeText) {
                await navigator.clipboard.writeText(text);
                return `copied “${text}”`;
            }
            return `clipboard unavailable · ${text}`;
        }
    },
    {
        key: 'json', title: 'JSON', icon: '{}', color: '#F85149', desc: '序列化节点与连线统计信息', endpoint: 'JSON.stringify()', size: '260×180',
        run: ({ tree }) => JSON.stringify({ ok: true, nodes: tree.nodes.count, links: tree.links.count, at: Date.now() })
    },
];

const svgIcon = (path: string, fill = false) => `<svg viewBox="0 0 24 24" ${fill ? 'fill="currentColor"' : 'fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"'} aria-hidden="true">${path}</svg>`;
const STORAGE_KEY = 'veloxdev-typescript-workflow';
const NODE_W = 260, NODE_H = 180, SLOT_Y = 90;
const fmt = (value: number): string => {
    const abs = Math.abs(value);
    if (!Number.isFinite(value)) return '0';
    if (abs < 10000) return String(Math.round(value));
    if (abs < 1000000) return `${Math.round(value / 1000 * 10) / 10}K`;
    return `${Math.round(value / 1000000 * 10) / 10}M`;
};

let cleanup: (() => void) | null = null;
let runSeq = 1;

export async function start(): Promise<void> {
    stop();
    const root = document.getElementById('velox-demo');
    if (!root) throw new Error('Missing #velox-demo root.');
    root.innerHTML = '';
    const app = document.createElement('div');
    app.className = 'wf-app';
    app.innerHTML = `
<header class="wf-topbar">
  <div class="wf-brand"><img src="veloxdev-logo.png" alt="VeloxDev" width="20" height="20" /><span class="wf-brand-name">VeloxDev</span></div>
  <div class="wf-topbar-menus">
    <details class="wf-menu"><summary>文件</summary><div class="wf-menu-panel">
      <button data-act="save"><span>保存工作流</span><span class="wf-menu-shortcut">Ctrl+S</span></button>
      <button data-act="load"><span>加载工作流</span><span class="wf-menu-shortcut">Ctrl+O</span></button>
      <button data-act="reset"><span>重新载入示例</span></button>
    </div></details>
    <details class="wf-menu"><summary>编辑</summary><div class="wf-menu-panel">
      <button data-act="undo"><span>撤销</span><span class="wf-menu-shortcut">Ctrl+Z</span></button>
      <button data-act="redo"><span>重做</span><span class="wf-menu-shortcut">Ctrl+Y</span></button>
      <div class="wf-menu-sep"></div>
      <button data-act="delete"><span>删除选中</span><span class="wf-menu-shortcut">Delete</span></button>
      <button data-act="fork"><span>Fork 选中节点</span></button>
    </div></details>
    <details class="wf-menu"><summary>视图</summary><div class="wf-menu-panel">
      <button data-panel="explorer">资源管理器</button>
      <button data-panel="run">运行</button>
      <button data-panel="mcp">MCP 服务器</button>
      <div class="wf-menu-sep"></div>
      <button data-itab="properties">属性</button>
      <button data-itab="agent">AI 助手</button>
      <button data-act="toggle-output">执行输出</button>
      <div class="wf-menu-sep"></div>
      <button data-act="fit">适配视图</button>
      <button data-act="zoom-reset">缩放重置 100%</button>
      <button data-act="minimap">切换小地图</button>
    </div></details>
    <details class="wf-menu"><summary>帮助</summary><div class="wf-menu-panel"><button data-act="about">关于 VeloxDev</button></div></details>
  </div>
  <div class="wf-topbar-center">
    <details class="wf-command" id="veloxdev-ts-command"><summary id="wf-command-summary"><span>搜索命令</span><span>Ctrl+Shift+P</span></summary>
      <div class="wf-menu-panel wf-command-panel">
        <button data-act="save"><span>保存工作流</span><span class="wf-menu-shortcut">Ctrl+S</span></button>
        <button data-act="load"><span>加载工作流</span><span class="wf-menu-shortcut">Ctrl+O</span></button>
        <button data-act="reset"><span>重新载入示例</span></button>
        <div class="wf-menu-sep"></div>
        <button data-act="undo"><span>撤销</span><span class="wf-menu-shortcut">Ctrl+Z</span></button>
        <button data-act="redo"><span>重做</span><span class="wf-menu-shortcut">Ctrl+Y</span></button>
        <div class="wf-menu-sep"></div>
        <button data-panel="explorer">资源管理器</button>
        <button data-panel="run">运行</button>
        <button data-panel="mcp">MCP 服务器</button>
        <button data-act="toggle-output">执行输出</button>
        <div class="wf-menu-sep"></div>
        <button data-act="run-all"><span>运行全部节点</span><span class="wf-menu-shortcut">Ctrl+R</span></button>
        <button data-act="fit">适配视图</button>
      </div>
    </details>
  </div>
  <span class="wf-topbar-meta">TypeScript · WebAssembly</span>
</header>
<div class="wf-workbench">
  <nav class="wf-activity-bar">
    <div class="wf-activity-top">
      <button class="wf-activity-btn active" title="资源管理器" data-panel="explorer">${svgIcon('<path d="M3 7V5a1 1 0 0 1 1-1h5l2 2h8a1 1 0 0 1 1 1v2" /><path d="M3 9h18l-2 10H5z" />')}</button>
      <button class="wf-activity-btn" title="运行任务" data-panel="run">${svgIcon('<path d="M8 5l11 7-11 7z" />', true)}</button>
      <button class="wf-activity-btn" title="MCP 服务器" data-panel="mcp">${svgIcon('<rect x="4" y="4" width="16" height="6" rx="1" /><rect x="4" y="14" width="16" height="6" rx="1" /><path d="M8 7h.01M8 17h.01" />')}</button>
      <button class="wf-activity-btn" title="执行输出" data-act="toggle-output">${svgIcon('<rect x="3" y="4" width="18" height="16" rx="2" /><path d="M7 9l3 3-3 3M12 15h5" />')}</button>
    </div>
    <div class="wf-activity-spacer"></div>
    <div class="wf-activity-bottom">
      <button class="wf-activity-btn active" title="属性" data-itab="properties">${svgIcon('<path d="M4 7h16M4 12h10M4 17h13" /><circle cx="19" cy="12" r="2" />')}</button>
      <button class="wf-activity-btn" title="AI 助手" data-itab="agent">${svgIcon('<path d="M4 5h16v11H9l-5 4z" />')}</button>
    </div>
  </nav>
  <div class="wf-sidebar-panel">
    <div class="wf-sidebar-header">
      <span class="wf-sidebar-title" id="veloxdev-ts-sidebar-title">资源管理器</span>
      <div class="wf-sidebar-actions">
        <button class="wf-action-btn" title="保存工作流" data-act="save">${svgIcon('<path d="M5 3h11l3 3v15H5z" /><path d="M8 3v6h8V3" /><path d="M8 14h8v7H8z" />')}</button>
        <button class="wf-action-btn" title="加载工作流" data-act="load">${svgIcon('<path d="M3 6h6l2 2h9v2" /><path d="M3 10h17l-2 8H5z" />')}</button>
        <button class="wf-action-btn" title="撤销" data-act="undo">${svgIcon('<path d="M9 5 4 10l5 5" /><path d="M4 10h8a6 6 0 0 1 6 6v1" />')}</button>
        <button class="wf-action-btn" title="重做" data-act="redo">${svgIcon('<path d="M15 5l5 5-5 5" /><path d="M20 10h-8a6 6 0 0 0-6 6v1" />')}</button>
        <button class="wf-action-btn" title="重新载入示例" data-act="reset">${svgIcon('<path d="M20 11a8 8 0 1 0-2.3 6.7" /><path d="M20 4v7h-7" />')}</button>
      </div>
    </div>
    <div class="wf-sidebar-body">
      <div class="wf-page" data-side-panel="explorer">
        <div class="wf-section-label">节点工具</div>
        <div class="wf-tool-panel" id="veloxdev-ts-palette"></div>
        <div class="wf-minimap-row"><span class="wf-muted">小地图</span><label class="wf-switch"><input type="checkbox" id="veloxdev-ts-minimap-toggle" checked />显示</label></div>
        <div class="wf-section-label">元素</div>
        <div class="wf-card-panel">
          <div class="wf-element-tabs">
            <button class="wf-element-tab active" data-etab="nodes">节点</button>
            <button class="wf-element-tab" data-etab="slots">插槽</button>
            <button class="wf-element-tab" data-etab="links">连线</button>
          </div>
          <div class="wf-element-list" id="veloxdev-ts-elements"></div>
          <div class="wf-element-status" id="veloxdev-ts-element-status"><span></span></div>
        </div>
      </div>
      <div class="wf-page veloxdev-ts-hidden" data-side-panel="run">
        <div class="wf-run-head">
          <div><div class="wf-run-title-text">运行任务</div><div class="wf-micro" id="veloxdev-ts-run-summary">0 运行中 · 0 已完成</div></div>
          <button class="wf-row-action" data-act="clear-runs">清除已完成</button>
        </div>
        <div class="wf-hint">手动运行与运行全部的任务都会出现在这里。选中一行，输出页会跟随它。</div>
        <div id="veloxdev-ts-runs"></div>
      </div>
      <div class="wf-page veloxdev-ts-hidden" data-side-panel="mcp">
        <div class="wf-section-label">服务器</div>
        <div class="wf-card-panel">
          <div class="wf-row-between">
            <span class="wf-accent-text" style="font-weight:600;">Web API 调试服务</span>
            <div class="wf-run-meta"><span class="wf-success-text" id="veloxdev-ts-mcp-summary">存活 3</span><span class="wf-danger-text">· 错误 0</span><button class="wf-tool" data-act="reload-mcp">重载</button></div>
          </div>
          <div class="wf-mcp-list" id="veloxdev-ts-mcp-list"></div>
        </div>
      </div>
    </div>
  </div>
  <div class="wf-splitter wf-splitter-left" role="separator" aria-orientation="vertical" title="拖动调整侧栏宽度"></div>
  <main class="wf-main">
    <div class="wf-main-tabs">
      <div class="wf-tabs">
        <button class="wf-editor-tab active" data-tab="canvas">流程图</button>
        <button class="wf-editor-tab" data-tab="output">输出</button>
      </div>
      <div class="wf-tabs-meta"><span class="wf-micro">Ctrl+滚轮缩放</span><span class="wf-micro">·</span><span class="wf-micro" id="veloxdev-ts-tabs-meta">0 节点 · 0 连线</span></div>
    </div>
    <div class="wf-main-view">
      <div class="wf-view" data-main-view="canvas">
        <div class="wf-canvas-wrapper" id="veloxdev-ts-canvas-wrapper">
          <div class="veloxdev-ts-stage" id="veloxdev-ts-stage" tabindex="0"></div>
          <div class="veloxdev-wf-info" id="veloxdev-ts-info">
            <div data-info="0"></div><div data-info="1"></div><div data-info="2"></div>
            <div data-info="3"></div><div data-info="4"></div><div data-info="5"></div>
            <button class="veloxdev-wf-info-copy" id="veloxdev-ts-info-copy">复制</button>
          </div>
          <div class="veloxdev-ts-scrollbar veloxdev-ts-scrollbar-v" id="veloxdev-ts-scrollbar-v"><div class="veloxdev-ts-scrollbar-thumb"></div></div>
          <div class="veloxdev-ts-scrollbar veloxdev-ts-scrollbar-h" id="veloxdev-ts-scrollbar-h"><div class="veloxdev-ts-scrollbar-thumb"></div></div>
          <div class="veloxdev-ts-scrollbar-corner" id="veloxdev-ts-scrollbar-corner"></div>
        </div>
      </div>
      <div class="wf-output veloxdev-ts-hidden" data-main-view="output">
        <div class="wf-output-header">
          <span class="wf-output-title">执行输出</span>
          <span class="wf-accent-text" id="veloxdev-ts-output-run">未选择任务</span>
          <span class="wf-muted" id="veloxdev-ts-output-state"></span>
          <span class="wf-output-count wf-micro" id="veloxdev-ts-output-count">已记录 0 行</span>
          <button class="wf-row-action" data-act="clear-log">清空</button>
        </div>
        <div class="wf-output-body" id="veloxdev-ts-output-body"></div>
      </div>
    </div>
  </main>
  <div class="wf-splitter wf-splitter-right" role="separator" aria-orientation="vertical" title="拖动调整检查器宽度"></div>
  <aside class="wf-inspector">
    <div class="wf-inspector-header">
      <button class="wf-panel-tab active" data-itab="properties">属性</button>
      <button class="wf-panel-tab" data-itab="agent">AI 助手</button>
    </div>
    <div class="wf-inspector-body">
      <div class="wf-inspector-page" data-inspector-panel="properties">
        <div class="wf-section-label">选中元素</div>
        <div class="wf-card-panel" id="veloxdev-ts-selected-card"></div>
        <div class="wf-section-label">编译结构</div>
        <div class="wf-card-panel" id="veloxdev-ts-compiled-card"></div>
      </div>
      <div class="wf-inspector-page veloxdev-ts-hidden" data-inspector-panel="agent">
        <div class="wf-section-label">会话</div>
        <div class="wf-card-panel" style="margin-top:0;"><div class="wf-row-between"><span class="wf-accent-text" style="font-weight:600;">本地调试助手</span><span class="wf-micro">TypeScript · offline</span></div><div class="wf-hint" style="margin:0;">我会读取当前画布的节点、连线与运行状态来回答。</div></div>
        <div class="wf-agent-head"><span class="wf-agent-title">Agent 对话</span></div>
        <div class="wf-agent-log" id="veloxdev-ts-agent-log"></div>
        <div class="wf-agent-input-row"><input class="wf-agent-input" id="veloxdev-ts-agent-input" type="text" placeholder="询问节点、连线或运行状态…" /><button class="wf-tool accent" data-act="agent-send">发送</button></div>
        <div class="wf-subagent-panel"><div class="wf-subagent-head"><span class="wf-accent-text" style="font-weight:600;">子代理</span><span class="wf-micro">0 个</span></div><div class="wf-hint" style="margin:0;">尚无子代理。</div></div>
      </div>
    </div>
  </aside>
</div>
<footer class="wf-statusbar">
  <div class="wf-status-left">
    <span class="wf-status-item"><span class="wf-status-dot idle" id="veloxdev-ts-status-dot"></span><span id="veloxdev-ts-status-main">就绪</span></span>
    <span class="wf-status-item" id="veloxdev-ts-status-compiled">编译 0 段</span>
    <span class="wf-status-item" id="veloxdev-ts-status-elements">元素 0 节点 · 0 连线</span>
  </div>
  <div class="wf-status-spacer"></div>
  <div class="wf-status-right">
    <span class="wf-status-item" id="veloxdev-ts-status-visible">可见 节点 0/0 · 连线 0/0</span>
    <span class="wf-status-item" id="veloxdev-ts-status-zoom">缩放 100%</span>
    <span class="wf-status-item wf-status-hint">Ctrl+滚轮缩放</span>
  </div>
</footer>`;
    root.appendChild(app);

    const query = <T extends HTMLElement = HTMLElement>(sel: string): T => app.querySelector(sel) as T;
    const stage = query('#veloxdev-ts-stage');
    const paletteEl = query('#veloxdev-ts-palette');
    const elementsEl = query('#veloxdev-ts-elements');
    const elementStatusEl = query('#veloxdev-ts-element-status');
    const runsEl = query('#veloxdev-ts-runs');
    const runSummaryEl = query('#veloxdev-ts-run-summary');
    const mcpListEl = query('#veloxdev-ts-mcp-list');
    const outputBodyEl = query('#veloxdev-ts-output-body');
    const outputRunEl = query('#veloxdev-ts-output-run');
    const outputStateEl = query('#veloxdev-ts-output-state');
    const outputCountEl = query('#veloxdev-ts-output-count');
    const selectedCardEl = query('#veloxdev-ts-selected-card');
    const compiledCardEl = query('#veloxdev-ts-compiled-card');
    const agentLogEl = query('#veloxdev-ts-agent-log');
    const agentInputEl = query<HTMLInputElement>('#veloxdev-ts-agent-input');
    const tabsMetaEl = query('#veloxdev-ts-tabs-meta');
    const statusMainEl = query('#veloxdev-ts-status-main');
    const statusDotEl = query('#veloxdev-ts-status-dot');
    const statusCompiledEl = query('#veloxdev-ts-status-compiled');
    const statusElementsEl = query('#veloxdev-ts-status-elements');
    const statusVisibleEl = query('#veloxdev-ts-status-visible');
    const statusZoomEl = query('#veloxdev-ts-status-zoom');
    const sidebarTitleEl = query('#veloxdev-ts-sidebar-title');
    const minimapToggle = query<HTMLInputElement>('#veloxdev-ts-minimap-toggle');
    const infoLines = Array.from(app.querySelectorAll('[data-info]')) as HTMLElement[];
    const infoCopyBtn = query<HTMLButtonElement>('#veloxdev-ts-info-copy');
    const workbenchEl = query('.wf-workbench');
    const sidebarEl = query('.wf-sidebar-panel');
    const inspectorEl = query('.wf-inspector');
    const leftSplitterEl = query('.wf-splitter-left');
    const rightSplitterEl = query('.wf-splitter-right');
    const scrollbarV = query('#veloxdev-ts-scrollbar-v');
    const scrollbarH = query('#veloxdev-ts-scrollbar-h');
    const scrollbarCorner = query('#veloxdev-ts-scrollbar-corner');
    const thumbV = scrollbarV.querySelector('.veloxdev-ts-scrollbar-thumb') as HTMLElement;
    const thumbH = scrollbarH.querySelector('.veloxdev-ts-scrollbar-thumb') as HTMLElement;

    const client = await createJsExportClient();
    const treeView = new WorkflowTreeView(stage, client, 'ts-api-demo');
    (treeView as Any).rulerReserve = 28;
    let tree = new TreeComponent();
    tree.initializeWorkflow();
    const logEntries: LogEntry[] = [];
    const tasks: RunTask[] = [];
    let selectedTaskId: string | null = null;
    let history: string[] = [];
    let historyIndex = -1;
    let suppressHistory = false;
    let elementTab: 'nodes' | 'slots' | 'links' = 'nodes';
    let mainTab: 'canvas' | 'output' = 'canvas';
    let inspectorTab: 'properties' | 'agent' = 'properties';
    let sidebarPanel: 'explorer' | 'run' | 'mcp' = 'explorer';
    let minimapVisible = true;
    let spacePressed = false;
    let menuBackdrop: HTMLElement | null = null;
    let menuEl: HTMLElement | null = null;
    let activeDrag: { nodes: Any[]; lastX: number; lastY: number; snapshot: string; captureTarget: Element | null; pointerId: number; viewportX: number; viewportY: number; chain: Promise<void> } | null = null;
    let groupDrag: { nodes: Any[]; lastX: number; lastY: number; snapshot: string; chain: Promise<void>; viewportX: number; viewportY: number } | null = null;
    let lastBlankDown: { time: number; x: number; y: number } | null = null;
    let suppressContextMenuUntil = 0;
    let cancelConnectionPreview: (() => void) | null = null;
    let selectionFrameEl: HTMLElement | null = null;
    let selectionBlockerEl: HTMLElement | null = null;
    let marqueeEl: HTMLElement | null = null;
    let marqueeBlockerEl: HTMLElement | null = null;
    let toolGhost: HTMLElement | null = null;
    let activeTool: ApiDef | null = null;
    let activeToolRow: HTMLElement | null = null;
    let infoText = '';
    let scrollMetrics = { maxX: 0, maxY: 0, scrollX: 0, scrollY: 0 };
    let scrollbarDrag: { axis: 'x' | 'y'; startClient: number; startScroll: number; span: number; max: number } | null = null;
    const agentLog: string[] = [
        '就绪：我可以读取当前画布的节点、连线、运行任务与选中元素。',
    ];
    const mcpServers = [
        { name: 'Fetch Runtime', state: '已连接', tools: 4 },
        { name: 'Storage Bridge', state: '已连接', tools: 3 },
        { name: 'Clipboard Probe', state: '已连接', tools: 2 },
    ];

    const timeNow = (): string => new Date().toLocaleTimeString('zh-CN', { hour12: false });
    const setStatus = (text: string, kind: 'idle' | 'running' | 'failed' = 'idle'): void => {
        statusMainEl.textContent = text;
        statusDotEl.className = `wf-status-dot ${kind}`;
    };
    const updateCounts = (): void => {
        const text = `${tree.nodes.count} 节点 · ${tree.links.count} 连线`;
        tabsMetaEl.textContent = text;
        statusElementsEl.textContent = `元素 ${tree.nodes.count} 节点 · ${tree.links.count} 连线`;
        statusCompiledEl.textContent = `编译 ${tree.nodes.count + tree.links.count} 段`;
        const frame = treeView.lastFrame as Any;
        const vn = frame?.nodes?.length ?? tree.nodes.count;
        const vl = frame?.links?.length ?? tree.links.count;
        statusVisibleEl.textContent = `可见 节点 ${vn}/${tree.nodes.count} · 连线 ${vl}/${tree.links.count}`;
    };
    const appendLog = (kind: LogEntry['kind'], title: string, message: string, nodeId?: string): void => {
        logEntries.push({ time: timeNow(), kind, title, message, nodeId });
        if (logEntries.length > 200) logEntries.splice(0, logEntries.length - 200);
        renderOutput();
    };
    const clampNumber = (value: number, min: number, max: number): number => Math.max(min, Math.min(max, value));
    const updateScrollbars = (): void => {
        const frame = treeView.lastFrame as Any;
        if (!frame) {
            scrollbarV.classList.remove('visible');
            scrollbarH.classList.remove('visible');
            scrollbarCorner.style.display = 'none';
            return;
        }
        const vw = Math.max(1, frame.viewportWidth || treeView.viewW);
        const vh = Math.max(1, frame.viewportHeight || treeView.viewH);
        const extentW = Math.max(vw, frame.extentWidth || vw);
        const extentH = Math.max(vh, frame.extentHeight || vh);
        const maxX = Math.max(0, extentW - vw);
        const maxY = Math.max(0, extentH - vh);
        const currentX = clampNumber(frame.scrollX ?? treeView.scrollLeft, 0, maxX);
        const currentY = clampNumber(frame.scrollY ?? treeView.scrollTop, 0, maxY);
        scrollMetrics = { maxX, maxY, scrollX: currentX, scrollY: currentY };
        const hasX = maxX > 0.5;
        const hasY = maxY > 0.5;
        scrollbarV.classList.toggle('visible', hasY);
        scrollbarH.classList.toggle('visible', hasX);
        scrollbarV.classList.toggle('no-h', !hasX);
        scrollbarH.classList.toggle('no-v', !hasY);
        scrollbarCorner.style.display = hasX && hasY ? 'block' : 'none';
        if (hasY) {
            const track = Math.max(1, scrollbarV.clientHeight);
            const thumb = Math.max(8, track * (vh / extentH));
            const offset = (track - thumb) * (currentY / maxY);
            thumbV.style.height = `${thumb}px`;
            thumbV.style.transform = `translateY(${offset}px)`;
        }
        if (hasX) {
            const track = Math.max(1, scrollbarH.clientWidth);
            const thumb = Math.max(8, track * (vw / extentW));
            const offset = (track - thumb) * (currentX / maxX);
            thumbH.style.width = `${thumb}px`;
            thumbH.style.transform = `translateX(${offset}px)`;
        }
    };
    const updateInfo = (): void => {
        const frame = treeView.lastFrame as Any;
        const layout = tree.layout as Any;
        const scale = treeView.scaleX;
        const zoomPercent = scale > 0 ? 100 / scale : 100;
        const actual = layout.actualSize ?? { width: 0, height: 0 };
        const offset = layout.actualOffset ?? { horizontal: 0, vertical: 0 };
        const sx = treeView.scrollLeft, sy = treeView.scrollTop;
        const vw = treeView.viewW, vh = treeView.viewH;
        const visibleNodes = frame?.nodes?.length ?? tree.nodes.count;
        const visibleLinks = frame?.links?.length ?? tree.links.count;
        const lines = [
            `画布 ${fmt(actual.width)} × ${fmt(actual.height)}`,
            `视口(画布) ${fmt(sx)}, ${fmt(sy)}  ${fmt(vw)}×${fmt(vh)}`,
            `视口(世界) ${fmt(sx * scale)}, ${fmt(sy * scale)}  ${fmt(vw * scale)}×${fmt(vh * scale)}`,
            `缩放 ${Math.round(zoomPercent)}%  ·  Scale ${scale.toFixed(2)}`,
            `原点 ${fmt(offset.horizontal)}, ${fmt(offset.vertical)}`,
            `元素 节点 ${visibleNodes}/${tree.nodes.count} · 连线 ${visibleLinks}/${tree.links.count}`,
        ];
        for (let i = 0; i < infoLines.length; i++) infoLines[i].textContent = lines[i] ?? '';
        infoText = lines.join('\n');
        statusZoomEl.textContent = `缩放 ${Math.round(zoomPercent)}%`;
        updateCounts();
        syncSelectionVisuals();
        updateScrollbars();
    };

    const renderOutput = (): void => {
        outputBodyEl.innerHTML = '';
        const section = document.createElement('div');
        section.className = 'wf-log-section';
        section.textContent = '实际执行顺序';
        outputBodyEl.appendChild(section);
        if (logEntries.length === 0) {
            const hint = document.createElement('div');
            hint.className = 'wf-hint';
            hint.style.margin = '0';
            hint.textContent = '运行一次节点或运行全部，节点开始、完成、失败与连接事件都会按顺序出现在这里。';
            outputBodyEl.appendChild(hint);
        } else {
            for (const entry of logEntries) {
                const line = document.createElement('div');
                line.className = 'wf-log-line';
                line.textContent = `[${entry.time}] ${entry.title} — ${entry.message}`;
                outputBodyEl.appendChild(line);
            }
        }
        outputCountEl.textContent = `已记录 ${logEntries.length} 行`;
        const selected = tasks.find(t => t.id === selectedTaskId);
        outputRunEl.textContent = selected ? selected.title : '未选择任务';
        outputStateEl.textContent = selected ? `${selected.state} · ${selected.progress}` : '';
        outputBodyEl.scrollTop = outputBodyEl.scrollHeight;
    };

    const renderCompiled = (): void => {
        compiledCardEl.innerHTML = '';
        const head = document.createElement('div');
        head.className = 'wf-row-between';
        head.innerHTML = `<span class="wf-muted">分段</span><span class="wf-micro">${tree.nodes.count + tree.links.count} 段</span>`;
        compiledCardEl.appendChild(head);
        const nodes = Array.from(treeView.nodeModels.values());
        const links = Array.from(treeView.linkModels.values());
        if (nodes.length === 0 && links.length === 0) {
            const hint = document.createElement('div');
            hint.className = 'wf-hint';
            hint.style.margin = '0';
            hint.textContent = '当前没有节点或连线。';
            compiledCardEl.appendChild(hint);
            return;
        }
        for (const node of nodes) {
            const row = document.createElement('div');
            row.className = 'wf-compiled-row';
            row.innerHTML = `<span class="wf-compiled-kind">节点</span><span class="wf-compiled-label"></span>`;
            (row.querySelector('.wf-compiled-label') as HTMLElement).textContent = node.title ?? 'Node';
            compiledCardEl.appendChild(row);
        }
        for (const link of links) {
            const row = document.createElement('div');
            row.className = 'wf-compiled-row';
            row.innerHTML = `<span class="wf-compiled-kind">连线</span><span class="wf-compiled-label"></span>`;
            const from = link.sender?.parent?.title ?? '?';
            const to = link.receiver?.parent?.title ?? '?';
            (row.querySelector('.wf-compiled-label') as HTMLElement).textContent = `${from} → ${to}`;
            compiledCardEl.appendChild(row);
        }
    };

    const renderSelected = (): void => {
        selectedCardEl.innerHTML = '';
        const ids = Array.from(treeView.selectedNodeIds);
        const linkId = treeView.selectedLinkId;
        if (ids.length === 0 && !linkId) {
            const hint = document.createElement('div');
            hint.className = 'wf-hint';
            hint.style.margin = '0';
            hint.textContent = '在左侧「元素」列表里选一行，这里显示它的类型、位置与连接。';
            selectedCardEl.appendChild(hint);
            return;
        }
        let label = '', kind = '', detail = '';
        if (ids.length > 1) {
            label = `已选中 ${ids.length} 个节点`; kind = '多选';
            detail = '拖动任意选中节点的标题可整体移动\nDelete 删除 · 编辑 > Fork 复制';
        } else if (ids.length === 1) {
            const node = treeView.nodeModels.get(ids[0]);
            if (!node) return;
            label = node.title ?? 'Node'; kind = '节点';
            const anchor = node.anchor;
            const size = node.size;
            detail = `位置 (${fmt(anchor.horizontal)}, ${fmt(anchor.vertical)}) · 尺寸 ${fmt(size.width)}×${fmt(size.height)}\n` +
                `端点 ${node.endpoint ?? '-'}\n状态 ${node.statusKind ?? 'idle'}${node.latency != null ? ` · ${node.latency}ms` : ''}\n` +
                `结果 ${node.lastResult ?? '尚未执行'}`;
        } else if (linkId) {
            const link = treeView.linkModels.get(linkId);
            const from = link?.sender?.parent?.title ?? '?';
            const to = link?.receiver?.parent?.title ?? '?';
            label = '连线'; kind = '连线'; detail = `${from} → ${to}`;
        }
        const head = document.createElement('div');
        head.className = 'wf-row-between';
        head.innerHTML = `<span class="wf-text-primary" style="font-weight:600;"></span><span class="wf-muted"></span>`;
        (head.querySelector('.wf-text-primary') as HTMLElement).textContent = label;
        (head.querySelector('.wf-muted') as HTMLElement).textContent = kind;
        const divider = document.createElement('div');
        divider.className = 'wf-divider-line';
        const body = document.createElement('div');
        body.className = 'wf-mono wf-muted';
        body.style.whiteSpace = 'pre-wrap';
        body.textContent = detail;
        const actions = document.createElement('div');
        actions.className = 'wf-prop-actions';
        actions.innerHTML = `<button class="wf-row-action" data-act="locate-selected">定位</button><button class="wf-row-action" data-act="delete">删除</button>`;
        selectedCardEl.append(head, divider, body, actions);
    };

    const renderAgent = (): void => {
        agentLogEl.innerHTML = '';
        for (const line of agentLog) {
            const el = document.createElement('div');
            el.className = 'wf-chat-line';
            el.textContent = line;
            agentLogEl.appendChild(el);
        }
        agentLogEl.scrollTop = agentLogEl.scrollHeight;
    };
    const sendAgent = (): void => {
        const text = agentInputEl.value.trim();
        if (!text) return;
        agentLog.push(`你：${text}`);
        const selected = treeView.selectedId ? `选中 ${treeView.selectedId.slice(0, 6)}…` : '未选中元素';
        let reply = `当前共 ${tree.nodes.count} 个节点、${tree.links.count} 条连线，${selected}。`;
        if (/运行|run/i.test(text)) {
            const states = tasks.map(t => `${t.title}:${t.state}`).join('，') || '暂无运行任务';
            reply += ` 任务状态：${states}。`;
        } else if (/节点|node/i.test(text)) {
            reply += ` 节点：${Array.from(treeView.nodeModels.values()).map(n => n.title).join('、')}。`;
        } else if (/缩放|zoom/i.test(text)) {
            reply += ` 当前缩放 ${statusZoomEl.textContent}。`;
        }
        agentLog.push(`助手：${reply}`);
        if (agentLog.length > 60) agentLog.splice(0, agentLog.length - 60);
        agentInputEl.value = '';
        renderAgent();
    };

    const renderMcp = (): void => {
        mcpListEl.innerHTML = '';
        for (const server of mcpServers) {
            const row = document.createElement('div');
            row.className = 'wf-log-entry';
            row.innerHTML = `<span class="wf-text-primary"></span> <span class="wf-muted"></span> <span class="wf-success-text">· ${server.tools} tools</span>`;
            (row.querySelector('.wf-text-primary') as HTMLElement).textContent = server.name;
            (row.querySelector('.wf-muted') as HTMLElement).textContent = server.state;
            mcpListEl.appendChild(row);
        }
        const summary = query('#veloxdev-ts-mcp-summary');
        summary.textContent = `存活 ${mcpServers.length}`;
    };

    const captureState = (): WorkflowSnapshot => {
        const scale = tree.layout.scale;
        const nodes = Array.from(tree.nodes as Iterable<any>).map(node => {
            const world = node.anchor.expand(scale);
            return {
                key: node.runtimeId,
                data: {
                    title: node.title, icon: node.icon, color: node.color, desc: node.desc, endpoint: node.endpoint,
                    status: node.status, statusKind: node.statusKind, lastResult: node.lastResult, latency: node.latency,
                    apiKey: node.apiKey, x: world.horizontal, y: world.vertical,
                } as NodeSnapshot,
            };
        });
        const links = Array.from(tree.links as Iterable<any>).map(link => ({
            fromKey: link.sender?.parent?.runtimeId ?? '',
            toKey: link.receiver?.parent?.runtimeId ?? '',
        })).filter(l => l.fromKey && l.toKey);
        return { nodes, links };
    };
    const pushHistory = (): void => {
        if (suppressHistory) return;
        try {
            history = history.slice(0, historyIndex + 1);
            history.push(JSON.stringify(captureState()));
            if (history.length > 60) history.shift();
            historyIndex = history.length - 1;
        } catch { /* best effort */ }
    };

    const addSlot = (node: Any, role: 'input' | 'output', x: number, y: number): Any => {
        const slot = new SlotComponent() as Any;
        slot.parent = node;
        slot.channel = SlotChannel.MultipleBoth;
        slot.portRole = role;
        slot.anchor = new Anchor(x, y, 0).collapse(tree.layout.scale);
        node.slots.add(slot);
        slot.initializeWorkflow();
        treeView.registerSlot(slot);
        return slot;
    };
    const cloneSlots = (source: Any, target: Any, dx: number, dy: number): void => {
        const sourceSlots = Array.from(source.slots as Iterable<Any>);
        const targetSlots = Array.from(target.slots as Iterable<Any>);
        const delta = new Anchor(dx, dy, 0).collapse(tree.layout.scale);
        while (targetSlots.length > sourceSlots.length) {
            const extra = targetSlots.pop();
            treeView.unregisterSlot(extra.runtimeId);
            target.slots.remove(extra);
        }
        for (let i = 0; i < sourceSlots.length; i++) {
            const from = sourceSlots[i];
            const anchor = new Anchor(from.anchor.horizontal + delta.horizontal, from.anchor.vertical + delta.vertical, from.anchor.layer);
            let slot = targetSlots[i];
            if (!slot) {
                const world = anchor.expand(tree.layout.scale);
                slot = addSlot(target, from.portRole ?? 'input', world.horizontal, world.vertical);
                slot.channel = from.channel;
                slot.anchor = anchor;
                treeView.applySlotAnchor(slot.runtimeId, anchor);
                continue;
            }
            slot.channel = from.channel;
            slot.portRole = from.portRole;
            slot.anchor = anchor;
            treeView.slotViews.get(slot.runtimeId)?.render();
            treeView.applySlotAnchor(slot.runtimeId, anchor);
        }
    };
    const makeNode = (def: ApiDef, title: string, x: number, y: number, override?: Partial<NodeSnapshot>): Any => {
        const node = new NodeComponent() as Any;
        node.title = override?.title ?? title;
        node.icon = override?.icon ?? def.icon;
        node.color = override?.color ?? def.color;
        node.desc = override?.desc ?? def.desc;
        node.endpoint = override?.endpoint ?? def.endpoint;
        node.status = override?.status ?? 'idle';
        node.statusKind = override?.statusKind ?? 'idle';
        node.lastResult = override?.lastResult ?? '尚未执行';
        node.latency = override?.latency ?? null;
        node.apiKey = override?.apiKey ?? def.key;
        node.anchor = new Anchor(x, y, 0);
        node.size = new Size(NODE_W, NODE_H);
        node.designWidth = NODE_W;
        node.designHeight = NODE_H;
        node.parent = tree;
        tree.nodes.add(node);
        node.initializeWorkflow();
        addSlot(node, 'input', x + 11, y + 108);
        addSlot(node, 'output', x + NODE_W - 19, y + 108);
        treeView.registerNode(node, target => { void runNode(target); });
        return node;
    };
    const defFor = (key: string): ApiDef => API_DEFS.find(d => d.key === key) ?? API_DEFS[0];
    const addLinkBetween = (fromNode: Any, toNode: Any): Any | null => {
        const existing = Array.from(tree.links as Iterable<any>).some(l => l.sender?.parent === fromNode && l.receiver?.parent === toNode);
        if (existing || fromNode === toNode) return null;
        const link = tree.connect(fromNode.slots.get(1), toNode.slots.get(0));
        treeView.registerLink(link);
        return link;
    };

    const setToolStatus = (text: string): void => {
        const el = document.getElementById('veloxdev-ts-tool-status');
        if (el) el.textContent = text;
    };
    const updateToolGhost = (clientX: number, clientY: number): void => {
        if (!toolGhost || !activeTool) return;
        const stageRect = stage.getBoundingClientRect();
        const zoom = treeView.zoomFactor;
        const visW = NODE_W * zoom, visH = NODE_H * zoom;
        toolGhost.style.left = `${clientX - stageRect.left - visW / 2}px`;
        toolGhost.style.top = `${clientY - stageRect.top - visH / 2}px`;
        toolGhost.style.width = `${visW}px`;
        toolGhost.style.height = `${visH}px`;
        const card = toolGhost.querySelector('.wf-tool-ghost-card') as HTMLElement | null;
        if (card) card.style.transform = `scale(${zoom})`;
    };
    const clearToolDrag = (): void => {
        window.removeEventListener('pointermove', toolMove);
        window.removeEventListener('pointerup', toolUp);
        window.removeEventListener('pointercancel', toolCancel);
        window.removeEventListener('keydown', toolKeyEscape);
        toolGhost?.remove();
        toolGhost = null;
        activeToolRow?.classList.remove('selected');
        activeTool = null;
        activeToolRow = null;
        setToolStatus('拖动工具到画布创建节点 · 节点标题区可拖动');
    };
    const toolMove = (e: PointerEvent): void => updateToolGhost(e.clientX, e.clientY);
    const toolCancel = (): void => { clearToolDrag(); setStatus('已取消创建节点'); };
    const toolKeyEscape = (e: KeyboardEvent): void => { if (e.key === 'Escape') { e.preventDefault(); toolCancel(); } };
    const toolUp = (e: PointerEvent): void => {
        const def = activeTool;
        const stageRect = stage.getBoundingClientRect();
        const inside = e.clientX >= stageRect.left && e.clientX <= stageRect.right && e.clientY >= stageRect.top && e.clientY <= stageRect.bottom;
        clearToolDrag();
        if (!def || !inside) { setStatus('已取消创建节点'); return; }
        const contentRect = treeView.contentEl.getBoundingClientRect();
        const scale = Math.max(0.05, tree.layout.scale.horizontal || 1);
        const worldX = (e.clientX - contentRect.left) * scale - NODE_W / 2;
        const worldY = (e.clientY - contentRect.top) * scale - NODE_H / 2;
        const node = makeNode(def, def.title, worldX, worldY);
        treeView.selectNode(node.runtimeId);
        void refreshView().then(() => {
            pushHistory();
            appendLog('info', '节点库', `已拖入创建 ${def.title}`, node.runtimeId);
            setStatus(`已创建 ${def.title}`);
        });
    };
    const startToolDrag = (def: ApiDef, row: HTMLElement, e: PointerEvent): void => {
        if (e.button !== 0) return;
        e.preventDefault();
        e.stopPropagation();
        clearToolDrag();
        activeTool = def;
        activeToolRow = row;
        row.classList.add('selected');
        setToolStatus(`拖到画布松手创建 · ${def.title}`);
        const ghost = document.createElement('div');
        ghost.className = 'wf-tool-ghost';
        ghost.style.borderColor = def.color;
        ghost.innerHTML = `<div class="wf-tool-ghost-card" style="width:${NODE_W}px;height:${NODE_H}px;"><span class="wf-tool-ghost-accent" style="background:${def.color};"></span><div class="wf-tool-ghost-body"><span class="wf-tool-ghost-title"></span><span class="wf-tool-ghost-desc"></span><span class="wf-tool-ghost-chip" style="border-color:${def.color};">松手创建</span></div></div>`;
        (ghost.querySelector('.wf-tool-ghost-title') as HTMLElement).textContent = def.title;
        (ghost.querySelector('.wf-tool-ghost-desc') as HTMLElement).textContent = def.desc;
        stage.appendChild(ghost);
        toolGhost = ghost;
        updateToolGhost(e.clientX, e.clientY);
        window.addEventListener('pointermove', toolMove);
        window.addEventListener('pointerup', toolUp);
        window.addEventListener('pointercancel', toolCancel);
        window.addEventListener('keydown', toolKeyEscape);
    };

    const clearSelectionFrame = (): void => {
        if (selectionFrameEl) selectionFrameEl.style.display = 'none';
        if (selectionBlockerEl) selectionBlockerEl.style.display = 'none';
        for (const view of treeView.nodeViews.values()) {
            ((view as Any).element as HTMLElement | null)?.classList.remove('veloxdev-ts-group-selected');
        }
        for (const view of treeView.slotViews.values()) {
            ((view as Any).element as HTMLElement | null)?.classList.remove('veloxdev-ts-group-selected');
        }
    };
    const noteBlankPointerDown = (e: PointerEvent): boolean => {
        if (e.button !== 0 && e.button !== 2) return false;
        const now = performance.now();
        const isDouble = !!lastBlankDown
            && now - lastBlankDown.time <= 450
            && Math.abs(e.clientX - lastBlankDown.x) <= 6
            && Math.abs(e.clientY - lastBlankDown.y) <= 6;
        if (isDouble) {
            lastBlankDown = null;
            return true;
        }
        lastBlankDown = { time: now, x: e.clientX, y: e.clientY };
        return false;
    };
    const nodesLocalRect = (nodes: Any[]): { x: number; y: number; width: number; height: number } | null => {
        let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
        for (const node of nodes) {
            if (!node) continue;
            const a = node.anchor, s = node.size;
            left = Math.min(left, a.horizontal); top = Math.min(top, a.vertical);
            right = Math.max(right, a.horizontal + s.width); bottom = Math.max(bottom, a.vertical + s.height);
        }
        if (!Number.isFinite(left)) return null;
        const pad = 12;
        return { x: left - pad, y: top - pad, width: right - left + pad * 2, height: bottom - top + pad * 2 };
    };
    const selectionFrameLocalRect = (): { x: number; y: number; width: number; height: number } | null => {
        const ids = Array.from(treeView.selectedNodeIds);
        if (ids.length < 2) return null;
        const nodes = ids.map(id => treeView.nodeModels.get(id)).filter(Boolean);
        return nodesLocalRect(nodes);
    };
    const syncSelectionVisuals = (): void => {
        const rect = selectionFrameLocalRect();
        if (!rect) { clearSelectionFrame(); return; }
        const frameX = rect.x, frameY = rect.y, frameW = rect.width, frameH = rect.height;
        if (!selectionFrameEl || !selectionBlockerEl) {
            selectionFrameEl = document.createElement('div');
            selectionFrameEl.className = 'wf-selection-frame';
            selectionBlockerEl = document.createElement('div');
            selectionBlockerEl.className = 'wf-selection-frame-blocker';
            selectionBlockerEl.dataset.veloxdevGroupDrag = 'true';
            selectionBlockerEl.addEventListener('pointerdown', e => {
                if (e.button === 0 || e.button === 2) {
                    dismissMenu();
                    const isDouble = noteBlankPointerDown(e);
                    if (e.button === 2) {
                        if (isDouble) {
                            e.preventDefault();
                            e.stopPropagation();
                            treeView.clearSelection();
                            setStatus('已清空组选');
                            suppressContextMenuUntil = performance.now() + 100;
                        }
                        return;
                    }
                    e.preventDefault();
                    e.stopPropagation();
                    if (isDouble) {
                        treeView.clearSelection();
                        setStatus('已清空组选');
                        return;
                    }
                }
                if (e.button !== 0 || e.altKey) return;
                const nodes = Array.from(treeView.selectedNodeIds).map(id => treeView.nodeModels.get(id)).filter(Boolean);
                const chain = treeView.clearOverflowRequest().catch(() => undefined);
                const origin = currentViewportOrigin();
                groupDrag = {
                    nodes, lastX: e.clientX, lastY: e.clientY,
                    snapshot: JSON.stringify(captureState()), chain,
                    viewportX: origin.x, viewportY: origin.y,
                };
                stage.classList.add('panning');
            });
            selectionBlockerEl.addEventListener('contextmenu', e => {
                e.preventDefault();
                e.stopPropagation();
                if (performance.now() < suppressContextMenuUntil) return;
                showMenu(e.clientX, e.clientY, [
                    { label: '删除组内所有成员', action: () => { void deleteSelectedNodes(); } },
                    { label: 'Fork 组内成员（含一样的连接关系）', action: () => { void forkSelection(); } },
                ], 'wf-layout-menu');
            });
            treeView.contentEl.append(selectionBlockerEl, selectionFrameEl);
        }
        selectionFrameEl.style.display = '';
        selectionBlockerEl.style.display = '';
        selectionFrameEl.style.left = `${frameX}px`;
        selectionFrameEl.style.top = `${frameY}px`;
        selectionFrameEl.style.width = `${frameW}px`;
        selectionFrameEl.style.height = `${frameH}px`;
        selectionBlockerEl.style.left = `${frameX}px`;
        selectionBlockerEl.style.top = `${frameY}px`;
        selectionBlockerEl.style.width = `${frameW}px`;
        selectionBlockerEl.style.height = `${frameH}px`;
        for (const [id, view] of treeView.nodeViews) {
            const el = (view as Any).element as HTMLElement | null;
            el?.classList.toggle('veloxdev-ts-group-selected', treeView.selectedNodeIds.has(id));
        }
        for (const [id, slot] of treeView.slotModels) {
            const ownerId = slot.parent?.runtimeId;
            const el = (treeView.slotViews.get(id) as Any)?.element as HTMLElement | null;
            el?.classList.toggle('veloxdev-ts-group-selected', treeView.selectedNodeIds.has(ownerId));
        }
    };

    const moveGroupNodes = (nodes: Any[], dx: number, dy: number): void => {
        const scale = tree.layout.scale;
        for (const node of nodes) {
            const world = node.anchor.expand(scale);
            node.anchor = new Anchor(world.horizontal + dx * scale.horizontal, world.vertical + dy * scale.vertical, world.layer);
            treeView.moveNodeVisual(node.runtimeId, node.anchor.horizontal, node.anchor.vertical);
            for (const slot of node.slots as any[]) {
                const anchor = slot.anchor;
                slot.anchor = new Anchor(anchor.horizontal + dx, anchor.vertical + dy, anchor.layer);
                treeView.applySlotAnchor(slot.runtimeId, slot.anchor);
            }
        }
    };
    const currentViewportOrigin = (): { x: number; y: number } => {
        const frame = treeView.lastFrame as Any;
        const scrollX = frame?.scrollX ?? treeView.scrollLeft;
        const scrollY = frame?.scrollY ?? treeView.scrollTop;
        const reserve = frame?.rulerReserve ?? ((treeView as Any).rulerReserve ?? 0);
        return { x: scrollX - reserve - (frame?.layoutX ?? 0), y: scrollY - reserve - (frame?.layoutY ?? 0) };
    };
    treeView.onOverflowApplied = result => {
        const drag = groupDrag ?? activeDrag;
        const frame = result.frame;
        if (!drag || !frame) return;
        const scrollX = result.scrollX ?? frame.scrollX ?? 0;
        const scrollY = result.scrollY ?? frame.scrollY ?? 0;
        const left = scrollX - frame.rulerReserve - frame.layoutX;
        const top = scrollY - frame.rulerReserve - frame.layoutY;
        const dx = left - drag.viewportX;
        const dy = top - drag.viewportY;
        if (Math.abs(dx) <= 1e-9 && Math.abs(dy) <= 1e-9) return;
        drag.viewportX = left;
        drag.viewportY = top;
        moveGroupNodes(drag.nodes, dx, dy);
        syncSelectionVisuals();
        const expected = groupDrag ? selectionFrameLocalRect() : nodesLocalRect(drag.nodes);
        drag.chain = drag.chain
            .then(() => (expected ? treeView.updateOverflowExpected(expected) : undefined))
            .then(() => treeView.sync(treeView.viewW, treeView.viewH))
            .then(() => treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes: true, includeLinks: true }))
            .then(() => undefined, () => undefined);
    };

    const renderPalette = (): void => {
        paletteEl.innerHTML = '';
        const groupTitle = document.createElement('div');
        groupTitle.className = 'wf-tool-group-title';
        groupTitle.innerHTML = `<span>Web API 调试节点</span><span class="wf-micro">${API_DEFS.length} 项</span>`;
        paletteEl.appendChild(groupTitle);
        for (const def of API_DEFS) {
            const row = document.createElement('div');
            row.className = 'wf-tool-row';
            row.title = `添加 ${def.title}`;
            row.innerHTML = `<span class="wf-tool-accent" style="background:${def.color}"></span><span class="wf-tool-text"><span class="wf-tool-title">${def.title}</span><span class="wf-tool-desc">${def.desc}</span></span><span class="wf-tool-size">${def.size}</span>`;
            row.addEventListener('pointerdown', e => startToolDrag(def, row, e));
            paletteEl.appendChild(row);
        }
        const status = document.createElement('div');
        status.className = 'wf-tool-status';
        status.id = 'veloxdev-ts-tool-status';
        status.textContent = '拖动工具到画布创建节点 · 节点标题区可拖动';
        paletteEl.appendChild(status);
    };

    const refreshView = async (includeNodes = true, includeLinks = true): Promise<void> => {
        await treeView.sync(treeView.viewW, treeView.viewH);
        await treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes, includeLinks });
        updateCounts();
        renderElements();
        renderRuns();
        renderSelected();
        renderCompiled();
        updateInfo();
    };

    const renderElements = (): void => {
        elementsEl.innerHTML = '';
        const rows: { label: string; kind: 'nodes' | 'slots' | 'links'; id: string; selected: boolean; nodeId?: string; entry: Any }[] = [];
        if (elementTab === 'nodes') {
            for (const [id, node] of treeView.nodeModels) rows.push({ label: node.title ?? 'Node', kind: 'nodes', id, selected: treeView.selectedNodeIds.has(id), nodeId: id, entry: node });
        } else if (elementTab === 'slots') {
            for (const [id, slot] of treeView.slotModels) {
                const parent = slot.parent;
                const selected = parent && treeView.selectedNodeIds.has(parent.runtimeId);
                rows.push({ label: `${parent?.title ?? '?'} · ${slot.portRole ?? 'slot'}`, kind: 'slots', id, selected: !!selected, nodeId: parent?.runtimeId, entry: slot });
            }
        } else {
            for (const [id, link] of treeView.linkModels) {
                rows.push({ label: `${link.sender?.parent?.title ?? '?'} → ${link.receiver?.parent?.title ?? '?'}`, kind: 'links', id, selected: treeView.selectedLinkId === id, entry: link });
            }
        }
        if (rows.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'wf-element-empty';
            empty.textContent = '（空）';
            elementsEl.appendChild(empty);
        }
        for (const entry of rows) {
            const row = document.createElement('div');
            row.className = `wf-element-row ${entry.selected ? 'selected' : ''}`;
            row.innerHTML = `<span class="wf-element-label"></span><button class="wf-row-action" data-row-act="locate">Locate</button><button class="wf-row-action" data-row-act="delete">Delete</button>`;
            const label = row.querySelector('.wf-element-label') as HTMLElement;
            label.textContent = entry.label;
            label.title = entry.label;
            row.addEventListener('click', e => {
                if ((e.target as HTMLElement).closest('.wf-row-action')) return;
                if (entry.kind === 'links') treeView.selectLink(entry.id);
                else if (entry.nodeId) treeView.selectNode(entry.nodeId);
            });
            row.querySelector('[data-row-act="locate"]')?.addEventListener('click', e => {
                e.stopPropagation();
                if (entry.kind === 'nodes') treeView.selectNode(entry.id);
                else if (entry.kind === 'slots' && entry.nodeId) treeView.selectNode(entry.nodeId);
                else if (entry.kind === 'links') treeView.selectLink(entry.id);
                void locateSelected();
            });
            row.querySelector('[data-row-act="delete"]')?.addEventListener('click', async e => {
                e.stopPropagation();
                if (entry.kind === 'links') { treeView.selectLink(entry.id); await deleteLink(entry.id); }
                else if (entry.nodeId) { treeView.selectNode(entry.nodeId); await deleteSelection(); }
            });
            elementsEl.appendChild(row);
        }
        const status = elementStatusEl.querySelector('span');
        if (status) status.textContent = `节点 ${tree.nodes.count} · 插槽 ${treeView.slotModels.size} · 连线 ${tree.links.count}`;
    };

    const renderRuns = (): void => {
        runsEl.innerHTML = '';
        const running = tasks.filter(t => t.state === 'running' || t.state === 'paused').length;
        const done = tasks.filter(t => t.state === 'completed').length;
        runSummaryEl.textContent = `${running} 运行中 · ${done} 已完成`;
        if (tasks.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'wf-empty-hint';
            empty.textContent = '还没有任务。点击节点卡片的 Run，或在命令面板选择「运行全部节点」。';
            runsEl.appendChild(empty);
        }
        for (const task of tasks) {
            const row = document.createElement('div');
            row.className = `wf-run-row ${task.id === selectedTaskId ? 'selected' : ''}`;
            const elapsed = Math.max(0, Math.round((task.state === 'running' ? performance.now() : task.elapsed)));
            row.innerHTML = `<div class="wf-run-main"><div class="wf-run-title"><span class="wf-run-source"></span><span class="wf-run-root"></span></div><div class="wf-run-meta"><span class="wf-state"></span><span class="wf-micro">${timeNow()}</span><span class="wf-micro">${elapsed}ms</span></div><div class="wf-run-progress"></div></div><div class="wf-run-actions"></div>`;
            (row.querySelector('.wf-run-source') as HTMLElement).textContent = task.source;
            (row.querySelector('.wf-run-root') as HTMLElement).textContent = task.title;
            (row.querySelector('.wf-state') as HTMLElement).textContent = task.state;
            (row.querySelector('.wf-run-progress') as HTMLElement).textContent = task.progress;
            const actions = row.querySelector('.wf-run-actions') as HTMLElement;
            const addAction = (label: string, act: string): void => {
                const btn = document.createElement('button');
                btn.className = 'wf-row-action';
                btn.textContent = label;
                btn.dataset.runAct = act;
                btn.addEventListener('click', e => { e.stopPropagation(); void runAction(task, act); });
                actions.appendChild(btn);
            };
            if (task.state === 'running') addAction('暂停', 'pause');
            if (task.state === 'paused') addAction('继续', 'resume');
            if (task.state === 'running' || task.state === 'paused') addAction('停止', 'stop');
            if (task.state === 'completed' || task.state === 'failed' || task.state === 'stopped') addAction('运行', 'start');
            addAction('移除', 'remove');
            row.addEventListener('click', () => {
                selectedTaskId = task.id;
                if (task.nodeId && treeView.nodeModels.has(task.nodeId)) treeView.selectNode(task.nodeId);
                renderRuns(); renderOutput();
            });
            runsEl.appendChild(row);
        }
        renderOutput();
    };

    const runAction = async (task: RunTask, act: string): Promise<void> => {
        if (act === 'pause' && task.state === 'running') { task.state = 'paused'; task.progress = '已暂停'; }
        else if (act === 'resume' && task.state === 'paused') { task.state = 'running'; task.progress = '继续运行…'; }
        else if (act === 'stop' && (task.state === 'running' || task.state === 'paused')) {
            task.state = 'stopped'; task.elapsed = performance.now() - task.startedAt; task.progress = '已停止';
        } else if (act === 'remove') {
            const idx = tasks.findIndex(t => t.id === task.id);
            if (idx >= 0) tasks.splice(idx, 1);
            if (selectedTaskId === task.id) selectedTaskId = null;
        } else if (act === 'start') {
            const node = task.nodeId ? treeView.nodeModels.get(task.nodeId) : null;
            if (!node) { setStatus('节点已不存在'); return; }
            await runNode(node, task.source);
            return;
        }
        renderRuns(); renderCompiled();
    };

    const locateSelected = async (): Promise<void> => {
        const ids = Array.from(treeView.selectedNodeIds);
        if (ids.length > 0) {
            const node = treeView.nodeModels.get(ids[0]);
            if (!node) return;
            const anchor = node.anchor, size = node.size;
            await treeView.centerOn(anchor.horizontal + size.width / 2, anchor.vertical + size.height / 2);
            setStatus(`已定位 ${node.title}`);
            return;
        }
        if (treeView.selectedLinkId) {
            const link = treeView.linkModels.get(treeView.selectedLinkId);
            if (!link) return;
            const a = link.sender?.anchor, b = link.receiver?.anchor;
            if (a && b) {
                await treeView.centerOn((a.horizontal + b.horizontal) / 2, (a.vertical + b.vertical) / 2);
                setStatus('已定位连线');
            }
        }
    };

    const runNode = async (node: Any, source = '手动'): Promise<void> => {
        const def = API_DEFS.find(d => d.key === node.apiKey);
        if (!def) return;
        const existing = tasks.find(t => t.nodeId === node.runtimeId && (t.state === 'running' || t.state === 'paused'));
        if (existing) return;
        const task: RunTask = {
            id: `task-${runSeq++}`, nodeId: node.runtimeId, title: node.title, source,
            state: 'running', startedAt: performance.now(), elapsed: 0, progress: `${def.endpoint} 请求中…`, detail: '',
        };
        tasks.unshift(task);
        selectedTaskId = task.id;
        if (tasks.length > 40) tasks.length = 40;
        node.statusKind = 'running';
        node.status = 'running…';
        treeView.renderNode(node.runtimeId);
        setStatus(`运行 ${node.title}…`, 'running');
        appendLog('run', node.title, `${def.endpoint} 请求中…`, node.runtimeId);
        renderRuns();
        const started = performance.now();
        try {
            const result = await def.run({ tree });
            const latency = Math.max(1, Math.round(performance.now() - started));
            if (task.state === 'stopped') return;
            task.state = 'completed';
            task.elapsed = performance.now() - task.startedAt;
            task.progress = result;
            node.statusKind = 'ok';
            node.status = result;
            node.lastResult = result;
            node.latency = latency;
            treeView.renderNode(node.runtimeId);
            appendLog('ok', node.title, `${result} · ${latency}ms`, node.runtimeId);
            setStatus(`${node.title} 完成 · ${latency}ms`);
        } catch (err) {
            if (task.state === 'stopped') return;
            const message = err instanceof Error ? err.message : String(err);
            task.state = 'failed';
            task.elapsed = performance.now() - task.startedAt;
            task.progress = `error: ${message}`;
            node.statusKind = 'error';
            node.status = `error: ${message}`;
            node.lastResult = node.status;
            node.latency = Math.round(performance.now() - started);
            treeView.renderNode(node.runtimeId);
            appendLog('error', node.title, node.status, node.runtimeId);
            setStatus(`${node.title} 失败`, 'failed');
        }
        renderRuns();
        renderSelected();
        renderCompiled();
        renderElements();
    };

    const restoreSnapshot = async (snapshot: WorkflowSnapshot): Promise<void> => {
        suppressHistory = true;
        try {
            const previous = tree.layout;
            const view = {
                originSize: previous.originSize.clone(),
                positiveOffset: previous.positiveOffset.clone(),
                negativeOffset: previous.negativeOffset.clone(),
                scale: previous.scale.clone(),
                viewportOffset: previous.viewportOffset.clone(),
                zoomCenter: previous.zoomCenter,
                collapsePivot: previous.collapsePivot.clone(),
                scrollX: treeView.scrollLeft,
                scrollY: treeView.scrollTop,
            };
            treeView.clearAll();
            dismissMenu();
            tree = new TreeComponent();
            tree.initializeWorkflow();
            tree.layout.originSize = view.originSize;
            tree.layout.positiveOffset = view.positiveOffset;
            tree.layout.negativeOffset = view.negativeOffset;
            tree.layout.scale = view.scale;
            tree.layout.viewportOffset = view.viewportOffset;
            tree.layout.zoomCenter = view.zoomCenter;
            tree.layout.collapsePivot = view.collapsePivot;
            tree.layout.update();
            (treeView as Any).scrollX = view.scrollX;
            (treeView as Any).scrollY = view.scrollY;
            treeView.bind(tree);
            const map = new Map<string, Any>();
            for (const item of snapshot.nodes) {
                const d = item.data;
                const node = makeNode(defFor(d.apiKey), d.title, d.x, d.y, d);
                map.set(item.key, node);
            }
            for (const link of snapshot.links) {
                const from = map.get(link.fromKey);
                const to = map.get(link.toKey);
                if (from && to) addLinkBetween(from, to);
            }
            treeView.clearSelection();
            await refreshView();
        } finally { suppressHistory = false; }
    };

    const deleteLink = async (linkId: string): Promise<void> => {
        const link = treeView.linkModels.get(linkId);
        if (!link) return;
        tree.links.remove(link);
        treeView.unregisterLink(linkId);
        treeView.clearLinkSelection();
        appendLog('info', '编辑', '已删除连线');
        await refreshView();
        pushHistory();
        setStatus('已删除连线');
    };
    const deleteSelectedNodes = async (): Promise<void> => {
        const ids = Array.from(treeView.selectedNodeIds);
        if (ids.length === 0) return;
        const allLinks = Array.from(tree.links as Iterable<any>);
        for (const id of ids) {
            const node = treeView.nodeModels.get(id);
            if (!node) continue;
            for (const link of allLinks) {
                if (link.sender?.parent === node || link.receiver?.parent === node) {
                    if (Array.from(tree.links as Iterable<any>).includes(link)) tree.links.remove(link);
                    treeView.unregisterLink(link.runtimeId);
                }
            }
            for (const slot of node.slots as any[]) treeView.unregisterSlot(slot.runtimeId);
            tree.nodes.remove(node);
            treeView.unregisterNode(id);
            appendLog('info', '编辑', `已删除节点 ${node.title}`);
        }
        treeView.clearSelection();
        await refreshView();
        pushHistory();
        setStatus('已删除选中对象');
    };
    const deleteSelection = async (): Promise<void> => {
        const linkId = treeView.selectedLinkId;
        if (linkId) { await deleteLink(linkId); return; }
        await deleteSelectedNodes();
    };

    const forkSelection = async (): Promise<void> => {
        const ids = Array.from(treeView.selectedNodeIds);
        if (ids.length === 0) { setStatus('请先选中要 Fork 的节点'); return; }
        const offset = 36;
        const map = new Map<string, Any>();
        const newIds: string[] = [];
        for (const id of ids) {
            const src = treeView.nodeModels.get(id);
            if (!src) continue;
            const world = src.anchor.expand(tree.layout.scale);
            const copy = makeNode(defFor(src.apiKey), src.title, world.horizontal + offset, world.vertical + offset, {
                title: src.title, icon: src.icon, color: src.color, desc: src.desc, endpoint: src.endpoint,
                status: 'idle', statusKind: 'idle', lastResult: '尚未执行', latency: null, apiKey: src.apiKey,
            });
            cloneSlots(src, copy, offset, offset);
            map.set(id, copy);
            newIds.push(copy.runtimeId);
        }
        for (const link of Array.from(tree.links as Iterable<any>)) {
            const fromNode = map.get(link.sender?.parent?.runtimeId ?? '');
            const toNode = map.get(link.receiver?.parent?.runtimeId ?? '');
            if (!fromNode || !toNode) continue;
            const fromIndex = Array.from(link.sender.parent.slots as Iterable<any>).indexOf(link.sender);
            const toIndex = Array.from(link.receiver.parent.slots as Iterable<any>).indexOf(link.receiver);
            const fromSlot = Array.from(fromNode.slots as Iterable<any>)[fromIndex];
            const toSlot = Array.from(toNode.slots as Iterable<any>)[toIndex];
            if (!fromSlot || !toSlot) continue;
            const exists = Array.from(tree.links as Iterable<any>).some(l => l.sender === fromSlot && l.receiver === toSlot);
            if (exists) continue;
            const copiedLink = tree.connect(fromSlot, toSlot);
            treeView.registerLink(copiedLink);
        }
        treeView.selectNodes(newIds);
        await refreshView();
        pushHistory();
        appendLog('info', '编辑', `已 Fork ${newIds.length} 个节点`);
    };

    let dragMoved = false;
    const finishConnection = async (sourceSlot: Any, upEvent: PointerEvent): Promise<void> => {
        treeView.endLinkPreview();
        const target = treeView.hitTestSlot(upEvent.clientX, upEvent.clientY);
        if (!target || target.portRole !== 'input' || target.parent === sourceSlot.parent) return;
        const link = addLinkBetween(sourceSlot.parent, target.parent);
        if (!link) return;
        await refreshView();
        pushHistory();
        appendLog('info', '连接', `${sourceSlot.parent.title} → ${target.parent.title}`);
        setStatus(`已连接 ${sourceSlot.parent.title} → ${target.parent.title}`);
    };

    const dismissMenu = (): void => {
        menuBackdrop?.remove(); menuBackdrop = null;
        menuEl?.remove(); menuEl = null;
    };
    const showMenu = (x: number, y: number, items: { label: string; action: () => void; danger?: boolean }[], kind: 'wf-layout-menu' | 'wf-link-menu' = 'wf-layout-menu'): void => {
        dismissMenu();
        const backdrop = document.createElement('div');
        backdrop.className = kind === 'wf-link-menu' ? 'wf-link-menu-backdrop' : 'wf-layout-menu-backdrop';
        backdrop.addEventListener('click', dismissMenu);
        backdrop.addEventListener('contextmenu', e => { e.preventDefault(); dismissMenu(); });
        const menu = document.createElement('div');
        menu.className = kind;
        menu.style.left = `${x}px`;
        menu.style.top = `${y}px`;
        for (const item of items) {
            const btn = document.createElement('button');
            btn.type = 'button';
            if (kind === 'wf-link-menu') btn.className = 'wf-link-menu-item';
            btn.textContent = item.label;
            btn.addEventListener('click', e => { e.stopPropagation(); dismissMenu(); item.action(); });
            menu.appendChild(btn);
        }
        document.body.append(backdrop, menu);
        menuBackdrop = backdrop; menuEl = menu;
    };

    treeView.onSelectionChange = () => { renderSelected(); renderElements(); syncSelectionVisuals(); };
    treeView.onFrame = () => updateInfo();
    const arrangeFrom = async (node: Any, traversal: 'Downstream' | 'Upstream' | 'Both'): Promise<void> => {
        try {
            const result = await treeView.arrange({
                nodeId: node.runtimeId,
                traversal,
                pinStartNode: true,
                positionTolerance: 8,
            });
            await refreshView();
            if (!result.dryRun && result.movedCount > 0) pushHistory();
            appendLog('info', '布局', `自动布局（${traversal}）：移动 ${result.movedCount} 个节点`);
            setStatus(`自动布局完成 · 移动 ${result.movedCount} 个节点`);
        } catch (err) {
            const message = err instanceof Error ? err.message : String(err);
            appendLog('error', '布局', `自动布局失败：${message}`);
            setStatus('自动布局失败', 'failed');
        }
    };
    treeView.onNodeContextMenu = (node, event) => {
        const inGroup = treeView.selectedNodeIds.has(node.runtimeId);
        const items: { label: string; action: () => void; danger?: boolean }[] = [
            { label: '运行节点', action: () => { void runNode(node); } },
            { label: '自动布局（下游）', action: () => { void arrangeFrom(node, 'Downstream'); } },
            { label: '自动布局（上游）', action: () => { void arrangeFrom(node, 'Upstream'); } },
            { label: '自动布局（双向）', action: () => { void arrangeFrom(node, 'Both'); } },
        ];
        // 右键未选中节点不进入组选通道，只提供节点自己的菜单；选中节点保持组选并给出组操作。
        if (inGroup) {
            items.push(
                { label: 'Fork 选中节点', action: () => { void forkSelection(); } },
                { label: '删除选中', action: () => { void deleteSelectedNodes(); } });
        }
        showMenu(event.clientX, event.clientY, items);
    };
    treeView.onLinkContextMenu = (link, event) => {
        treeView.selectLink(link.runtimeId);
        showMenu(event.clientX, event.clientY, [{ label: 'Delete', action: () => { void deleteLink(link.runtimeId); } }], 'wf-link-menu');
    };
    treeView.onNodeDragStart = (event, node) => {
        if (event.button !== 0 || event.altKey) return;
        const captureTarget = (event.currentTarget as Element | null) ?? null;
        const origin = currentViewportOrigin();
        const chain = treeView.clearOverflowRequest().catch(() => undefined);
        activeDrag = {
            nodes: [node], lastX: event.clientX, lastY: event.clientY,
            snapshot: JSON.stringify(captureState()), captureTarget, pointerId: event.pointerId,
            viewportX: origin.x, viewportY: origin.y, chain,
        };
        dragMoved = false;
        (captureTarget as HTMLElement | null)?.setPointerCapture?.(event.pointerId);
    };
    treeView.onSlotPointerDown = (event, slot) => {
        if (event.button !== 0 || slot.portRole !== 'output') return;
        const source = slot;
        treeView.beginLinkPreview(source, event.clientX, event.clientY);
        let done = false;
        const cleanup = (): void => {
            window.removeEventListener('pointermove', movePreview);
            window.removeEventListener('pointerup', upPreview);
            window.removeEventListener('pointercancel', upPreview);
            if (cancelConnectionPreview === cancel) cancelConnectionPreview = null;
        };
        const cancel = (): void => {
            if (done) return;
            done = true;
            cleanup();
            treeView.endLinkPreview();
            setStatus('已取消连接');
        };
        const movePreview = (e: PointerEvent): void => {
            treeView.updateLinkPreview(source, e.clientX, e.clientY);
            for (const el of Array.from(stage.querySelectorAll('.veloxdev-ts-slot.drop-target'))) el.classList.remove('drop-target');
            const target = treeView.hitTestSlot(e.clientX, e.clientY);
            if (target && target.portRole === 'input' && target.parent !== source.parent) {
                treeView.slotViews.get(target.runtimeId)?.element?.classList.add('drop-target');
            }
        };
        const upPreview = (e: PointerEvent): void => {
            if (done) return;
            done = true;
            cleanup();
            void finishConnection(source, e);
        };
        cancelConnectionPreview = cancel;
        window.addEventListener('pointermove', movePreview);
        window.addEventListener('pointerup', upPreview);
        window.addEventListener('pointercancel', upPreview);
    };

    const setSidebarPanel = (panel: 'explorer' | 'run' | 'mcp'): void => {
        sidebarPanel = panel;
        sidebarTitleEl.textContent = panel === 'explorer' ? '资源管理器' : panel === 'run' ? '运行任务' : 'MCP 服务器';
        for (const el of Array.from(app.querySelectorAll('[data-side-panel]'))) {
            (el as HTMLElement).classList.toggle('veloxdev-ts-hidden', (el as HTMLElement).dataset.sidePanel !== panel);
        }
        for (const btn of Array.from(app.querySelectorAll('.wf-activity-btn[data-panel]'))) {
            (btn as HTMLElement).classList.toggle('active', (btn as HTMLElement).dataset.panel === panel);
        }
    };
    const setMainTab = (tab: 'canvas' | 'output'): void => {
        mainTab = tab;
        for (const el of Array.from(app.querySelectorAll('[data-main-view]'))) {
            (el as HTMLElement).classList.toggle('veloxdev-ts-hidden', (el as HTMLElement).dataset.mainView !== tab);
        }
        for (const btn of Array.from(app.querySelectorAll('[data-tab]'))) {
            (btn as HTMLElement).classList.toggle('active', (btn as HTMLElement).dataset.tab === tab);
        }
        for (const btn of Array.from(app.querySelectorAll('.wf-activity-btn[data-act="toggle-output"]'))) {
            (btn as HTMLElement).classList.toggle('active', tab === 'output');
        }
    };
    const setInspectorTab = (tab: 'properties' | 'agent'): void => {
        inspectorTab = tab;
        for (const el of Array.from(app.querySelectorAll('[data-inspector-panel]'))) {
            (el as HTMLElement).classList.toggle('veloxdev-ts-hidden', (el as HTMLElement).dataset.inspectorPanel !== tab);
        }
        for (const btn of Array.from(app.querySelectorAll('[data-itab]'))) {
            if (btn.classList.contains('wf-panel-tab') || btn.classList.contains('wf-activity-btn')) {
                btn.classList.toggle('active', (btn as HTMLElement).dataset.itab === tab);
            }
        }
        if (tab === 'agent') renderAgent();
    };
    const resetZoom = async (): Promise<void> => {
        for (let i = 0; i < 24; i++) {
            const scale = treeView.scaleX;
            if (Math.abs(scale - 1) < 0.005) break;
            await treeView.zoomBy(scale > 1 ? 120 : -120, treeView.scrollLeft, treeView.scrollTop, treeView.viewW, treeView.viewH);
        }
    };
    const setMinimapVisible = (visible: boolean): void => {
        minimapVisible = visible;
        treeView.setMinimapVisible(visible);
        minimapToggle.checked = visible;
        setStatus(visible ? '已显示小地图' : '已隐藏小地图');
    };

    const actions: Record<string, () => void | Promise<void>> = {
        save: () => {
            localStorage.setItem(STORAGE_KEY, JSON.stringify(captureState()));
            appendLog('info', '文件', `已保存到 localStorage（${tree.nodes.count} 节点）`);
            setStatus('已保存工作流');
        },
        load: async () => {
            const raw = localStorage.getItem(STORAGE_KEY);
            if (!raw) { appendLog('error', '文件', '没有已保存的工作流'); setStatus('没有已保存的工作流', 'failed'); return; }
            try {
                await restoreSnapshot(JSON.parse(raw) as WorkflowSnapshot);
                history = [JSON.stringify(captureState())];
                historyIndex = 0;
                appendLog('info', '文件', '已加载工作流');
                setStatus('已加载工作流');
            } catch (err) {
                appendLog('error', '文件', `加载失败：${err instanceof Error ? err.message : String(err)}`);
            }
        },
        reset: () => { void start(); },
        undo: async () => {
            if (historyIndex <= 0) { setStatus('没有可撤销的操作'); return; }
            try {
                const snapshot = JSON.parse(history[historyIndex - 1]) as WorkflowSnapshot;
                await restoreSnapshot(snapshot);
                historyIndex--;
                appendLog('info', '编辑', '已撤销');
                setStatus('已撤销');
            } catch (err) {
                const message = err instanceof Error ? err.message : String(err);
                appendLog('error', '编辑', `撤销失败：${message}`);
                setStatus('撤销失败', 'failed');
            }
        },
        redo: async () => {
            if (historyIndex >= history.length - 1) { setStatus('没有可重做的操作'); return; }
            try {
                const snapshot = JSON.parse(history[historyIndex + 1]) as WorkflowSnapshot;
                await restoreSnapshot(snapshot);
                historyIndex++;
                appendLog('info', '编辑', '已重做');
                setStatus('已重做');
            } catch (err) {
                const message = err instanceof Error ? err.message : String(err);
                appendLog('error', '编辑', `重做失败：${message}`);
                setStatus('重做失败', 'failed');
            }
        },
        delete: () => deleteSelection(),
        fork: () => forkSelection(),
        fit: () => treeView.fitView(),
        'zoom-reset': () => resetZoom(),
        minimap: () => setMinimapVisible(!minimapVisible),
        'toggle-output': () => setMainTab(mainTab === 'output' ? 'canvas' : 'output'),
        'clear-log': () => { logEntries.length = 0; renderOutput(); },
        'clear-runs': () => {
            for (let i = tasks.length - 1; i >= 0; i--) {
                if (tasks[i].state !== 'running' && tasks[i].state !== 'paused') tasks.splice(i, 1);
            }
            renderRuns();
        },
        'reload-mcp': () => {
            appendLog('info', 'MCP', `已重载 ${mcpServers.length} 个本地调试服务`);
            renderMcp();
            setStatus('MCP 服务已重载');
        },
        'locate-selected': () => locateSelected(),
        'agent-send': () => sendAgent(),
        'run-all': () => runAllNodes(),
        'run-selected': () => runSelectedNodes(),
        about: () => {
            appendLog('info', '关于', 'VeloxDev TypeScript · Core.WebAssembly JSExport host');
            setStatus('VeloxDev Workflow TypeScript Demo');
        },
    };
    const runAllNodes = async (): Promise<void> => {
        for (const node of Array.from(tree.nodes as Iterable<any>)) await runNode(node, '全部');
        setStatus('全部节点执行完成');
    };
    const runSelectedNodes = async (): Promise<void> => {
        const nodes = Array.from(treeView.selectedNodeIds).map(id => treeView.nodeModels.get(id)).filter(Boolean);
        if (nodes.length === 0) { setStatus('未选中节点'); return; }
        for (const node of nodes) await runNode(node, '选中');
    };

    const closeDetails = (target: HTMLElement | null): void => {
        const details = target?.closest('details') as HTMLDetailsElement | null;
        if (details) details.open = false;
        for (const el of Array.from(app.querySelectorAll('details[open]'))) (el as HTMLDetailsElement).open = false;
    };
    app.addEventListener('click', e => {
        const target = e.target as HTMLElement;
        const panelBtn = target.closest('[data-panel]') as HTMLElement | null;
        if (panelBtn) { setSidebarPanel(panelBtn.dataset.panel as 'explorer' | 'run' | 'mcp'); closeDetails(panelBtn); return; }
        const tabBtn = target.closest('[data-tab]') as HTMLElement | null;
        if (tabBtn) { setMainTab(tabBtn.dataset.tab as 'canvas' | 'output'); return; }
        const itabBtn = target.closest('[data-itab]') as HTMLElement | null;
        if (itabBtn) { setInspectorTab(itabBtn.dataset.itab as 'properties' | 'agent'); closeDetails(itabBtn); return; }
        const etabBtn = target.closest('[data-etab]') as HTMLElement | null;
        if (etabBtn) {
            elementTab = etabBtn.dataset.etab as 'nodes' | 'slots' | 'links';
            for (const b of Array.from(app.querySelectorAll('[data-etab]'))) (b as HTMLElement).classList.toggle('active', b === etabBtn);
            renderElements();
            return;
        }
        const actBtn = target.closest('[data-act]') as HTMLElement | null;
        if (actBtn) {
            const action = actions[actBtn.dataset.act ?? ''];
            if (action) void action();
            closeDetails(actBtn);
        }
    });

    const keydown = (e: KeyboardEvent): void => {
        const t = e.target as HTMLElement | null;
        const typing = !!t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT' || t.isContentEditable);
        if ((e.ctrlKey || e.metaKey) && e.shiftKey && e.key.toLowerCase() === 'p') {
            e.preventDefault();
            closeDetails(null);
            const cmd = app.querySelector('#veloxdev-ts-command') as HTMLDetailsElement | null;
            if (cmd) cmd.open = true;
            return;
        }
        if (e.key === ' ' && !typing) { spacePressed = true; stage.classList.add('space-pan'); }
        if (e.key === 'Escape') {
            e.preventDefault();
            if (cancelActiveStep()) return;
            dismissMenu(); closeDetails(null); setMainTab('canvas');
            void treeView.escape().then(result => {
                if (result.action !== 1) treeView.clearLinkSelection();
                if (result.action === 2) {
                    renderSelected();
                    setStatus('已清空组选');
                }
            }).catch(() => undefined);
            return;
        }
        if (typing) {
            if (e.key === 'Enter' && t === agentInputEl) sendAgent();
            return;
        }
        if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); void deleteSelection(); return; }
        if (!(e.ctrlKey || e.metaKey)) return;
        const key = e.key.toLowerCase();
        if (e.shiftKey && key === 'z') { e.preventDefault(); void actions.redo(); return; }
        if (e.shiftKey) return;
        if (key === 's') { e.preventDefault(); void actions.save(); }
        else if (key === 'o') { e.preventDefault(); void actions.load(); }
        else if (key === 'z') { e.preventDefault(); void actions.undo(); }
        else if (key === 'y') { e.preventDefault(); void actions.redo(); }
    };
    const keyup = (e: KeyboardEvent): void => {
        if (e.key === ' ') { spacePressed = false; stage.classList.remove('space-pan'); }
    };

    let pan: { lastX: number; lastY: number } | null = null;
    let marqueeStart: { clientX: number; clientY: number } | null = null;
    const clearMarquee = (): void => {
        marqueeEl?.remove(); marqueeEl = null;
        marqueeBlockerEl?.remove(); marqueeBlockerEl = null;
        marqueeStart = null;
    };
    const finishGroupDrag = (): void => {
        if (!groupDrag) return;
        const snapshot = groupDrag.snapshot;
        const dragging = groupDrag;
        groupDrag = null;
        stage.classList.remove('panning');
        void dragging.chain.then(() => treeView.clearOverflowRequest()).catch(() => undefined);
        if (JSON.stringify(captureState()) !== snapshot) {
            pushHistory();
            setStatus('已移动选中组');
        }
    };
    const finishActiveDrag = (): void => {
        if (!activeDrag) return;
        const snapshot = activeDrag.snapshot;
        const captureTarget = activeDrag.captureTarget;
        const pointerId = activeDrag.pointerId;
        const dragging = activeDrag;
        activeDrag = null;
        try { captureTarget?.releasePointerCapture?.(pointerId); } catch { /* pointer already released */ }
        void dragging.chain.then(() => treeView.clearOverflowRequest()).catch(() => undefined);
        if (dragMoved && JSON.stringify(captureState()) !== snapshot) {
            pushHistory();
            setStatus('已移动节点');
        }
    };
    const cancelActiveStep = (): boolean => {
        if (menuEl || menuBackdrop) { dismissMenu(); return true; }
        if (activeTool) { toolCancel(); return true; }
        if (cancelConnectionPreview) { cancelConnectionPreview(); return true; }
        if (marqueeStart) { clearMarquee(); setStatus('已取消框选'); return true; }
        if (groupDrag) { finishGroupDrag(); return true; }
        if (activeDrag) { finishActiveDrag(); return true; }
        return false;
    };
    const move = (e: PointerEvent): void => {
        if (groupDrag) {
            const drag = groupDrag;
            const dx = e.clientX - drag.lastX;
            const dy = e.clientY - drag.lastY;
            if (dx === 0 && dy === 0) return;
            drag.lastX = e.clientX;
            drag.lastY = e.clientY;
            moveGroupNodes(drag.nodes, dx, dy);
            syncSelectionVisuals();
            const expected = selectionFrameLocalRect();
            drag.chain = drag.chain
                .then(() => treeView.sync(treeView.viewW, treeView.viewH))
                .then(() => treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes: true, includeLinks: true }))
                .then(() => (expected ? treeView.overflow(expected, 3, { kind: 'group-drag' }) : undefined))
                .then(() => undefined, () => undefined);
            return;
        }
        if (activeDrag) {
            const dx = e.clientX - activeDrag.lastX;
            const dy = e.clientY - activeDrag.lastY;
            if (dx === 0 && dy === 0) return;
            activeDrag.lastX = e.clientX;
            activeDrag.lastY = e.clientY;
            dragMoved = true;
            const scale = tree.layout.scale;
            for (const node of activeDrag.nodes) {
                const world = node.anchor.expand(scale);
                node.anchor = new Anchor(world.horizontal + dx * scale.horizontal, world.vertical + dy * scale.vertical, world.layer);
                treeView.moveNodeVisual(node.runtimeId, node.anchor.horizontal, node.anchor.vertical);
                for (const slot of node.slots as any[]) {
                    const anchor = slot.anchor;
                    slot.anchor = new Anchor(anchor.horizontal + dx, anchor.vertical + dy, anchor.layer);
                    treeView.applySlotAnchor(slot.runtimeId, slot.anchor);
                }
            }
            const expected = nodesLocalRect(activeDrag.nodes);
            activeDrag.chain = activeDrag.chain
                .then(() => treeView.sync(treeView.viewW, treeView.viewH))
                .then(() => treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes: true, includeLinks: true }))
                .then(() => (expected ? treeView.overflow(expected, 3, { kind: 'node-drag' }) : undefined))
                .then(() => undefined, () => undefined);
            return;
        }
        if (pan) {
            const dx = e.clientX - pan.lastX;
            const dy = e.clientY - pan.lastY;
            pan.lastX = e.clientX;
            pan.lastY = e.clientY;
            void treeView.panBy(-dx, -dy, treeView.scrollLeft, treeView.scrollTop);
            return;
        }
        if (marqueeStart && marqueeEl) {
            const stageRect = stage.getBoundingClientRect();
            const x1 = Math.min(marqueeStart.clientX, e.clientX) - stageRect.left;
            const y1 = Math.min(marqueeStart.clientY, e.clientY) - stageRect.top;
            marqueeEl.style.left = `${x1}px`;
            marqueeEl.style.top = `${y1}px`;
            marqueeEl.style.width = `${Math.abs(e.clientX - marqueeStart.clientX)}px`;
            marqueeEl.style.height = `${Math.abs(e.clientY - marqueeStart.clientY)}px`;
        }
    };
    const up = (e: PointerEvent): void => {
        finishGroupDrag();
        finishActiveDrag();
        if (pan) pan = null;
        stage.classList.remove('panning');
        if (marqueeStart) {
            const start = marqueeStart;
            const rect = marqueeEl?.getBoundingClientRect();
            clearMarquee();
            if (rect && rect.width >= 3 && rect.height >= 3) {
                const ids: string[] = [];
                for (const [id, view] of treeView.nodeViews) {
                    const el = (view as Any).element as HTMLElement | null;
                    if (!el) continue;
                    const r = el.getBoundingClientRect();
                    if (r.left <= rect.right && r.right >= rect.left && r.top <= rect.bottom && r.bottom >= rect.top) ids.push(id);
                }
                treeView.selectNodes(ids);
                setStatus(ids.length ? `框选了 ${ids.length} 个节点` : '未框选到节点');
            } else if (Math.abs(e.clientX - start.clientX) < 3 && Math.abs(e.clientY - start.clientY) < 3) {
                treeView.clearSelection();
            }
        }
    };
    const stageDown = (e: PointerEvent): void => {
        dismissMenu();
        const target = e.target as HTMLElement;
        const blank = !target.closest('.veloxdev-ts-node') && !target.closest('.veloxdev-ts-slot')
            && !target.closest('button') && !target.closest('.veloxdev-ts-minimap')
            && !target.closest('.wf-selection-frame-blocker');
        if (blank && noteBlankPointerDown(e)) {
            e.preventDefault();
            e.stopPropagation();
            treeView.clearSelection();
            setStatus('已清空组选');
            suppressContextMenuUntil = performance.now() + 100;
            return;
        }
        if (e.button === 0 && e.altKey) {
            if (target.closest('button, input, .veloxdev-ts-minimap')) return;
            e.preventDefault();
            clearToolDrag();
            treeView.clearSelection();
            const stageRect = stage.getBoundingClientRect();
            marqueeStart = { clientX: e.clientX, clientY: e.clientY };
            marqueeEl = document.createElement('div');
            marqueeEl.className = 'wf-selection-marquee';
            marqueeEl.style.left = `${e.clientX - stageRect.left}px`;
            marqueeEl.style.top = `${e.clientY - stageRect.top}px`;
            marqueeEl.style.width = '0px';
            marqueeEl.style.height = '0px';
            marqueeBlockerEl = document.createElement('div');
            marqueeBlockerEl.className = 'wf-selection-blocker';
            marqueeBlockerEl.style.left = '0';
            marqueeBlockerEl.style.top = '0';
            marqueeBlockerEl.style.right = '0';
            marqueeBlockerEl.style.bottom = '0';
            stage.append(marqueeEl, marqueeBlockerEl);
            return;
        }
        if (target.closest('.veloxdev-ts-node') || target.closest('.veloxdev-ts-slot') || target.closest('button') || target.closest('.veloxdev-ts-minimap')) return;
        if (e.button === 1 || e.button === 0) {
            e.preventDefault();
            pan = { lastX: e.clientX, lastY: e.clientY };
            stage.classList.add('panning');
            stage.focus({ preventScroll: true });
        }
    };
    const wheel = (e: WheelEvent): void => {
        e.preventDefault();
        if (e.ctrlKey || e.metaKey) void treeView.zoomBy(e.deltaY > 0 ? -120 : 120, treeView.scrollLeft, treeView.scrollTop, treeView.viewW, treeView.viewH);
        else void treeView.wheelBy(e.deltaX, -e.deltaY, treeView.scrollLeft, treeView.scrollTop);
    };

    const fetchNode = makeNode(API_DEFS[0], 'Fetch API', 70, 60);
    const timerNode = makeNode(API_DEFS[1], 'Timer', 400, 60);
    const storageNode = makeNode(API_DEFS[2], 'Storage', 730, 60);
    const cryptoNode = makeNode(API_DEFS[3], 'Crypto', 70, 290);
    const clipboardNode = makeNode(API_DEFS[4], 'Clipboard', 730, 290);
    const jsonNode = makeNode(API_DEFS[5], 'JSON', 400, 290);
    addLinkBetween(fetchNode, jsonNode);
    addLinkBetween(timerNode, jsonNode);
    addLinkBetween(cryptoNode, jsonNode);
    addLinkBetween(storageNode, clipboardNode);

    treeView.bind(tree);
    await refreshView();
    renderPalette();
    renderMcp();
    renderAgent();
    renderRuns();
    renderOutput();
    renderSelected();
    renderCompiled();
    updateInfo();
    pushHistory();
    appendLog('info', '调试套件', '已载入 6 个 Web API 调试节点 · 4 条连线');
    setStatus('就绪 · 点击 Run 或运行全部');

    const beginSplitterDrag = (side: 'left' | 'right', event: PointerEvent): void => {
        if (event.button !== 0) return;
        event.preventDefault();
        event.stopPropagation();
        const splitter = side === 'left' ? leftSplitterEl : rightSplitterEl;
        const panel = side === 'left' ? sidebarEl : inspectorEl;
        const other = side === 'left' ? inspectorEl : sidebarEl;
        const startClient = event.clientX;
        const startWidth = panel.getBoundingClientRect().width;
        const minWidth = side === 'left' ? 180 : 220;
        const maxWidth = Math.max(minWidth, workbenchEl.clientWidth - 48 - 8 - other.getBoundingClientRect().width - 240);
        splitter.classList.add('dragging');
        document.body.style.cursor = 'col-resize';
        document.body.style.userSelect = 'none';
        const move = (e: PointerEvent): void => {
            const delta = e.clientX - startClient;
            const raw = side === 'left' ? startWidth + delta : startWidth - delta;
            const width = clampNumber(raw, minWidth, maxWidth);
            workbenchEl.style.setProperty(side === 'left' ? '--wf-sidebar-width' : '--wf-inspector-width', `${Math.round(width)}px`);
        };
        const end = (): void => {
            splitter.classList.remove('dragging');
            document.body.style.cursor = '';
            document.body.style.userSelect = '';
            window.removeEventListener('pointermove', move);
            window.removeEventListener('pointerup', end);
            window.removeEventListener('pointercancel', end);
        };
        window.addEventListener('pointermove', move);
        window.addEventListener('pointerup', end);
        window.addEventListener('pointercancel', end);
    };
    const moveScrollbarTo = (axis: 'x' | 'y', target: number): void => {
        const frame = treeView.lastFrame as Any;
        const current = axis === 'x' ? (frame?.scrollX ?? treeView.scrollLeft) : (frame?.scrollY ?? treeView.scrollTop);
        const delta = target - current;
        if (Math.abs(delta) < 0.01) return;
        if (axis === 'x') void treeView.panBy(delta, 0, treeView.scrollLeft, treeView.scrollTop);
        else void treeView.panBy(0, delta, treeView.scrollLeft, treeView.scrollTop);
    };
    const beginScrollbarDrag = (axis: 'x' | 'y', event: PointerEvent): void => {
        if (event.button !== 0) return;
        event.preventDefault();
        event.stopPropagation();
        const thumbEl = axis === 'x' ? thumbH : thumbV;
        const bar = axis === 'x' ? scrollbarH : scrollbarV;
        const max = axis === 'x' ? scrollMetrics.maxX : scrollMetrics.maxY;
        if (max <= 0) return;
        const track = axis === 'x' ? bar.clientWidth : bar.clientHeight;
        const thumb = axis === 'x' ? thumbEl.offsetWidth : thumbEl.offsetHeight;
        const frame = treeView.lastFrame as Any;
        const startScroll = axis === 'x' ? (frame?.scrollX ?? treeView.scrollLeft) : (frame?.scrollY ?? treeView.scrollTop);
        const drag = {
            axis,
            startClient: axis === 'x' ? event.clientX : event.clientY,
            startScroll,
            span: Math.max(1, track - thumb),
            max,
        };
        scrollbarDrag = drag;
        thumbEl.classList.add('dragging');
        const move = (e: PointerEvent): void => {
            if (scrollbarDrag !== drag) return;
            const pos = axis === 'x' ? e.clientX : e.clientY;
            const target = drag.startScroll + ((pos - drag.startClient) / drag.span) * drag.max;
            moveScrollbarTo(axis, clampNumber(target, 0, drag.max));
        };
        const end = (): void => {
            if (scrollbarDrag === drag) scrollbarDrag = null;
            thumbEl.classList.remove('dragging');
            window.removeEventListener('pointermove', move);
            window.removeEventListener('pointerup', end);
            window.removeEventListener('pointercancel', end);
        };
        window.addEventListener('pointermove', move);
        window.addEventListener('pointerup', end);
        window.addEventListener('pointercancel', end);
    };
    leftSplitterEl.addEventListener('pointerdown', e => beginSplitterDrag('left', e));
    rightSplitterEl.addEventListener('pointerdown', e => beginSplitterDrag('right', e));
    leftSplitterEl.addEventListener('dblclick', () => workbenchEl.style.removeProperty('--wf-sidebar-width'));
    rightSplitterEl.addEventListener('dblclick', () => workbenchEl.style.removeProperty('--wf-inspector-width'));
    thumbV.addEventListener('pointerdown', e => beginScrollbarDrag('y', e));
    thumbH.addEventListener('pointerdown', e => beginScrollbarDrag('x', e));
    minimapToggle.addEventListener('change', () => setMinimapVisible(minimapToggle.checked));
    infoCopyBtn.addEventListener('click', () => {
        void navigator.clipboard?.writeText?.(infoText);
        infoCopyBtn.textContent = '已复制';
        window.setTimeout(() => { infoCopyBtn.textContent = '复制'; }, 1200);
    });

    const onDocClick = (e: MouseEvent): void => {
        if (!(e.target as Element).closest('.wf-topbar details')) closeDetails(null);
    };
    document.addEventListener('click', onDocClick);
    window.addEventListener('keydown', keydown);
    window.addEventListener('keyup', keyup);
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
    window.addEventListener('pointercancel', up);
    stage.addEventListener('pointerdown', stageDown);
    stage.addEventListener('wheel', wheel, { passive: false });

    const resizeObserver = new ResizeObserver(() => {
        void treeView.sync(Math.max(1, stage.clientWidth), Math.max(1, stage.clientHeight))
            .then(() => treeView.refresh({ scrollX: treeView.scrollLeft, scrollY: treeView.scrollTop, includeNodes: false, includeLinks: false }));
    });
    resizeObserver.observe(stage);

    cleanup = () => {
        dismissMenu();
        clearMarquee();
        clearToolDrag();
        document.removeEventListener('click', onDocClick);
        window.removeEventListener('keydown', keydown);
        window.removeEventListener('keyup', keyup);
        window.removeEventListener('pointermove', move);
        window.removeEventListener('pointerup', up);
        window.removeEventListener('pointercancel', up);
        stage.removeEventListener('pointerdown', stageDown);
        stage.removeEventListener('wheel', wheel);
        resizeObserver.disconnect();
        treeView.dispose();
    };
}

export function stop(): void {
    cleanup?.();
    cleanup = null;
}

void start();
if ((import.meta as any).hot) (import.meta as any).hot.dispose(() => stop());
