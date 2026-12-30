import type { KeyGeom, Layout } from './types';

export const CANVAS_W = 1600;

export function buildKeys(layout: Layout | null | undefined): { keys: KeyGeom[]; height: number } {
  if (!layout || !layout.leds?.length) return { keys: [], height: 506 };
  const aspect = layout.width > 0 && layout.height > 0 ? layout.height / layout.width : 0.316;
  // Keep the reference canvas height (1600×560) as a floor so the 101-key board keeps
  // generous vertical breathing room and near-square keycaps instead of looking squashed.
  const H = Math.max(Math.round(CANVAS_W * aspect), 560);
  const pad = Math.round(CANVAS_W * 0.018);
  const padY = Math.round(H * 0.018);
  const innerW = CANVAS_W - pad * 2;
  const innerH = H - padY * 2;
  const keys: KeyGeom[] = [];
  for (const l of layout.leds) {
    const w = l.width * innerW;
    const h = l.height * innerH;
    const cx = pad + l.x * innerW;
    const cy = padY + l.y * innerH;
    keys.push({
      idx: l.index,
      id: l.id || '',
      label: l.label || l.id || '',
      zone: l.zone,
      nx: l.x,
      ny: l.y,
      x: cx - w / 2,
      y: cy - h / 2,
      w,
      h,
      cx,
      cy,
      down: 0,
      heat: 0,
      sparkPhase: (l.index * 1.6180339) % 10,
    });
  }
  keys.sort((a, b) => a.idx - b.idx);
  return { keys, height: H };
}
