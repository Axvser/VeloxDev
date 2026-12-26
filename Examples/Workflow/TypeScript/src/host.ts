// Loads the non-Blazor C# WebAssembly JSExport runtime and attaches the SDK transport to it.
import { attachExternalHost, WebAssemblyClient, dispatchToTs } from '@veloxdev/core-webassembly';

interface HostExports {
    Invoke(command: string, payloadJson: string): string;
    OnBrowserFrame(timestampMs: number): string | void;
    OnVisibilityChanged(hidden: boolean): void;
}

function findHostExports(value: unknown, depth = 0): HostExports | null {
    if (!value || typeof value !== 'object' || depth > 6) return null;
    const record = value as Record<string, unknown>;
    if (typeof record.Invoke === 'function' && typeof record.OnBrowserFrame === 'function') {
        return record as unknown as HostExports;
    }
    for (const child of Object.values(record)) {
        const found = findHostExports(child, depth + 1);
        if (found) return found;
    }
    return null;
}

export async function createJsExportClient(wasmBase = '/wasm'): Promise<WebAssemblyClient> {
    const dotnet = await import(/* @vite-ignore */ `${wasmBase}/_framework/dotnet.js`);
    const runtime = await dotnet.dotnet.create();
    const config = runtime.getConfig();
    const exports = await runtime.getAssemblyExports(config.mainAssemblyName);
    const host = findHostExports(exports);
    if (!host) throw new Error('The VeloxDev JSExport host exports were not found.');
    return attachExternalHost({
        invoke: (command, payloadJson) => host.Invoke(command, payloadJson),
        onBrowserFrame: timestampMs => {
            const raw = host.OnBrowserFrame(timestampMs);
            if (!raw) return;
            try {
                const events = JSON.parse(raw) as Array<{ name: string; payload: string }>;
                for (const event of events) dispatchToTs(event.name, event.payload);
            } catch { /* malformed frame payload stays local */ }
        },
        onVisibilityChanged: hidden => host.OnVisibilityChanged(hidden),
    });
}
