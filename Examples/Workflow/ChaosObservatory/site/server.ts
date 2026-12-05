import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const port = 5174;
const root = fileURLToPath(new URL('.', import.meta.url));
const clients = new Set<import('node:http').ServerResponse>();
const history: string[] = [];

const mime: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.json': 'application/json; charset=utf-8',
};

function send(res: import('node:http').ServerResponse, status: number, type: string, body: string): void {
  res.writeHead(status, { 'content-type': type, 'access-control-allow-origin': '*', 'cache-control': 'no-store' });
  res.end(body);
}

function broadcast(event: string): void {
  history.push(event);
  if (history.length > 500) history.shift();
  for (const client of clients) {
    client.write(`data: ${event}\n\n`);
  }
}

const server = createServer(async (req, res) => {
  const url = new URL(req.url ?? '/', `http://127.0.0.1:${port}`);
  if (req.method === 'OPTIONS') {
    res.writeHead(204, {
      'access-control-allow-origin': '*',
      'access-control-allow-methods': 'GET,POST,OPTIONS',
      'access-control-allow-headers': 'content-type',
    });
    res.end();
    return;
  }

  if (url.pathname === '/api/events' && req.method === 'POST') {
    let body = '';
    for await (const chunk of req) body += chunk;
    try {
      const event = JSON.parse(body);
      broadcast(JSON.stringify(event));
      send(res, 202, 'application/json', '{"ok":true}');
    } catch {
      send(res, 400, 'application/json', '{"ok":false}');
    }
    return;
  }

  if (url.pathname === '/api/stream') {
    res.writeHead(200, {
      'content-type': 'text/event-stream',
      'cache-control': 'no-cache',
      connection: 'keep-alive',
      'access-control-allow-origin': '*',
    });
    res.write(': connected\n\n');
    for (const event of history) res.write(`data: ${event}\n\n`);
    clients.add(res);
    req.on('close', () => clients.delete(res));
    return;
  }

  const requested = url.pathname === '/' ? '/index.html' : url.pathname;
  const safe = normalize(requested).replace(/^(\.\.[/\\])+/, '');
  const path = join(root, 'dist', safe);
  try {
    const data = await readFile(path);
    send(res, 200, mime[extname(path)] ?? 'application/octet-stream', data.toString());
  } catch {
    send(res, 404, 'text/plain; charset=utf-8', 'Build the site first: npm run build');
  }
});

server.listen(port, '127.0.0.1', () => {
  console.log(`Chaos Observatory: http://127.0.0.1:${port}/`);
});
