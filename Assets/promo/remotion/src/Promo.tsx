import React from 'react';
import {
  AbsoluteFill,
  Easing,
  interpolate,
  spring,
  useCurrentFrame,
  useVideoConfig,
} from 'remotion';

const C = {
  bg: '#080b10',
  panel: '#0e141d',
  panel2: '#111a25',
  line: '#243244',
  text: '#e8eef7',
  muted: '#8293aa',
  accent: '#5eead4',
  amber: '#fbbf24',
  blue: '#60a5fa',
  green: '#34d399',
};

const clamp = {extrapolateLeft: 'clamp', extrapolateRight: 'clamp'} as const;

const fade = (frame: number, start: number, end: number) =>
  interpolate(frame, [start, start + 12, end - 12, end], [0, 1, 1, 0], clamp);

const reveal = (frame: number, start: number) =>
  interpolate(frame, [start, start + 14], [0, 1], clamp);

const NodeCard: React.FC<{
  x: number;
  y: number;
  label: string;
  detail: string;
  color: string;
  frame: number;
  start: number;
}> = ({x, y, label, detail, color, frame, start}) => {
  const s = spring({frame: frame - start, fps: 30, config: {damping: 18, stiffness: 180}});
  const opacity = interpolate(frame, [start, start + 8], [0, 1], clamp);
  return (
    <div
      style={{
        position: 'absolute',
        left: x,
        top: y,
        width: 172,
        height: 68,
        borderRadius: 12,
        border: `1px solid ${color}66`,
        background: `linear-gradient(145deg, ${C.panel2}, ${C.panel})`,
        boxShadow: `0 10px 28px #0008, inset 0 1px 0 #ffffff0d`,
        opacity,
        transform: `scale(${0.82 + s * 0.18})`,
        padding: '10px 12px',
        boxSizing: 'border-box',
      }}
    >
      <div style={{fontSize: 11, letterSpacing: 1.2, color, fontWeight: 700}}>{label}</div>
      <div style={{fontSize: 10, color: C.muted, marginTop: 7}}>{detail}</div>
      <div style={{display: 'flex', gap: 4, marginTop: 8}}>
        <span style={{width: 18, height: 4, borderRadius: 2, background: color}} />
        <span style={{width: 30, height: 4, borderRadius: 2, background: `${color}55`}} />
      </div>
    </div>
  );
};

const Wire: React.FC<{
  d: string;
  frame: number;
  start: number;
  color: string;
  dash?: boolean;
}> = ({d, frame, start, color, dash}) => {
  const p = interpolate(frame, [start, start + 24], [0, 1], {...clamp, easing: Easing.out(Easing.cubic)});
  return (
    <path
      d={d}
      fill="none"
      stroke={color}
      strokeWidth={2}
      strokeLinecap="round"
      strokeDasharray={dash ? '6 8' : undefined}
      strokeDashoffset={dash ? -frame * 1.5 : undefined}
      pathLength={1}
      style={{opacity: p, strokeDasharray: dash ? '6 8' : `${p} 1`}}
    />
  );
};

const WorkflowScene: React.FC<{frame: number}> = ({frame}) => {
  const panelOpacity = fade(frame, 60, 310);
  const compile = interpolate(frame, [225, 250], [0, 1], clamp);
  const run = interpolate(frame, [252, 275], [0, 1], clamp);
  return (
    <div style={{opacity: panelOpacity}}>
      <div
        style={{
          position: 'absolute',
          left: 58,
          top: 126,
          width: 1000,
          height: 492,
          borderRadius: 18,
          border: `1px solid ${C.line}`,
          background: `radial-gradient(circle at 20% 0%, #16223355, transparent 55%), ${C.panel}`,
          overflow: 'hidden',
        }}
      >
        <svg width="1000" height="492" style={{position: 'absolute', inset: 0, opacity: 0.5}}>
          {Array.from({length: 21}).map((_, i) => (
            <line key={`v${i}`} x1={i * 50} y1={0} x2={i * 50} y2={492} stroke="#172233" strokeWidth={1} />
          ))}
          {Array.from({length: 10}).map((_, i) => (
            <line key={`h${i}`} x1={0} y1={i * 50} x2={800} y2={i * 50} stroke="#172233" strokeWidth={1} />
          ))}
        </svg>
        <div style={{position: 'absolute', left: 24, top: 18, display: 'flex', gap: 7}}>
          <span style={{width: 8, height: 8, borderRadius: 99, background: '#ff5f57'}} />
          <span style={{width: 8, height: 8, borderRadius: 99, background: '#febc2e'}} />
          <span style={{width: 8, height: 8, borderRadius: 99, background: '#28c840'}} />
        </div>
        <div style={{position: 'absolute', right: 26, top: 20, fontSize: 10, color: C.muted, letterSpacing: 1.5}}>
          workflow / order-pipeline
        </div>

        <svg width="1000" height="492" style={{position: 'absolute', inset: 0}}>
          <Wire d="M 214 210 C 260 210, 270 210, 310 210" frame={frame} start={118} color={C.accent} />
          <Wire d="M 482 210 C 530 210, 540 150, 580 150" frame={frame} start={148} color={C.blue} />
          <Wire d="M 482 210 C 530 210, 540 270, 580 270" frame={frame} start={156} color={C.blue} />
          <Wire d="M 752 150 C 770 150, 780 190, 790 210" frame={frame} start={180} color={C.amber} />
          <Wire d="M 752 270 C 770 270, 780 230, 790 210" frame={frame} start={184} color={C.amber} />
          <Wire d="M 214 210 C 260 210, 270 210, 310 210" frame={frame} start={230} color={C.green} dash />
        </svg>

        <NodeCard x={42} y={176} label="ORDER" detail="1 input · 1 output" color={C.accent} frame={frame} start={80} />
        <NodeCard x={310} y={176} label="VALIDATE" detail="rules + schema" color={C.blue} frame={frame} start={108} />
        <NodeCard x={580} y={116} label="CHARGE" detail="payment worker" color={C.blue} frame={frame} start={146} />
        <NodeCard x={580} y={236} label="FULFILL" detail="warehouse worker" color={C.blue} frame={frame} start={154} />
        <NodeCard x={790} y={176} label="RESULT" detail="join · one output" color={C.amber} frame={frame} start={174} />

        <div
          style={{
            position: 'absolute',
            left: 26,
            bottom: 22,
            padding: '9px 13px',
            borderRadius: 9,
            border: `1px solid ${C.line}`,
            background: '#0b121bcc',
            color: C.text,
            fontSize: 11,
            fontFamily: 'ui-monospace, SFMono-Regular, Menlo, monospace',
          }}
        >
          <span style={{color: C.muted}}>compile </span>
          <span style={{color: C.accent, opacity: compile}}>chain 1 · branch 2 · parallel 2</span>
          <span style={{color: C.muted}}>  run </span>
          <span style={{color: C.amber, opacity: run}}>18ms</span>
        </div>
      </div>
    </div>
  );
};

const TerminalScene: React.FC<{frame: number}> = ({frame}) => {
  const opacity = fade(frame, 300, 480);
  const lines = [
    {t: 312, p: '$ ', text: 'veloxdev run workflow.vxwf --output ./out', color: C.text},
    {t: 326, p: '  ', text: 'loading archive... 12 nodes · 15 links', color: C.muted},
    {t: 340, p: '  ', text: 'compiling... chain 4 · branch 2 · parallel 1', color: C.blue},
    {t: 358, p: '  ', text: 'run 01HQ... completed in 18ms', color: C.green},
    {t: 374, p: '  ', text: 'output ./out/result.json', color: C.amber},
  ];
  return (
    <div style={{opacity}}>
      <div
        style={{
          position: 'absolute',
          left: 130,
          top: 150,
          width: 1020,
          height: 370,
          borderRadius: 18,
          border: `1px solid ${C.line}`,
          background: `linear-gradient(160deg, #111b26, ${C.panel})`,
          boxShadow: '0 24px 80px #0009',
          overflow: 'hidden',
        }}
      >
        <div style={{height: 44, borderBottom: `1px solid ${C.line}`, display: 'flex', alignItems: 'center', padding: '0 18px', gap: 8}}>
          <span style={{width: 9, height: 9, borderRadius: 99, background: '#ff5f57'}} />
          <span style={{width: 9, height: 9, borderRadius: 99, background: '#febc2e'}} />
          <span style={{width: 9, height: 9, borderRadius: 99, background: '#28c840'}} />
          <span style={{marginLeft: 12, fontSize: 11, color: C.muted, letterSpacing: 1.4}}>veloxdev · terminal</span>
        </div>
        <div style={{padding: '28px 30px', fontFamily: 'ui-monospace, SFMono-Regular, Menlo, monospace', fontSize: 20, lineHeight: 1.8}}>
          {lines.map((line, i) => {
            const p = reveal(frame, line.t);
            return (
              <div key={i} style={{opacity: p, transform: `translateY(${(1 - p) * 8}px)`}}>
                <span style={{color: C.muted}}>{line.p}</span>
                <span style={{color: line.color}}>{line.text}</span>
              </div>
            );
          })}
          <div style={{marginTop: 8, opacity: reveal(frame, 394)}}>
            <span style={{color: C.accent}}>✓</span>
            <span style={{color: C.muted}}> workflow ready for the next run</span>
            <span style={{display: 'inline-block', width: 10, height: 21, marginLeft: 6, background: C.accent, verticalAlign: 'middle', opacity: frame % 30 < 15 ? 1 : 0}} />
          </div>
        </div>
      </div>
    </div>
  );
};

export const Promo: React.FC = () => {
  const frame = useCurrentFrame();
  const {fps} = useVideoConfig();
  const intro = fade(frame, 0, 66);
  const titleY = interpolate(frame, [0, 26], [18, 0], {...clamp, easing: Easing.out(Easing.cubic)});
  const close = fade(frame, 480, 540);
  const glow = interpolate(frame, [0, 180, 540], [0.25, 0.5, 0.3], clamp);

  return (
    <AbsoluteFill style={{background: C.bg, color: C.text, fontFamily: 'Inter, ui-sans-serif, system-ui, -apple-system, sans-serif'}}>
      <div
        style={{
          position: 'absolute',
          inset: -200,
          background: `radial-gradient(circle at 72% 30%, ${C.accent}18, transparent 42%), radial-gradient(circle at 20% 80%, ${C.blue}12, transparent 40%)`,
          opacity: glow,
        }}
      />
      <div style={{position: 'absolute', left: 58, top: 44, display: 'flex', alignItems: 'center', gap: 12}}>
        <div style={{width: 28, height: 28, borderRadius: 8, background: `linear-gradient(135deg, ${C.accent}, ${C.blue})`, boxShadow: `0 0 28px ${C.accent}55`}} />
        <div style={{fontSize: 19, fontWeight: 760, letterSpacing: -0.4}}>VeloxDev</div>
        <div style={{fontSize: 11, color: C.muted, letterSpacing: 1.6, textTransform: 'uppercase', marginLeft: 4}}>workflow runtime</div>
      </div>

      <div style={{opacity: intro, transform: `translateY(${titleY}px)`, position: 'absolute', left: 58, top: 128}}>
        <div style={{fontSize: 12, letterSpacing: 3, color: C.accent, fontWeight: 700}}>BUILD · COMPILE · RUN</div>
        <div style={{fontSize: 54, lineHeight: 1.02, fontWeight: 780, letterSpacing: -2.2, marginTop: 12}}>
          A real workflow,
          <br />
          <span style={{color: C.accent}}>not a diagram.</span>
        </div>
      </div>

      <WorkflowScene frame={frame} />
      <TerminalScene frame={frame} />

      <div style={{opacity: close, position: 'absolute', left: 0, right: 0, top: 250, textAlign: 'center'}}>
        <div style={{fontSize: 52, fontWeight: 800, letterSpacing: -2}}>VeloxDev</div>
        <div style={{fontSize: 16, color: C.muted, marginTop: 10}}>Core · Adapters · Templates · Agent · CLI</div>
        <div style={{fontSize: 12, color: C.accent, marginTop: 20, letterSpacing: 2}}>ONE GRAPH. ANY SURFACE.</div>
      </div>

      <div style={{position: 'absolute', left: 58, bottom: 34, fontSize: 10, color: '#52647a', letterSpacing: 1.5}}>
        github.com/Axvser/VeloxDev
      </div>
    </AbsoluteFill>
  );
};
