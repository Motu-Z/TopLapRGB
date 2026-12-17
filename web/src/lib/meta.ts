import type { EffectDef, ParamDef } from './types';

export const BLEND_MODES: [string, string][] = [
  ['Normal', '正常'],
  ['Add', '叠加'],
  ['Screen', '滤色'],
  ['Multiply', '正片叠底'],
];

export const BLEND_LABEL: Record<string, string> = Object.fromEntries(BLEND_MODES);

export const CAP_RANK: Record<string, number> = {
  OneZone: 1,
  '1zone': 1,
  FourZone: 2,
  '4zone': 2,
  PerKey: 3,
  'perkey': 3,
};

export interface EffectGroup {
  id: string;
  name: string;
}

export const GROUPS: EffectGroup[] = [
  { id: 'all', name: '全部' },
  { id: 'static', name: '静态' },
  { id: 'breath', name: '呼吸与渐变' },
  { id: 'wave', name: '波浪与扫描' },
  { id: 'particle', name: '粒子与自然' },
  { id: 'interactive', name: '按键交互' },
  { id: 'realtime', name: '实时联动' },
  { id: 'other', name: '其他' },
];

export const EFFECT_GROUP: Record<string, string> = {
  static: 'static',
  breathing: 'breath',
  strobe: 'breath',
  'color-cycle': 'breath',
  aurora: 'breath',
  wave: 'wave',
  vortex: 'wave',
  marquee: 'wave',
  scan: 'wave',
  meteor: 'wave',
  rain: 'particle',
  sparkle: 'particle',
  fire: 'particle',
  lightning: 'particle',
  ripple: 'interactive',
  reactive: 'interactive',
  heatmap: 'interactive',
  'screen-ambient': 'realtime',
  'audio-viz': 'realtime',
  'sys-telemetry': 'realtime',
};

export const EFFECT_ICON: Record<string, string> = {
  static: 'material-symbols:lightbulb-outline',
  breathing: 'material-symbols:brightness-low',
  strobe: 'material-symbols:flash-on',
  'color-cycle': 'material-symbols:palette',
  aurora: 'material-symbols:auto-awesome',
  wave: 'material-symbols:waves',
  vortex: 'material-symbols:cyclone',
  marquee: 'material-symbols:swap-horiz',
  scan: 'material-symbols:radar',
  meteor: 'material-symbols:south-west',
  rain: 'material-symbols:water-drop',
  sparkle: 'material-symbols:star-outline',
  fire: 'material-symbols:local-fire-department',
  lightning: 'material-symbols:bolt',
  ripple: 'material-symbols:touch-app',
  reactive: 'material-symbols:ads-click',
  heatmap: 'material-symbols:grid-view',
  'screen-ambient': 'material-symbols:desktop-windows',
  'audio-viz': 'material-symbols:graphic-eq',
  'sys-telemetry': 'material-symbols:monitor-heart',
};

export const DEFAULT_PALETTE = ['#ff3b30', '#ffcc00', '#34c759', '#00b7ff', '#5856d6', '#ff2d92'];

export const IDLE_PRESETS = [0, 30, 60, 300, 900];

export function effectGradient(fx: EffectDef | null | undefined): string {
  if (!fx) return 'linear-gradient(135deg, #9aa3b2, #5b6474)';
  const colors = (fx.schema || []).filter((p) => p.kind === 'color').map((p) => p.default);
  switch (fx.id) {
    case 'color-cycle':
      return 'linear-gradient(135deg, #ff4d6d, #f5a623, #46d28a, #33c8ff, #845ef7)';
    case 'aurora':
      return 'linear-gradient(135deg, #22ffb0, #2f7bff, #b14dff)';
    case 'fire':
      return 'linear-gradient(135deg, #ff4d00, #ffb300, #fff1a8)';
    case 'screen-ambient':
      return 'linear-gradient(135deg, #2dd4bf, #3b82f6, #a855f7)';
    case 'audio-viz':
      return 'linear-gradient(135deg, #ff3b7f, #2ee6ff)';
    case 'sys-telemetry':
      return 'linear-gradient(135deg, #2ed59b, #f5b92d, #ff4655)';
    default:
      if (colors.length > 1) return `linear-gradient(135deg, ${colors[0]}, ${colors[1]})`;
      if (colors.length === 1) return `linear-gradient(135deg, ${colors[0]}, ${colors[colors.length - 1]} 160%)`;
      return 'linear-gradient(135deg, #8a94a6, #5c6678)';
  }
}

export function hexToRgb(hex: string | undefined | null): [number, number, number] {
  const m = /^#?([0-9a-f]{6})$/i.exec((hex || '').trim());
  if (!m) return [255, 255, 255];
  const n = parseInt(m[1], 16);
  return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
}

export function rgbToHex(r: number, g: number, b: number): string {
  const c = (v: number) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0');
  return '#' + c(r) + c(g) + c(b);
}

export function hexToHsl(hex: string): [number, number, number] {
  const [ri, gi, bi] = hexToRgb(hex);
  const r = ri / 255;
  const g = gi / 255;
  const b = bi / 255;
  const mx = Math.max(r, g, b);
  const mn = Math.min(r, g, b);
  const l = (mx + mn) / 2;
  let h = 0;
  let s = 0;
  if (mx !== mn) {
    const d = mx - mn;
    s = l > 0.5 ? d / (2 - mx - mn) : d / (mx + mn);
    if (mx === r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6;
    else if (mx === g) h = ((b - r) / d + 2) / 6;
    else h = ((r - g) / d + 4) / 6;
  }
  return [Math.round(h * 360) % 360, Math.round(s * 100), Math.round(l * 100)];
}

export function hslToHex(h: number, s: number, l: number): string {
  const hn = (((h % 360) + 360) % 360) / 360;
  const sn = Math.max(0, Math.min(100, s)) / 100;
  const ln = Math.max(0, Math.min(100, l)) / 100;
  if (sn === 0) {
    const v = Math.round(ln * 255);
    return rgbToHex(v, v, v);
  }
  const q = ln < 0.5 ? ln * (1 + sn) : ln + sn - ln * sn;
  const p = 2 * ln - q;
  const hue = (t: number) => {
    let x = t;
    if (x < 0) x += 1;
    if (x > 1) x -= 1;
    if (x < 1 / 6) return p + (q - p) * 6 * x;
    if (x < 1 / 2) return q;
    if (x < 2 / 3) return p + (q - p) * (2 / 3 - x) * 6;
    return p;
  };
  return rgbToHex(hue(hn + 1 / 3) * 255, hue(hn) * 255, hue(hn - 1 / 3) * 255);
}

export function fmtNum(v: number, step: number | string): string {
  const s = String(step).toLowerCase();
  let dec: number;
  if (s.includes('e-')) {
    const m = s.match(/e-(\d+)/);
    dec = m ? parseInt(m[1], 10) : 0;
  } else {
    const frac = (s.split('.')[1] || '').replace(/0+$/, '');
    dec = frac.length;
  }
  return Number(v).toFixed(Math.min(dec, 6));
}

export function pct(v: number, a: number, b: number): string {
  if (b === a) return '0%';
  const p = ((v - a) / (b - a)) * 100;
  return Math.max(0, Math.min(100, p)) + '%';
}

export function paramVisible(p: ParamDef, layer: { params?: Record<string, string> }, schema: ParamDef[] | undefined): boolean {
  if (!p.visibleWhen) return true;
  const depDef = (schema || []).find((x) => x.key === p.visibleWhen!.key);
  const curVal = String(layer.params?.[p.visibleWhen.key] ?? (depDef ? depDef.default : ''));
  return (p.visibleWhen.values || []).map(String).includes(curVal);
}

export function getPalette(raw: string | undefined, p: ParamDef): string[] {
  const minC = Math.max(2, Number(p.min) || 2);
  const maxC = Math.min(6, Number(p.max) || 6);
  let arr = String(raw || '')
    .split(',')
    .map((x) => x.trim())
    .filter((x) => /^#[0-9a-f]{6}$/i.test(x));
  while (arr.length < minC) arr.push(DEFAULT_PALETTE[arr.length % DEFAULT_PALETTE.length]);
  return arr.slice(0, maxC);
}

export function isHexColor(v: string | undefined | null): boolean {
  return /^#[0-9a-f]{6}$/i.test((v || '').trim());
}
