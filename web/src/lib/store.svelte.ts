import {
  CAP_RANK, CUSTOM_PAINT_ID, FPS_PRESETS, KEY_GROUP_MAX, NATIVE_EFFECT_NAME_EN, declaredParamKeys,
  defaultParams, defaultParamsForCap, filterSchemaForCap, isCustomPaintLayer,
  isSimplifiedCaps, localizeTerm, normalizeEffects, normalizeParamValue,
} from './meta';
import { I18N } from './i18n';
import { buildKeys } from './keyboard';
import { createSocket, fetchBootstrap, fetchHotkeys, fetchMetrics, fetchSignals, fetchSystemStatus, fetchVersion, initToken, postDeviceState, postFirmwarePreset, postFirmwareSave, postGlobalState, postHardwareReconnect, postHotkeys, endSystemPeek as apiEndSystemPeek, releaseAll as apiReleaseAll, selectCalibrationLayout, trigger as apiTrigger, type FirmwarePresetOptions } from './api';
import { setExpectedEpoch, setFrame } from './frame';
import { comboToWire, wireToCombo, type HotkeyConfigWithGlobal, type WireGlobalBinding } from './hotkey-wire';
import {
  BLEND_FROM_WIRE, BLEND_TO_WIRE, DEFAULT_GLOBAL_BINDINGS, clearStoredCustomZones, persistCustomPresets, persistGlobalBindings,
  persistHiddenBuiltinZones, persistPaintPresets, readCustomZones, readGlobalBindings, readHiddenBuiltinZones, readPaintPresets,
  readStoredPresets,
} from './persist';
import type { CustomPreset, CustomZone, GlobalHotkeyAction, GlobalHotkeyBinding, PaintPreset } from './persist';
export type { CustomPreset, GlobalHotkeyAction, GlobalHotkeyBinding, PaintPreset } from './persist';
import type {
  AppLifecycle, BatteryMode, BlendMode, BoardMode, Bootstrap, CalibrationEvent, Capabilities, CoordRect, DetectedInfo,
  DeviceCapabilities, DeviceControlSource, DeviceIdleBehavior, DeviceIdleOverride, DeviceInfo, DeviceLightingState, DeviceStateResponse, DcPolicy, EffectDef, EffectPack, FirmwareState,
  GlobalLightingState, GlobalState, HardwareCap, HotkeyConfig, HwCap, KeyGeom, KeyGroup, Lang, LayerState, Layout, LightingState, PowerEnv,
  MetricDescriptor, PowerSource, ScreenRoi, ScreenSettings, ScreenTargetMode, SignalEventDescriptor, SystemCapabilities, SystemRule, SystemRuleComposition, SystemRuleLifecycle, SystemRuleOperator, SystemRuleTrigger, SyncMode, ThemePref, UnadaptedDevice, ViewId,
  WireLayerState, QuickMenuMode, QuickMenuItemId, IdleAction, ScreenBackendPref, LogLevel } from './types';

export interface ResolvedKeyGroup {
  id: string;
  name: string;
  keyIds: string[];
  indices: number[];
  builtIn: boolean;
  zone: number | null;
}

const BUILTIN_ZONE_IDS: Record<number, string> = { 0: 'main', 1: 'function', 2: 'arrows', 3: 'numpad' };
const BUILTIN_GROUP_IDS = new Set(Object.values(BUILTIN_ZONE_IDS));
const PACK_REACTIVE_EFFECTS = new Set(['reactive-key', 'reactive-zone', 'ripple', 'beam', 'heatmap']);
const PACK_USES_ORDER = ['screen', 'audio', 'reactive', 'telemetry'];

const QUICK_MENU_ALL: QuickMenuItemId[] = ['device', 'lifecycle', 'brightness', 'speed', 'fps', 'idle', 'idleFade', 'wakeFade', 'idleAction', 'battery', 'batteryLimits'];
const QUICK_MENU_PRESETS: Record<'compact' | 'detailed', Record<QuickMenuItemId, boolean>> = {
  compact: { device: false, lifecycle: true, brightness: true, speed: true, fps: true, idle: true, idleFade: false, wakeFade: false, idleAction: false, battery: true, batteryLimits: false },
  detailed: { device: true, lifecycle: true, brightness: true, speed: true, fps: true, idle: true, idleFade: true, wakeFade: true, idleAction: true, battery: true, batteryLimits: true },
};

const BAT_TO_WIRE: Record<BatteryMode, DcPolicy> = { normal: 'Normal', powersave: 'PowerSave', off: 'Off' };
const BAT_FROM_WIRE: Record<string, BatteryMode> = { Normal: 'normal', PowerSave: 'powersave', Off: 'off' };
const CAP_FROM_WIRE: Record<string, HardwareCap> = { PerKey: 'perkey', FourZone: '4zone', OneZone: '1zone', None: 'none' };

const MAX_TARGET_FPS = 60;
const IDLE_PRESETS = [0, 10, 180];
const FADE_PRESETS = [0, 2, 5];

interface DeviceUi {
  devIdx: number;
  deviceKey: string;
  driverId: string;
  attached: boolean;
  faulted: boolean;
  leaseWarning: string;
  capabilities: DeviceCapabilities;
  firmware: FirmwareState;
  layout: Layout;
  keys: KeyGeom[];
  canvasH: number;
  layoutId: string;
  alias: string | null;
  enabled: boolean;
  syncMode: SyncMode;
  coordRect: CoordRect;
  zIndex: number;
  brightness: number;
  controlSource: DeviceControlSource;
  targetFps: number;
  idleOverride: DeviceIdleOverride | null;
  fwDraftCustom: boolean;
  fwPaint: Record<string, string>;
  layers: LayerState[];
  selectedId: number;
  nativeColor: string | null;
  nativeEffect: string | null;
}

const DEFAULT_DEVICE_CAPS: DeviceCapabilities = {
  primary: 'None', zoneCount: 0, formFactor: 'Other', isBuiltIn: false,
  supportsCalibration: false, supportsFirmwareRead: false, supportsFirmwarePersist: false,
  supportsIdleControl: false, supportsLayers: true, supportsMask: false,
  defaultCoordRect: { x: 0, y: 0, w: 1, h: 1 }, defaultName: '', supportedEffects: [],
};
const EMPTY_FIRMWARE: FirmwareState = { supported: false, canRead: false, canWritePersist: false, activePreset: null, presets: [], currentParams: null };
const DEFAULT_COORD: CoordRect = { x: 0, y: 0, w: 1, h: 1 };
export const AUX_VIEW_KEY = '__aux__';
const SKIP_KEY = 'tlr.skipHome';

const clamp = (v: number, a: number, b: number) => Math.max(a, Math.min(b, v));
const MAX_COORD_EXTENT = 16;

function normalizeCoordRect(raw: Partial<CoordRect> | null | undefined): CoordRect {
  if (!raw || typeof raw !== 'object') return { ...DEFAULT_COORD };
  const num = (v: unknown, def: number): number => {
    const n = typeof v === 'number' ? v : Number(v);
    return Number.isFinite(n) ? n : def;
  };
  const w = num(raw.w, 1);
  const h = num(raw.h, 1);
  if (!(w > 0.0001) || !(h > 0.0001)) return { ...DEFAULT_COORD };
  return {
    x: clamp(num(raw.x, 0), 0, MAX_COORD_EXTENT),
    y: clamp(num(raw.y, 0), 0, MAX_COORD_EXTENT),
    w: clamp(w, 0, MAX_COORD_EXTENT),
    h: clamp(h, 0, MAX_COORD_EXTENT),
  };
}

const defaultRoi = (): ScreenRoi => ({ x: 0, y: 0, w: 1, h: 1 });

function normalizeRoi(raw: unknown): ScreenRoi {
  const r = raw && typeof raw === 'object' ? (raw as Partial<ScreenRoi>) : null;
  const num = (v: unknown, def: number): number => {
    const n = typeof v === 'number' ? v : Number(v);
    return Number.isFinite(n) ? n : def;
  };
  const x = clamp(num(r?.x, 0), 0, 1);
  const y = clamp(num(r?.y, 0), 0, 1);
  let w = clamp(num(r?.w, 1), 0, 1);
  let h = clamp(num(r?.h, 1), 0, 1);
  if (x + w > 1) w = 1 - x;
  if (y + h > 1) h = 1 - y;
  if (w <= 0.001 || h <= 0.001) return defaultRoi();
  return { x, y, w, h };
}

function normalizeScreen(raw: unknown): ScreenSettings {
  const s = raw && typeof raw === 'object' ? (raw as Partial<ScreenSettings>) : null;
  const mode: ScreenTargetMode = s?.mode === 'window' || s?.mode === 'roi' ? s.mode : 'fullscreen';
  return {
    mode,
    displayId: typeof s?.displayId === 'string' && s.displayId.trim() ? s.displayId.trim() : null,
    roi: s?.roi != null ? normalizeRoi(s.roi) : mode === 'roi' ? defaultRoi() : null,
    windowHandle: null,
    windowTitle: null,
  };
}

const normalizeScreenBackend = (v: unknown): ScreenBackendPref => (v === 'DXGI' || v === 'GDI' ? v : 'Auto');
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

export type SettingsTab = 'general' | 'output' | 'devices' | 'input' | 'rules' | 'sources' | 'firmware' | 'config' | 'about';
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
  quickMenuMode = $state<QuickMenuMode>((() => {
    try {
      const m = localStorage.getItem('tlr.quickMenuMode');
      return m === 'detailed' || m === 'custom' ? m : 'compact';
    } catch { return 'compact'; }
  })());
  quickMenuItems = $state<QuickMenuItemId[]>((() => {
    try {
      const raw = localStorage.getItem('tlr.quickMenuItems');
      if (raw) {
        const parsed = JSON.parse(raw);
        if (Array.isArray(parsed)) return parsed.filter((k): k is QuickMenuItemId => QUICK_MENU_ALL.includes(k as QuickMenuItemId));
      }
    } catch { /* ignore */ }
    return QUICK_MENU_ALL.filter((k) => QUICK_MENU_PRESETS.compact[k]);
  })());
  keyGroups = $state<KeyGroup[]>([]);
  systemRules = $state<SystemRule[]>([]);
  metrics = $state<MetricDescriptor[]>([]);
  signals = $state<SignalEventDescriptor[]>([]);
  peekActive = $state(false);
  hiddenBuiltinZones = $state<number[]>([]);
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

  effects = $state<EffectDef[]>([]);
  topologyEpoch = $state(0);
  devices = $state<DeviceUi[]>([]);
  activeKey = $state('');
  systemCaps = $state<SystemCapabilities>({ audioAvailable: false, screenAvailable: false, telemetryAvailable: false, screenBackend: 'None', screenWgcAvailable: false, screenWgcReason: null, screenDxgiAvailable: false, screenDxgiReason: null, acpiKeys: [] });
  screen = $state<ScreenSettings>({ mode: 'fullscreen', displayId: null, roi: null, windowHandle: null, windowTitle: null });
  lastUsedPort = $state(0);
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
  hotkeys = $state<HotkeyConfig>({
    enabled: true,
    brightnessStepPercent: 25,
    systemPeekSeconds: 3,
    systemPeekContent: 'battery',
    systemPeekDim: 0.15,
    bindings: [],
  });
  customPresets = $state<CustomPreset[]>([]);
  paintPresets = $state<PaintPreset[]>([]);
  toastVal = $state({ show: false, message: '' });
  paintVersion = $state(0);
  reconnecting = $state(false);

  lifecycle = $state<AppLifecycle>('Active');
  _masterBrightness = $state(100);
  globalSpeedScale = $state(1);
  primaryDeviceKey = $state<string | null>(null);
  unadaptedDevices = $state<UnadaptedDevice[]>([]);
  powerEnv = $state<PowerEnv>('AC');
  useGlobalInput = $state(true);
  openInAppWindow = $state(true);
  preferredPort = $state(0);
  idleTimeoutSeconds = $state(0);
  idleFadeSeconds = $state(2);
  wakeFadeSeconds = $state(2);
  idleAction = $state<IdleAction>('eco');
  idleEcoMaxFps = $state(8);
  idleEcoBrightnessCap = $state(0.3);
  idleEcoSpeedScale = $state(0.8);
  screenBackendPref = $state<ScreenBackendPref>('Auto');
  logLevel = $state<LogLevel>('info');
  dcPolicy = $state<DcPolicy>('PowerSave');
  dcMaxFps = $state(8);
  dcBrightnessCap = $state(0.3);
  dcSpeedScale = $state(0.8);
  syncCanvasAspect = $state(16 / 9);

  _fpsCustomKeys = $state<Record<string, boolean>>({});
  _devIdleCustomKeys = $state<Record<string, boolean>>({});
  _idleCustom = $state(false);
  _idleFadeCustom = $state(false);
  _wakeFadeCustom = $state(false);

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
  private saveInFlight = false;
  private pendingRefresh = false;
  private toastTimer: ReturnType<typeof setTimeout> | undefined;
  private effectParamCache: Record<string, Record<string, string>> = {};
  private confirmedGlobalJson = '';
  private confirmedDeviceJson = new Map<string, string>();
  private pendingGlobalJson = '';
  private pendingDeviceJsons = new Map<string, string>();

  get keyboards(): DeviceUi[] {
    return this.devices.filter((d) => d.capabilities.formFactor === 'Keyboard');
  }
  get canvasKeyboards(): DeviceUi[] {
    return this.keyboards.filter((d) => !this.isNativeEffectDevice(d));
  }
  get auxDevices(): DeviceUi[] {
    return this.devices.filter((d) => d.capabilities.formFactor !== 'Keyboard');
  }
  /** 当前选中项：普通设备取自身；「其他灯光」合并视图为哨兵键时回退到主键盘供外围读取。 */
  get active(): DeviceUi | undefined {
    const sel = this.devices.find((d) => d.deviceKey === this.activeKey);
    return sel ?? this.keyboards[0] ?? this.devices[0];
  }
  get activeDeviceKey(): string { return this.active?.deviceKey ?? ''; }
  get primary(): DeviceUi | undefined {
    return this.devices.find((d) => d.deviceKey === this.primaryDeviceKey) ?? this.active ?? this.devices[0];
  }
  isLinked(d: DeviceUi): boolean {
    return this.devices.length > 1 && !!this.primaryDeviceKey && d.deviceKey !== this.primaryDeviceKey && d.syncMode === 'linked';
  }
  get activeLinked(): boolean {
    const a = this.active;
    return !!a && this.isLinked(a);
  }
  /** 跟随主控的其他灯光设备展示主控的图层栈，其余情况用自身。 */
  get layerSource(): DeviceUi | undefined {
    const a = this.active;
    if (!a) return undefined;
    if (this.isLinked(a)) {
      const p = this.devices.find((d) => d.deviceKey === this.primaryDeviceKey);
      if (p) return p;
    }
    return a;
  }
  get canEditActive(): boolean {
    const a = this.active;
    return !!a && !this.isLinked(a) && a.enabled && this.lifecycle === 'Active' && a.controlSource === 'Software';
  }
  /** 主控只取键盘，排除 EC Logo 等纯其他灯光原厂直控设备。 */
  get primaryCandidates(): DeviceUi[] { return this.keyboards.filter((d) => !this.isNativeEffectDevice(d)); }
  isFirmwareCapable(d: DeviceUi | null | undefined): boolean {
    return !!d && d.capabilities.formFactor === 'Keyboard' && !this.isNativeEffectDevice(d)
      && (!!d.firmware?.supported || d.capabilities.supportsFirmwareRead);
  }
  supportsFrameRate(d: DeviceUi | null | undefined): boolean {
    return !!d && d.capabilities.formFactor === 'Keyboard' && !this.isNativeEffectDevice(d);
  }
  setLifecycle(lifecycle: AppLifecycle): void {
    if (this.lifecycle !== lifecycle) this.lifecycle = lifecycle;
  }
  setDeviceControlSource(key: string, source: 'Software' | 'Firmware'): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d || this.isNativeEffectDevice(d) || d.controlSource === source) return;
    if (source === 'Firmware' && !this.isFirmwareCapable(d)) return;
    d.controlSource = source;
    d.fwDraftCustom = false;
    d.fwPaint = {};
    this.paintVersion++;
    this.normalizeBoardMode();
    this.scheduleSave();
  }
  setActiveControlSource(source: 'Software' | 'Firmware'): void {
    const a = this.active;
    if (a) this.setDeviceControlSource(a.deviceKey, source);
  }
  /** 固件自定义槽位不走预设切换接口，先进入固件模式并开启逐键涂色草稿。 */
  selectFirmwareCustomPreset(): void {
    const a = this.active;
    if (!a || !this.isFirmwareCapable(a)) return;
    if (a.controlSource !== 'Firmware') {
      a.controlSource = 'Firmware';
      this.scheduleSave();
    }
    a.fwDraftCustom = true;
    a.fwPaint = {};
    this.paintVersion++;
    this.normalizeBoardMode();
  }
  get idleTimeoutBehavior(): 'eco' | 'blackout' {
    return this.idleAction === 'eco' ? 'eco' : 'blackout';
  }
  set idleTimeoutBehavior(v: 'eco' | 'blackout') {
    this.idleAction = v === 'eco' ? 'eco' : 'off';
  }
  setDeviceTargetFps(key: string, v: number): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d) return;
    d.targetFps = clamp(Math.round(Number(v) || 15), 1, this.maxFpsOf(d));
  }
  maxFpsOf(d: DeviceUi | undefined): number {
    const cap = d?.capabilities.maxFps;
    return cap && cap > 0 ? Math.min(MAX_TARGET_FPS, Math.floor(cap)) : MAX_TARGET_FPS;
  }
  get targetFps(): number { return this.active?.targetFps ?? 15; }
  set targetFps(v: number) {
    const a = this.active;
    if (a) a.targetFps = clamp(Math.round(Number(v) || 15), 1, this.maxFpsOf(a));
  }
  isFpsCustom(d: DeviceUi | undefined | null): boolean {
    if (!d) return false;
    return !!this._fpsCustomKeys[d.deviceKey] || !FPS_PRESETS.includes(d.targetFps);
  }
  enterFpsCustom(d: DeviceUi): void {
    this._fpsCustomKeys[d.deviceKey] = true;
  }
  selectFpsPreset(d: DeviceUi, fps: number): void {
    this._fpsCustomKeys[d.deviceKey] = false;
    this.setDeviceTargetFps(d.deviceKey, fps);
  }
  isIdleTimeoutCustom(d: DeviceUi): boolean {
    const t = d.idleOverride?.timeoutSeconds;
    return !!this._devIdleCustomKeys[d.deviceKey] || (t !== undefined && t !== 0 && t !== 10 && t !== 180);
  }
  enterIdleTimeoutCustom(d: DeviceUi): void {
    this._devIdleCustomKeys[d.deviceKey] = true;
  }
  selectIdleTimeoutPreset(d: DeviceUi, sec: number): void {
    this._devIdleCustomKeys[d.deviceKey] = false;
    if (!d.idleOverride) return;
    this.setDeviceIdleOverride(d.deviceKey, { ...d.idleOverride, timeoutSeconds: sec });
  }
  get devIdx(): number { return this.active?.devIdx ?? 0; }
  get layout(): Layout | null { return this.active?.layout ?? null; }
  get keys(): KeyGeom[] { return this.active?.keys ?? []; }
  get canvasH(): number { return this.active?.canvasH ?? 506; }
  get layers(): LayerState[] { return this.layerSource?.layers ?? this.active?.layers ?? []; }
  set layers(v: LayerState[]) { const s = this.layerSource ?? this.active; if (s) s.layers = v; }
  get selectedId(): number { return this.layerSource?.selectedId ?? 0; }
  set selectedId(v: number) { const s = this.layerSource ?? this.active; if (s) s.selectedId = v; }
  get brightness(): number { return this.active?.brightness ?? 1; }
  set brightness(v: number) { const a = this.active; if (a) a.brightness = clamp(Number(v) || 0, 0, 1); }
  get deviceBrightnessPercent(): number { return Math.round(this.brightness * 100); }
  set deviceBrightnessPercent(v: number) { this.brightness = clamp(Number(v) || 0, 0, 100) / 100; }
  get masterBrightness(): number { return this._masterBrightness; }
  set masterBrightness(v: number) { const n = Number(v); this._masterBrightness = clamp(Math.round(Number.isFinite(n) ? n : this._masterBrightness), 0, 100); }
  get activeEnabled(): boolean { return this.active?.enabled !== false; }
  set activeEnabled(v: boolean) { const a = this.active; if (a) a.enabled = !!v; }
  deviceLabel(d: DeviceUi): string { return (d.alias || '').trim() || d.capabilities.defaultName || d.deviceKey; }
  isNativeEffectDevice(d: DeviceUi | null | undefined = this.active): boolean {
    const ne = d?.capabilities?.nativeEffects;
    return !!ne && Object.keys(ne).length > 0;
  }
  nativeEffectLabel(id: string, lang: string = this.lang, d: DeviceUi | null | undefined = this.active): string {
    const label = d?.capabilities?.nativeEffects?.[id];
    return label ? (lang === 'en' ? NATIVE_EFFECT_NAME_EN[label] || label : label) : id;
  }
  /** 与后端取「首个可见图层」一致：UI 图层栈末端是主层。 */
  mainLayerOf(d: DeviceUi | undefined): LayerState | undefined {
    if (!d) return undefined;
    for (let i = d.layers.length - 1; i >= 0; i--) {
      if (d.layers[i].enabled) return d.layers[i];
    }
    return d.layers[d.layers.length - 1];
  }
  private selectedLayerOf(d: DeviceUi): LayerState | undefined {
    return d.layers.find((l) => l.id === d.selectedId) ?? d.layers[d.layers.length - 1];
  }
  get firmware(): FirmwareState | null { return this.active?.firmware ?? null; }
  get hwCap(): HwCap { return this.active?.capabilities.primary ?? 'None'; }
  get hardwareAttached(): boolean { return this.devices.some((d) => d.attached); }
  get hardwareFaulted(): boolean { return this.devices.some((d) => d.faulted); }
  get leaseWarning(): string { return this.active?.leaseWarning || this.devices.find((d) => d.leaseWarning)?.leaseWarning || ''; }
  get device(): DeviceInfo {
    const a = this.active;
    return a
      ? { attached: a.attached, driverId: a.driverId, key: a.deviceKey, layoutId: a.layout.id, layoutName: a.layout.name }
      : { attached: false, driverId: '', key: '', layoutId: '', layoutName: '' };
  }
  get capabilities(): Capabilities {
    const sc = this.systemCaps;
    const ac = this.active?.capabilities;
    return {
      audioAvailable: sc.audioAvailable,
      screenAvailable: sc.screenAvailable,
      telemetryAvailable: sc.telemetryAvailable,
      firmwareRead: ac?.supportsFirmwareRead ?? false,
      firmwarePersist: ac?.supportsFirmwarePersist ?? false,
      supportsCalibration: ac?.supportsCalibration ?? false,
      screenBackend: sc.screenBackend || 'None',
      screenWgcAvailable: !!sc.screenWgcAvailable,
      screenWgcReason: sc.screenWgcReason ?? null,
      screenDxgiAvailable: sc.screenDxgiAvailable !== false,
      screenDxgiReason: sc.screenDxgiReason ?? null,
      acpiKeys: sc.acpiKeys ?? [],
    };
  }

  constructor() {
    this.buildAdapters();
  }

  private buildAdapters(): void {
    const s = this;
    const g = {} as GlobalState;
    const prop = (obj: object, name: string, get: () => unknown, set?: (v: unknown) => void) => {
      Object.defineProperty(obj, name, { enumerable: true, configurable: true, get, set });
    };

    prop(g, 'keyHook', () => s.useGlobalInput, (v) => { s.useGlobalInput = !!v; });
    prop(g, 'speed', () => s.globalSpeedScale, (v) => { s.globalSpeedScale = clamp(Number(v) || 1, 0.25, 2); });
    prop(g, 'idle', () => s.idleTimeoutSeconds, (v) => {
      const n = clamp(Math.round(Number(v) || 0), 0, 3600);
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
    prop(g, 'idleCustomSec', () => s.idleTimeoutSeconds, (v) => { s.idleTimeoutSeconds = clamp(Math.round(Number(v) || 1), 1, 3600); });
    prop(g, 'idleFade', () => s.idleFadeSeconds, (v) => { const n = clamp(Math.round(Number(v) || 0), 0, 60); s.idleFadeSeconds = n; s._idleFadeCustom = !FADE_PRESETS.includes(n); });
    prop(g, 'idleFadeCustom', () => s._idleFadeCustom, (v) => { if (v) { s._idleFadeCustom = true; if (FADE_PRESETS.includes(s.idleFadeSeconds)) s.idleFadeSeconds = 3; } else { s._idleFadeCustom = false; } });
    prop(g, 'wakeFade', () => s.wakeFadeSeconds, (v) => { const n = clamp(Math.round(Number(v) || 0), 0, 60); s.wakeFadeSeconds = n; s._wakeFadeCustom = !FADE_PRESETS.includes(n); });
    prop(g, 'wakeFadeCustom', () => s._wakeFadeCustom, (v) => { if (v) { s._wakeFadeCustom = true; if (FADE_PRESETS.includes(s.wakeFadeSeconds)) s.wakeFadeSeconds = 3; } else { s._wakeFadeCustom = false; } });
    prop(g, 'batMode', () => BAT_FROM_WIRE[s.dcPolicy] || 'normal', (v) => { s.dcPolicy = BAT_TO_WIRE[v as BatteryMode] || 'Normal'; });
    prop(g, 'batFps', () => s.dcMaxFps, (v) => { s.dcMaxFps = clamp(Math.round(Number(v) || 1), 1, 30); });
    prop(g, 'batBri', () => Math.round(s.dcBrightnessCap * 100), (v) => { s.dcBrightnessCap = clamp(Number(v) || 0, 5, 100) / 100; });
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
    const a = this.active;
    if (this.fwPaintActive && a) {
      for (const k in a.fwPaint) {
        const n = Number(k);
        if (Number.isFinite(n)) m.set(n, a.fwPaint[k]);
      }
      return m;
    }
    const l = this.selectedLayer;
    if (!l?.keyColors) return m;
    for (const k in l.keyColors) {
      const n = Number(k);
      if (Number.isFinite(n)) m.set(n, l.keyColors[k]);
    }
    return m;
  }


  get effectiveSpeed(): number {
    let scale = this.globalSpeedScale;
    if (this.detected.hasBattery && this.detected.power === 'dc' && this.global.batMode === 'powersave') scale = Math.min(scale, this.dcSpeedScale);
    return scale;
  }

  get effectiveBrightness(): number {
    if (this.lifecycle === 'Idle' && this.active?.controlSource === 'Software') return 0;
    let cap = 1;
    if (this.detected.hasBattery && this.detected.power === 'dc' && this.global.batMode === 'powersave') cap = Math.min(cap, this.dcBrightnessCap);
    return Math.min(this.brightness * (this.masterBrightness / 100), cap);
  }

  get effectiveFps(): number {
    if (this.lifecycle === 'Idle' && this.active?.controlSource === 'Software') return 0;
    if (this.detected.hasBattery && this.detected.power === 'dc' && this.global.batMode === 'powersave') return Math.min(this.targetFps, this.dcMaxFps);
    return this.targetFps;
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
    const supported = this.active?.capabilities.supportedEffects;
    return Array.isArray(supported) && supported.includes(fx.id);
  }

  supports(minCap: string | null | undefined): boolean {
    return (CAP_RANK[minCap || '1zone'] ?? 1) <= (CAP_RANK[this.hwCap] ?? 0);
  }

  /* ---------- toast ---------- */
  toast(message: string): void {
    this.toastVal.message = message;
    this.toastVal.show = true;
    clearTimeout(this.toastTimer);
    this.toastTimer = setTimeout(() => { this.toastVal.show = false; }, 2600);
  }

  /* ---------- wire mapping ---------- */
  private fromWireLayer(w: WireLayerState, cap?: string | null): LayerState {
    const fx = this.effectOf(w.effect);
    const fxId = fx?.id || w.effect || 'static-solid';
    const defaults = defaultParamsForCap(fx, cap);
    const params: Record<string, string> = { ...defaults };
    for (const k in w.params || {}) {
      if (!(k in params)) continue;
      const v = w.params![k];
      const allowEmpty = fxId === 'system-status' && (k === 'row1' || k === 'row2' || k === 'row3' || k === 'row4');
      if (v !== undefined && v !== null && (v !== '' || allowEmpty)) params[k] = normalizeParamValue(fx, k, String(v), cap);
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

  private toWireLayer(l: LayerState, dev?: DeviceUi): WireLayerState {
    // 仅发送后端 schema 声明的参数；精简设备按能力过滤并按过滤后选项规范化
    const simple = !!dev && isSimplifiedCaps(dev.capabilities);
    const cap = dev?.capabilities.primary;
    const fx = this.effectOf(l.fxId);
    const allowed = simple ? new Set(filterSchemaForCap(fx, cap).map((p) => p.key)) : declaredParamKeys(l.fxId);
    const params: Record<string, string> = {};
    for (const [k, v] of Object.entries(l.params)) {
      if (allowed && !allowed.has(k)) continue;
      params[k] = simple ? normalizeParamValue(fx, k, v, cap) : v;
    }
    return {
      id: l.bid,
      effect: l.fxId,
      visible: l.enabled,
      blend: BLEND_TO_WIRE[l.blend] || 'Normal',
      opacity: clamp(l.opacity / 100, 0, 1),
      lumaKey: l.lumaKey,
      params,
      mask: simple || l.mask === null ? null : [...l.mask].sort((a, b) => a - b),
      keyColors: simple ? {} : { ...l.keyColors },
    };
  }

  serialize(): LightingState {
    const a = this.active;
    return {
      hwCap: this.hwCap,
      runMode: this.lifecycle === 'Idle' ? 'Idle' : a?.controlSource === 'Firmware' ? 'FirmwareNative' : 'ActiveSoftware',
      powerEnv: this.powerEnv,
      brightness: a?.brightness ?? 1,
      targetFps: clamp(Math.round(a?.targetFps ?? 15), 1, this.maxFpsOf(a)),
      globalSpeedScale: clamp(this.globalSpeedScale, 0.25, 2),
      useGlobalInput: this.useGlobalInput,
      openInAppWindow: this.openInAppWindow,
      preferredPort: this.preferredPort,
      idleTimeoutSeconds: clamp(Math.round(this.idleTimeoutSeconds), 0, 86400),
      idleFadeSeconds: clamp(Math.round(this.idleFadeSeconds), 0, 60),
      wakeFadeSeconds: clamp(Math.round(this.wakeFadeSeconds), 0, 60),
      idleAction: this.idleAction === 'eco' ? 'eco' : 'off',
      idleEcoMaxFps: clamp(Math.round(this.idleEcoMaxFps) || 8, 1, 30),
      idleEcoBrightnessCap: clamp(this.idleEcoBrightnessCap, 0.05, 1),
      idleEcoSpeedScale: clamp(this.idleEcoSpeedScale, 0.2, 1.5),
      screenBackendPref: normalizeScreenBackend(this.screenBackendPref),
      logLevel: this.logLevel === 'debug' || this.logLevel === 'warn' || this.logLevel === 'error' ? this.logLevel : 'info',
      dcPolicy: this.dcPolicy,
      dcMaxFps: clamp(Math.round(this.dcMaxFps) || 8, 1, 30),
      dcBrightnessCap: clamp(this.dcBrightnessCap, 0, 1),
      dcSpeedScale: clamp(this.dcSpeedScale, 0.1, 2),
      layers: a ? [...a.layers].reverse().map((l) => this.toWireLayer(l, a)) : [],
    };
  }

  private serializeGlobal(): GlobalLightingState {
    return {
      lifecycle: this.lifecycle === 'Idle' ? 'Idle' : 'Active',
      globalSpeedScale: clamp(this.globalSpeedScale, 0.25, 2),
      useGlobalInput: this.useGlobalInput,
      idleTimeoutSeconds: clamp(Math.round(this.idleTimeoutSeconds), 0, 86400),
      idleFadeSeconds: clamp(Math.round(this.idleFadeSeconds), 0, 60),
      wakeFadeSeconds: clamp(Math.round(this.wakeFadeSeconds), 0, 60),
      idleAction: this.idleAction === 'eco' ? 'eco' : 'off',
      idleEcoMaxFps: clamp(Math.round(this.idleEcoMaxFps) || 8, 1, 30),
      idleEcoBrightnessCap: clamp(this.idleEcoBrightnessCap, 0.05, 1),
      idleEcoSpeedScale: clamp(this.idleEcoSpeedScale, 0.2, 1.5),
      screenBackendPref: normalizeScreenBackend(this.screenBackendPref),
      logLevel: this.logLevel === 'debug' || this.logLevel === 'warn' || this.logLevel === 'error' ? this.logLevel : 'info',
      dcPolicy: this.dcPolicy === 'PowerSave' || this.dcPolicy === 'Off' ? this.dcPolicy : 'PowerSave',
      dcMaxFps: clamp(Math.round(this.dcMaxFps) || 8, 1, 30),
      dcBrightnessCap: clamp(this.dcBrightnessCap, 0, 1),
      dcSpeedScale: clamp(this.dcSpeedScale, 0.1, 2),
      openInAppWindow: this.openInAppWindow,
      preferredPort: this.preferredPort,
      lastUsedPort: this.lastUsedPort,
      masterBrightness: clamp(Math.round(this.masterBrightness), 0, 100),
      primaryDeviceKey: this.primaryDeviceKey,
      syncCanvasAspect: this.syncCanvasAspect > 0 ? this.syncCanvasAspect : 16 / 9,
      screen: normalizeScreen(this.screen),
      keyGroups: this.keyGroups.map((g) => ({ id: g.id, name: g.name, keyIds: [...g.keyIds] })),
      systemRules: this.systemRules.map((r) => ({
        id: r.id,
        enabled: r.enabled !== false,
        trigger: r.trigger === 'event' ? 'event' : 'metric',
        metric: r.metric,
        operator: r.operator === 'gte' ? 'gte' : 'lt',
        threshold: clamp(Number(r.threshold) || 0, 0, 100),
        durationSeconds: clamp(Math.round(Number(r.durationSeconds) || 0), 0, 3600),
        eventId: r.eventId || '',
        eventValue: r.eventValue || '',
        effectId: r.effectId,
        params: r.params ? { ...r.params } : null,
        lifecycle: r.lifecycle,
        actionSeconds: clamp(Math.round(Number(r.actionSeconds) || 5), 1, 30),
        composition: r.composition === 'overlay' ? 'overlay' : 'replace',
        dim: clamp(Number(r.dim) || 0, 0, 1),
      })),
    };
  }

  private serializeDevice(a: DeviceUi): DeviceLightingState {
    return {
      alias: a.alias?.trim() || null,
      enabled: a.enabled !== false,
      layoutId: a.layout.id,
      syncMode: a.syncMode === 'linked' || a.syncMode === 'canvas' ? a.syncMode : 'independent',
      coordRect: normalizeCoordRect(a.coordRect),
      zIndex: Math.round(Number(a.zIndex) || 0),
      brightness: clamp(a.brightness, 0, 1),
      controlSource: this.isNativeEffectDevice(a) ? 'Native' : a.controlSource === 'Firmware' ? 'Firmware' : 'Software',
      targetFps: clamp(Math.round(a.targetFps) || 15, 1, this.maxFpsOf(a)),
      idleOverride: a.idleOverride ? {
        timeoutSeconds: clamp(Math.round(a.idleOverride.timeoutSeconds), 0, 86400),
        behavior: a.idleOverride.behavior === 'Eco' ? 'Eco' : 'Blackout',
        idleFadeSeconds: a.idleOverride.idleFadeSeconds ?? null,
        wakeFadeSeconds: a.idleOverride.wakeFadeSeconds ?? null,
        idleEcoMaxFps: typeof a.idleOverride.idleEcoMaxFps === 'number' ? clamp(Math.round(a.idleOverride.idleEcoMaxFps) || 8, 1, 30) : null,
        idleEcoBrightnessCap: typeof a.idleOverride.idleEcoBrightnessCap === 'number' ? clamp(a.idleOverride.idleEcoBrightnessCap, 0.05, 1) : null,
        idleEcoSpeedScale: typeof a.idleOverride.idleEcoSpeedScale === 'number' ? clamp(a.idleOverride.idleEcoSpeedScale, 0.2, 1.5) : null,
      } : null,
      layers: [...a.layers].reverse().map((l) => this.toWireLayer(l, a)),
    };
  }

  private applyWire(st: Partial<LightingState>, keepSelection = false): void {
    const num = (v: unknown, def: number): number => {
      const n = typeof v === 'number' ? v : Number(v);
      return Number.isFinite(n) ? n : def;
    };
    if (st.runMode === 'FirmwareNative' || st.runMode === 'Idle' || st.runMode === 'ActiveSoftware') this.lifecycle = st.runMode === 'Idle' ? 'Idle' : 'Active';
    if (st.powerEnv === 'DC' || st.powerEnv === 'None' || st.powerEnv === 'AC') this.powerEnv = st.powerEnv;
    this.globalSpeedScale = clamp(num(st.globalSpeedScale, 1), 0.25, 2);
    this.useGlobalInput = st.useGlobalInput !== false;
    this.openInAppWindow = st.openInAppWindow !== false;
    const pp = Math.round(num(st.preferredPort, 0));
    this.preferredPort = (pp === 0 || (pp >= 1024 && pp <= 65535)) ? pp : 0;
    this.idleTimeoutSeconds = clamp(Math.round(num(st.idleTimeoutSeconds, 0)), 0, 86400);
    this.idleFadeSeconds = clamp(Math.round(num(st.idleFadeSeconds, 2)), 0, 60);
    this.wakeFadeSeconds = clamp(Math.round(num(st.wakeFadeSeconds, 2)), 0, 60);
    this.idleAction = st.idleAction === 'off' ? 'off' : 'eco';
    this.idleEcoMaxFps = clamp(Math.round(num(st.idleEcoMaxFps, 8)) || 8, 1, 30);
    this.idleEcoBrightnessCap = clamp(num(st.idleEcoBrightnessCap, 0.3), 0.05, 1);
    this.idleEcoSpeedScale = clamp(num(st.idleEcoSpeedScale, 0.8), 0.2, 1.5);
    this.screenBackendPref = normalizeScreenBackend(st.screenBackendPref);
    this.logLevel = st.logLevel === 'debug' || st.logLevel === 'warn' || st.logLevel === 'error' ? st.logLevel : 'info';
    this.dcPolicy = st.dcPolicy === 'PowerSave' || st.dcPolicy === 'Off' || st.dcPolicy === 'Normal' ? st.dcPolicy : 'PowerSave';
    this.dcMaxFps = clamp(Math.round(num(st.dcMaxFps, 8)) || 8, 1, 30);
    this.dcBrightnessCap = clamp(num(st.dcBrightnessCap, 0.3), 0, 1);
    this.dcSpeedScale = clamp(num(st.dcSpeedScale, 0.8), 0.1, 2);
    this._idleCustom = !IDLE_PRESETS.includes(this.idleTimeoutSeconds);
    this._idleFadeCustom = !FADE_PRESETS.includes(this.idleFadeSeconds);
    this._wakeFadeCustom = !FADE_PRESETS.includes(this.wakeFadeSeconds);
    const a = this.active;
    if (a) {
      const prevBid = keepSelection ? a.layers.find((l) => l.id === a.selectedId)?.bid : undefined;
      if (typeof st.brightness === 'number' && Number.isFinite(st.brightness)) a.brightness = clamp(st.brightness, 0, 1);
      if (st.runMode === 'ActiveSoftware') a.controlSource = 'Software';
      else if (st.runMode === 'FirmwareNative' && !this.isNativeEffectDevice(a)) a.controlSource = 'Firmware';
      if (typeof st.targetFps === 'number' && Number.isFinite(st.targetFps)) a.targetFps = clamp(Math.round(st.targetFps) || 15, 1, this.maxFpsOf(a));
      delete this._fpsCustomKeys[a.deviceKey];
      const wireLayers = Array.isArray(st.layers) ? st.layers.filter((w) => w && typeof w === 'object') : [];
      const ui = [...wireLayers].reverse().map((w) => this.fromWireLayer(w, this.active?.capabilities.primary));
      if (!ui.length) ui.push(this.chooseDefaultLayer(a));
      a.layers = ui;
      const found = prevBid ? ui.find((l) => l.bid === prevBid) : undefined;
      a.selectedId = found ? found.id : ui[ui.length - 1].id;
    }
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  private applyGlobalWire(g: Partial<GlobalLightingState>, initial = false): void {
    const legacyRunMode = (g as { runMode?: string }).runMode;
    if (g.lifecycle === 'Active' || g.lifecycle === 'Idle') this.lifecycle = g.lifecycle;
    else if (legacyRunMode === 'Idle') this.lifecycle = 'Idle';
    else if (legacyRunMode === 'FirmwareNative' || legacyRunMode === 'ActiveSoftware') this.lifecycle = 'Active';
    if (typeof g.useGlobalInput === 'boolean') this.useGlobalInput = g.useGlobalInput;
    if (typeof g.globalSpeedScale === 'number') this.globalSpeedScale = clamp(g.globalSpeedScale, 0.25, 2);
    if (typeof g.openInAppWindow === 'boolean') this.openInAppWindow = g.openInAppWindow;
    if (typeof g.preferredPort === 'number') {
      const pp = Math.round(g.preferredPort);
      this.preferredPort = (pp === 0 || (pp >= 1024 && pp <= 65535)) ? pp : 0;
    }
    if (typeof g.idleTimeoutSeconds === 'number') this.idleTimeoutSeconds = clamp(Math.round(g.idleTimeoutSeconds), 0, 86400);
    if (typeof g.idleFadeSeconds === 'number') this.idleFadeSeconds = clamp(Math.round(g.idleFadeSeconds), 0, 60);
    if (typeof g.wakeFadeSeconds === 'number') this.wakeFadeSeconds = clamp(Math.round(g.wakeFadeSeconds), 0, 60);
    if (g.idleAction === 'off' || g.idleAction === 'eco') this.idleAction = g.idleAction;
    if (typeof g.idleEcoMaxFps === 'number') this.idleEcoMaxFps = clamp(Math.round(g.idleEcoMaxFps) || 8, 1, 30);
    if (typeof g.idleEcoBrightnessCap === 'number') this.idleEcoBrightnessCap = clamp(g.idleEcoBrightnessCap, 0.05, 1);
    if (typeof g.idleEcoSpeedScale === 'number') this.idleEcoSpeedScale = clamp(g.idleEcoSpeedScale, 0.2, 1.5);
    if (g.screenBackendPref !== undefined) this.screenBackendPref = normalizeScreenBackend(g.screenBackendPref);
    if (g.logLevel === 'debug' || g.logLevel === 'info' || g.logLevel === 'warn' || g.logLevel === 'error') this.logLevel = g.logLevel;
    if (g.dcPolicy === 'PowerSave' || g.dcPolicy === 'Off' || g.dcPolicy === 'Normal') this.dcPolicy = g.dcPolicy;
    if (typeof g.dcMaxFps === 'number') this.dcMaxFps = clamp(Math.round(g.dcMaxFps) || 8, 1, 30);
    if (typeof g.dcBrightnessCap === 'number') this.dcBrightnessCap = clamp(g.dcBrightnessCap, 0, 1);
    if (typeof g.dcSpeedScale === 'number') this.dcSpeedScale = clamp(g.dcSpeedScale, 0.1, 2);
    if (typeof g.lastUsedPort === 'number') this.lastUsedPort = g.lastUsedPort;
    if (typeof g.masterBrightness === 'number') this.masterBrightness = g.masterBrightness;
    if (typeof g.syncCanvasAspect === 'number' && Number.isFinite(g.syncCanvasAspect) && g.syncCanvasAspect > 0) this.syncCanvasAspect = g.syncCanvasAspect;
    this.primaryDeviceKey = typeof g.primaryDeviceKey === 'string' && g.primaryDeviceKey ? g.primaryDeviceKey : null;
    this.screen = normalizeScreen(g.screen);
    if (Array.isArray(g.keyGroups)) this.applyKeyGroupsWire(g.keyGroups);
    if (Array.isArray(g.systemRules)) {
      this.systemRules = g.systemRules
        .filter((r): r is SystemRule => !!r && typeof r === 'object')
        .map((r, i) => this.sanitizeSystemRule(r, i));
    } else if (initial) {
      this.systemRules = [];
    }
    this._idleCustom = !IDLE_PRESETS.includes(this.idleTimeoutSeconds);
    this._idleFadeCustom = !FADE_PRESETS.includes(this.idleFadeSeconds);
    this._wakeFadeCustom = !FADE_PRESETS.includes(this.wakeFadeSeconds);
  }

  private chooseDefaultLayer(device: DeviceUi): LayerState {
    if (this.isNativeEffectDevice(device)) {
      const id = (device.capabilities.supportedEffects || [])[0] || 'static';
      return makeLayer(id, { params: { color: '#ffffff', speed: '0.5' } });
    }
    const supported = new Set(device.capabilities.supportedEffects || []);
    const fx = this.effects.find((e) => supported.has(e.id)) || this.effects[0];
    return makeLayer(fx?.id || 'static-solid', { params: defaultParamsForCap(fx, device.capabilities.primary) });
  }

  private applyDeviceWire(device: DeviceUi, st: Partial<DeviceLightingState> | undefined | null, keepSelection: boolean): void {
    const prevBid = keepSelection ? device.layers.find((l) => l.id === device.selectedId)?.bid : undefined;
    const prevSource = device.controlSource;
    const num = (v: unknown, def: number): number => {
      const n = typeof v === 'number' ? v : Number(v);
      return Number.isFinite(n) ? n : def;
    };
    device.coordRect = normalizeCoordRect(st?.coordRect);
    device.alias = typeof st?.alias === 'string' && st.alias.trim() ? st.alias.trim() : null;
    device.enabled = st?.enabled !== false;
    device.brightness = clamp(num(st?.brightness, 1), 0, 1);
    const nativeDevice = this.isNativeEffectDevice(device);
    const firmwareCapable = !!device.firmware?.supported || device.capabilities.supportsFirmwareRead;
    device.controlSource = nativeDevice ? 'Native' : st?.controlSource === 'Firmware' && firmwareCapable ? 'Firmware' : 'Software';
    if (prevSource === 'Firmware' && device.controlSource !== 'Firmware') {
      device.fwDraftCustom = false;
      device.fwPaint = {};
    }
    device.targetFps = clamp(Math.round(num(st?.targetFps, 15)) || 15, 1, this.maxFpsOf(device));
    const io = st?.idleOverride;
    device.idleOverride = io
      ? {
          timeoutSeconds: clamp(Math.round(num(io.timeoutSeconds, 0)), 0, 86400),
          behavior: io.behavior === 'Eco' ? 'Eco' : 'Blackout',
          idleFadeSeconds: typeof io.idleFadeSeconds === 'number' ? clamp(Math.round(io.idleFadeSeconds), 0, 60) : null,
          wakeFadeSeconds: typeof io.wakeFadeSeconds === 'number' ? clamp(Math.round(io.wakeFadeSeconds), 0, 60) : null,
          idleEcoMaxFps: typeof io.idleEcoMaxFps === 'number' ? clamp(Math.round(io.idleEcoMaxFps) || 8, 1, 30) : null,
          idleEcoBrightnessCap: typeof io.idleEcoBrightnessCap === 'number' ? clamp(io.idleEcoBrightnessCap, 0.05, 1) : null,
          idleEcoSpeedScale: typeof io.idleEcoSpeedScale === 'number' ? clamp(io.idleEcoSpeedScale, 0.2, 1.5) : null,
        }
      : null;
    device.syncMode = st?.syncMode === 'linked' ? 'linked' : st?.syncMode === 'canvas' ? 'canvas' : 'independent';
    device.zIndex = Number.isFinite(st?.zIndex) ? Math.round(Number(st!.zIndex)) : 0;
    device.layoutId = st?.layoutId || device.layout.id;
    const wireLayers = Array.isArray(st?.layers) ? st!.layers.filter((w) => w && typeof w === 'object') : [];
    const ui = [...wireLayers].reverse().map((w) => this.fromWireLayer(w, device.capabilities.primary));
    if (!ui.length) ui.push(this.chooseDefaultLayer(device));
    device.layers = ui;
    if (keepSelection && prevBid) {
      const found = ui.find((l) => l.bid === prevBid);
      device.selectedId = found ? found.id : ui[ui.length - 1].id;
    } else {
      device.selectedId = ui[ui.length - 1].id;
    }
    delete this._fpsCustomKeys[device.deviceKey];
    delete this._devIdleCustomKeys[device.deviceKey];
    if (device === this.active) {
      this.paintVersion++;
      this.normalizeBoardMode();
    }
  }

  private buildDevice(e: DeviceStateResponse, keepSelection = false): DeviceUi {
    const built = buildKeys(e.layout);
    const device: DeviceUi = {
      devIdx: e.devIdx,
      deviceKey: e.deviceKey,
      driverId: e.driverId ?? '',
      attached: !!e.attached,
      faulted: !!e.faulted,
      leaseWarning: e.leaseWarning ?? '',
      capabilities: e.capabilities ? { ...DEFAULT_DEVICE_CAPS, ...e.capabilities } : { ...DEFAULT_DEVICE_CAPS },
      firmware: e.firmware ? { ...e.firmware, presets: [...(e.firmware.presets ?? [])] } : { ...EMPTY_FIRMWARE, presets: [] },
      layout: e.layout,
      keys: built.keys,
      canvasH: built.height,
      layoutId: e.state?.layoutId || e.layout.id,
      alias: null,
      enabled: true,
      syncMode: 'independent',
      coordRect: { ...DEFAULT_COORD },
      zIndex: 0,
      brightness: 1,
      controlSource: 'Software',
      targetFps: 15,
      idleOverride: null,
      fwDraftCustom: false,
      fwPaint: {},
      layers: [],
      selectedId: 0,
      nativeColor: null,
      nativeEffect: null,
    };
    this.applyDeviceWire(device, e.state, keepSelection);
    return device;
  }

  private updateDeviceMeta(ui: DeviceUi, e: DeviceStateResponse): void {
    ui.devIdx = e.devIdx;
    ui.driverId = e.driverId ?? '';
    ui.attached = !!e.attached;
    ui.faulted = !!e.faulted;
    ui.leaseWarning = e.leaseWarning ?? '';
    ui.capabilities = e.capabilities ? { ...DEFAULT_DEVICE_CAPS, ...e.capabilities } : { ...DEFAULT_DEVICE_CAPS };
    const prevPreset = ui.firmware?.activePreset ?? null;
    const prevLayoutId = ui.layout?.id ?? '';
    ui.firmware = e.firmware ? { ...e.firmware, presets: [...(e.firmware.presets ?? [])] } : { ...EMPTY_FIRMWARE, presets: [] };
    ui.layout = e.layout;
    const nextPreset = ui.firmware.activePreset ?? null;
    if ((e.layout?.id ?? '') !== prevLayoutId) {
      ui.fwPaint = {};
      ui.fwDraftCustom = false;
      this.paintVersion++;
    } else if (nextPreset !== prevPreset) {
      const nextIsCustom = !!ui.firmware.presets.find((p) => p.id === nextPreset)?.isCustom;
      ui.fwDraftCustom = false;
      if (!nextIsCustom) {
        ui.fwPaint = {};
        this.paintVersion++;
      }
    }
    const built = buildKeys(e.layout);
    ui.keys = built.keys;
    ui.canvasH = built.height;
    ui.nativeColor = e.nativeColor ?? null;
    ui.nativeEffect = e.nativeEffect ?? null;
  }

  private applyBootstrapResponse(b: Bootstrap, initial: boolean): void {
    const prevEpoch = this.topologyEpoch;
    const epoch = typeof b.topologyEpoch === 'number' ? b.topologyEpoch : 0;
    this.topologyEpoch = epoch;
    setExpectedEpoch(epoch, initial || epoch !== prevEpoch);
    this.effects = normalizeEffects(b.effects || []);
    const p: PowerEnv = b.powerEnv === 'DC' || b.powerEnv === 'None' ? b.powerEnv : 'AC';
    this.powerEnv = p;
    if (b.server) {
      this.serverInfo = {
        preferredPort: b.server.preferredPort ?? 0,
        actualPort: b.server.actualPort ?? 0,
        portFallback: !!b.server.portFallback,
      };
    }
    const sc = b.capabilities;
    if (sc) {
      this.systemCaps = {
        audioAvailable: !!sc.audioAvailable,
        screenAvailable: !!sc.screenAvailable,
        telemetryAvailable: !!sc.telemetryAvailable,
        screenBackend: sc.screenBackend || 'None',
        screenWgcAvailable: !!sc.screenWgcAvailable,
        screenWgcReason: sc.screenWgcReason ?? null,
        screenDxgiAvailable: sc.screenDxgiAvailable !== false,
        screenDxgiReason: sc.screenDxgiReason ?? null,
        acpiKeys: Array.isArray(sc.acpiKeys) ? sc.acpiKeys.filter((k: unknown) => typeof k === 'number' && Number.isFinite(k)) : [],
      };
    }

    if (b.global) {
      const clean = initial || JSON.stringify(this.serializeGlobal()) === this.confirmedGlobalJson;
      if (clean) {
        this.applyGlobalWire(b.global, initial);
        this.confirmedGlobalJson = JSON.stringify(this.serializeGlobal());
      }
    }

    const incoming = Array.isArray(b.devices) ? b.devices : [];
    const current = new Map(this.devices.map((d) => [d.deviceKey, d]));
    const seen = new Set<string>();
    const next: DeviceUi[] = [];
    for (const e of incoming) {
      if (!e || typeof e.deviceKey !== 'string' || !e.layout || seen.has(e.deviceKey)) continue;
      seen.add(e.deviceKey);
      const existing = current.get(e.deviceKey);
      if (!existing) {
        const ui = this.buildDevice(e, false);
        this.confirmedDeviceJson.set(e.deviceKey, JSON.stringify(this.serializeDevice(ui)));
        next.push(ui);
        continue;
      }
      const curJson = JSON.stringify(this.serializeDevice(existing));
      const confirmed = this.confirmedDeviceJson.get(e.deviceKey);
      const clean = initial || confirmed === undefined || curJson === confirmed;
      this.updateDeviceMeta(existing, e);
      if (clean) {
        this.applyDeviceWire(existing, e.state, true);
        this.confirmedDeviceJson.set(e.deviceKey, JSON.stringify(this.serializeDevice(existing)));
      }
      next.push(existing);
    }
    for (const key of [...this.confirmedDeviceJson.keys()]) if (!seen.has(key)) this.confirmedDeviceJson.delete(key);
    for (const key of Object.keys(this._fpsCustomKeys)) if (!seen.has(key)) delete this._fpsCustomKeys[key];
    for (const key of Object.keys(this._devIdleCustomKeys)) if (!seen.has(key)) delete this._devIdleCustomKeys[key];
    this.devices = next;
    this.unadaptedDevices = Array.isArray(b.unadaptedDevices)
      ? b.unadaptedDevices.filter((d) => d && typeof d.name === 'string' && typeof d.vendorId === 'string' && typeof d.productId === 'string')
      : [];
    const auxKeyValid = this.activeKey === AUX_VIEW_KEY && next.some((d) => d.capabilities.formFactor !== 'Keyboard');
    if (!this.activeKey || (!auxKeyValid && !seen.has(this.activeKey))) this.activeKey = next[0]?.deviceKey ?? '';
    this.paintVersion++;
  }

  selectDevice(key: string): void {
    if (!key || key === this.activeKey) return;
    if (key !== AUX_VIEW_KEY && !this.devices.some((d) => d.deviceKey === key)) return;
    clearTimeout(this.saveTimer);
    this.saveTimer = undefined;
    if (this.pendingDeviceJsons.size || this.pendingGlobalJson) this.flushSave();
    this.activeKey = key;
    this.normalizeBoardMode();
    this.paintVersion++;
  }

  setPrimaryDevice(key: string): void {
    const target = this.devices.find((d) => d.deviceKey === key);
    if (!target || key === this.primaryDeviceKey) return;
    const old = this.devices.find((d) => d.deviceKey === this.primaryDeviceKey);
    if (old && old.syncMode !== 'independent') old.syncMode = 'independent';
    target.syncMode = 'independent';
    this.primaryDeviceKey = key;
    this.showToast(`${this.t('primarySetPrefix')}${this.deviceLabel(target)}${this.t('primarySetSuffix')}`);
    this.scheduleSave();
  }

  setScreenMode(mode: ScreenTargetMode): void {
    const cur = this.screen;
    if (mode === cur.mode && cur.windowHandle == null && cur.windowTitle == null) return;
    if (mode === 'roi') {
      this.screen = { mode: 'roi', displayId: cur.displayId ?? null, roi: normalizeRoi(cur.roi ?? defaultRoi()), windowHandle: null, windowTitle: null };
    } else {
      this.screen = { ...cur, mode, windowHandle: null, windowTitle: null };
    }
    this.scheduleSave();
  }

  setScreenWindow(handle: number | null, title: string | null): void {
    if (handle == null || !Number.isFinite(handle) || handle <= 0) {
      if (this.screen.mode === 'fullscreen' && this.screen.windowHandle == null) return;
      this.screen = { ...this.screen, mode: 'fullscreen', windowHandle: null, windowTitle: null };
      this.scheduleSave();
      return;
    }
    const nextHandle = Math.round(handle);
    const nextTitle = title?.trim() || null;
    if (this.screen.mode === 'window' && this.screen.windowHandle === nextHandle && this.screen.windowTitle === nextTitle) return;
    this.screen = { ...this.screen, mode: 'window', windowHandle: nextHandle, windowTitle: nextTitle };
    this.scheduleSave();
  }

  setScreenRoi(patch: Partial<ScreenRoi>): void {
    const cur = normalizeRoi(this.screen.roi ?? defaultRoi());
    const next = normalizeRoi({ ...cur, ...patch });
    if (cur.x === next.x && cur.y === next.y && cur.w === next.w && cur.h === next.h) return;
    this.screen = { ...this.screen, roi: next };
    this.scheduleSave();
  }

  setDeviceEnabled(key: string, enabled: boolean): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d || d.enabled === enabled) return;
    d.enabled = enabled;
    this.normalizeBoardMode();
    this.scheduleSave();
  }

  setDeviceSync(key: string, mode: SyncMode): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d || d.syncMode === mode || key === this.primaryDeviceKey) return;
    d.syncMode = mode === 'linked' ? 'linked' : 'independent';
    if (this.active && this.active.deviceKey === key) {
      this.normalizeBoardMode();
      this.paintVersion++;
    }
    this.scheduleSave();
  }

  setDeviceCanvasRects(rects: Record<string, CoordRect>): void {
    let changed = false;
    for (const d of this.devices) {
      const raw = rects[d.deviceKey];
      if (!raw) continue;
      const next = normalizeCoordRect(raw);
      const cur = d.coordRect;
      if (cur.x === next.x && cur.y === next.y && cur.w === next.w && cur.h === next.h) continue;
      d.coordRect = next;
      changed = true;
    }
    if (changed) this.scheduleSave();
  }

  setDeviceAlias(key: string, alias: string): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d) return;
    d.alias = alias;
    this.scheduleSave();
  }

  deviceStatusText(d: DeviceUi): string {
    if (!d.attached) return this.t('devStatusOffline');
    if (this.devices.length > 1 && d.deviceKey === this.primaryDeviceKey) return this.t('devStatusPrimary');
    if (this.isLinked(d)) return this.t('devStatusLinked');
    return d.enabled ? this.t('devStatusIndependent') : this.t('devStatusDisabled');
  }

  setDeviceIdleOverride(key: string, value: DeviceIdleOverride | null): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d) return;
    if (!value) {
      if (d.idleOverride === null) return;
      d.idleOverride = null;
    } else {
      const next: DeviceIdleOverride = {
        timeoutSeconds: clamp(Math.round(value.timeoutSeconds), 0, 86400),
        behavior: value.behavior === 'Eco' ? 'Eco' : 'Blackout',
        idleFadeSeconds: typeof value.idleFadeSeconds === 'number' ? clamp(Math.round(value.idleFadeSeconds), 0, 60) : null,
        wakeFadeSeconds: typeof value.wakeFadeSeconds === 'number' ? clamp(Math.round(value.wakeFadeSeconds), 0, 60) : null,
        idleEcoMaxFps: typeof value.idleEcoMaxFps === 'number' ? clamp(Math.round(value.idleEcoMaxFps) || 8, 1, 30) : null,
        idleEcoBrightnessCap: typeof value.idleEcoBrightnessCap === 'number' ? clamp(value.idleEcoBrightnessCap, 0.05, 1) : null,
        idleEcoSpeedScale: typeof value.idleEcoSpeedScale === 'number' ? clamp(value.idleEcoSpeedScale, 0.2, 1.5) : null,
      };
      const prev = d.idleOverride;
      if (prev && prev.timeoutSeconds === next.timeoutSeconds && prev.behavior === next.behavior
        && (prev.idleFadeSeconds ?? null) === next.idleFadeSeconds
        && (prev.wakeFadeSeconds ?? null) === next.wakeFadeSeconds
        && (prev.idleEcoMaxFps ?? null) === next.idleEcoMaxFps
        && (prev.idleEcoBrightnessCap ?? null) === next.idleEcoBrightnessCap
        && (prev.idleEcoSpeedScale ?? null) === next.idleEcoSpeedScale) return;
      d.idleOverride = next;
    }
    this.scheduleSave();
  }

  setDeviceBrightnessPercent(key: string, percent: number): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d) return;
    const raw = clamp(Number(percent) || 0, 0, 100);
    const steps = d.capabilities.brightnessSteps ?? 0;
    // 离散档位设备统一吸附到硬件支持的档位，所有亮度入口共用同一映射。
    const snapped = steps >= 1 ? (Math.round((raw / 100) * steps) / steps) * 100 : raw;
    const next = clamp(snapped, 0, 100) / 100;
    if (d.brightness === next) return;
    d.brightness = next;
    this.scheduleSave();
  }

  /* ---------- system status rules ---------- */

  private defaultRuleParams(effectId: string): Record<string, string> {
    const fx = this.effects.find((e) => e.id === effectId);
    if (!fx) return {};
    return defaultParamsForCap(fx, this.active?.capabilities.primary ?? ('PerKey' as never));
  }

  private sanitizeMetricId(raw: unknown): string {
    const v = String(raw ?? '').trim().toLowerCase();
    if (v === 'battery') return 'system.battery.percent';
    if (v === 'cpu') return 'system.cpu.usage';
    if (v === 'memory' || v === 'ram') return 'system.ram.usage';
    if (v === 'gpu') return 'system.gpu.usage';
    if (/^[a-z0-9_]+(\.[a-z0-9_]+)+$/.test(v)) return v;
    return 'system.battery.percent';
  }

  private sanitizeSystemRule(raw: Partial<SystemRule>, index: number): SystemRule {
    const trigger: SystemRuleTrigger = raw.trigger === 'event' ? 'event' : 'metric';
    const operator: SystemRuleOperator = raw.operator === 'gte' ? 'gte' : 'lt';
    const thresholdNum = Number(raw.threshold);
    const durationNum = Number(raw.durationSeconds);
    const actionNum = Number(raw.actionSeconds);
    const dimNum = Number(raw.dim);
    const lifecycle: SystemRuleLifecycle =
      raw.lifecycle === 'once' || raw.lifecycle === 'toggle' || raw.lifecycle === 'hold' ? raw.lifecycle : 'hold';
    const composition: SystemRuleComposition = raw.composition === 'overlay' ? 'overlay' : 'replace';
    const params: Record<string, string> = {};
    if (raw.params && typeof raw.params === 'object') {
      for (const [k, v] of Object.entries(raw.params)) if (typeof v === 'string') params[k] = v;
    }
    return {
      id: typeof raw.id === 'string' && raw.id.trim() ? raw.id.trim() : `rule-${index + 1}`,
      enabled: raw.enabled !== false,
      trigger,
      metric: this.sanitizeMetricId(raw.metric),
      operator,
      threshold: Number.isFinite(thresholdNum) ? clamp(thresholdNum, 0, 100) : 20,
      durationSeconds: Number.isFinite(durationNum) ? clamp(Math.round(durationNum), 0, 3600) : 3,
      eventId: trigger === 'event' ? String(raw.eventId ?? '').trim().toLowerCase() : '',
      eventValue: trigger === 'event' ? String(raw.eventValue ?? '').trim() : '',
      effectId: typeof raw.effectId === 'string' && raw.effectId ? raw.effectId : 'breathing',
      params,
      lifecycle,
      actionSeconds: Number.isFinite(actionNum) ? clamp(Math.round(actionNum), 1, 30) : 5,
      composition,
      dim: Number.isFinite(dimNum) ? clamp(dimNum, 0, 1) : 0.15,
    };
  }

  addSystemRule(): string {
    if (this.systemRules.length >= 16) return '';
    const preferred = this.effects.some((e) => e.id === 'system-status') ? 'system-status' : (this.effects.some((e) => e.id === 'breathing') ? 'breathing' : (this.effects[0]?.id || 'static-solid'));
    let n = 1;
    while (this.systemRules.some((r) => r.id === `rule-${n}`)) n++;
    const id = `rule-${n}`;
    this.systemRules.push({
      id,
      enabled: true,
      trigger: 'metric',
      metric: 'system.battery.percent',
      operator: 'lt',
      threshold: 20,
      durationSeconds: 3,
      eventId: '',
      eventValue: '',
      effectId: preferred,
      params: this.defaultRuleParams(preferred),
      lifecycle: 'hold',
      actionSeconds: 5,
      composition: 'replace',
      dim: 0.15,
    });
    this.scheduleSave();
    return id;
  }

  updateSystemRule(id: string, patch: Partial<SystemRule>): void {
    const rule = this.systemRules.find((r) => r.id === id);
    if (!rule) return;
    const index = this.systemRules.indexOf(rule);
    const effectChanged = typeof patch.effectId === 'string' && patch.effectId !== rule.effectId;
    const merged = this.sanitizeSystemRule({ ...rule, ...patch }, index);
    if (effectChanged && patch.params == null) merged.params = this.defaultRuleParams(merged.effectId);
    this.systemRules[index] = merged;
    this.scheduleSave();
  }

  setSystemRuleParam(id: string, key: string, value: string): void {
    const rule = this.systemRules.find((r) => r.id === id);
    if (!rule) return;
    rule.params = { ...(rule.params || {}), [key]: value };
    this.scheduleSave();
  }

  removeSystemRule(id: string): void {
    const i = this.systemRules.findIndex((r) => r.id === id);
    if (i < 0) return;
    this.systemRules.splice(i, 1);
    this.scheduleSave();
  }

  async refreshSignals(): Promise<void> {
    try {
      const [metrics, signals] = await Promise.all([fetchMetrics(), fetchSignals()]);
      this.metrics = Array.isArray(metrics) ? metrics : [];
      this.signals = Array.isArray(signals) ? signals : [];
    } catch {
      /* 保留已有列表 */
    }
  }

  async refreshSystemStatus(): Promise<void> {
    try {
      const status = await fetchSystemStatus();
      this.peekActive = !!status?.peekActive;
    } catch {
      /* ignore */
    }
  }

  async endSystemPeek(): Promise<void> {
    try {
      await apiEndSystemPeek();
      this.peekActive = false;
    } catch {
      /* ignore */
    }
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
    this.paintPresets = readPaintPresets();
    const legacyZones = readCustomZones();
    this.hiddenBuiltinZones = readHiddenBuiltinZones();
    this.globalBindings = readGlobalBindings();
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
      const hadServerGroups = Array.isArray(b.global?.keyGroups) && b.global.keyGroups.length > 0;
      this.applyBootstrapResponse(b, true);
      const migrated = !hadServerGroups && legacyZones.length > 0 && this.migrateLegacyCustomZones(legacyZones);
      this.ready = true;
      this.suppressSave = true;
      this.startTracking();
      if (migrated) this.scheduleSave();
      this.connectSocket();
      void this.refreshHotkeys();
      void this.refreshVersion();
      void this.refreshSignals();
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

  private connectSocket(): void {
    this.closeSocket?.();
    let connectedOnce = false;
    this.closeSocket = createSocket({
      frame: (devIdx, epoch, f) => { setFrame(devIdx, epoch, f); },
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
      deviceKey: typeof ev.deviceKey === 'string' ? ev.deviceKey : null,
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
      deviceKey: null,
    };
  }

  private handleSocketEvent(payload: Uint8Array): void {
    let msg: {
      type?: string; reason?: string; level?: string; message?: string; topologyEpoch?: number;
      deviceKey?: string; attached?: boolean; faulted?: boolean; color?: string; effect?: string | null;
    } & Partial<CalibrationEvent>;
    try {
      msg = JSON.parse(new TextDecoder().decode(payload));
    } catch {
      return;
    }
    if (!msg || typeof msg !== 'object') return;
    if (msg.type === 'state-dirty') {
      void this.pullState();
    } else if (msg.type === 'devices-changed') {
      if (typeof msg.topologyEpoch === 'number' && msg.topologyEpoch !== this.topologyEpoch) {
        this.topologyEpoch = msg.topologyEpoch;
        setExpectedEpoch(msg.topologyEpoch, true);
      }
      void this.pullState();
    } else if (msg.type === 'device-state') {
      if (typeof msg.deviceKey === 'string') {
        const d = this.devices.find((x) => x.deviceKey === msg.deviceKey);
        if (d) {
          d.attached = !!msg.attached;
          d.faulted = !!msg.faulted;
        }
      }
      if (msg.reason === 'recovered' || msg.reason === 'attached' || msg.reason === 'detached') void this.pullState();
    } else if (msg.type === 'native-color') {
      if (typeof msg.deviceKey === 'string' && typeof msg.color === 'string') {
        const d = this.devices.find((x) => x.deviceKey === msg.deviceKey);
        if (d) {
          d.nativeColor = msg.color;
          d.nativeEffect = typeof msg.effect === 'string' ? msg.effect : null;
        }
      }
    } else if (msg.type === 'hw-event' && typeof msg.message === 'string' && msg.message) {
      this.toast(msg.message);
    } else if (msg.type === 'shutdown') {
      this.closeSocket?.();
      this.closeSocket = null;
      this.online = false;
      window.close();
      setTimeout(() => { this.toast(this.t('appExited')); }, 300);
    } else if (msg.type === 'cal_event' && typeof msg.phase === 'string') {
      const key = typeof msg.deviceKey === 'string' ? msg.deviceKey : null;
      if (!key || !this.activeDeviceKey || key === this.activeDeviceKey) this.applyCalibrationEvent(msg as CalibrationEvent);
    }
  }

  /** 主动拉取一次最新状态（例如进入设置页刷新未适配设备列表）。 */
  async refreshState(): Promise<void> {
    await this.pullState();
  }

  private hasUnsavedWork(): boolean {
    return this.saveTimer !== undefined || this.pendingGlobalJson !== '' || this.pendingDeviceJsons.size > 0 || this.saveInFlight;
  }

  private flushPendingRefresh(): void {
    if (!this.pendingRefresh || this.hasUnsavedWork()) return;
    this.pendingRefresh = false;
    void this.pullState();
  }

  private async pullState(): Promise<void> {
    if (!this.ready) return;
    // 本地还有未落盘的修改时暂不拉取，等保存链走完再刷新，避免服务端旧状态把刚改的值覆盖回去
    if (this.hasUnsavedWork()) {
      this.pendingRefresh = true;
      this.chain.then(() => this.flushPendingRefresh());
      return;
    }
    this.pendingRefresh = false;
    const seq = ++this.pullSeq;
    try {
      const b = await fetchBootstrap();
      if (seq !== this.pullSeq) return;
      this.applyBootstrapResponse(b, false);
    } catch {
      /* 网络抖动或旧服务端无该字段时忽略 */
    }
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
      else persistGlobalBindings(this.globalBindings);
      return null;
    } catch (e) {
      this.hotkeys = prev;
      this.globalBindings = prevBindings;
      const msg = e instanceof Error ? e.message : String(e);
      this.toast(msg);
      return msg;
    }
  }

  async switchFirmwarePreset(presetId: string, persist = false, options?: FirmwarePresetOptions): Promise<string | null> {
    try {
      await postFirmwarePreset(presetId, persist, this.activeDeviceKey || undefined, options);
      const a = this.active;
      if (a) a.fwDraftCustom = false;
      await this.pullState();
      return null;
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      this.toast(msg);
      return msg;
    }
  }

  async saveFirmwareFrame(persist = false): Promise<string | null> {
    const a = this.active;
    const keyColors = this.fwPaintActive && a
      ? a.layout.leds.map((led) => a.fwPaint[String(led.index)] || '#000000')
      : undefined;
    try {
      await postFirmwareSave(persist, this.activeDeviceKey || undefined, keyColors);
      const cur = this.active;
      if (cur) cur.fwDraftCustom = false;
      await this.pullState();
      return null;
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      this.toast(msg);
      return msg;
    }
  }

  async reconnectHardware(): Promise<string | null> {
    if (this.reconnecting) return null;
    this.reconnecting = true;
    try {
      await postHardwareReconnect(this.activeDeviceKey || undefined);
      await new Promise((resolve) => setTimeout(resolve, 600));
      await this.pullState();
      this.showToast(this.t('reconnected'));
      return null;
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      this.toast(msg);
      return msg;
    } finally {
      this.reconnecting = false;
    }
  }

  fwPaintActiveOf(d: DeviceUi | undefined): boolean {
    if (!d || d.capabilities.formFactor !== 'Keyboard' || this.lifecycle !== 'Active' || d.controlSource !== 'Firmware') return false;
    if (d.fwDraftCustom) return true;
    const preset = d.firmware?.presets?.find((p) => p.id === d.firmware?.activePreset);
    return !!preset?.isCustom;
  }
  get fwPaintActive(): boolean { return this.fwPaintActiveOf(this.active); }

  async switchLayout(layoutId: string): Promise<string | null> {
    try {
      const a = this.active;
      if (a) {
        a.fwPaint = {};
        a.fwDraftCustom = false;
      }
      await selectCalibrationLayout({ layoutId, deviceKey: this.activeDeviceKey || undefined });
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
      this.lifecycle, this.powerEnv, this.globalSpeedScale, this.useGlobalInput, this.openInAppWindow,
      this.preferredPort, this.idleTimeoutSeconds, this.idleFadeSeconds, this.wakeFadeSeconds, this.idleAction,
      this.idleEcoMaxFps, this.idleEcoBrightnessCap, this.idleEcoSpeedScale, this.screenBackendPref,
      this.logLevel, this.primaryDeviceKey, this.dcPolicy, this.dcMaxFps, this.dcBrightnessCap, this.dcSpeedScale,
      this.masterBrightness, this.syncCanvasAspect,
      this.screen.mode, this.screen.displayId, this.screen.windowHandle, this.screen.windowTitle,
      this.screen.roi?.x, this.screen.roi?.y, this.screen.roi?.w, this.screen.roi?.h,
    ];
    for (const g of this.keyGroups) {
      void [g.id, g.name];
      for (const keyId of g.keyIds) void keyId;
    }
    for (const d of this.devices) {
      void [d.alias, d.enabled, d.brightness, d.syncMode, d.controlSource, d.targetFps, d.idleOverride?.timeoutSeconds, d.idleOverride?.behavior, d.idleOverride?.idleFadeSeconds, d.idleOverride?.wakeFadeSeconds, d.idleOverride?.idleEcoMaxFps, d.idleOverride?.idleEcoBrightnessCap, d.idleOverride?.idleEcoSpeedScale, d.coordRect.x, d.coordRect.y, d.coordRect.w, d.coordRect.h, d.zIndex, d.selectedId];
    }
    const src = this.layerSource;
    if (!src) return;
    for (const l of src.layers) {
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
    this.pendingGlobalJson = JSON.stringify(this.serializeGlobal());
    this.pendingDeviceJsons.clear();
    for (const d of this.devices) this.pendingDeviceJsons.set(d.deviceKey, JSON.stringify(this.serializeDevice(d)));
    this.sync = 'pending';
    clearTimeout(this.saveTimer);
    this.saveTimer = setTimeout(() => this.flushSave(), 60);
  }

  private flushSave(): void {
    if (!this.ready) return;
    clearTimeout(this.saveTimer);
    this.saveTimer = undefined;
    const seq = ++this.saveSeq;
    const globalJson = this.pendingGlobalJson || JSON.stringify(this.serializeGlobal());
    const deviceSnapshots = new Map(this.pendingDeviceJsons);
    this.pendingGlobalJson = '';
    this.pendingDeviceJsons.clear();
    const sendGlobal = globalJson !== this.confirmedGlobalJson;
    const sendDevices = [...deviceSnapshots.entries()].filter(([k, j]) => j !== (this.confirmedDeviceJson.get(k) ?? ''));
    if (!sendGlobal && !sendDevices.length) {
      if (seq === this.saveSeq) {
        this.sync = 'ok';
        this.syncError = '';
      }
      this.flushPendingRefresh();
      return;
    }
    this.sync = 'saving';
    this.saveInFlight = true;
    this.chain = this.chain.then(async () => {
      try {
        if (sendGlobal) {
          await postGlobalState(JSON.parse(globalJson) as GlobalLightingState);
          // 已有更新序号在途时不回写确认快照，避免旧内容污染 confirmed 基线
          if (seq === this.saveSeq) this.confirmedGlobalJson = globalJson;
        }
        for (const [key, json] of sendDevices) {
          await postDeviceState(key, JSON.parse(json) as DeviceLightingState);
          if (seq === this.saveSeq) this.confirmedDeviceJson.set(key, json);
        }
        if (seq === this.saveSeq) {
          this.sync = 'ok';
          this.syncError = '';
        }
        this.flushPendingRefresh();
      } catch (e) {
        const msg = e instanceof Error ? e.message : String(e);
        if (seq === this.saveSeq) {
          this.sync = 'error';
          this.syncError = msg;
        }
        this.toast(this.t('saveFail') + msg);
      } finally {
        this.saveInFlight = false;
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

  setQuickMenuMode(mode: QuickMenuMode) {
    this.quickMenuMode = mode;
    if (mode === 'compact' || mode === 'detailed') {
      this.quickMenuItems = QUICK_MENU_ALL.filter((k) => QUICK_MENU_PRESETS[mode][k]);
    }
    this.persistQuickMenu();
  }

  toggleQuickMenuItem(id: QuickMenuItemId) {
    const visible = QUICK_MENU_ALL.filter((k) => this.showQuickItem(k));
    const next = visible.includes(id) ? visible.filter((k) => k !== id) : [...visible, id];
    this.quickMenuMode = 'custom';
    this.quickMenuItems = next;
    this.persistQuickMenu();
  }

  private persistQuickMenu(): void {
    try {
      localStorage.setItem('tlr.quickMenuMode', this.quickMenuMode);
      localStorage.setItem('tlr.quickMenuItems', JSON.stringify(this.quickMenuItems));
    } catch { /* ignore */ }
  }

  showQuickItem(id: QuickMenuItemId): boolean {
    if (this.quickMenuMode === 'compact' || this.quickMenuMode === 'detailed') return QUICK_MENU_PRESETS[this.quickMenuMode][id];
    return this.quickMenuItems.includes(id);
  }

  canPaint(): boolean {
    const a = this.active;
    if (!a) return false;
    if (this.fwPaintActive) return a.enabled && !this.isLinked(a) && a.capabilities.formFactor === 'Keyboard';
    return this.canEditActive && a.capabilities.formFactor === 'Keyboard' && !!a.capabilities.supportsMask
      && isCustomPaintLayer(this.selectedLayer);
  }

  canMask(): boolean {
    if (this.fwPaintActive) return false;
    const a = this.active;
    return this.canEditActive && !!a && !!a.capabilities.supportsMask && this.keys.length > 0
      && a.capabilities.formFactor === 'Keyboard' && !isSimplifiedCaps(a.capabilities);
  }

  normalizeBoardMode(): void {
    if (this.fwPaintActive) {
      this.paintSessionActive = false;
      this.paintSnapshot = null;
      if (this.boardMode !== 'trigger') this.boardMode = 'trigger';
      return;
    }
    if (!this.canPaint()) {
      this.paintSessionActive = false;
      this.paintSnapshot = null;
      if (this.boardMode === 'paint') this.boardMode = 'trigger';
    }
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
  private applyEffectToDevice(d: DeviceUi, fxId: string): boolean {
    const l = this.selectedLayerOf(d);
    if (!l) return false;
    const supported = d.capabilities.supportedEffects || [];
    if (this.isNativeEffectDevice(d)) {
      if (!supported.includes(fxId)) return false;
      l.fxId = fxId;
      if (!('color' in l.params)) l.params.color = '#ffffff';
      if (!('speed' in l.params)) l.params.speed = '0.5';
      l.mask = null;
      l.keyColors = {};
      return true;
    }
    const fx = this.effectOf(fxId);
    if (!fx || !supported.includes(fx.id)) return false;
    const cap = d.capabilities.primary;
    this.effectParamCache[l.fxId] = { ...l.params };
    l.fxId = fx.id;
    const cached = this.effectParamCache[fx.id];
    l.params = cached ? { ...cached } : defaultParamsForCap(fx, cap);
    for (const k of Object.keys(l.params)) l.params[k] = normalizeParamValue(fx, k, l.params[k], cap);
    l.mask = null;
    l.keyColors = {};
    return true;
  }

  applyEffectToSelected(fxId: string): void {
    const a = this.active;
    if (!a || !this.canEditActive || this.activeLinked) return;
    if (!this.applyEffectToDevice(a, fxId)) return;
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  /** 其他灯光行内直接改自己的图层，不切换 active。 */
  setDeviceEffect(key: string, fxId: string): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d || !d.enabled || this.isLinked(d)) return;
    if (!this.applyEffectToDevice(d, fxId)) return;
    this.paintVersion++;
    this.scheduleSave();
  }

  setDeviceLayerParam(key: string, paramKey: string, value: string): void {
    const d = this.devices.find((x) => x.deviceKey === key);
    if (!d || !d.enabled) return;
    const l = this.selectedLayerOf(d);
    if (!l) return;
    l.params[paramKey] = value;
    this.paintVersion++;
    this.scheduleSave();
  }

  addOverlayLayer(fxId: string): void {
    const a = this.active;
    const fx = this.effectOf(fxId);
    if (!fx || !this.isEffectSupported(fx) || !this.canEditActive || this.activeLinked || !a?.capabilities.supportsLayers) return;
    if (isSimplifiedCaps(a.capabilities)) return;
    const nl = makeLayer(fx.id, { blend: 'add', opacity: 75, params: defaultParamsForCap(fx, a.capabilities.primary) });
    this.layers.unshift(nl);
    this.selectedId = nl.id;
    this.normalizeBoardMode();
  }

  selectLayer(id: number): void {
    this.selectedId = id;
    this.normalizeBoardMode();
  }

  toggleLayer(id: number): void {
    if (this.activeLinked) return;
    const l = this.layers.find((x) => x.id === id);
    if (l) l.enabled = !l.enabled;
  }

  moveLayer(id: number, dir: -1 | 1): void {
    if (this.activeLinked) return;
    const list = this.layers;
    const idx = list.findIndex((x) => x.id === id);
    const target = idx + dir;
    if (idx < 0 || target < 0 || target >= list.length) return;
    [list[idx], list[target]] = [list[target], list[idx]];
  }

  removeLayer(id: number): void {
    if (this.activeLinked) return;
    if (this.layers.length <= 1) {
      this.toast(this.t('lastLayer'));
      return;
    }
    const list = this.layers;
    const idx = list.findIndex((x) => x.id === id);
    if (idx < 0) return;
    list.splice(idx, 1);
    if (this.selectedId === id) this.selectedId = list[list.length - 1].id;
    this.normalizeBoardMode();
  }

  resetLayer(layer: LayerState): void {
    if (this.activeLinked) return;
    const fx = this.effectOf(layer.fxId);
    layer.params = defaultParamsForCap(fx, this.active?.capabilities.primary);
    this.effectParamCache[layer.fxId] = { ...layer.params };
    layer.mask = null;
    layer.keyColors = {};
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  /* ---------- masks ---------- */
  applyMaskOp(op: 'all' | 'clear' | 'invert'): void {
    const l = this.selectedLayer;
    if (!l || !this.canMask()) return;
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
    if (!l || !this.canMask()) return;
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

  setMaskIndices(indices: Iterable<number>): void {
    const l = this.selectedLayer;
    if (!l || !this.canMask()) return;
    const total = this.keys.length;
    const next = new Set<number>();
    for (const idx of indices) next.add(idx);
    l.mask = total > 0 && next.size >= total ? null : next;
    this.paintVersion++;
  }

  /* ---------- paint ---------- */
  paintKey(idx: number, erase: boolean): void {
    if (this.fwPaintActive) {
      const a = this.active;
      if (!a || !this.canPaint()) return;
      const fwKey = String(idx);
      if (erase) delete a.fwPaint[fwKey];
      else a.fwPaint[fwKey] = this.brush;
      this.paintVersion++;
      return;
    }
    const l = this.selectedLayer;
    if (!l || !this.canPaint()) return;
    const key = String(idx);
    if (erase) {
      if (key in l.keyColors) delete l.keyColors[key];
    } else {
      l.keyColors[key] = this.brush;
    }
    this.paintVersion++;
  }

  clearPaint(): void {
    if (this.fwPaintActive) {
      const a = this.active;
      if (!a || !this.canPaint()) return;
      a.fwPaint = {};
      this.paintVersion++;
      return;
    }
    const l = this.selectedLayer;
    if (!l || !this.canPaint()) return;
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

  private ensureCustomPaintLayer(): LayerState | null {
    if (this.fwPaintActive) return null;
    const l = this.selectedLayer;
    if (l && isCustomPaintLayer(l)) return l;
    const a = this.active;
    if (!this.canEditActive || this.activeLinked || !a || a.capabilities.formFactor !== 'Keyboard' || !a.capabilities.supportsMask) return null;
    const nl = makeLayer(CUSTOM_PAINT_ID, { params: {}, keyColors: {} });
    if (this.layers.length > 1 || isCustomPaintLayer(this.layers[0])) this.layers.unshift(nl);
    else this.layers = [nl];
    this.selectedId = nl.id;
    this.paintVersion++;
    return nl;
  }

  createCustomPaintLayer(): void {
    if (!this.ensureCustomPaintLayer()) return;
    this.normalizeBoardMode();
    this.startPaintSession();
  }

  /* ---------- paint presets (local frontend storage) ---------- */
  private uniquePaintPresetName(base: string): string {
    const taken = new Set(this.paintPresets.map((p) => p.name));
    if (!taken.has(base)) return base;
    for (let n = 2; ; n++) {
      const candidate = `${base} (${n})`;
      if (!taken.has(candidate)) return candidate;
    }
  }

  saveCurrentPaintPreset(name: string): PaintPreset | null {
    const l = this.selectedLayer;
    if (!l || !isCustomPaintLayer(l) || !this.canPaint()) return null;
    const clean = this.uniquePaintPresetName(name.trim() || `${this.t('paintPresetDefaultPrefix')}${this.paintPresets.length + 1}`);
    const p: PaintPreset = {
      id: 'pp-' + Date.now().toString(36) + Math.random().toString(36).slice(2, 5),
      name: clean,
      keyColors: { ...l.keyColors },
    };
    this.paintPresets.push(p);
    persistPaintPresets(this.paintPresets);
    return p;
  }

  applyPaintPreset(p: PaintPreset): void {
    const l = this.ensureCustomPaintLayer();
    if (!l) return;
    l.keyColors = { ...p.keyColors };
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  overlayPaintPreset(p: PaintPreset): void {
    const l = this.ensureCustomPaintLayer();
    if (!l) return;
    Object.assign(l.keyColors, p.keyColors);
    this.paintVersion++;
    this.normalizeBoardMode();
  }

  deletePaintPreset(id: string): void {
    const i = this.paintPresets.findIndex((p) => p.id === id);
    if (i < 0) return;
    this.paintPresets.splice(i, 1);
    persistPaintPresets(this.paintPresets);
  }

  private parsePaintKeyColors(raw: unknown): Record<string, string> | null {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return null;
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(raw)) {
      if (Number.isFinite(Number(k)) && typeof v === 'string') out[k] = v;
    }
    return out;
  }

  importPaintPresetJson(text: string): boolean {
    let data: Record<string, unknown>;
    try {
      const parsed = JSON.parse(text);
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return false;
      data = parsed as Record<string, unknown>;
    } catch {
      return false;
    }
    if (data.format === 'toplaprgb') return this.importJson(text);
    const keyColors = this.parsePaintKeyColors(data.keyColors);
    if (!keyColors) return false;
    const name = typeof data.name === 'string' && data.name.trim() ? data.name.trim() : undefined;
    if (name) {
      const p: PaintPreset = {
        id: 'pp-' + Date.now().toString(36) + Math.random().toString(36).slice(2, 5),
        name: this.uniquePaintPresetName(name),
        keyColors,
      };
      this.paintPresets.push(p);
      persistPaintPresets(this.paintPresets);
    }
    this.applyPaintPreset({ id: '', name: name || '', keyColors });
    return true;
  }

  /* ---------- key groups (global persisted) ---------- */
  private resolveKeyIdsToIndices(keyIds: string[]): number[] {
    const byId = new Map<string, number>();
    for (const k of this.keys) {
      if (!k.id) continue;
      const low = k.id.toLowerCase();
      if (!byId.has(low)) byId.set(low, k.idx);
    }
    const out: number[] = [];
    const seen = new Set<number>();
    for (const raw of keyIds) {
      const idx = byId.get(String(raw).trim().toLowerCase());
      if (idx === undefined || seen.has(idx)) continue;
      seen.add(idx);
      out.push(idx);
    }
    out.sort((a, b) => a - b);
    return out;
  }

  get resolvedKeyGroups(): ResolvedKeyGroup[] {
    const list: ResolvedKeyGroup[] = [];
    const zones = this.layout?.zones ?? [];
    for (const z of zones) {
      const canonical = BUILTIN_ZONE_IDS[z.id];
      if (!canonical) continue;
      const members = this.keys.filter((k) => k.zone === z.id && !!k.id);
      if (!members.length) continue;
      list.push({
        id: canonical,
        name: this.tt(canonical),
        keyIds: members.map((k) => k.id),
        indices: members.map((k) => k.idx),
        builtIn: true,
        zone: z.id,
      });
    }
    for (const g of this.keyGroups) {
      list.push({
        id: g.id,
        name: g.name,
        keyIds: [...g.keyIds],
        indices: this.resolveKeyIdsToIndices(g.keyIds),
        builtIn: false,
        zone: null,
      });
    }
    return list;
  }

  findKeyGroup(id: string): ResolvedKeyGroup | undefined {
    return this.resolvedKeyGroups.find((g) => g.id === id);
  }

  private keyGroupNameTaken(name: string, ignoreId?: string): boolean {
    const low = name.trim().toLowerCase();
    if (!low) return false;
    return this.keyGroups.some((g) => g.id !== ignoreId && g.name.trim().toLowerCase() === low);
  }

  private uniqueGroupName(base: string): string {
    if (!this.keyGroupNameTaken(base)) return base;
    for (let n = 2; ; n++) {
      const candidate = `${base} (${n})`;
      if (!this.keyGroupNameTaken(candidate)) return candidate;
    }
  }

  private newKeyGroupId(): string {
    for (;;) {
      const id = 'kg-' + Date.now().toString(36) + Math.random().toString(36).slice(2, 5);
      if (!this.keyGroups.some((g) => g.id === id)) return id;
    }
  }

  private selectionKeyIds(): string[] {
    const l = this.selectedLayer;
    if (!l) return [];
    const indices = l.mask === null ? this.keys.map((k) => k.idx) : [...l.mask];
    const byIdx = new Map<number, string>();
    for (const k of this.keys) if (k.id) byIdx.set(k.idx, k.id);
    const out: string[] = [];
    const seen = new Set<string>();
    for (const idx of indices.sort((a, b) => a - b)) {
      const id = byIdx.get(idx);
      if (!id) continue;
      const low = id.toLowerCase();
      if (seen.has(low)) continue;
      seen.add(low);
      out.push(id);
    }
    return out;
  }

  private applyKeyGroupsWire(list: unknown): void {
    if (!Array.isArray(list)) return;
    const out: KeyGroup[] = [];
    for (const item of list) {
      if (!item || typeof item !== 'object') continue;
      const g = item as Partial<KeyGroup>;
      if (typeof g.id !== 'string' || !g.id.trim() || typeof g.name !== 'string' || !g.name.trim() || !Array.isArray(g.keyIds)) continue;
      const keyIds: string[] = [];
      const seen = new Set<string>();
      for (const raw of g.keyIds) {
        if (typeof raw !== 'string') continue;
        const id = raw.trim();
        if (!id || seen.has(id.toLowerCase())) continue;
        seen.add(id.toLowerCase());
        keyIds.push(id);
      }
      if (!keyIds.length) continue;
      out.push({ id: g.id.trim(), name: g.name.trim(), keyIds });
    }
    this.keyGroups = out;
  }

  private migrateLegacyCustomZones(zones: CustomZone[]): boolean {
    const dev = this.devices.find((d) => d.deviceKey === this.primaryDeviceKey && d.capabilities.formFactor === 'Keyboard')
      ?? this.keyboards[0] ?? this.active;
    const byIndex = new Map<number, string>();
    for (const led of dev?.layout?.leds ?? []) if (led.id) byIndex.set(led.index, led.id);
    let added = false;
    for (const z of zones) {
      const name = z.name.trim();
      if (!name || !z.keys.length || this.keyGroups.length >= KEY_GROUP_MAX) continue;
      const keyIds: string[] = [];
      const seen = new Set<string>();
      for (const idx of z.keys) {
        const id = byIndex.get(idx);
        if (!id) continue;
        const low = id.toLowerCase();
        if (seen.has(low)) continue;
        seen.add(low);
        keyIds.push(id);
      }
      if (!keyIds.length) continue;
      const rawId = z.id.trim();
      const id = rawId && /^[A-Za-z0-9_-]{1,64}$/.test(rawId) && !BUILTIN_GROUP_IDS.has(rawId.toLowerCase())
        && !this.keyGroups.some((g) => g.id.toLowerCase() === rawId.toLowerCase())
        ? rawId : this.newKeyGroupId();
      this.keyGroups.push({ id, name: this.uniqueGroupName(name), keyIds });
      added = true;
    }
    clearStoredCustomZones();
    return added;
  }

  hideBuiltinZonePreset(zone: number): void {
    if (this.hiddenBuiltinZones.includes(zone)) return;
    this.hiddenBuiltinZones.push(zone);
    persistHiddenBuiltinZones(this.hiddenBuiltinZones);
  }

  restoreBuiltinZonePresets(): void {
    if (!this.hiddenBuiltinZones.length) return;
    this.hiddenBuiltinZones = [];
    persistHiddenBuiltinZones(this.hiddenBuiltinZones);
  }

  saveSelectionAsKeyGroup(name: string): KeyGroup | null {
    const keyIds = this.selectionKeyIds();
    if (!keyIds.length) {
      this.toast(this.t('kgEmpty'));
      return null;
    }
    if (this.keyGroups.length >= KEY_GROUP_MAX) {
      this.toast(this.t('kgLimitReached'));
      return null;
    }
    const clean = name.trim() || `${this.t('kgDefaultPrefix')}${this.keyGroups.length + 1}`;
    if (this.keyGroupNameTaken(clean)) {
      this.toast(this.t('kgNameExists'));
      return null;
    }
    const group: KeyGroup = { id: this.newKeyGroupId(), name: clean, keyIds };
    this.keyGroups.push(group);
    this.scheduleSave();
    return group;
  }

  renameKeyGroup(id: string, name: string): boolean {
    const group = this.keyGroups.find((g) => g.id === id);
    if (!group) return false;
    const clean = name.trim();
    if (!clean) {
      this.toast(this.t('kgNameEmpty'));
      return false;
    }
    if (clean === group.name) return true;
    if (this.keyGroupNameTaken(clean, id)) {
      this.toast(this.t('kgNameExists'));
      return false;
    }
    group.name = clean;
    this.scheduleSave();
    return true;
  }

  updateKeyGroupFromSelection(id: string): boolean {
    const group = this.keyGroups.find((g) => g.id === id);
    if (!group) return false;
    const keyIds = this.selectionKeyIds();
    if (!keyIds.length) {
      this.toast(this.t('kgEmpty'));
      return false;
    }
    group.keyIds = keyIds;
    this.scheduleSave();
    return true;
  }

  deleteKeyGroup(id: string): void {
    const idx = this.keyGroups.findIndex((g) => g.id === id);
    if (idx < 0) return;
    this.keyGroups.splice(idx, 1);
    this.scheduleSave();
  }

  toggleKeyGroupMask(groupId: string): void {
    const group = this.findKeyGroup(groupId);
    const l = this.selectedLayer;
    if (!group || !l || !this.canMask() || !group.indices.length) return;
    const total = this.keys.length;
    const current = l.mask === null ? new Set(this.keys.map((k) => k.idx)) : new Set(l.mask);
    const all = group.indices.every((idx) => current.has(idx));
    for (const idx of group.indices) {
      if (all) current.delete(idx);
      else current.add(idx);
    }
    l.mask = total > 0 && current.size >= total ? null : current;
    this.paintVersion++;
  }

  fillKeyGroup(id: string): void {
    const group = this.findKeyGroup(id);
    if (!group || !group.indices.length) return;
    if (this.fwPaintActive) {
      const a = this.active;
      if (!a || !this.canPaint()) return;
      for (const k of group.indices) a.fwPaint[String(k)] = this.brush;
      this.paintVersion++;
      return;
    }
    const l = this.selectedLayer;
    if (!l || !this.canPaint()) return;
    for (const k of group.indices) l.keyColors[String(k)] = this.brush;
    this.paintVersion++;
  }

  /* ---------- application-level global hotkeys ---------- */
  setGlobalBinding(index: number, next: Partial<GlobalHotkeyBinding>): string | null {
    const cur = this.globalBindings[index];
    if (!cur) return null;
    const combo = (next.combo ?? cur.combo).trim();
    const action = next.action ?? cur.action;
    if (combo && this.globalBindings.some((b, i) => i !== index && b.combo.toLowerCase() === combo.toLowerCase())) {
      return `${this.t('shortcutConflictPrefix')}${combo}`;
    }
    this.globalBindings[index] = { combo, action };
    persistGlobalBindings(this.globalBindings);
    void this.saveHotkeys(this.hotkeys);
    return null;
  }

  resetGlobalBindings(): void {
    this.globalBindings = DEFAULT_GLOBAL_BINDINGS.map((b) => ({ ...b }));
    persistGlobalBindings(this.globalBindings);
    void this.saveHotkeys(this.hotkeys);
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
    persistGlobalBindings(this.globalBindings);
  }

  diagSnapshot(): string {
    return JSON.stringify({
      app: 'TopLapRGB',
      appVersion: this.appVersion || null,
      timestamp: new Date().toISOString(),
      topologyEpoch: this.topologyEpoch,
      activeDeviceKey: this.activeDeviceKey || null,
      powerEnv: this.powerEnv,
      lifecycle: this.lifecycle,
      controlSource: this.active?.controlSource ?? null,
      hardwareAttached: this.hardwareAttached,
      hardwareFaulted: this.hardwareFaulted,
      leaseWarning: this.leaseWarning || null,
      targetFps: this.targetFps,
      effectiveFps: this.effectiveFps,
      idleFadeSeconds: this.idleFadeSeconds,
      wakeFadeSeconds: this.wakeFadeSeconds,
      useGlobalInput: this.useGlobalInput,
      server: {
        preferredPort: this.serverInfo.preferredPort,
        actualPort: this.serverInfo.actualPort,
        portFallback: this.serverInfo.portFallback,
      },
      capabilities: this.capabilities,
      devices: this.devices.map((d) => ({
        devIdx: d.devIdx,
        key: d.deviceKey,
        driverId: d.driverId,
        attached: d.attached,
        faulted: d.faulted,
        leaseWarning: d.leaseWarning || null,
        primary: d.capabilities.primary,
        zoneCount: d.capabilities.zoneCount,
        formFactor: d.capabilities.formFactor,
        isBuiltIn: d.capabilities.isBuiltIn,
        alias: d.alias,
        enabled: d.enabled,
        syncMode: d.syncMode,
        zIndex: d.zIndex,
        controlSource: d.controlSource,
        targetFps: d.targetFps,
        supportsCalibration: d.capabilities.supportsCalibration,
        supportsFirmwareRead: d.capabilities.supportsFirmwareRead,
        supportsFirmwarePersist: d.capabilities.supportsFirmwarePersist,
        layoutId: d.layout.id,
        keyCount: d.keys.length,
        brightness: Math.round(d.brightness * 100),
        layers: d.layers.map((l) => ({ fxId: l.fxId, enabled: l.enabled })),
        firmwareSupported: !!d.firmware?.supported,
        firmwarePreset: d.firmware?.activePreset ?? null,
      })),
      online: this.online,
    }, null, 2);
  }

  fillZone(zone: 'main' | 'func' | 'nav' | 'all' | number): void {
    const zoneId = zone === 'main' ? 0 : zone === 'func' ? 1 : zone === 'nav' ? 2 : zone;
    if (this.fwPaintActive) {
      const a = this.active;
      if (!a || !this.canPaint()) return;
      for (const k of this.keys) {
        if (zone === 'all' || k.zone === zoneId) a.fwPaint[String(k.idx)] = this.brush;
      }
      this.paintVersion++;
      return;
    }
    const l = this.selectedLayer;
    if (!l || !this.canPaint()) return;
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
      effect: target?.id || 'static-solid',
      visible: true,
      blend: 'Normal',
      opacity: 1,
      lumaKey: false,
      params: defaultParamsForCap(target, this.active?.capabilities.primary),
      mask: null,
      keyColors: {},
    };
    this._masterBrightness = 100;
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
      idleFadeSeconds: 2,
      wakeFadeSeconds: 2,
      idleAction: 'eco',
      idleEcoMaxFps: 8,
      idleEcoBrightnessCap: 0.3,
      idleEcoSpeedScale: 0.8,
      dcPolicy: 'PowerSave',
      dcMaxFps: 8,
      dcBrightnessCap: 0.3,
      dcSpeedScale: 0.8,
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
    const cap = this.active?.capabilities.primary;
    const params = defaultParamsForCap(fx, cap);
    if (fx.id === seed.effect && seed.params) {
      for (const k in seed.params) {
        if (k in params) params[k] = normalizeParamValue(fx, k, seed.params[k], cap);
      }
    }
    if (isSimplifiedCaps(this.active?.capabilities)) {
      return makeLayer(fx.id, { params, blend: seed.blend || 'normal', opacity: seed.opacity ?? 100, lumaKey: !!seed.lumaKey });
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
    if (this.activeLinked) return;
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
    persistCustomPresets(this.customPresets);
  }

  deleteCustomPreset(id: string): void {
    const i = this.customPresets.findIndex((p) => p.id === id);
    if (i < 0) return;
    this.customPresets.splice(i, 1);
    persistCustomPresets(this.customPresets);
  }

  /* ---------- effect packs ---------- */
  private computePackUses(layers: { effect?: string | null }[]): string[] {
    const found = new Set<string>();
    for (const l of layers) {
      const id = (l.effect || '').trim();
      if (id === 'screen-ambient') found.add('screen');
      else if (id === 'audio-viz') found.add('audio');
      else if (PACK_REACTIVE_EFFECTS.has(id)) found.add('reactive');
    }
    return PACK_USES_ORDER.filter((u) => found.has(u));
  }

  exportEffectPack(name?: string): string {
    const dev = this.layerSource ?? this.active;
    const layers: WireLayerState[] = dev ? [...dev.layers].reverse().map((l) => this.toWireLayer(l, dev)) : [];
    const usedGroupIds = new Set<string>();
    for (const l of layers) {
      const raw = l.params?.groupColors;
      if (!raw) continue;
      for (const token of raw.split(/[;,]/)) {
        const eq = token.indexOf('=');
        if (eq > 0) usedGroupIds.add(token.slice(0, eq).trim().toLowerCase());
      }
    }
    const keyGroups = this.keyGroups
      .filter((g) => usedGroupIds.has(g.id.toLowerCase()))
      .map((g) => ({ id: g.id, name: g.name, keyIds: [...g.keyIds] }));
    const pack: EffectPack = {
      format: 'toplaprgb-effect-pack',
      schemaVersion: 1,
      meta: { name: (name || '').trim() || this.t('packDefaultName') },
      uses: this.computePackUses(layers),
      ...(keyGroups.length ? { keyGroups } : {}),
      layers,
    };
    return JSON.stringify(pack, null, 2);
  }

  private remapGroupColors(raw: string, idMap: Record<string, string>): string {
    const parts: string[] = [];
    for (const token of raw.split(';')) {
      const eq = token.indexOf('=');
      if (eq <= 0) continue;
      const oldId = token.slice(0, eq).trim();
      const color = token.slice(eq + 1).trim();
      if (!oldId || !color) continue;
      parts.push(`${idMap[oldId] || idMap[oldId.toLowerCase()] || oldId}=${color}`);
    }
    return parts.join(';');
  }

  private packToPresetLayers(layers: WireLayerState[] | null | undefined, idMap?: Record<string, string>): CustomPreset['layers'] {
    const out: CustomPreset['layers'] = [];
    if (!Array.isArray(layers)) return out;
    for (const w of layers) {
      if (!w || typeof w.effect !== 'string') continue;
      const fx = this.effectOf(w.effect);
      if (!fx) continue;
      const params: Record<string, string> = {};
      for (const [k, v] of Object.entries(w.params || {})) {
        if (typeof v === 'string') params[k] = v;
      }
      if (idMap && params.groupColors) params.groupColors = this.remapGroupColors(params.groupColors, idMap);
      out.push({
        fxId: fx.id,
        enabled: w.visible !== false,
        blend: BLEND_FROM_WIRE[w.blend] || 'normal',
        opacity: clamp(Math.round((typeof w.opacity === 'number' && Number.isFinite(w.opacity) ? w.opacity : 1) * 100), 0, 100),
        lumaKey: !!w.lumaKey,
        params,
        mask: Array.isArray(w.mask) ? [...w.mask].sort((a, b) => a - b) : null,
        keyColors: w.keyColors && typeof w.keyColors === 'object' ? { ...w.keyColors } : {},
      });
    }
    return out;
  }

  /** 同名同键视为已存在；同名不同键另存新组，不覆盖已有键组。 */
  private mergePackKeyGroups(groups: KeyGroup[] | null | undefined): Record<string, string> {
    const idMap: Record<string, string> = {};
    if (!Array.isArray(groups) || !groups.length) return idMap;
    for (const g of groups) {
      if (!g || typeof g.id !== 'string' || typeof g.name !== 'string' || !Array.isArray(g.keyIds)) continue;
      const name = g.name.trim();
      const keyIds = g.keyIds.map((k) => String(k).trim()).filter(Boolean);
      if (!name || !keyIds.length) continue;
      const srcId = g.id.trim();
      if (!srcId) continue;
      const existing = this.keyGroups.find((x) => x.name.trim().toLowerCase() === name.toLowerCase());
      if (existing) {
        const sameKeys = existing.keyIds.length === keyIds.length
          && existing.keyIds.every((k, i) => k.toLowerCase() === keyIds[i].toLowerCase());
        if (sameKeys) {
          idMap[srcId] = existing.id;
          idMap[srcId.toLowerCase()] = existing.id;
          continue;
        }
        if (this.keyGroups.length >= KEY_GROUP_MAX) continue;
        const id = this.newKeyGroupId();
        this.keyGroups.push({ id, name: this.uniqueGroupName(name), keyIds });
        idMap[srcId] = id;
        idMap[srcId.toLowerCase()] = id;
        continue;
      }
      if (this.keyGroups.length >= KEY_GROUP_MAX) continue;
      const collision = this.keyGroups.some((x) => x.id.toLowerCase() === srcId.toLowerCase());
      const id = collision ? this.newKeyGroupId() : srcId;
      this.keyGroups.push({ id, name, keyIds });
      idMap[srcId] = id;
      idMap[srcId.toLowerCase()] = id;
    }
    return idMap;
  }

  applyEffectPack(pack: EffectPack): boolean {
    const a = this.active;
    if (!a || !this.canEditActive || this.activeLinked || !a.capabilities.supportsLayers) return false;
    if (!this.effects.some((e) => this.isEffectSupported(e))) return false;
    const idMap = this.mergePackKeyGroups(pack.keyGroups);
    const seeds: PresetSeed[] = this.packToPresetLayers(pack.layers, idMap).map((l) => ({
      effect: l.fxId,
      params: l.params,
      blend: l.blend,
      opacity: l.opacity,
      lumaKey: l.lumaKey,
      mask: l.mask,
      keyColors: l.keyColors,
    }));
    const layers = seeds.map((s) => this.materializeSeed(s)).filter((x): x is LayerState => !!x);
    if (!layers.length) return false;
    this.layers = layers.reverse();
    this.selectedId = this.layers[this.layers.length - 1].id;
    this.paintVersion++;
    this.normalizeBoardMode();
    this.scheduleSave();
    return true;
  }

  saveEffectPackAsPreset(pack: EffectPack): boolean {
    const idMap = this.mergePackKeyGroups(pack.keyGroups);
    const layers = this.packToPresetLayers(pack.layers, idMap);
    if (!layers.length) return false;
    const name = this.uniquePresetName((pack.meta?.name || '').trim() || this.t('presetName'));
    this.customPresets.push({ id: 'p' + Date.now().toString(36) + Math.random().toString(36).slice(2, 6), name, layers });
    persistCustomPresets(this.customPresets);
    this.scheduleSave();
    return true;
  }

}

export const store = new AppStore();
