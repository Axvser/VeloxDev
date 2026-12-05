# VeloxDev README promo

One 18-second Remotion composition for the repository README.

## Source

`src/Promo.tsx` — one `VeloxDevPromo` composition, 1280×720, 30 fps:

- 0–2 s: dark title;
- 2–10 s: workflow graph construction, compile/run signal;
- 10–16 s: CLI archive → compile → run → output;
- 16–18 s: close card.

All visuals are React/SVG; no third-party footage.

## Render

```powershell
cd Assets/promo/remotion
npm ci
$env:TEMP = (Resolve-Path .tmp).Path
$env:TMP  = $env:TEMP
npx remotion render src/index.ts VeloxDevPromo ../veloxdev-promo.mp4 --codec=h264 --crf=20 --concurrency=1
npx remotion still src/index.ts VeloxDevPromo ../veloxdev-promo-poster.png --frame=220 --concurrency=1
cd ..
ffmpeg -y -i veloxdev-promo.mp4 -vf "fps=15,scale=960:-1:flags=lanczos,split[s0][s1];[s0]palettegen=max_colors=128[p];[s1][p]paletteuse=dither=bayer:bayer_scale=3" -loop 0 veloxdev-promo.gif
```

The `TEMP` override is needed on Windows when the default temp directory is not writable by the Remotion renderer.

## Output

| File | Size | Use |
|---|---:|---|
| `veloxdev-promo.gif` | ~3.2 MB | README hero |
| `veloxdev-promo.mp4` | ~520 KB | linked/downloadable video |
| `veloxdev-promo-poster.png` | ~390 KB | fallback/poster |

A single media block is enough:

```html
<a href="Assets/promo/veloxdev-promo.mp4">
  <img src="Assets/promo/veloxdev-promo.gif" width="100%" alt="VeloxDev: build a workflow graph, compile it, run it through the CLI">
</a>
```
