import type { RgbColor } from './types';

export const PRESET_COLORS = ['#ff3b30', '#ff9500', '#ffcc00', '#34c759', '#00b7ff', '#5856d6', '#b14dff'];

export function rgbHex(c: RgbColor): string {
  const part = (v: number) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0');
  return `#${part(c.r)}${part(c.g)}${part(c.b)}`;
}

const PRESET_RGB = PRESET_COLORS.map((hex) => ({
  hex,
  rgb: [parseInt(hex.slice(1, 3), 16), parseInt(hex.slice(3, 5), 16), parseInt(hex.slice(5, 7), 16)] as const,
}));

/** 原生直控按最近预置色匹配，高亮也取最近色。 */
export function nearestPresetColor(value: string): string {
  const m = /^#?([0-9a-f]{6})/i.exec((value || '').trim());
  if (!m) return '';
  const r = parseInt(m[1].slice(0, 2), 16);
  const g = parseInt(m[1].slice(2, 4), 16);
  const b = parseInt(m[1].slice(4, 6), 16);
  let best = '';
  let bestDist = Infinity;
  for (const s of PRESET_RGB) {
    const dr = r - s.rgb[0], dg = g - s.rgb[1], db = b - s.rgb[2];
    const dist = dr * dr + dg * dg + db * db;
    if (dist < bestDist) { bestDist = dist; best = s.hex; }
  }
  return best;
}
