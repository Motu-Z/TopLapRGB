export const IDLE_MAX_SEC = 3600;
export const IDLE_SLIDER_MAX = 118;

export function idleSecToSlider(sec: number): number {
  const s = Math.max(1, Math.min(IDLE_MAX_SEC, Math.round(sec) || 1));
  return s < 60 ? s - 1 : 58 + Math.round(s / 60);
}

export function idleSliderToSec(idx: number): number {
  const i = Math.max(0, Math.min(IDLE_SLIDER_MAX, Math.round(idx) || 0));
  return i < 59 ? i + 1 : (i - 58) * 60;
}

export function formatIdleSec(sec: number): string {
  return sec < 60 ? `${Math.round(sec)}s` : `${Math.round(sec / 60)}m`;
}
