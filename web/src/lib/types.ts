export type RunMode = 'ActiveSoftware' | 'FirmwareNative' | 'Idle';
export type HwCap = 'PerKey' | 'FourZone' | 'OneZone';
export type PowerEnv = 'AC' | 'DC' | 'None';
export type DcPolicy = 'Normal' | 'PowerSave' | 'Off';
export type BlendMode = 'Normal' | 'Add' | 'Screen' | 'Multiply';
export type ParamKind = 'color' | 'slider' | 'enum' | 'bool' | 'palette';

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

export interface VisibleWhen {
  key: string;
  values: string[];
}

export interface ParamDef {
  key: string;
  label: string;
  kind: ParamKind;
  group: string;
  default: string;
  min?: number;
  max?: number;
  step?: number;
  options?: string[];
  visibleWhen?: VisibleWhen;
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
}

export interface FirmwareState {
  supported: boolean;
  canRead: boolean;
  canWritePersist: boolean;
  activePreset: string | null;
  presets: FirmwarePreset[];
}

export interface LayerState {
  id: string;
  effect: string;
  visible: boolean;
  blend: BlendMode;
  opacity: number;
  lumaKey: boolean;
  params: Record<string, string>;
  mask: number[] | null;
  keyColors: Record<string, string>;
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
  layers: LayerState[];
}

export interface Bootstrap {
  layout: Layout;
  effects: EffectDef[];
  firmware: FirmwareState;
  state: LightingState;
}
