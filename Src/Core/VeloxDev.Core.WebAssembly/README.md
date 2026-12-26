# @veloxdev/core-webassembly

TypeScript SDK and component base classes for VeloxDev workflow surfaces. The geometry, frame, zoom and
scroll backend runs in `VeloxDev.Core.WebAssembly` (C# WebAssembly).

This is a local-only package (not published to npm). Build the project once, then install it by path or tarball:

```bash
dotnet build Src/Core/VeloxDev.Core.WebAssembly/VeloxDev.Core.WebAssembly.csproj -c Debug
npm install file:../VeloxDev/Src/Core/VeloxDev.Core.WebAssembly
# or: cd Src/Core/VeloxDev.Core.WebAssembly && npm pack
```

```ts
import {
  NodeViewBase, SlotViewBase, LinkViewBase, SurfaceViewBase,
  TreeComponent, NodeComponent, SlotComponent, WebAssemblyClient,
} from '@veloxdev/core-webassembly';
```

The build produces two directories inside the package:

- `wwwroot/` — the compiled ESM SDK (`veloxdev.webassembly.js`, `core/*.js`, `.d.ts`).
- `wasm/` — the JSExport browser runtime (`_framework/dotnet.js` and assemblies). Serve this directory over HTTP
  (for example copy it to your static site's `/wasm`) and pass its base URL to the host loader; see
  `Examples/Workflow/TypeScript/src/host.ts`.

View components keep their markup and styles in sibling `.html` / `.css` files and load them with
`loadViewTemplate(new URL('./View.html', import.meta.url), new URL('./View.css', import.meta.url))`; each loaded
fragment is cloned per instance and its stylesheet is linked once.

Hosts supply a `WebAssemblyTransport` (or use `attachExternalHost` with a JSExport WASM host / a custom
WebSocket transport). Blazor hosts keep using `_content/VeloxDev.Core.WebAssembly/veloxdev.webassembly.js`
and `WebAssemblyCore.AttachAsync` from the NuGet package.
