# Chaos Observatory site

TypeScript dashboard for the .NET example.

```powershell
npm install
npm run build
npm run dev
```

- UI: `http://127.0.0.1:5174/`
- SSE: `GET /api/stream`
- ingest: `POST /api/events`
- the dashboard is read-only; there is no control endpoint or Start/Stop button

The history is in memory; restarting the server clears it. `npm run build` produces `dist/`, which `server.ts` serves.
