import { CAP_RANK, declaredParamKeys, defaultParams, isPerKeyStyle, localizeTerm, normalizeEffects, normalizeParamValue } from './meta';
import { I18N } from './i18n';
import { buildKeys } from './keyboard';
import { createSocket, fetchBootstrap, fetchHotkeys, fetchVersion, initToken, postFirmwarePreset, postFirmwareSave, postHotkeys, postState, releaseAll as apiReleaseAll, trigger as apiTrigger } from './api';
import { setFrame } from './frame';
import { comboToWire, wireToCombo, type HotkeyConfigWithGlobal, type WireGlobalBinding } from './hotkey-wire';
import type {
  BatteryMode, BlendMode, BoardMode, Bootstrap, CalibrationEvent, Capabilities, DetectedInfo, DeviceInfo, DcPolicy, EffectDef, FirmwareState,
  GlobalState, HardwareCap, HotkeyConfig, HwCap, KeyGeom, Lang, LayerState, Layout, LightingState,
  ParamDef, PowerEnv, PowerSource, RunMode, ThemePref, UIRunMode, ViewId, WireLayerState,
} from './types';

const BLEND_TO_WIRE: Record<BlendMode, string> = { normal: 'Normal', add: 'Add', screen: 'Screen', multiply: 'Multiply' };
const BLEND_FROM_WIRE: Record<string, BlendMode> = { Normal: 'normal', Add: 'add', Screen: 'screen', Multiply: 'multiply' };
const BAT_TO_WIRE: Record<BatteryMode, DcPolicy> = { normal: 'Normal', powersave: 'PowerSave', off: 'Off' };
const BAT_FROM_WIRE: Record<string, BatteryMode> = { Normal: 'normal', PowerSave: 'powersave', Off: 'off' };
const CAP_FROM_WIRE: Record<string, HardwareCap> = { PerKey: 'perkey', FourZone: '4zone', OneZone: '1zone' };
const RUN_FROM_WIRE: Record<string, UIRunMode> = { ActiveSoftware: 'software', FirmwareNative: 'firmware', Idle: 'idle' };
const RUN_TO_WIRE: Record<UIRunMode, RunMode> = { software: 'ActiveSoftware', firmware: 'FirmwareNative', idle: 'Idle' };

const FPS_PRESETS = [15, 30, 60];
const MAX_TARGET_FPS = 60;
const MAX_DC_FPS = 30;
const IDLE_PRESETS = [0, 10, 180];

type ScalarFields = Pick<LightingState,
  'hwCap' | 'runMode' | 'powerEnv' | 'brightness' | 'targetFps' | 'globalSpeedScale'
  | 'useGlobalInput' | 'idleTimeoutSeconds' | 'dcPolicy' | 'dcMaxFps' | 'dcBrightnessCap' | 'dcSpeedScale' | 'openInAppWindow' | 'preferredPort'>;
const PRESET_KEY = 'tlr.presets';
const PRESET_BAK_KEY = 'tlr.presets.bak';
const SKIP_KEY = 'tlr.skipHome';

const clamp = (v: number, a: number, b: number) => Math.max(a, Math.min(b, v));
const clone = <T>(v: T): T => JSON.parse(JSON.stringify(v)) as T;
const newBid = () => 'l' + Math.random().toString(36).slice(2, 8) + Date.now().toString(36).slice(-3);

let nextLayerId = 1;

export function makeLayer(fxId: string, opts: Partial<LayerState> = {}): LayerState {
  return {
    id: opts.id ?? nextLayerId++,
    bid: opts.bid || newBid(),
    fxId,
    enabled: opts.enabled ?? true,
    blend: opts.blend || 'normal',
    opacity: opts.opacity ?? 100,
    lumaKey: opts.lumaKey ?? false,
    params: { ...(opts.params || {}) },
    mask: opts.mask instanceof Set ? new Set(opts.mask) : null,
    keyColors: { ...(opts.keyColors || {}) },
  };
}

export interface PresetSeed {
  effect: string;
  params?: Record<string, string>;
  blend?: BlendMode;
  opacity?: number;
  lumaKey?: boolean;
  mask?: number[] | null;
  keyColors?: Record<string, string>;
}

export interface BuiltinPreset {
  id: string;
  effect: string;
  nameKey: string;
  metaKey: string;
  seeds: PresetSeed[];
}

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

export type SettingsTab = 'general' | 'input' | 'firmware' | 'sources' | 'data' | 'about';
export type GlobalHotkeyAction = 'toggleLighting' | 'nextEffect' | 'restoreSoftware' | 'restoreAndNextEffect';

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
];

const CUSTOM_ZONES_KEY = 'tlr.customZones';
const GLOBAL_BINDINGS_KEY = 'tlr.globalBindings';

export const BUILTIN_PRESETS: BuiltinPreset[] = [
  { id: 'office-static', effect: 'static', nameKey: 'presetOffice', metaKey: 'presetOfficeMeta', seeds: [{ effect: 'static', params: { style: 'single', color: '#ffd7a8' } }] },
  { id: 'audio-beat', effect: 'audio-viz', nameKey: 'presetAudio', metaKey: 'presetAudioMeta', seeds: [{ effect: 'audio-viz' }] },
  { id: 'screen-sync', effect: 'screen-ambient', nameKey: 'presetScreen', metaKey: 'presetScreenMeta', seeds: [{ effect: 'screen-ambient' }] },
  { id: 'sys-monitor', effect: 'sys-telemetry', nameKey: 'presetSys', metaKey: 'presetSysMeta', seeds: [{ effect: 'sys-telemetry' }] },
];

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

function readStoredPresets(): CustomPreset[] {
  try {
    const main = parseStoredPresets(localStorage.getItem(PRESET_KEY));
    if (main) return main;
    return parseStoredPresets(localStorage.getItem(PRESET_BAK_KEY)) || [];
  } catch {
    return [];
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

class AppStore {
  ready = $state(false);
  error = $state('');
  online = $state(false);
  sync = $state<'ok' | 'pending' | 'saving' | 'error'>('ok');
  syncError = $state('');
  wsFps = $state(0);
  embed = $state(false);
  skipHome = $state(false);
  view = $state<ViewId>('console');
  settingsTab = $state<SettingsTab>('general');
  customZones = $state<CustomZone[]>([]);
  globalBindings = $state<GlobalHotkeyBinding[]>(DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b })));
  paintSessionActive = $state(false);
  private paintSnapshot: Record<string, string> | null = null;
  lang = $state<Lang>((() => {
    try { return localStorage.getItem('tlr.lang') === 'en' ? 'en' : 'zh'; } catch { return 'zh'; }
  })());
  themePref = $state<ThemePref>((() => {
    try {
      const s = localStorage.getItem('tlr.theme');
      return s === 'light' || s === 'dark' || s === 'auto' ? s : 'auto';
    } catch { return 'auto'; }
  })());

  group = $state('all');
  boardMode = $state<BoardMode>('trigger');
  brush = $state('#9bc0c9');
  erase = $state(false);

  layout = $state<Layout | null>(null);
  effects = $state<EffectDef[]>([]);
  firmware = $state<FirmwareState | null>(null);
  hardwareAttached = $state(false);
  hardwareFaulted = $state(false);
  leaseWarning = $state('');
  device = $state<DeviceInfo>({ attached: false, driverId: '', key: '', layoutId: '', layoutName: '' });
  appVersion = $state('');
  serverInfo = $state<{ preferredPort: number; actualPort: number; portFallback: boolean }>({ preferredPort: 0, actualPort: 0, portFallback: false });
  calibration = $state<CalibrationEvent>({
    phase: 'Idle',
    mode: 'check',
    index: 0,
    total: 0,
    currentOffset: null,
    capturePaused: false,
    capturedCount: 0,
    recent: [],
    unlitKeys: [],
    verifyInput: null,
    verifyOffset: null,
    verifyExpectedKeyId: null,
    verifyError: null,
    verifyResults: [],
    layoutId: null,
    layoutName: null,
    currentKeyId: null,
    currentKeyLabel: null,
    keyOverrides: null,
    conflicts: null,
    unlitLayoutKeys: null,
    localOverrides: null,
  });
  capabilities = $state<Capabilities>({
    audioAvailable: false,
    screenAvailable: false,
    telemetryAvailable: false,
    firmwareRead: false,
    firmwarePersist: false,
  });
  hotkeys = $state<HotkeyConfig>({
    enabled: true,
    brightnessStepPercent: 25,
    bindings: [
      { code: 177, action: 'brightnessDown' },
      { code: 178, action: 'brightnessUp' },
    ],
  });
  keys = $state<KeyGeom[]>([]);
  canvasH = $state(506);

  layers = $state<LayerState[]>([]);
  selectedId = $state(0);
  customPresets = $state<CustomPreset[]>([]);
  toastVal = $state({ show: false, message: '' });
  paintVersion = $state(0);

  hwCap = $state<HwCap>('PerKey');
  runMode = $state<RunMode>('ActiveSoftware');
  powerEnv = $state<PowerEnv>('AC');
  brightness = $state(1);
  targetFps = $state(15);
  globalSpeedScale = $state(1);
  useGlobalInput = $state(true);
  openInAppWindow = $state(true);
  preferredPort = $state(0);
  idleTimeoutSeconds = $state(0);
  dcPolicy = $state<DcPolicy>('Normal');
  dcMaxFps = $state(15);
  dcBrightnessCap = $state(0.5);
  dcSpeedScale = $state(0.7);

  _fpsCustom = $state(false);
  _idleCustom = $state(false);

  global!: GlobalState;
  detected!: DetectedInfo;

  private booted = false;
  private suppressSave = true;
  private stopTracking: (() => void) | null = null;
  private closeSocket: (() => void) | null = null;
  private saveTimer: ReturnType<typeof setTimeout> | undefined;
  private saveSeq = 0;
  private pullSeq = 0;
  private chain: Promise<void> = Promise.resolve();
  private toastTimer: ReturnType<typeof setTimeout> | undefined;
  private effectParamCache: Record<string, Record<string, string>> = {};
  // 服务端已确认的标量值；本地值与之一致才允许被 /api/state 回显覆盖。
  private confirmedScalars: ScalarFields = {
    hwCap: 'PerKey',
    runMode: 'ActiveSoftware',
    powerEnv: 'AC',
    brightness: 1,
    targetFps: 15,
    globalSpeedScale: 1,
    useGlobalInput: true,
    openInAppWindow: true,
    preferredPort: 0,
    idleTimeoutSeconds: 0,
    dcPolicy: 'Normal',
    dcMaxFps: 15,
    dcBrightnessCap: 0.5,
    dcSpeedScale: 0.7,
  };

  constructor() {
    this.buildAdapters();
  }

  private buildAdapters(): void {
    const s = this;
    const g = {} as GlobalState;
    const prop = (obj: object, name: string, get: () => unknown, set?: (v: unknown) => void) => {
      Object.defineProperty(obj, name, { enumerable: true, configurable: true, get, set });
    };

    prop(g, 'outputMode', () => RUN_FROM_WIRE[s.runMode] || 'software', (v) => { s.runMode = RUN_TO_WIRE[v as UIRunMode] || 'ActiveSoftware'; });
    prop(g, 'fps', () => s.targetFps, (v) => {
      const n = clamp(Math.round(Number(v) || 0), 1, MAX_TARGET_FPS);
      if (!FPS_PRESETS.includes(n)) s._fpsCustom = true;
      s.targetFps = n;
    });
    prop(g, 'fpsCustom', () => s._fpsCustom || !FPS_PRESETS.includes(s.targetFps), (v) => {
      if (v) s._fpsCustom = true;
      else s._fpsCustom = false;
    });
    prop(g, 'speed', () => s.globalSpeedScale, (v) => { s.globalSpeedScale = clamp(Number(v) || 1, 0.25, 2); });
    prop(g, 'keyHook', () => s.useGlobalInput, (v) => { s.useGlobalInput = !!v; });
    prop(g, 'idle', () => s.idleTimeoutSeconds, (v) => {
      const n = clamp(Math.round(Number(v) || 0), 0, 86400);
      if (!IDLE_PRESETS.includes(n)) s._idleCustom = true;
      s.idleTimeoutSeconds = n;
    });
    prop(g, 'idleCustom', () => s._idleCustom || !IDLE_PRESETS.includes(s.idleTimeoutSeconds), (v) => {
      if (v) {
        s._idleCustom = true;
        if (s.idleTimeoutSeconds <= 0) s.idleTimeoutSeconds = 120;
      } else {
        s._idleCustom = false;
      }
    });
    prop(g, 'idleCustomSec', () => s.idleTimeoutSeconds, (v) => { s.idleTimeoutSeconds = clamp(Math.round(Number(v) || 1), 1, 86400); });
    prop(g, 'batMode', () => BAT_FROM_WIRE[s.dcPolicy] || 'normal', (v) => { s.dcPolicy = BAT_TO_WIRE[v as BatteryMode] || 'Normal'; });
    prop(g, 'batFps', () => s.dcMaxFps, (v) => { s.dcMaxFps = clamp(Math.round(Number(v) || 1), 1, MAX_DC_FPS); });
    prop(g, 'batBri', () => Math.round(s.dcBrightnessCap * 100), (v) => { s.dcBrightnessCap = clamp(Number(v) || 0, 0, 100) / 100; });
    prop(g, 'batSpeed', () => s.dcSpeedScale, (v) => { s.dcSpeedScale = clamp(Number(v) || 0.1, 0.1, 2); });
    this.global = g;

    const d = {} as DetectedInfo;
    prop(d, 'cap', () => CAP_FROM_WIRE[s.hwCap] || 'perkey');
    prop(d, 'power', () => (s.powerEnv === 'DC' ? 'dc' : 'ac'));
    prop(d, 'hasBattery', () => s.powerEnv !== 'None');
    this.detected = d;
  }

  t(key: string): string {
    return I18N[this.lang][key] ?? key;
  }

  tt(text: string, fxId?: string | null, key?: string | null): string {
    return localizeTerm(text, this.lang, fxId, key);
  }

  isDark(): boolean {
    const t = document.documentElement.dataset.theme;
    return t === 'dark' || (t !== 'light' && matchMedia('(prefers-color-scheme: dark)').matches);
  }

  get selectedLayer(): LayerState {
    return this.layers.find((l) => l.id === this.selectedId) || this.layers[this.layers.length - 1];
  }

  get paintMap(): Map<number, string> {
    const m = new Map<number, string>();
    const l = this.selectedLayer;
    if (!l?.keyColors) return m;
    for (const k in l.keyColors) {
      const n = Number(k);
      if (Number.isFinite(n)) m.set(n, l.keyColors[k]);
    }
    return m;
  }

  get outputBrightness(): number {
    return Math.round(this.brightness * 100);
  }
  set outputBrightness(v: number) {
    this.brightness = clamp(Number(v) || 0, 0, 100) / 100;
  }

  get effectiveSpeed(): number {
    return this.detected.hasBattery && this.detected.power === 'dc' && this.global.batMode === 'powersave'
      ? Math.min(this.global.speed, this.global.batSpeed)
      : this.global.speed;
  }

  get effectiveBrightness(): number {
    if (this.global.outputMode === 'idle') return 0;
    const cap = this.detected.hasBattery && this.detected.power === 'dc' && this.global.batMode === 'powersave'
      ? this.global.batBri / 100 : 1;
    return Math.min(this.brightness, cap);
  }

  get effectiveFps(): number {
    if (this.global.outputMode === 'idle') return 0;
    return this.detected.hasBattery && this.detected.power === 'dc' && this.global.batMode === 'powersave'
      ? Math.min(this.global.fps, this.global.batFps) : this.global.fps;
  }

  get effectiveIdleTimeout(): number {
    return this.idleTimeoutSeconds;
  }

  effectOf(id: string | null | undefined): EffectDef | null {
    if (!id) return null;
    return this.effects.find((e) => e.id === id) || null;
  }

  isEffectSupported(fx: EffectDef | null | undefined): boolean {
    if (!fx) return false;
    if (!this.effectAvailable(fx)) return false;
    return (CAP_RANK[fx.minCap] ?? 3) <= (CAP_RANK[this.hwCap] ?? 3);
  }

  effectAvailable(fx: EffectDef | null | undefined): boolean {
    if (!fx) return false;
    if (fx.id === 'screen-ambient') return this.capabilities.screenAvailable;
    if (fx.id === 'audio-viz') return this.capabilities.audioAvailable;
    if (fx.id === 'sys-telemetry') return this.capabilities.telemetryAvailable;
    return true;
  }

  supports(minCap: string | null | undefined): boolean {
    return (CAP_RANK[minCap || '1zone'] ?? 1) <= (CAP_RANK[this.hwCap] ?? 3);
  }

  /* ---------- toast ---------- */
  toast(message: string): void {
    this.toastVal.message = message;
    this.toastVal.show = true;
    clearTimeout(this.toastTimer);
    this.toastTimer = setTimeout(() => { this.toastVal.show = false; }, 2600);
  }

  /* ---------- wire mapping ---------- */
  private fromWireLayer(w: WireLayerState): LayerState {
    const fx = this.effectOf(w.effect) || this.effects[0] || null;
    const fxId = fx?.id || w.effect || 'static';
    const defaults = defaultParams(fx);
    const params: Record<string, string> = { ...defaults };
    for (const k in w.params || {}) {
      if (!(k in params)) continue;
      const v = w.params![k];
      if (v !== undefined && v !== null && v !== '') params[k] = normalizeParamValue(fx, k, String(v));
    }
    return {
      id: nextLayerId++,
      bid: w.id || newBid(),
      fxId,
      enabled: w.visible !== false,
      blend: BLEND_FROM_WIRE[w.blend] || 'normal',
      opacity: clamp(Math.round(typeof w.opacity === 'number' && Number.isFinite(w.opacity) ? w.opacity * 100 : 100), 0, 100),
      lumaKey: !!w.lumaKey,
      params,
      mask: Array.isArray(w.mask) ? new Set(w.mask.filter((n) => Number.isFinite(n))) : null,
      keyColors: w.keyColors && typeof w.keyColors === 'object'
        ? Object.fromEntries(Object.entries(w.keyColors).filter(([k, v]) => Number.isFinite(Number(k)) && typeof v === 'string'))
        : {},
    };
  }

  private toWireLayer(l: LayerState): WireLayerState {
    // 仅发送后端 schema 声明的参数，剔除前端展示层注入项（waveform/shape/falloff）
    const declared = declaredParamKeys(l.fxId);
    const params: Record<string, string> = {};
    for (const [k, v] of Object.entries(l.params)) {
      if (declared && !declared.has(k)) continue;
      params[k] = v;
    }
    return {
      id: l.bid,
      effect: l.fxId,
      visible: l.enabled,
      blend: BLEND_TO_WIRE[l.blend] || 'Normal',
      opacity: clamp(l.opacity / 100, 0, 1),
      lumaKey: l.lumaKey,
      params,
      mask: l.mask === null ? null : [...l.mask].sort((a, b) => a - b),
      keyColors: { ...l.keyColors },
    };
  }

  serialize(): LightingState {
    const layers = [...this.layers].reverse().map((l) => this.toWireLayer(l));
    return {
      hwCap: this.hwCap,
      runMode: this.runMode,
      powerEnv: this.powerEnv,
      brightness: clamp(this.brightness, 0, 1),
      targetFps: clamp(Math.round(this.targetFps), 1, MAX_TARGET_FPS),
      globalSpeedScale: clamp(this.globalSpeedScale, 0.25, 2),
      useGlobalInput: this.useGlobalInput,
      openInAppWindow: this.openInAppWindow,
      preferredPort: this.preferredPort,
      idleTimeoutSeconds: clamp(Math.round(this.idleTimeoutSeconds), 0, 86400),
      dcPolicy: this.dcPolicy,
      dcMaxFps: clamp(Math.round(this.dcMaxFps), 1, MAX_DC_FPS),
      dcBrightnessCap: clamp(this.dcBrightnessCap, 0, 1),
      dcSpeedScale: clamp(this.dcSpeedScale, 0.1, 2),
      layers,
    };
  }

  private applyWire(st: Partial<LightingState>, keepSelection = false): void {
    const prevSel = this.selectedLayer?.bid;
    const num = (v: unknown, def: number): number => {
      const n = typeof v === 'number' ? v : Number(v);
      return Number.isFinite(n) ? n : def;
    };
    this.hwCap = st.hwCap === 'FourZone' || st.hwCap === 'OneZone' || st.hwCap === 'PerKey' ? st.hwCap : 'PerKey';
    this.runMode = st.runMode === 'FirmwareNative' || st.runMode === 'Idle' || st.runMode === 'ActiveSoftware' ? st.runMode : 'ActiveSoftware';
    this.powerEnv = st.powerEnv === 'DC' || st.powerEnv === 'None' || st.powerEnv === 'AC' ? st.powerEnv : 'AC';
    this.brightness = clamp(num(st.brightness, 1), 0, 1);
    this.targetFps = clamp(Math.round(num(st.targetFps, 15)) || 15, 1, MAX_TARGET_FPS);
    this.globalSpeedScale = clamp(num(st.globalSpeedScale, 1), 0.25, 2);
    this.useGlobalInput = st.useGlobalInput !== false;
    this.openInAppWindow = st.openInAppWindow !== false;
    const pp = Math.round(num(st.preferredPort, 0));
    this.preferredPort = (pp === 0 || (pp >= 1024 && pp <= 65535)) ? pp : 0;
    this.idleTimeoutSeconds = clamp(Math.round(num(st.idleTimeoutSeconds, 0)), 0, 86400);
    this.dcPolicy = st.dcPolicy === 'PowerSave' || st.dcPolicy === 'Off' || st.dcPolicy === 'Normal' ? st.dcPolicy : 'Normal';
    this.dcMaxFps = clamp(Math.round(num(st.dcMaxFps, 15)) || 15, 1, MAX_DC_FPS);
    this.dcBrightnessCap = clamp(num(st.dcBrightnessCap, 0.5), 0, 1);
    this.dcSpeedScale = clamp(num(st.dcSpeedScale, 0.7), 0.1, 2);
    this._fpsCustom = !FPS_PRESETS.includes(this.targetFps);
    this._idleCustom = !IDLE_PRESETS.includes(this.idleTimeoutSeconds);

    const wireLayers = Array.isArray(st.layers) ? st.layers.filter((w) => w && typeof w === 'object') : [];
    const ui = [...wireLayers].reverse().map((w) => this.fromWireLayer(w));
    if (!ui.length) {
      const fx = this.effects.find((e) => this.isEffectSupported(e)) || this.effects[0];
      ui.push(makeLayer(fx?.id || 'static', { params: defaultParams(fx) }));
    }
    this.layers = ui;
    if (keepSelection && prevSel) {
      const found = ui.find((l) => l.bid === prevSel);
      this.selectedId = found ? found.id : ui[ui.length - 1].id;
    } else {
      this.selectedId = ui[ui.length - 1].id;
    }
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  /* ---------- boot & persistence ---------- */
  async boot(): Promise<void> {
    if (this.booted) return;
    this.booted = true;
    initToken();
    const q = new URLSearchParams(location.search);
    this.embed = q.get('embed') === '1';
    try {
      this.skipHome = localStorage.getItem(SKIP_KEY) === '1';
    } catch {
      this.skipHome = false;
    }
    this.customPresets = readStoredPresets();
    this.customZones = this.readCustomZones();
    this.globalBindings = this.readGlobalBindings();
    const qv = q.get('view');
    if (qv === 'about') {
      this.view = 'settings';
      this.settingsTab = 'about';
    } else if (qv === 'home' || qv === 'console' || qv === 'settings') {
      this.view = qv;
    } else {
      this.view = this.embed || this.skipHome ? 'console' : 'home';
    }

    try {
      const b = await fetchBootstrap();
      this.layout = b.layout;
      this.effects = normalizeEffects(b.effects || []);
      this.applyServerMeta(b);
      const built = buildKeys(b.layout);
      this.keys = built.keys;
      this.canvasH = built.height;
      this.suppressSave = true;
      this.applyWire(b.state);
      this.confirmedScalars = this.readScalars();
      this.ready = true;
      this.startTracking();
      this.connectSocket();
      void this.refreshHotkeys();
      void this.refreshVersion();
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      this.error = msg;
      this.toast(this.t('loadErr') + '：' + msg);
    }
  }

  private async refreshVersion(): Promise<void> {
    try {
      this.appVersion = await fetchVersion();
    } catch {
      this.appVersion = '';
    }
  }

  private applyServerMeta(b: Bootstrap): void {
    this.firmware = b.firmware;
    this.hardwareAttached = b.hardwareAttached ?? !!b.firmware?.supported;
    this.hardwareFaulted = b.hardwareFaulted ?? false;
    this.leaseWarning = typeof b.leaseWarning === 'string' ? b.leaseWarning : '';
    if (b.device) this.device = { ...b.device };
    if (b.server) this.serverInfo = { ...b.server };
    this.capabilities = b.capabilities ?? {
      audioAvailable: true,
      screenAvailable: true,
      telemetryAvailable: true,
      firmwareRead: !!b.firmware?.canRead,
      firmwarePersist: !!b.firmware?.canWritePersist,
    };
  }

  private connectSocket(): void {
    this.closeSocket?.();
    let connectedOnce = false;
    this.closeSocket = createSocket({
      frame: (f) => setFrame(f),
      event: (payload) => this.handleSocketEvent(payload),
      online: (on) => {
        this.online = on;
        if (on) {
          if (connectedOnce) void this.pullState();
          connectedOnce = true;
        }
      },
      fps: (n) => { if (this.wsFps !== n) this.wsFps = n; },
    });
  }

  applyCalibrationEvent(ev: CalibrationEvent): void {
    if (!ev || typeof ev !== 'object') return;
    this.calibration = {
      phase: ev.phase ?? 'Idle',
      mode: ev.mode ?? 'check',
      index: typeof ev.index === 'number' ? ev.index : 0,
      total: typeof ev.total === 'number' ? ev.total : 0,
      currentOffset: typeof ev.currentOffset === 'number' ? ev.currentOffset : null,
      capturePaused: Boolean(ev.capturePaused),
      capturedCount: typeof ev.capturedCount === 'number' ? ev.capturedCount : 0,
      recent: Array.isArray(ev.recent) ? ev.recent : [],
      unlitKeys: Array.isArray(ev.unlitKeys) ? ev.unlitKeys : [],
      verifyInput: typeof ev.verifyInput === 'string' ? ev.verifyInput : null,
      verifyOffset: typeof ev.verifyOffset === 'number' ? ev.verifyOffset : null,
      verifyExpectedKeyId: typeof ev.verifyExpectedKeyId === 'string' ? ev.verifyExpectedKeyId : null,
      verifyError: typeof ev.verifyError === 'string' ? ev.verifyError : null,
      verifyResults: Array.isArray(ev.verifyResults) ? ev.verifyResults : [],
      layoutId: typeof ev.layoutId === 'string' ? ev.layoutId : null,
      layoutName: typeof ev.layoutName === 'string' ? ev.layoutName : null,
      currentKeyId: typeof ev.currentKeyId === 'string' ? ev.currentKeyId : null,
      currentKeyLabel: typeof ev.currentKeyLabel === 'string' ? ev.currentKeyLabel : null,
      keyOverrides: ev.keyOverrides && typeof ev.keyOverrides === 'object' ? ev.keyOverrides : null,
      conflicts: Array.isArray(ev.conflicts) ? ev.conflicts : null,
      unlitLayoutKeys: Array.isArray(ev.unlitLayoutKeys) ? ev.unlitLayoutKeys : null,
      localOverrides: ev.localOverrides && typeof ev.localOverrides === 'object' ? ev.localOverrides : null,
    };
  }

  resetCalibrationLocal(): void {
    this.calibration = {
      phase: 'Idle',
      mode: 'check',
      index: 0,
      total: 0,
      currentOffset: null,
      capturePaused: false,
      capturedCount: 0,
      recent: [],
      unlitKeys: [],
      verifyInput: null,
      verifyOffset: null,
      verifyExpectedKeyId: null,
      verifyError: null,
      verifyResults: [],
      layoutId: null,
      layoutName: null,
      currentKeyId: null,
      currentKeyLabel: null,
      keyOverrides: null,
      conflicts: null,
      unlitLayoutKeys: null,
      localOverrides: null,
    };
  }

  private handleSocketEvent(payload: Uint8Array): void {
    let msg: { type?: string; reason?: string; level?: string; message?: string } & Partial<CalibrationEvent>;
    try {
      msg = JSON.parse(new TextDecoder().decode(payload));
    } catch {
      return;
    }
    if (!msg || typeof msg !== 'object') return;
    if (msg.type === 'state-dirty') {
      void this.pullState();
    } else if (msg.type === 'hw-event' && typeof msg.message === 'string' && msg.message) {
      this.toast(msg.message);
    } else if (msg.type === 'shutdown') {
      this.closeSocket?.();
      this.closeSocket = null;
      this.online = false;
      window.close();
      setTimeout(() => { this.toast(this.t('appExited')); }, 300);
    } else if (msg.type === 'cal_event' && typeof msg.phase === 'string') {
      this.applyCalibrationEvent(msg as CalibrationEvent);
    }
  }

  private async pullState(): Promise<void> {
    if (!this.ready) return;
    const seq = ++this.pullSeq;
    try {
      const b = await fetchBootstrap();
      if (seq !== this.pullSeq) return;
      this.applyServerMeta(b);
      this.applyServerScalars(b.state);
    } catch {
      /* 网络抖动或旧服务端无该字段时忽略 */
    }
  }

  private readScalars(): ScalarFields {
    return {
      hwCap: this.hwCap,
      runMode: this.runMode,
      powerEnv: this.powerEnv,
      brightness: this.brightness,
      targetFps: this.targetFps,
      globalSpeedScale: this.globalSpeedScale,
      useGlobalInput: this.useGlobalInput,
      idleTimeoutSeconds: this.idleTimeoutSeconds,
      dcPolicy: this.dcPolicy,
      dcMaxFps: this.dcMaxFps,
      dcBrightnessCap: this.dcBrightnessCap,
      dcSpeedScale: this.dcSpeedScale,
      openInAppWindow: this.openInAppWindow,
      preferredPort: this.preferredPort,
    };
  }

  private applyServerScalars(st: Partial<LightingState>): void {
    const num = (v: unknown, def: number): number => {
      const n = typeof v === 'number' ? v : Number(v);
      return Number.isFinite(n) ? n : def;
    };
    const hwCap: HwCap = st.hwCap === 'FourZone' || st.hwCap === 'OneZone' || st.hwCap === 'PerKey' ? st.hwCap : 'PerKey';
    const runMode: RunMode = st.runMode === 'FirmwareNative' || st.runMode === 'Idle' || st.runMode === 'ActiveSoftware' ? st.runMode : 'ActiveSoftware';
    const powerEnv: PowerEnv = st.powerEnv === 'DC' || st.powerEnv === 'None' || st.powerEnv === 'AC' ? st.powerEnv : 'AC';
    const brightness = clamp(num(st.brightness, 1), 0, 1);
    const targetFps = clamp(Math.round(num(st.targetFps, 15)) || 15, 1, MAX_TARGET_FPS);
    const globalSpeedScale = clamp(num(st.globalSpeedScale, 1), 0.25, 2);
    const useGlobalInput = st.useGlobalInput !== false;
    const openInAppWindow = st.openInAppWindow !== false;
    const ppRaw = Math.round(num(st.preferredPort, 0));
    const preferredPort = (ppRaw === 0 || (ppRaw >= 1024 && ppRaw <= 65535)) ? ppRaw : 0;
    const idleTimeoutSeconds = clamp(Math.round(num(st.idleTimeoutSeconds, 0)), 0, 86400);
    const dcPolicy: DcPolicy = st.dcPolicy === 'PowerSave' || st.dcPolicy === 'Off' || st.dcPolicy === 'Normal' ? st.dcPolicy : 'Normal';
    const dcMaxFps = clamp(Math.round(num(st.dcMaxFps, 15)) || 15, 1, MAX_DC_FPS);
    const dcBrightnessCap = clamp(num(st.dcBrightnessCap, 0.5), 0, 1);
    const dcSpeedScale = clamp(num(st.dcSpeedScale, 0.7), 0.1, 2);

    const c = this.confirmedScalars;
    const takeRunMode = this.runMode === c.runMode;
    const takeBrightness = this.brightness === c.brightness;
    const takeTargetFps = this.targetFps === c.targetFps;
    const takeGlobalSpeedScale = this.globalSpeedScale === c.globalSpeedScale;
    const takeUseGlobalInput = this.useGlobalInput === c.useGlobalInput;
    const takeOpenInAppWindow = this.openInAppWindow === c.openInAppWindow;
    const takePreferredPort = this.preferredPort === c.preferredPort;
    const takeIdleTimeout = this.idleTimeoutSeconds === c.idleTimeoutSeconds;
    const takeDcPolicy = this.dcPolicy === c.dcPolicy;
    const takeDcMaxFps = this.dcMaxFps === c.dcMaxFps;
    const takeDcBrightnessCap = this.dcBrightnessCap === c.dcBrightnessCap;
    const takeDcSpeedScale = this.dcSpeedScale === c.dcSpeedScale;

    const next = {
      runMode: takeRunMode ? runMode : this.runMode,
      brightness: takeBrightness ? brightness : this.brightness,
      targetFps: takeTargetFps ? targetFps : this.targetFps,
      globalSpeedScale: takeGlobalSpeedScale ? globalSpeedScale : this.globalSpeedScale,
      useGlobalInput: takeUseGlobalInput ? useGlobalInput : this.useGlobalInput,
      openInAppWindow: takeOpenInAppWindow ? openInAppWindow : this.openInAppWindow,
      preferredPort: takePreferredPort ? preferredPort : this.preferredPort,
      idleTimeoutSeconds: takeIdleTimeout ? idleTimeoutSeconds : this.idleTimeoutSeconds,
      dcPolicy: takeDcPolicy ? dcPolicy : this.dcPolicy,
      dcMaxFps: takeDcMaxFps ? dcMaxFps : this.dcMaxFps,
      dcBrightnessCap: takeDcBrightnessCap ? dcBrightnessCap : this.dcBrightnessCap,
      dcSpeedScale: takeDcSpeedScale ? dcSpeedScale : this.dcSpeedScale,
    };
    const changed = this.hwCap !== hwCap || this.powerEnv !== powerEnv
      || this.runMode !== next.runMode || this.brightness !== next.brightness || this.targetFps !== next.targetFps
      || this.globalSpeedScale !== next.globalSpeedScale || this.useGlobalInput !== next.useGlobalInput
      || this.openInAppWindow !== next.openInAppWindow
      || this.preferredPort !== next.preferredPort
      || this.idleTimeoutSeconds !== next.idleTimeoutSeconds || this.dcPolicy !== next.dcPolicy
      || this.dcMaxFps !== next.dcMaxFps || this.dcBrightnessCap !== next.dcBrightnessCap
      || this.dcSpeedScale !== next.dcSpeedScale;
    if (!changed) return;
    this.suppressSave = true;
    this.hwCap = hwCap;
    this.powerEnv = powerEnv;
    this.runMode = next.runMode;
    this.brightness = next.brightness;
    this.targetFps = next.targetFps;
    this.globalSpeedScale = next.globalSpeedScale;
    this.useGlobalInput = next.useGlobalInput;
    this.openInAppWindow = next.openInAppWindow;
    this.preferredPort = next.preferredPort;
    this.idleTimeoutSeconds = next.idleTimeoutSeconds;
    this.dcPolicy = next.dcPolicy;
    this.dcMaxFps = next.dcMaxFps;
    this.dcBrightnessCap = next.dcBrightnessCap;
    this.dcSpeedScale = next.dcSpeedScale;
    this._fpsCustom = !FPS_PRESETS.includes(this.targetFps);
    this._idleCustom = !IDLE_PRESETS.includes(this.idleTimeoutSeconds);
    c.hwCap = hwCap;
    c.powerEnv = powerEnv;
    if (takeRunMode) c.runMode = runMode;
    if (takeBrightness) c.brightness = brightness;
    if (takeTargetFps) c.targetFps = targetFps;
    if (takeGlobalSpeedScale) c.globalSpeedScale = globalSpeedScale;
    if (takeUseGlobalInput) c.useGlobalInput = useGlobalInput;
    if (takeOpenInAppWindow) c.openInAppWindow = openInAppWindow;
    if (takePreferredPort) c.preferredPort = preferredPort;
    if (takeIdleTimeout) c.idleTimeoutSeconds = idleTimeoutSeconds;
    if (takeDcPolicy) c.dcPolicy = dcPolicy;
    if (takeDcMaxFps) c.dcMaxFps = dcMaxFps;
    if (takeDcBrightnessCap) c.dcBrightnessCap = dcBrightnessCap;
    if (takeDcSpeedScale) c.dcSpeedScale = dcSpeedScale;
  }

  private confirmSaved(snapshot: LightingState): void {
    const c = this.confirmedScalars;
    c.runMode = snapshot.runMode;
    c.brightness = snapshot.brightness;
    c.targetFps = snapshot.targetFps;
    c.globalSpeedScale = snapshot.globalSpeedScale;
    c.useGlobalInput = snapshot.useGlobalInput;
    c.openInAppWindow = snapshot.openInAppWindow;
    c.preferredPort = snapshot.preferredPort;
    c.idleTimeoutSeconds = snapshot.idleTimeoutSeconds;
    c.dcPolicy = snapshot.dcPolicy;
    c.dcMaxFps = snapshot.dcMaxFps;
    c.dcBrightnessCap = snapshot.dcBrightnessCap;
    c.dcSpeedScale = snapshot.dcSpeedScale;
  }

  private async refreshHotkeys(): Promise<void> {
    try {
      const fetched = (await fetchHotkeys()) as HotkeyConfigWithGlobal;
      this.hotkeys = fetched;
      if (Array.isArray(fetched.globalBindings)) this.applyWireGlobalBindings(fetched.globalBindings);
    } catch {
      /* 旧服务端无该路由时保留默认配置 */
    }
  }

  async saveHotkeys(next: HotkeyConfig): Promise<string | null> {
    const prev = this.hotkeys;
    const prevBindings = this.globalBindings;
    const { wire, skipped } = this.buildGlobalWire();
    if (skipped.length) {
      const msg = `${this.t('shortcutSkippedPrefix')}${skipped.join(this.t('listSep'))}`;
      console.warn('[hotkeys] ' + msg);
      this.toast(msg);
    }
    // 显式携带 globalBindings（含空数组），后端缺省该字段时会沿用旧值
    const payload: HotkeyConfigWithGlobal = { ...next, globalBindings: wire };
    this.hotkeys = next;
    try {
      const applied = (await postHotkeys(payload)) as HotkeyConfigWithGlobal;
      this.hotkeys = applied;
      if (Array.isArray(applied.globalBindings)) this.applyWireGlobalBindings(applied.globalBindings);
      else this.persistGlobalBindings();
      return null;
    } catch (e) {
      this.hotkeys = prev;
      this.globalBindings = prevBindings;
      const msg = e instanceof Error ? e.message : String(e);
      this.toast(msg);
      return msg;
    }
  }

  async switchFirmwarePreset(presetId: string, persist = false): Promise<string | null> {
    try {
      await postFirmwarePreset(presetId, persist);
      await this.pullState();
      return null;
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      this.toast(msg);
      return msg;
    }
  }

  async saveFirmwareFrame(persist = false): Promise<string | null> {
    try {
      await postFirmwareSave(persist);
      await this.pullState();
      return null;
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      this.toast(msg);
      return msg;
    }
  }

  private startTracking(): void {
    if (this.stopTracking) return;
    this.stopTracking = $effect.root(() => {
      $effect(() => {
        this.trackAll();
        if (this.suppressSave) {
          this.suppressSave = false;
          return;
        }
        if (!this.ready) return;
        this.scheduleSave();
      });
    });
  }

  private trackAll(): void {
    void [
      this.hwCap, this.runMode, this.powerEnv, this.brightness, this.targetFps,
      this.globalSpeedScale, this.useGlobalInput, this.openInAppWindow, this.preferredPort, this.idleTimeoutSeconds,
      this.dcPolicy, this.dcMaxFps, this.dcBrightnessCap, this.dcSpeedScale,
    ];
    for (const l of this.layers) {
      void [l.id, l.bid, l.fxId, l.enabled, l.blend, l.opacity, l.lumaKey];
      for (const k in l.params) void l.params[k];
      if (l.mask) {
        void l.mask.size;
        for (const v of l.mask) void v;
      }
      for (const k in l.keyColors) void l.keyColors[k];
    }
  }

  private scheduleSave(): void {
    if (!this.ready) return;
    this.sync = 'pending';
    clearTimeout(this.saveTimer);
    this.saveTimer = setTimeout(() => this.flushSave(), 60);
  }

  private flushSave(): void {
    if (!this.ready) return;
    const seq = ++this.saveSeq;
    this.sync = 'saving';
    const snapshot = this.serialize();
    this.chain = this.chain.then(async () => {
      try {
        await postState(snapshot);
        this.confirmSaved(snapshot);
        if (seq === this.saveSeq) {
          this.sync = 'ok';
          this.syncError = '';
        }
      } catch (e) {
        const msg = e instanceof Error ? e.message : String(e);
        if (seq === this.saveSeq) {
          this.sync = 'error';
          this.syncError = msg;
          this.toast(this.t('saveFail') + msg);
        }
      }
    });
  }

  /* ---------- navigation & ui ---------- */
  setView(v: ViewId, tab?: SettingsTab): void {
    if (v === 'about') {
      this.view = 'settings';
      this.settingsTab = 'about';
    } else {
      this.view = v;
      if (tab) this.settingsTab = tab;
    }
    window.scrollTo({ top: 0, behavior: 'instant' });
  }

  showToast(message: string): void {
    this.toast(message);
  }

  setLang(l: Lang): void {
    this.lang = l;
    document.documentElement.lang = l === 'en' ? 'en-US' : 'zh-CN';
    try { localStorage.setItem('tlr.lang', l); } catch { /* ignore */ }
  }

  setThemePref(pref: ThemePref): void {
    this.themePref = pref;
    try { localStorage.setItem('tlr.theme', pref); } catch { /* ignore */ }
    const resolved = pref === 'auto' ? (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light') : pref;
    document.documentElement.dataset.themePreference = pref;
    document.documentElement.dataset.theme = resolved;
    document.querySelector('meta[name="theme-color"]')?.setAttribute('content', resolved === 'dark' ? '#11161f' : '#fcfdff');
  }

  setSkipHome(v: boolean): void {
    this.skipHome = v;
    try { localStorage.setItem(SKIP_KEY, v ? '1' : '0'); } catch { /* ignore */ }
  }

  canPaint(): boolean {
    return isPerKeyStyle(this.selectedLayer) && this.supports('PerKey');
  }

  canMask(): boolean {
    return this.supports('PerKey') && !!this.selectedLayer && this.keys.length > 0;
  }

  normalizeBoardMode(): void {
    if (this.boardMode === 'paint' && !this.canPaint()) this.boardMode = 'trigger';
    if (this.boardMode === 'mask' && !this.canMask()) this.boardMode = 'trigger';
  }

  setBoardMode(m: BoardMode): void {
    if (m === 'paint' && !this.canPaint()) return;
    if (m === 'mask' && !this.canMask()) return;
    this.boardMode = m;
  }

  /* ---------- triggers ---------- */
  triggerKey(idx: number, pressed: boolean): void {
    apiTrigger(idx, pressed).catch(() => { /* WS/HTTP unavailable */ });
  }

  releaseAllKeys(): void {
    apiReleaseAll().catch(() => { /* ignore */ });
  }

  /* ---------- layer ops ---------- */
  applyEffectToSelected(fxId: string): void {
    const fx = this.effectOf(fxId);
    const l = this.selectedLayer;
    if (!fx || !l || !this.isEffectSupported(fx)) return;
    this.effectParamCache[l.fxId] = { ...l.params };
    l.fxId = fx.id;
    const cached = this.effectParamCache[fx.id];
    l.params = cached ? { ...cached } : defaultParams(fx);
    l.mask = null;
    l.keyColors = {};
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  addOverlayLayer(fxId: string): void {
    const fx = this.effectOf(fxId);
    if (!fx || !this.isEffectSupported(fx)) return;
    const nl = makeLayer(fx.id, { blend: 'add', opacity: 75, params: defaultParams(fx) });
    this.layers.unshift(nl);
    this.selectedId = nl.id;
    this.normalizeBoardMode();
  }

  selectLayer(id: number): void {
    this.selectedId = id;
    this.normalizeBoardMode();
  }

  toggleLayer(id: number): void {
    const l = this.layers.find((x) => x.id === id);
    if (l) l.enabled = !l.enabled;
  }

  moveLayer(id: number, dir: -1 | 1): void {
    const idx = this.layers.findIndex((x) => x.id === id);
    const target = idx + dir;
    if (idx < 0 || target < 0 || target >= this.layers.length) return;
    [this.layers[idx], this.layers[target]] = [this.layers[target], this.layers[idx]];
  }

  removeLayer(id: number): void {
    if (this.layers.length <= 1) {
      this.toast(this.t('lastLayer'));
      return;
    }
    const idx = this.layers.findIndex((x) => x.id === id);
    if (idx < 0) return;
    this.layers.splice(idx, 1);
    if (this.selectedId === id) this.selectedId = this.layers[this.layers.length - 1].id;
    this.normalizeBoardMode();
  }

  resetLayer(layer: LayerState): void {
    const fx = this.effectOf(layer.fxId);
    layer.params = defaultParams(fx);
    this.effectParamCache[layer.fxId] = { ...layer.params };
    layer.mask = null;
    layer.keyColors = {};
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  /* ---------- masks ---------- */
  applyMaskOp(op: 'all' | 'clear' | 'invert'): void {
    const l = this.selectedLayer;
    if (!l) return;
    const total = this.keys.length;
    if (op === 'all') {
      l.mask = null;
    } else if (op === 'clear') {
      l.mask = new Set();
    } else {
      const next = new Set<number>();
      for (const k of this.keys) {
        if (l.mask !== null && !l.mask.has(k.idx)) next.add(k.idx);
      }
      l.mask = total > 0 && next.size === total ? null : next;
    }
    this.paintVersion++;
  }

  toggleMaskKey(idx: number): void {
    const l = this.selectedLayer;
    if (!l) return;
    const next = new Set(l.mask ?? this.keys.map((k) => k.idx));
    if (next.has(idx)) {
      next.delete(idx);
    } else {
      next.add(idx);
      if (next.size === this.keys.length) {
        l.mask = null;
        this.paintVersion++;
        return;
      }
    }
    l.mask = next;
    this.paintVersion++;
  }

  toggleZoneMask(zone: number): void {
    const l = this.selectedLayer;
    if (!l) return;
    const ids = this.keys.filter((k) => k.zone === zone).map((k) => k.idx);
    if (!ids.length) return;
    const next = new Set(l.mask ?? this.keys.map((k) => k.idx));
    const allOn = ids.every((i) => next.has(i));
    for (const i of ids) {
      if (allOn) next.delete(i);
      else next.add(i);
    }
    l.mask = next.size === this.keys.length ? null : next;
    this.paintVersion++;
  }

  zoneOn(zone: number): boolean {
    const l = this.selectedLayer;
    if (!l) return false;
    if (l.mask === null) return true;
    return this.keys.some((k) => k.zone === zone && l.mask!.has(k.idx));
  }

  /* ---------- paint ---------- */
  paintKey(idx: number, erase: boolean): void {
    const l = this.selectedLayer;
    if (!l) return;
    const key = String(idx);
    if (erase) {
      if (key in l.keyColors) delete l.keyColors[key];
    } else {
      l.keyColors[key] = this.brush;
    }
    this.paintVersion++;
  }

  clearPaint(): void {
    const l = this.selectedLayer;
    if (!l) return;
    l.keyColors = {};
    this.paintVersion++;
  }

  startPaintSession(): void {
    const l = this.selectedLayer;
    if (!l || !this.canPaint()) return;
    this.paintSnapshot = { ...l.keyColors };
    this.paintSessionActive = true;
    this.boardMode = 'paint';
  }

  savePaintSession(): void {
    this.paintSnapshot = null;
    this.paintSessionActive = false;
    this.boardMode = 'trigger';
    this.showToast(this.t('toastPaintSaved'));
  }

  cancelPaintSession(): void {
    const l = this.selectedLayer;
    if (l && this.paintSnapshot) {
      l.keyColors = { ...this.paintSnapshot };
      this.paintVersion++;
    }
    this.paintSnapshot = null;
    this.paintSessionActive = false;
    this.boardMode = 'trigger';
    this.showToast(this.t('toastPaintDiscarded'));
  }

  /* ---------- custom zones (local frontend storage) ---------- */
  private readCustomZones(): CustomZone[] {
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

  private persistCustomZones(): void {
    try { localStorage.setItem(CUSTOM_ZONES_KEY, JSON.stringify(this.customZones)); } catch { /* ignore */ }
  }

  createCustomZone(name: string, keys: number[] = []): CustomZone | null {
    const clean = name.trim();
    if (!clean) return null;
    const z: CustomZone = {
      id: 'cz-' + Date.now().toString(36) + Math.random().toString(36).slice(2, 5),
      name: clean,
      keys: [...new Set(keys)].sort((a, b) => a - b),
    };
    this.customZones.push(z);
    this.persistCustomZones();
    return z;
  }

  importSelectionAsZone(name: string): CustomZone | null {
    const l = this.selectedLayer;
    if (!l) return null;
    const keys = l.mask === null ? this.keys.map((k) => k.idx) : [...l.mask];
    return this.createCustomZone(name || `${this.t('zoneDefaultPrefix')}${this.customZones.length + 1}`, keys);
  }

  deleteCustomZone(id: string): void {
    const idx = this.customZones.findIndex((z) => z.id === id);
    if (idx < 0) return;
    this.customZones.splice(idx, 1);
    this.persistCustomZones();
  }

  applyCustomZoneMask(id: string): void {
    const z = this.customZones.find((x) => x.id === id);
    const l = this.selectedLayer;
    if (!z || !l) return;
    l.mask = new Set(z.keys);
    this.paintVersion++;
  }

  fillCustomZone(id: string): void {
    const z = this.customZones.find((x) => x.id === id);
    const l = this.selectedLayer;
    if (!z || !l) return;
    for (const k of z.keys) l.keyColors[String(k)] = this.brush;
    this.paintVersion++;
  }

  /* ---------- application-level global hotkeys ---------- */
  private readGlobalBindings(): GlobalHotkeyBinding[] {
    try {
      const raw = localStorage.getItem(GLOBAL_BINDINGS_KEY);
      if (!raw) return DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
      const arr = JSON.parse(raw);
      if (!Array.isArray(arr) || !arr.length) return DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
      return arr
        .filter((b) => b && typeof b.combo === 'string' && typeof b.action === 'string')
        .map((b) => ({ combo: String(b.combo), action: b.action as GlobalHotkeyAction }));
    } catch {
      return DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
    }
  }

  setGlobalBinding(index: number, next: Partial<GlobalHotkeyBinding>): string | null {
    const cur = this.globalBindings[index];
    if (!cur) return null;
    const combo = (next.combo ?? cur.combo).trim();
    const action = next.action ?? cur.action;
    if (combo && this.globalBindings.some((b, i) => i !== index && b.combo.toLowerCase() === combo.toLowerCase())) {
      return `${this.t('shortcutConflictPrefix')}${combo}`;
    }
    this.globalBindings[index] = { combo, action };
    this.persistGlobalBindings();
    void this.saveHotkeys(this.hotkeys);
    return null;
  }

  resetGlobalBindings(): void {
    this.globalBindings = DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
    this.persistGlobalBindings();
    void this.saveHotkeys(this.hotkeys);
  }

  private persistGlobalBindings(): void {
    try { localStorage.setItem(GLOBAL_BINDINGS_KEY, JSON.stringify(this.globalBindings)); } catch { /* ignore */ }
  }

  /** 前端 combo 转线格式；空 combo 视为未绑定，无法识别的组合跳过并回报。 */
  private buildGlobalWire(): { wire: WireGlobalBinding[]; skipped: string[] } {
    const wire: WireGlobalBinding[] = [];
    const skipped: string[] = [];
    const seen = new Set<string>();
    for (const b of this.globalBindings) {
      const combo = b.combo.trim();
      if (!combo) continue;
      const converted = comboToWire(combo, b.action);
      if (!converted) {
        skipped.push(combo);
        continue;
      }
      const key = `${converted.modifiers}:${converted.virtualKey}`;
      if (seen.has(key)) continue;
      seen.add(key);
      wire.push(converted);
    }
    return { wire, skipped };
  }

  /** 后端全局绑定反向格式化回 combo，覆盖对应动作行并写回本地缓存。 */
  private applyWireGlobalBindings(wire: WireGlobalBinding[]): void {
    const byAction = new Map<string, string>();
    for (const item of wire) {
      if (!item || typeof item !== 'object') continue;
      const combo = wireToCombo(item);
      if (!combo) {
        console.warn('[hotkeys] 无法解析后端全局热键', item);
        continue;
      }
      if (!byAction.has(item.action)) byAction.set(item.action, combo);
    }
    const used = new Set<string>();
    const next = this.globalBindings.map((b) => {
      const fromWire = used.has(b.action) ? undefined : byAction.get(b.action);
      if (fromWire) {
        used.add(b.action);
        return { ...b, combo: fromWire };
      }
      return { ...b };
    });
    for (const [action, combo] of byAction) {
      if (used.has(action)) continue;
      used.add(action);
      next.push({ combo, action: action as GlobalHotkeyAction });
    }
    this.globalBindings = next;
    this.persistGlobalBindings();
  }

  diagSnapshot(): string {
    return JSON.stringify({
      app: 'TopLapRGB',
      appVersion: this.appVersion || null,
      timestamp: new Date().toISOString(),
      hwCap: this.hwCap,
      powerEnv: this.powerEnv,
      runMode: this.runMode,
      hardwareAttached: this.hardwareAttached,
      hardwareFaulted: this.hardwareFaulted,
      leaseWarning: this.leaseWarning || null,
      targetFps: this.targetFps,
      effectiveFps: this.effectiveFps,
      brightness: Math.round(this.brightness * 100),
      globalSpeedScale: this.globalSpeedScale,
      useGlobalInput: this.useGlobalInput,
      layout: this.layout?.id ?? null,
      keyCount: this.keys.length,
      device: {
        driverId: this.device.driverId,
        key: this.device.key,
        layoutId: this.device.layoutId,
        layoutName: this.device.layoutName,
      },
      server: {
        preferredPort: this.serverInfo.preferredPort,
        actualPort: this.serverInfo.actualPort,
        portFallback: this.serverInfo.portFallback,
      },
      layers: this.layers.map((l) => ({ fxId: l.fxId, enabled: l.enabled })),
      firmwareSupported: !!this.firmware?.supported,
      firmwarePreset: this.firmware?.activePreset ?? null,
      capabilities: this.capabilities,
      online: this.online,
    }, null, 2);
  }

  fillZone(zone: 'main' | 'func' | 'nav' | 'all' | number): void {
    const l = this.selectedLayer;
    if (!l) return;
    const zoneId = zone === 'main' ? 0 : zone === 'func' ? 1 : zone === 'nav' ? 2 : zone;
    for (const k of this.keys) {
      if (zone === 'all' || k.zone === zoneId) l.keyColors[String(k.idx)] = this.brush;
    }
    this.paintVersion++;
  }

  /* ---------- profiles ---------- */
  exportJson(): string {
    return JSON.stringify({ format: 'toplaprgb', version: 1, state: this.serialize() }, null, 2);
  }

  importJson(text: string): boolean {
    try {
      const data = JSON.parse(text);
      if (!data || typeof data !== 'object' || Array.isArray(data)) return false;
      if (data.format !== 'toplaprgb') return false;
      if (typeof data.version !== 'number' || !Number.isFinite(data.version) || data.version < 1 || data.version > 1) return false;
      const st = data.state;
      if (!st || typeof st !== 'object' || Array.isArray(st)) return false;
      if (!Array.isArray(st.layers) || !st.layers.length) return false;
      this.applyWire(st as Partial<LightingState>, true);
      this.scheduleSave();
      return true;
    } catch {
      return false;
    }
  }

  resetDefaults(): void {
    const fx = this.effectOf('wave');
    const target = fx && this.isEffectSupported(fx) ? fx : (this.effects.find((e) => this.isEffectSupported(e)) || fx);
    const layer: WireLayerState = {
      id: newBid(),
      effect: target?.id || 'static',
      visible: true,
      blend: 'Normal',
      opacity: 1,
      lumaKey: false,
      params: defaultParams(target),
      mask: null,
      keyColors: {},
    };
    this.applyWire({
      hwCap: this.hwCap,
      runMode: 'ActiveSoftware',
      powerEnv: this.powerEnv,
      brightness: 1,
      targetFps: 15,
      globalSpeedScale: 1,
      useGlobalInput: true,
      openInAppWindow: this.openInAppWindow,
      preferredPort: this.preferredPort,
      idleTimeoutSeconds: 0,
      dcPolicy: 'Normal',
      dcMaxFps: 15,
      dcBrightnessCap: 0.5,
      dcSpeedScale: 0.7,
      layers: [layer],
    });
    this.scheduleSave();
  }

  /* ---------- presets ---------- */
  private materializeSeed(seed: PresetSeed): LayerState | null {
    let fx = this.effectOf(seed.effect);
    if (!fx || !this.isEffectSupported(fx)) {
      fx = this.effects.find((e) => this.isEffectSupported(e)) || null;
    }
    if (!fx) return null;
    const params = defaultParams(fx);
    if (fx.id === seed.effect && seed.params) {
      for (const k in seed.params) {
        if (k in params) params[k] = normalizeParamValue(fx, k, seed.params[k]);
      }
    }
    return makeLayer(fx.id, {
      params,
      blend: seed.blend || 'normal',
      opacity: seed.opacity ?? 100,
      lumaKey: !!seed.lumaKey,
      mask: Array.isArray(seed.mask) ? new Set(seed.mask) : null,
      keyColors: seed.keyColors ? { ...seed.keyColors } : {},
    });
  }

  private applySeeds(seeds: PresetSeed[]): void {
    const layers = seeds.map((s) => this.materializeSeed(s)).filter((x): x is LayerState => !!x);
    if (!layers.length) {
      this.toast(this.t('noPreset'));
      return;
    }
    this.layers = layers.reverse();
    this.selectedId = this.layers[this.layers.length - 1].id;
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  applyBuiltinPreset(p: BuiltinPreset): void {
    this.applySeeds(p.seeds);
  }

  applyCustomPreset(p: CustomPreset): void {
    this.applySeeds(p.layers.map((l) => ({
      effect: l.fxId,
      params: l.params,
      blend: l.blend,
      opacity: l.opacity,
      lumaKey: l.lumaKey,
      mask: l.mask,
      keyColors: l.keyColors,
    })));
  }

  private uniquePresetName(base: string): string {
    const taken = new Set(this.customPresets.map((p) => p.name));
    if (!taken.has(base)) return base;
    for (let n = 2; ; n++) {
      const candidate = `${base} (${n})`;
      if (!taken.has(candidate)) return candidate;
    }
  }

  saveCustomPreset(name: string): void {
    const clean = this.uniquePresetName(name.trim() || (this.t('presetName') + ' ' + (this.customPresets.length + 1)));
    const layers = this.layers.map((l) => ({
      fxId: l.fxId,
      enabled: l.enabled,
      blend: l.blend,
      opacity: l.opacity,
      lumaKey: l.lumaKey,
      params: { ...l.params },
      mask: l.mask === null ? null : [...l.mask].sort((a, b) => a - b),
      keyColors: { ...l.keyColors },
    }));
    this.customPresets.push({ id: 'p' + Date.now().toString(36) + Math.random().toString(36).slice(2, 6), name: clean, layers });
    this.persistCustomPresets();
  }

  deleteCustomPreset(id: string): void {
    const i = this.customPresets.findIndex((p) => p.id === id);
    if (i < 0) return;
    this.customPresets.splice(i, 1);
    this.persistCustomPresets();
  }

  private persistCustomPresets(): void {
    try {
      const prev = localStorage.getItem(PRESET_KEY);
      if (prev !== null) localStorage.setItem(PRESET_BAK_KEY, prev);
      localStorage.setItem(PRESET_KEY, JSON.stringify(this.customPresets));
    } catch { /* ignore */ }
  }

  paramVisible(p: ParamDef, layer: LayerState | null | undefined): boolean {
    const fx = this.effectOf(layer?.fxId);
    if (!p.visibleWhen) return true;
    const dep = fx?.schema.find((x) => x.key === p.visibleWhen!.key);
    const cur = String(layer?.params?.[p.visibleWhen.key] ?? dep?.default ?? '');
    return p.visibleWhen.values.map(String).includes(cur);
  }
}

export const store = new AppStore();
