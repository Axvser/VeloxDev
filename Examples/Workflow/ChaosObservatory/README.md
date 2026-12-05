# Chaos Observatory

A 128-node chaotic workflow runs continuously through the real compiler and runtime, and a TypeScript dashboard observes the complete event flow.

## One command

```powershell
dotnet run --project Examples/Workflow/ChaosObservatory/ChaosObservatory.csproj
```

The .NET host:

- starts the TS site with `npm run dev` if `http://127.0.0.1:5174/` is not already running;
- waits for HTTP 200 and opens the dashboard in the system browser;
- keeps running and repeats the chaos flow so the dashboard stays live; exits on Ctrl+C;
- the dashboard opens as a normal system-browser tab; the .NET process cannot close an externally opened tab;
- stops the site on exit only when it started it.

If the site is already running, the host attaches without taking ownership.
The dashboard is read-only: it has no Start/Stop controls and never sends control requests.

## Fallback: two terminals

Terminal 1:

```powershell
cd Examples/Workflow/ChaosObservatory/site
npm install
npm run dev
```

Terminal 2:

```powershell
dotnet run --project Examples/Workflow/ChaosObservatory/ChaosObservatory.csproj
```

## Dashboard

`http://127.0.0.1:5174/`

- run KPIs: active/completed/failed/timed-out, throughput, p50/p95 duration, retry rate, checkpoint success/fail, compensation count;
- live 60-second sparklines for runs and faults;
- current run/attempt/outcome, branch count, node count, event rate;
- slowest nodes and failure hotspots;
- filterable live event stream;
- precise timestamps (`HH:mm:ss.SSS`), millisecond durations, run elapsed and last-event age with ms.

The site is data/trend/realtime only; it intentionally has no graph canvas and no controls.

## Chaos

- 128 compiled nodes: root, intake, router, 45-node left chain, 45-node right chain, join, post, two fan-out nodes, 30-node tail, terminal;
- random node failures with up to 2 retries;
- one redirectable node;
- a 3s node versus a 2s node timeout;
- checkpoint store that fails every seventh save;
- compensation on failed runs;
- 30s run timeout.

`--once` runs three passes and exits; the default flow stays alive for live observation. `--no-browser` skips opening a browser for headless smoke runs.

## Smoke

```powershell
dotnet run --project Examples/Workflow/ChaosObservatory/ChaosObservatory.csproj -- --no-browser
```

See [`site/README.md`](site/README.md) for the dashboard build and event protocol.

### Browser close behavior

The dashboard opens as a normal system-browser tab. The .NET process cannot close a tab it did not open itself; close it from the browser when done. The site is stopped on .NET exit.
