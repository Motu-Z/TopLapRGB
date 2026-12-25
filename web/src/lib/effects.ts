import type { EffectDef, LayerState } from './types';

const hexCache = new Map<string, [number, number, number]>();
export const hexToRgb = (hex: string | undefined | null): [number, number, number] => {
  const h = (hex || '').trim();
  const hit = hexCache.get(h);
  if (hit) return hit;
  const m = /^#?([0-9a-f]{6}|[0-9a-f]{3})$/i.exec(h);
  let rgb: [number, number, number] = [155, 192, 201];
  if (m) {
    const s = m[1].length === 3 ? m[1].split('').map((c) => c + c).join('') : m[1];
    rgb = [parseInt(s.slice(0, 2), 16), parseInt(s.slice(2, 4), 16), parseInt(s.slice(4, 6), 16)];
  }
  hexCache.set(h, rgb);
  return rgb;
};

export const parsePalette = (str: string | undefined, fallback?: string[]): string[] => {
  const arr = (str || '')
    .split(',')
    .map((s) => s.trim())
    .filter((s) => /^#[0-9a-f]{6}$/i.test(s));
  const fb = fallback && fallback.length ? fallback : ['#9bc0c9', '#38d996', '#6f8fd8'];
  const out = [...arr];
  if (out.length === 0) return [...fb];
  for (const c of fb) {
    if (out.length >= 3) break;
    if (!out.includes(c)) out.push(c);
  }
  return out;
};

export const gradCss = (palette: string[]) =>
  palette.length === 1
    ? `linear-gradient(135deg, ${palette[0]}, ${palette[0]})`
    : `linear-gradient(135deg, ${palette.slice(0, 4).join(', ')})`;

export const effectDefaultsPalette = (fx: EffectDef | null | undefined): string[] => {
  const out: string[] = [];
  for (const p of fx?.schema || []) {
    if (p.kind === 'palette' || p.kind === 'color') {
      for (const c of String(p.default || '').split(',')) {
        if (/^#[0-9a-f]{6}$/i.test(c.trim())) out.push(c.trim());
      }
    }
    if (out.length >= 3) break;
  }
  return out.length ? out : ['#9bc0c9', '#38d996', '#6f8fd8'];
};

export const layerSwatchPalette = (layer: LayerState, fx?: EffectDef | null): string[] => {
  const p = layer.params || {};
  const fb = effectDefaultsPalette(fx);
  if (p.colorMode === 'single' && p.color) return [p.color];
  if (p.colorMode === 'dual' && p.color && p.color2) return [p.color, p.color2];
  if (p.colorMode === 'multi' && p.palette) return parsePalette(p.palette, fb);
  if (p.palette) return parsePalette(p.palette, fb);
  if (p.color && p.color2) return [p.color, p.color2];
  if (p.color) return [p.color];
  return fb;
};
