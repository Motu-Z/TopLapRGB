import type {
  BlendMode,
  DcPolicy,
  EffectDef,
  FirmwareState,
  HwCap,
  LayerState,
  Layout,
  LightingState,
  ParamDef,
  PowerEnv,
  RunMode,
} from './types';
import { createSocket, fetchBootstrap, initToken, postState, releaseAll as apiReleaseAll, trigger } from './api';
import { requestRedraw, setFrame } from './frame';
import { CAP_RANK, fmtNum } from './meta';
import { applyHue, applyTheme } from './theme.svelte';

export type BoardMode = 'trigger' | 'paint' | 'mask';

export interface PresetSeed {
  effect: string;
  params?: Record<string, string>;
  blend?: string;
  opacity?: number;
  visible?: boolean;
  lumaKey?: boolean;
  mask?: number[] | null;
  keyColors?: Record<string, string>;
}

export interface BuiltinPreset {
  id: string;
  name: string;
  effect: string;
  seeds: PresetSeed[];
}

export interface CustomPreset {
  id: string;
  name: string;
  layers: LayerState[];
}

export const BUILTIN_PRESETS: BuiltinPreset[] = [
  { id: 'office-static', name: '办公静态', effect: 'static', seeds: [{ effect: 'static', params: { color: '#ffd7a8' } }] },
  { id: 'audio-beat', name: '音频律动', effect: 'audio-viz', seeds: [{ effect: 'audio-viz' }] },
  { id: 'screen-sync', name: '屏幕同步', effect: 'screen-ambient', seeds: [{ effect: 'screen-ambient' }] },
  { id: 'sys-monitor', name: '系统监控', effect: 'sys-telemetry', seeds: [{ effect: 'sys-telemetry' }] },
];

const PRESET_KEY = 'toplaprgb.presets';

function loadCustomPresets(): CustomPreset[] {
  try {
    const raw = localStorage.getItem(PRESET_KEY);
    if (!raw) return [];
    const parsed = JSON.parse(raw);
    if (!Array.isArray(parsed)) return [];
    return parsed
      .filter((x) => x && typeof x.id === 'string' && typeof x.name === 'string' && Array.isArray(x.layers))
      .map((x) => ({
        id: String(x.id),
        name: String(x.name),
        layers: x.layers.filter((l: LayerState) => l && typeof l.effect === 'string').map(normalizeStoredLayer),
      }))
      .filter((p) => p.layers.length > 0);
  } catch {
    return [];
  }
}

function normalizeStoredLayer(l: LayerState): LayerState {
  return {
    id: String(l.id || uid()),
    effect: String(l.effect),
    visible: l.visible !== false,
    blend: (l.blend as BlendMode) || 'Normal',
    opacity: typeof l.opacity === 'number' ? l.opacity : 1,
    lumaKey: !!l.lumaKey,
    params: { ...(l.params || {}) },
    mask: Array.isArray(l.mask) ? [...l.mask] : null,
    keyColors: { ...(l.keyColors || {}) },
  };
}

export const app = $state({
  ready: false,
  error: '',
  embed: false,
  skipHome: false,
  view: 'home' as 'home' | 'console',
  layout: null as Layout | null,
  effects: [] as EffectDef[],
  firmware: null as FirmwareState | null,
  state: null as LightingState | null,
  selected: '',
  online: false,
  fps: 0,
  sync: 'ok' as 'ok' | 'pending' | 'saving' | 'error',
  syncError: '',
  toast: { show: false, message: '' },
  ui: {
    group: 'all',
    boardMode: 'trigger' as BoardMode,
    brush: '#ff2d6f',
    erase: false,
    fpsCustom: false,
  },
  customPresets: loadCustomPresets(),
  saveForm: false,
  saveName: '',
});

/* ---------- utilities ---------- */
export function uid(): string {
  return 'L' + Math.random().toString(36).slice(2, 8) + Date.now().toString(36).slice(-3);
}

export function effectOf(id: string | null | undefined): EffectDef | null {
  if (!id) return null;
  return app.effects.find((e) => e.id === id) || null;
}

export function selectedLayer(): LayerState | null {
  const s = app.state;
  if (!s) return null;
  return s.layers.find((l) => l.id === app.selected) || null;
}

export function supports(minCap?: string | null): boolean {
  const rank = CAP_RANK[app.state?.hwCap || 'PerKey'] ?? 3;
  const need = CAP_RANK[minCap || '1zone'] ?? 1;
  return rank >= need;
}

export function zoneName(z: number): string {
  const zone = app.layout?.zones?.[z];
  return zone?.name || '分区 ' + (z + 1);
}

export function defaultsOf(fx: EffectDef | null | undefined): Record<string, string> {
  const out: Record<string, string> = {};
  for (const p of fx?.schema || []) out[p.key] = String(p.default);
  return out;
}

export function newLayer(fx: EffectDef): LayerState {
  return {
    id: uid(),
    effect: fx.id,
    visible: true,
    blend: 'Normal',
    opacity: 1,
    lumaKey: false,
    params: defaultsOf(fx),
    mask: null,
    keyColors: {},
  };
}

export function activeLayerColor(layer: LayerState): string {
  return (layer.keyColors && Object.keys(layer.keyColors).length && layer.params?.color) || layer.params?.color || '#ffffff';
}

/* ---------- toast ---------- */
let toastTimer: ReturnType<typeof setTimeout> | undefined;

export function toast(message: string): void {
  app.toast.message = message;
  app.toast.show = true;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => {
    app.toast.show = false;
  }, 2600);
}

/* ---------- save pipeline (60ms debounce + serialized POST) ---------- */
let saveTimer: ReturnType<typeof setTimeout> | undefined;
let saveSeq = 0;
let chain: Promise<void> = Promise.resolve();

export function save(): void {
  if (!app.state) return;
  clearTimeout(saveTimer);
  app.sync = 'pending';
  saveTimer = setTimeout(flushSave, 60);
}

function flushSave(): void {
  if (!app.state) return;
  const seq = ++saveSeq;
  app.sync = 'saving';
  const snapshot = $state.snapshot(app.state) as LightingState;
  chain = chain.then(async () => {
    try {
      await postState(snapshot);
      if (seq === saveSeq) {
        app.sync = 'ok';
        app.syncError = '';
      }
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      if (seq === saveSeq) {
        app.sync = 'error';
        app.syncError = msg;
        toast('保存失败：' + msg);
      }
    }
  });
}

export function commit(): void {
  save();
  requestRedraw();
}

/* ---------- boot & connection ---------- */
let closeSocket: (() => void) | null = null;
let booted = false;

export async function boot(): Promise<void> {
  if (booted) return;
  booted = true;
  initToken();
  applyTheme();
  applyHue();
  app.embed = new URLSearchParams(location.search).get('embed') === '1';
  try {
    app.skipHome = localStorage.getItem('toplaprgb.skipHome') === '1';
  } catch {
    app.skipHome = false;
  }
  app.view = app.embed || app.skipHome ? 'console' : 'home';
  try {
    const b = await fetchBootstrap();
    app.layout = b.layout;
    app.effects = b.effects || [];
    app.firmware = b.firmware;
    b.state.layers = b.state.layers || [];
    app.state = b.state;
    app.selected = b.state.layers[0]?.id ?? '';
    app.ui.fpsCustom = ![15, 30, 60].includes(b.state.targetFps);
    app.ready = true;
    ensureSupportedSelection();
    normalizeBoardMode();
    closeSocket?.();
    closeSocket = createSocket({
      frame: (frame) => setFrame(frame.buffer as ArrayBuffer),
      online: (on) => {
        app.online = on;
      },
      fps: (n) => {
        if (app.fps !== n) app.fps = n;
      },
    });
  } catch (e) {
    const msg = e instanceof Error ? e.message : String(e);
    app.error = msg;
    toast('无法读取后端状态：' + msg);
  }
}

/* ---------- navigation ---------- */
export function setView(v: 'home' | 'console'): void {
  app.view = v;
  requestRedraw();
}

export function setSkipHome(v: boolean): void {
  app.skipHome = v;
  try {
    localStorage.setItem('toplaprgb.skipHome', v ? '1' : '0');
  } catch {
    /* ignore */
  }
}

/* ---------- board modes ---------- */
export function canPaint(): boolean {
  const L = selectedLayer();
  return !!L && L.effect === 'static' && supports('PerKey');
}

export function canMask(): boolean {
  return supports('PerKey') && !!selectedLayer();
}

export function normalizeBoardMode(): void {
  if (app.ui.boardMode === 'paint' && !canPaint()) app.ui.boardMode = 'trigger';
  if (app.ui.boardMode === 'mask' && !canMask()) app.ui.boardMode = 'trigger';
}

export function setBoardMode(m: BoardMode): void {
  app.ui.boardMode = m;
  requestRedraw();
}

export function setBrush(color: string): void {
  app.ui.brush = color;
}

export function setErase(v: boolean): void {
  app.ui.erase = v;
  requestRedraw();
}

export function triggerKey(led: number, pressed: boolean): void {
  trigger(led, pressed).catch(() => {});
}

export function releaseAllKeys(): void {
  apiReleaseAll().catch(() => {});
}

export function triggerDemo(): void {
  const leds = app.layout?.leds || [];
  if (!leds.length) return;
  const idx = leds[Math.floor(Math.random() * leds.length)].index;
  trigger(idx, true)
    .then(() => setTimeout(() => trigger(idx, false).catch(() => {}), 140))
    .catch(() => {});
}

/* ---------- layer & effect operations ---------- */
function resolveEffect(id: string): EffectDef | null {
  const fx = effectOf(id);
  if (fx && supports(fx.minCap)) return fx;
  return app.effects.find((e) => supports(e.minCap)) || app.effects[0] || null;
}

export function ensureSupportedSelection(): void {
  const s = app.state;
  if (!s || !s.layers.length) return;
  const L = selectedLayer() || s.layers[0];
  const fx = L ? effectOf(L.effect) : null;
  if (!fx || !supports(fx.minCap)) {
    const fallback = resolveEffect(L?.effect || 'static');
    if (fallback && s.layers[0]) {
      const fresh = newLayer(fallback);
      Object.assign(s.layers[0], fresh, { id: s.layers[0].id });
      app.selected = s.layers[0].id;
    }
  }
  normalizeBoardMode();
}

export function setMainEffect(fxId: string): void {
  const s = app.state;
  const fx = effectOf(fxId);
  if (!s || !fx || !supports(fx.minCap)) return;
  let L = s.layers[0];
  if (!L) {
    L = newLayer(fx);
    s.layers.push(L);
  } else {
    const fresh = newLayer(fx);
    Object.assign(L, fresh, { id: L.id });
  }
  app.selected = L.id;
  normalizeBoardMode();
  commit();
}

export function addOverlay(fxId: string): void {
  const s = app.state;
  const fx = effectOf(fxId);
  if (!s || !fx || !supports(fx.minCap)) return;
  const L = newLayer(fx);
  s.layers.push(L);
  app.selected = L.id;
  normalizeBoardMode();
  commit();
}

export function selectLayer(id: string): void {
  app.selected = id;
  normalizeBoardMode();
  requestRedraw();
}

export function toggleLayerVisible(layer: LayerState): void {
  layer.visible = !layer.visible;
  commit();
}

export function moveLayerUp(layer: LayerState): void {
  const s = app.state;
  if (!s) return;
  const i = s.layers.indexOf(layer);
  if (i >= 0 && i < s.layers.length - 1) {
    [s.layers[i], s.layers[i + 1]] = [s.layers[i + 1], s.layers[i]];
    commit();
  }
}

export function moveLayerDown(layer: LayerState): void {
  const s = app.state;
  if (!s) return;
  const i = s.layers.indexOf(layer);
  if (i > 0) {
    [s.layers[i], s.layers[i - 1]] = [s.layers[i - 1], s.layers[i]];
    commit();
  }
}

export function removeLayer(layer: LayerState): void {
  const s = app.state;
  if (!s) return;
  if (s.layers.length <= 1) {
    toast('至少保留一个主灯效');
    return;
  }
  const i = s.layers.indexOf(layer);
  if (i < 0) return;
  s.layers.splice(i, 1);
  if (app.selected === layer.id) {
    app.selected = s.layers.length ? s.layers[0].id : '';
  }
  normalizeBoardMode();
  commit();
}

export function resetLayer(layer: LayerState): void {
  const fx = effectOf(layer.effect);
  if (!fx) return;
  layer.params = defaultsOf(fx);
  layer.keyColors = {};
  layer.mask = null;
  commit();
}

export function setParam(layer: LayerState, p: ParamDef, value: string | number | boolean): void {
  if (!layer.params) layer.params = {};
  let out: string;
  if (p.kind === 'slider') out = fmtNum(Number(value), typeof p.step === 'number' ? p.step : 0.01);
  else if (p.kind === 'bool') out = value ? 'true' : 'false';
  else out = String(value);
  layer.params[p.key] = out;
  save();
  requestRedraw();
}

export function setPalette(layer: LayerState, p: ParamDef, colors: string[]): void {
  if (!layer.params) layer.params = {};
  layer.params[p.key] = colors.join(',');
  save();
  requestRedraw();
}

export function clearKeyColors(layer: LayerState): void {
  layer.keyColors = {};
  commit();
}

export function applyPaint(layer: LayerState, index: number, erase: boolean): void {
  if (!layer.keyColors) layer.keyColors = {};
  const key = String(index);
  if (erase) {
    if (key in layer.keyColors) delete layer.keyColors[key];
  } else {
    layer.keyColors[key] = app.ui.brush;
  }
  save();
  requestRedraw();
}

export function maskSetOf(layer: LayerState, leds: { index: number }[]): Set<number> {
  return new Set(layer.mask || leds.map((l) => l.index));
}

export function beginMask(layer: LayerState, index: number): void {
  layer.mask = [index];
  save();
  requestRedraw();
}

export function applyMaskDrag(layer: LayerState, index: number, add: boolean): void {
  const leds = app.layout?.leds || [];
  const s = maskSetOf(layer, leds);
  if (add) s.add(index);
  else s.delete(index);
  layer.mask = s.size === leds.length ? null : [...s].sort((a, b) => a - b);
  save();
  requestRedraw();
}

export function setMaskAll(layer: LayerState): void {
  layer.mask = null;
  commit();
}

export function invertMask(layer: LayerState): void {
  const leds = app.layout?.leds || [];
  const s = maskSetOf(layer, leds);
  const next = new Set<number>();
  for (const l of leds) if (!s.has(l.index)) next.add(l.index);
  layer.mask = next.size === leds.length ? null : [...next].sort((a, b) => a - b);
  commit();
}

export function toggleZoneMask(layer: LayerState, zone: number): void {
  const leds = app.layout?.leds || [];
  const ids = leds.filter((l) => l.zone === zone).map((l) => l.index);
  const s = maskSetOf(layer, leds);
  const allOn = ids.every((i) => s.has(i));
  for (const i of ids) {
    if (allOn) s.delete(i);
    else s.add(i);
  }
  layer.mask = s.size === leds.length ? null : [...s].sort((a, b) => a - b);
  commit();
}

/* ---------- global / output state ---------- */
export function setHwCap(cap: HwCap): void {
  if (!app.state) return;
  app.state.hwCap = cap;
  ensureSupportedSelection();
  normalizeBoardMode();
  commit();
}

export function setRunMode(mode: RunMode): void {
  if (!app.state) return;
  app.state.runMode = mode;
  save();
}

export function setPowerEnv(env: PowerEnv): void {
  if (!app.state) return;
  app.state.powerEnv = env;
  save();
}

export function setBrightness(v: number): void {
  if (!app.state) return;
  app.state.brightness = Math.max(0, Math.min(1, v));
  save();
}

export function setTargetFps(n: number): void {
  if (!app.state) return;
  app.state.targetFps = Math.max(1, Math.min(120, Math.round(n) || 15));
  save();
}

export function setFpsPreset(v: number): void {
  if (!app.state) return;
  app.ui.fpsCustom = false;
  app.state.targetFps = v;
  save();
}

export function enableCustomFps(): void {
  app.ui.fpsCustom = true;
}

export function setGlobalSpeedScale(v: number): void {
  if (!app.state) return;
  app.state.globalSpeedScale = v;
  save();
}

export function setUseGlobalInput(v: boolean): void {
  if (!app.state) return;
  app.state.useGlobalInput = v;
  save();
}

export function setIdleTimeout(seconds: number): void {
  if (!app.state) return;
  app.state.idleTimeoutSeconds = seconds;
  save();
}

export function setDcPolicy(policy: DcPolicy): void {
  if (!app.state) return;
  app.state.dcPolicy = policy;
  save();
}

export function setDcMaxFps(v: number): void {
  if (!app.state) return;
  app.state.dcMaxFps = Math.max(1, Math.min(120, Math.round(v)));
  save();
}

export function setDcBrightnessCap(v: number): void {
  if (!app.state) return;
  app.state.dcBrightnessCap = Math.max(0, Math.min(1, v));
  save();
}

export function setDcSpeedScale(v: number): void {
  if (!app.state) return;
  app.state.dcSpeedScale = v;
  save();
}

/* ---------- presets ---------- */
function materializeLayer(src: Partial<LayerState>): LayerState | null {
  if (!src || !src.effect) return null;
  const fx = effectOf(src.effect);
  if (!fx) return null;
  const useSource = supports(fx.minCap);
  const target = useSource ? fx : resolveEffect(src.effect);
  if (!target) return null;
  const L = newLayer(target);
  if (useSource && target.id === src.effect) {
    L.visible = src.visible !== false;
    L.blend = (src.blend as BlendMode) || 'Normal';
    L.opacity = typeof src.opacity === 'number' ? src.opacity : 1;
    L.lumaKey = !!src.lumaKey;
    for (const p of target.schema) {
      const v = src.params?.[p.key];
      if (v !== undefined && v !== null && v !== '') L.params[p.key] = String(v);
    }
    L.mask = Array.isArray(src.mask) ? [...src.mask] : null;
    L.keyColors = src.keyColors ? { ...src.keyColors } : {};
  }
  return L;
}

function applyPresetSeeds(seeds: Partial<LayerState>[]): void {
  const s = app.state;
  if (!s) return;
  const layers = seeds.map((seed) => materializeLayer(seed)).filter((x): x is LayerState => !!x);
  if (!layers.length) {
    toast('该预设没有可用灯效');
    return;
  }
  s.layers = layers;
  app.selected = layers[0].id;
  normalizeBoardMode();
  commit();
}

export function applyBuiltinPreset(p: BuiltinPreset): void {
  applyPresetSeeds(p.seeds);
}

export function applyCustomPreset(p: CustomPreset): void {
  applyPresetSeeds(p.layers);
}

export function openSaveForm(): void {
  app.saveName = '我的预设 ' + (app.customPresets.length + 1);
  app.saveForm = true;
}

export function cancelSaveForm(): void {
  app.saveForm = false;
  app.saveName = '';
}

export function saveCustomPreset(name: string): void {
  const s = app.state;
  if (!s) return;
  const clean = name.trim() || '我的预设 ' + (app.customPresets.length + 1);
  const snap = $state.snapshot(s.layers) as LayerState[];
  const layers: LayerState[] = snap.map((l) => ({
    ...l,
    params: { ...(l.params || {}) },
    mask: Array.isArray(l.mask) ? [...l.mask] : null,
    keyColors: { ...(l.keyColors || {}) },
  }));
  const item: CustomPreset = {
    id: 'p' + Date.now().toString(36) + Math.random().toString(36).slice(2, 6),
    name: clean,
    layers,
  };
  app.customPresets.push(item);
  persistCustomPresets();
  app.saveForm = false;
  app.saveName = '';
}

export function deleteCustomPreset(id: string): void {
  const i = app.customPresets.findIndex((p) => p.id === id);
  if (i < 0) return;
  app.customPresets.splice(i, 1);
  persistCustomPresets();
}

function persistCustomPresets(): void {
  try {
    localStorage.setItem(PRESET_KEY, JSON.stringify(app.customPresets));
  } catch {
    /* ignore */
  }
}
