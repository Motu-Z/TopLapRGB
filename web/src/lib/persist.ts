import type { BlendMode } from './types';

/** 前端枚举与后端线格式枚举的互转。 */
export const BLEND_TO_WIRE: Record<BlendMode, string> = { normal: 'Normal', add: 'Add', screen: 'Screen', multiply: 'Multiply' };
export const BLEND_FROM_WIRE: Record<string, BlendMode> = { Normal: 'normal', Add: 'add', Screen: 'screen', Multiply: 'multiply' };

const clamp = (v: number, a: number, b: number) => Math.max(a, Math.min(b, v));

const PRESET_KEY = 'tlr.presets';
const PRESET_BAK_KEY = 'tlr.presets.bak';
const PAINT_PRESETS_KEY = 'tlr.paintPresets';
const CUSTOM_ZONES_KEY = 'tlr.customZones';
const HIDDEN_BUILTIN_ZONES_KEY = 'tlr.hiddenBuiltinZones';
const GLOBAL_BINDINGS_KEY = 'tlr.globalBindings';

export interface CustomPreset {
  id: string;
  name: string;
  layers: {
    fxId: string;
    enabled: boolean;
    blend: BlendMode;
    opacity: number;
    lumaKey: boolean;
    params: Record<string, string>;
    mask: number[] | null;
    keyColors: Record<string, string>;
  }[];
}

export interface PaintPreset {
  id: string;
  name: string;
  keyColors: Record<string, string>;
}

export type GlobalHotkeyAction = 'toggleLighting' | 'nextEffect' | 'restoreSoftware' | 'restoreAndNextEffect' | 'peekSystemRule' | 'toggleSystemRule';

export interface GlobalHotkeyBinding {
  combo: string;
  action: GlobalHotkeyAction;
}

export interface CustomZone {
  id: string;
  name: string;
  keys: number[];
}

export const DEFAULT_GLOBAL_BINDINGS: GlobalHotkeyBinding[] = [
  { combo: 'Ctrl+Alt+F9', action: 'toggleLighting' },
  { combo: 'Ctrl+Alt+F10', action: 'nextEffect' },
  { combo: 'Ctrl+Shift+F6', action: 'restoreSoftware' },
  { combo: 'Ctrl+Shift+F7', action: 'restoreAndNextEffect' },
  { combo: '', action: 'peekSystemRule' },
  { combo: '', action: 'toggleSystemRule' },
];

function ensureGlobalBindingActions(bindings: GlobalHotkeyBinding[]): GlobalHotkeyBinding[] {
  const out = bindings.map((b) => ({ ...b }));
  for (const def of DEFAULT_GLOBAL_BINDINGS) {
    if (!out.some((b) => b.action === def.action)) out.push({ ...def });
  }
  return out;
}

function parseStoredPresets(raw: string | null): CustomPreset[] | null {
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw);
    if (!Array.isArray(parsed)) return null;
    return parsed
      .filter((x) => x && typeof x.id === 'string' && typeof x.name === 'string' && Array.isArray(x.layers))
      .map((x) => ({
        id: String(x.id),
        name: String(x.name),
        layers: x.layers.map(normalizeStoredLayer).filter((l): l is CustomPreset['layers'][number] => !!l),
      }))
      .filter((p) => p.layers.length > 0);
  } catch {
    return null;
  }
}

function normalizeStoredLayer(l: Record<string, unknown>): CustomPreset['layers'][number] | null {
  if (!l || typeof l !== 'object') return null;
  const legacy = typeof l.effect === 'string' && typeof l.fxId !== 'string';
  const fxId = String(legacy ? l.effect : l.fxId || '');
  if (!fxId) return null;
  const blendRaw = String(l.blend || 'Normal');
  const blend = (BLEND_FROM_WIRE[blendRaw] || blendRaw.toLowerCase()) as BlendMode;
  const opacity = typeof l.opacity === 'number' ? (legacy ? l.opacity * 100 : l.opacity) : 100;
  return {
    fxId,
    enabled: legacy ? l.visible !== false : l.enabled !== false,
    blend: BLEND_TO_WIRE[blend] ? blend : 'normal',
    opacity: clamp(Math.round(opacity), 0, 100),
    lumaKey: !!l.lumaKey,
    params: l.params && typeof l.params === 'object' ? { ...(l.params as Record<string, string>) } : {},
    mask: Array.isArray(l.mask) ? [...(l.mask as number[])] : null,
    keyColors: l.keyColors && typeof l.keyColors === 'object' ? { ...(l.keyColors as Record<string, string>) } : {},
  };
}

export function readStoredPresets(): CustomPreset[] {
  try {
    const main = parseStoredPresets(localStorage.getItem(PRESET_KEY));
    if (main) return main;
    return parseStoredPresets(localStorage.getItem(PRESET_BAK_KEY)) || [];
  } catch {
    return [];
  }
}

export function persistCustomPresets(presets: CustomPreset[]): void {
  try {
    const prev = localStorage.getItem(PRESET_KEY);
    if (prev !== null) localStorage.setItem(PRESET_BAK_KEY, prev);
    localStorage.setItem(PRESET_KEY, JSON.stringify(presets));
  } catch { /* ignore */ }
}

export function readPaintPresets(): PaintPreset[] {
  try {
    const raw = localStorage.getItem(PAINT_PRESETS_KEY);
    if (!raw) return [];
    const arr = JSON.parse(raw);
    if (!Array.isArray(arr)) return [];
    return arr
      .filter((p) => p && typeof p.id === 'string' && typeof p.name === 'string' && p.keyColors && typeof p.keyColors === 'object' && !Array.isArray(p.keyColors))
      .map((p) => ({
        id: String(p.id),
        name: String(p.name),
        keyColors: Object.fromEntries(
          Object.entries(p.keyColors as Record<string, unknown>).filter(([k, v]) => Number.isFinite(Number(k)) && typeof v === 'string'),
        ) as Record<string, string>,
      }));
  } catch {
    return [];
  }
}

export function persistPaintPresets(presets: PaintPreset[]): void {
  try { localStorage.setItem(PAINT_PRESETS_KEY, JSON.stringify(presets)); } catch { /* ignore */ }
}

export function readCustomZones(): CustomZone[] {
  try {
    const raw = localStorage.getItem(CUSTOM_ZONES_KEY);
    if (!raw) return [];
    const arr = JSON.parse(raw);
    if (!Array.isArray(arr)) return [];
    return arr
      .filter((z) => z && typeof z.id === 'string' && typeof z.name === 'string' && Array.isArray(z.keys))
      .map((z) => ({
        id: String(z.id),
        name: String(z.name),
        keys: z.keys.filter((n: unknown) => typeof n === 'number' && Number.isFinite(n)),
      }));
  } catch {
    return [];
  }
}

export function clearStoredCustomZones(): void {
  try { localStorage.removeItem(CUSTOM_ZONES_KEY); } catch { /* ignore */ }
}

export function readHiddenBuiltinZones(): number[] {
  try {
    const raw = localStorage.getItem(HIDDEN_BUILTIN_ZONES_KEY);
    if (!raw) return [];
    const arr = JSON.parse(raw);
    if (!Array.isArray(arr)) return [];
    return arr.filter((n: unknown): n is number => typeof n === 'number' && Number.isInteger(n) && n >= 0);
  } catch {
    return [];
  }
}

export function persistHiddenBuiltinZones(zones: number[]): void {
  try { localStorage.setItem(HIDDEN_BUILTIN_ZONES_KEY, JSON.stringify(zones)); } catch { /* ignore */ }
}

export function readGlobalBindings(): GlobalHotkeyBinding[] {
  try {
    const raw = localStorage.getItem(GLOBAL_BINDINGS_KEY);
    if (!raw) return DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
    const arr = JSON.parse(raw);
    if (!Array.isArray(arr) || !arr.length) return DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
    return ensureGlobalBindingActions(arr
      .filter((b) => b && typeof b.combo === 'string' && typeof b.action === 'string')
      .map((b) => ({ combo: String(b.combo), action: b.action as GlobalHotkeyAction })));
  } catch {
    return DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
  }
}

export function persistGlobalBindings(bindings: GlobalHotkeyBinding[]): void {
  try { localStorage.setItem(GLOBAL_BINDINGS_KEY, JSON.stringify(bindings)); } catch { /* ignore */ }
}
