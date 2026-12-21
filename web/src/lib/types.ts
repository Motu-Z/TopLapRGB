export type ViewId = 'home' | 'console' | 'settings' | 'about';
export type Lang = 'zh' | 'en';
export type ThemePref = 'auto' | 'light' | 'dark';
export type BoardMode = 'trigger' | 'paint' | 'mask';

export type HardwareCap = 'perkey' | '4zone' | '1zone';
export type PowerSource = 'ac' | 'dc';
export type UIRunMode = 'software' | 'firmware' | 'idle';
export type BatteryMode = 'normal' | 'powersave' | 'off';
export type BlendMode = 'normal' | 'add' | 'screen' | 'multiply';

/* Wire types (exact JSON shape of /api/state). */

export type HwCap = 'PerKey' | 'FourZone' | 'OneZone';
export type RunMode = 'ActiveSoftware' | 'FirmwareNative' | 'Idle';
export type PowerEnv = 'AC' | 'DC' | 'None';
export type DcPolicy = 'Normal' | 'PowerSave' | 'Off';

export interface Led {
  index: number;
  id: string;
  label: string;
  x: number;
  y: number;
  width: number;
  height: number;
  zone: number;
}

export interface Zone {
  id: number;
  name: string;
}

export interface Layout {
  id: string;
  name: string;
  width: number;
  height: number;
  zones: Zone[];
  leds: Led[];
}

export interface ParamVisibleWhen {
  key: string;
  values: string[];
}

export interface ParamDef {
  key: string;
  label: string;
  kind: 'color' | 'slider' | 'enum' | 'bool' | 'palette';
  group: string;
  default: string;
  min?: number;
  max?: number;
  step?: number;
  options?: string[] | null;
  visibleWhen?: ParamVisibleWhen | null;
}

export interface EffectDef {
  id: string;
  name: string;
  minCap: string;
  schema: ParamDef[];
}

export interface FirmwarePreset {
  id: string;
  name: string;
  isCustom: boolean;
}

export interface FirmwareState {
  supported: boolean;
  canRead: boolean;
  canWritePersist: boolean;
  activePreset: string | null;
  presets: FirmwarePreset[];
}

export interface Capabilities {
  audioAvailable: boolean;
  screenAvailable: boolean;
  telemetryAvailable: boolean;
  firmwareRead: boolean;
  firmwarePersist: boolean;
}

export type HotkeyAction = 'brightnessDown' | 'brightnessUp';

export interface HotkeyBinding {
  code: number;
  action: HotkeyAction;
}

export interface HotkeyConfig {
  enabled: boolean;
  brightnessStepPercent: number;
  bindings: HotkeyBinding[];
}

export interface WireLayerState {
  id: string;
  effect: string;
  visible: boolean;
  blend: string;
  opacity: number;
  lumaKey: boolean;
  params?: Record<string, string> | null;
  mask?: number[] | null;
  keyColors?: Record<string, string> | null;
}

export interface LightingState {
  hwCap: HwCap;
  runMode: RunMode;
  powerEnv: PowerEnv;
  brightness: number;
  targetFps: number;
  globalSpeedScale: number;
  useGlobalInput: boolean;
  idleTimeoutSeconds: number;
  dcPolicy: DcPolicy;
  dcMaxFps: number;
  dcBrightnessCap: number;
  dcSpeedScale: number;
  openInAppWindow?: boolean;
  preferredPort?: number;
  lastUsedPort?: number;
  layers: WireLayerState[];
}

export interface DeviceInfo {
  attached: boolean;
  driverId: string;
  key: string;
  layoutId: string;
  layoutName: string;
}

export interface ServerInfo {
  preferredPort: number;
  actualPort: number;
  portFallback: boolean;
}

export interface Bootstrap {
  layout: Layout;
  effects: EffectDef[];
  firmware: FirmwareState;
  state: LightingState;
  hardwareAttached?: boolean;
  hardwareFaulted?: boolean;
  leaseWarning?: string;
  capabilities?: Capabilities;
  device?: DeviceInfo;
  server?: ServerInfo;
}

/* UI layer model (numeric id, normalized blend names, Set mask). */

export interface LayerState {
  id: number;
  bid: string;
  fxId: string;
  enabled: boolean;
  blend: BlendMode;
  opacity: number;
  lumaKey: boolean;
  params: Record<string, string>;
  mask: Set<number> | null;
  keyColors: Record<string, string>;
}

export interface GlobalState {
  outputMode: UIRunMode;
  fps: number;
  fpsCustom: boolean;
  speed: number;
  keyHook: boolean;
  idle: number;
  idleCustom: boolean;
  idleCustomSec: number;
  batMode: BatteryMode;
  batFps: number;
  batBri: number;
  batSpeed: number;
}

export interface DetectedInfo {
  cap: HardwareCap;
  power: PowerSource;
  hasBattery: boolean;
}

export interface KeyGeom {
  idx: number;
  label: string;
  zone: number;
  nx: number;
  ny: number;
  x: number;
  y: number;
  w: number;
  h: number;
  cx: number;
  cy: number;
  down: number;
  heat: number;
  sparkPhase: number;
}
