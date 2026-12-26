# VeloxDev Workflow — TypeScript Trimmed

Minimal Vite + TypeScript demo mirroring the generated item templates and the other platforms' Trimmed demos:
- 48px top bar (`VeloxDev Workflow — TypeScript Trimmed Demo`), 16px canvas margin, `#1E1E1E` surface
- four-quadrant sample tree (`Lower-right (+x,+y)`, `Lower-left  (-x,+y)`, `Upper-left  (-x,-y)`, `Upper-right (+x,-y)`),
  negative offset (320, 260), 260×180 white template cards, 18px input and 14px output slots with enum labels
- 40px minor grid / 5-cell major grid with 28px rulers, 2px white cubic links, 180×120 top-right minimap, six-line info overlay
- each view is an HTML/CSS/TS triple (`WorkflowX.html`, `WorkflowX.css`, `WorkflowX.ts`); the TS file fetches the markup through `loadViewTemplate`

Build the browser runtime once (`dotnet build Src/Core/VeloxDev.Core.WebAssembly/VeloxDev.Core.WebAssembly.csproj -c Debug`), then `npm install && npm run dev`.
Interaction tests (23 checks): `npm run test:e2e -- trimmed http://127.0.0.1:5174`.
