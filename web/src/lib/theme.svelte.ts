export type ThemeMode = 'light' | 'dark' | 'auto';

export const DEFAULT_HUE = 250;

function readMode(): ThemeMode {
  try {
    const v = localStorage.getItem('theme');
    return v === 'light' || v === 'dark' || v === 'auto' ? v : 'auto';
  } catch {
    return 'auto';
  }
}

function readHue(): number {
  try {
    const v = localStorage.getItem('hue');
    const n = v == null ? NaN : parseInt(v, 10);
    return Number.isFinite(n) ? ((n % 360) + 360) % 360 : DEFAULT_HUE;
  } catch {
    return DEFAULT_HUE;
  }
}

function readAutoHue(): boolean {
  try {
    return localStorage.getItem('toplaprgb.autoHue') === '1';
  } catch {
    return false;
  }
}

export const theme = $state({
  mode: readMode() as ThemeMode,
  hue: readHue(),
  autoHue: readAutoHue(),
});

function media(): MediaQueryList | null {
  return typeof window !== 'undefined' && window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;
}

export function isDark(): boolean {
  if (theme.mode === 'dark') return true;
  if (theme.mode === 'light') return false;
  return !!media()?.matches;
}

export function applyTheme(): void {
  if (typeof document === 'undefined') return;
  document.documentElement.classList.toggle('dark', isDark());
}

export function applyHue(): void {
  if (typeof document === 'undefined') return;
  document.documentElement.style.setProperty('--hue', String(Math.round(theme.hue)));
}

export function watchScheme(): () => void {
  const mq = media();
  if (!mq) return () => {};
  const handler = () => {
    if (theme.mode === 'auto') applyTheme();
  };
  mq.addEventListener('change', handler);
  return () => mq.removeEventListener('change', handler);
}

export function setMode(m: ThemeMode): void {
  theme.mode = m;
  try {
    localStorage.setItem('theme', m);
  } catch {
    /* ignore */
  }
  applyTheme();
}

export function setHue(h: number, persist = true): void {
  const next = ((Math.round(h) % 360) + 360) % 360;
  if (next === theme.hue && persist === false) return;
  theme.hue = next;
  if (persist) {
    try {
      localStorage.setItem('hue', String(next));
    } catch {
      /* ignore */
    }
  }
  applyHue();
}

export function resetHue(): void {
  setHue(DEFAULT_HUE);
}

export function setAutoHue(v: boolean): void {
  theme.autoHue = v;
  try {
    localStorage.setItem('toplaprgb.autoHue', v ? '1' : '0');
  } catch {
    /* ignore */
  }
}

export function hueFromRgb(r: number, g: number, b: number): number | null {
  const mx = Math.max(r, g, b);
  const mn = Math.min(r, g, b);
  const d = mx - mn;
  if (mx < 8 || d < 4) return null;
  let h: number;
  if (mx === r) h = ((g - b) / d) % 6;
  else if (mx === g) h = (b - r) / d + 2;
  else h = (r - g) / d + 4;
  h *= 60;
  if (h < 0) h += 360;
  return h;
}
