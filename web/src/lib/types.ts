export type ViewId = 'home' | 'console' | 'settings' | 'about';
export type Lang = 'zh' | 'en';
export type ThemePref = 'auto' | 'light' | 'dark';
export type BoardMode = 'trigger' | 'paint' | 'mask';

export type HardwareCap = 'perkey' | '4zone' | '1zone' | 'none';
export type PowerSource = 'ac' | 'dc';
export type BatteryMode = 'normal' | 'powersave' | 'off';
export type BlendMode = 'normal' | 'add' | 'screen' | 'multiply';

/* Wire types (exact JSON shape of /api/state). */

export type HwCap = 'PerKey' | 'FourZone' | 'OneZone' | 'None';
export type DeviceFormFactor = 'Keyboard' | 'LightBar' | 'Logo' | 'LampArray' | 'Other';
export type SyncMode = 'independent' | 'linked' | 'canvas';
export type RunMode = 'ActiveSoftware' | 'FirmwareNative' | 'Idle';
export type AppLifecycle = 'Active' | 'Idle';
export type DeviceControlSource = 'Software' | 'Firmware' | 'Native';
export type DeviceIdleBehavior = 'Blackout' | 'Eco';
export interface DeviceIdleOverride {
  timeoutSeconds: number;
  behavior: DeviceIdleBehavior;
  idleFadeSeconds?: number | null;
  wakeFadeSeconds?: number | null;
  idleEcoMaxFps?: number | null;
  idleEcoBrightnessCap?: number | null;
  idleEcoSpeedScale?: number | null;
}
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
  kind: 'color' | 'slider' | 'enum' | 'bool' | 'palette' | 'groupColors' | 'text';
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

export type FirmwareColorBehavior = 'None' | 'Single' | 'Palette7';
export type FirmwareDirectionKind = 'None' | 'Binary' | 'Wave4';

export interface RgbColor {
  r: number;
  g: number;
  b: number;
  a?: number;
}

export interface FirmwareEffectParams {
  brightness: number | null;
  speed: number | null;
  direction: number | null;
  colors: RgbColor[] | null;
  mix?: boolean | null;
}

export interface FirmwarePreset {
  id: string;
  name: string;
  nameEn?: string | null;
  isCustom: boolean;
  colorBehavior: FirmwareColorBehavior;
  editableColor: boolean;
  hasSpeed: boolean;
  directionKind: FirmwareDirectionKind;
}

export interface FirmwareState {
  supported: boolean;
  canRead: boolean;
  canWritePersist: boolean;
  activePreset: string | null;
  presets: FirmwarePreset[];
  currentParams?: FirmwareEffectParams | null;
}

export interface SystemCapabilities {
  audioAvailable: boolean;
  screenAvailable: boolean;
  telemetryAvailable: boolean;
  screenBackend?: string;
  screenWgcAvailable?: boolean;
  screenWgcReason?: string | null;
  screenDxgiAvailable?: boolean;
  screenDxgiReason?: string | null;
  acpiKeys?: number[];
}

export interface EffectParamSupport {
  color: 'rgb' | 'preset' | 'none';
  speed: boolean;
  brightness: boolean;
  direction: boolean;
}

export interface DeviceCapabilities {
  primary: HwCap;
  zoneCount: number;
  formFactor: DeviceFormFactor;
  isBuiltIn: boolean;
  supportsCalibration: boolean;
  supportsFirmwareRead: boolean;
  supportsFirmwarePersist: boolean;
  supportsIdleControl: boolean;
  supportsLayers: boolean;
  supportsMask: boolean;
  defaultCoordRect: CoordRect;
  defaultName: string;
  supportedEffects: string[];
  effectParams?: Record<string, EffectParamSupport>;
  brightnessSteps?: number | null;
  nativeEffects?: Record<string, string> | null;
  maxFps?: number | null;
}

export interface Capabilities {
  audioAvailable: boolean;
  screenAvailable: boolean;
  telemetryAvailable: boolean;
  firmwareRead: boolean;
  firmwarePersist: boolean;
  supportsCalibration?: boolean;
  screenBackend?: string;
  screenWgcAvailable?: boolean;
  screenWgcReason?: string | null;
  screenDxgiAvailable?: boolean;
  screenDxgiReason?: string | null;
  acpiKeys: number[];
}

export interface CoordRect {
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface ScreenRoi {
  x: number;
  y: number;
  w: number;
  h: number;
}

export type ScreenTargetMode = 'fullscreen' | 'window' | 'roi';

export interface ScreenSettings {
  mode: ScreenTargetMode;
  displayId?: string | null;
  roi?: ScreenRoi | null;
  windowHandle?: number | null;
  windowTitle?: string | null;
}

export interface ScreenWindow {
  handle: number;
  title: string;
}

export type IdleAction = 'off' | 'eco';
export type ScreenBackendPref = 'Auto' | 'DXGI' | 'GDI';
export type LogLevel = 'debug' | 'info' | 'warn' | 'error';

export interface KeyGroup {
  id: string;
  name: string;
  keyIds: string[];
}

export type SystemRuleTrigger = 'metric' | 'event';
export type SystemRuleOperator = 'lt' | 'gte';
export type SystemRuleLifecycle = 'once' | 'hold' | 'toggle';
export type SystemRuleComposition = 'replace' | 'overlay';

export interface SystemRule {
  id: string;
  enabled: boolean;
  trigger: SystemRuleTrigger;
  metric: string;
  operator: SystemRuleOperator;
  threshold: number;
  durationSeconds: number;
  eventId: string;
  eventValue: string;
  effectId: string;
  params?: Record<string, string> | null;
  lifecycle: SystemRuleLifecycle;
  actionSeconds: number;
  composition: SystemRuleComposition;
  dim: number;
}

export interface MetricDescriptor {
  id: string;
  source: string;
  group: string;
  label: string;
  unit: string;
  min: number;
  max: number;
}

export interface SignalEventDescriptor {
  id: string;
  source: string;
  group: string;
  label: string;
}

export interface SystemStatusPayload {
  peekActive: boolean;
}

export interface GlobalLightingState {
  lifecycle: AppLifecycle;
  globalSpeedScale: number;
  useGlobalInput: boolean;
  idleTimeoutSeconds: number;
  idleFadeSeconds: number;
  wakeFadeSeconds: number;
  idleAction: IdleAction;
  idleEcoMaxFps: number;
  idleEcoBrightnessCap: number;
  idleEcoSpeedScale: number;
  screenBackendPref: ScreenBackendPref;
  logLevel: LogLevel;
  dcPolicy: DcPolicy;
  dcMaxFps: number;
  dcBrightnessCap: number;
  dcSpeedScale: number;
  openInAppWindow: boolean;
  preferredPort: number;
  lastUsedPort: number;
  masterBrightness: number;
  primaryDeviceKey: string | null;
  syncCanvasAspect: number;
  screen?: ScreenSettings | null;
  keyGroups?: KeyGroup[] | null;
  systemRules?: SystemRule[] | null;
}

export interface DeviceLightingState {
  alias: string | null;
  enabled: boolean;
  layoutId: string;
  syncMode: SyncMode;
  coordRect: CoordRect;
  zIndex: number;
  brightness: number;
  controlSource: DeviceControlSource;
  targetFps: number;
  idleOverride?: DeviceIdleOverride | null;
  layers: WireLayerState[];
}

export interface DeviceStateResponse {
  devIdx: number;
  deviceKey: string;
  driverId: string;
  attached: boolean;
  faulted: boolean;
  leaseWarning: string;
  capabilities: DeviceCapabilities;
  firmware: FirmwareState;
  layout: Layout;
  state: DeviceLightingState;
  nativeColor?: string | null;
  nativeEffect?: string | null;
}

export interface UnadaptedDevice {
  name: string;
  vendorId: string;
  productId: string;
}

export interface StateResponse {
  topologyEpoch: number;
  powerEnv: PowerEnv;
  server: ServerInfo;
  capabilities: SystemCapabilities;
  global: GlobalLightingState;
  effects: EffectDef[];
  devices: DeviceStateResponse[];
  unadaptedDevices?: UnadaptedDevice[];
}

export interface DevicesChangedEvent {
  type: 'devices-changed';
  topologyEpoch: number;
}

export interface DeviceStateEvent {
  type: 'device-state';
  deviceKey: string;
  attached: boolean;
  faulted: boolean;
  reason: string;
}

export type CalibrationMode = 'check' | 'unknown' | 'all' | 'layout';
export type CalibrationPhase = 'Idle' | 'ColorCheck' | 'Verify' | 'Sweep' | 'UnlitCapture' | 'Result';

export interface CalibrationConflict {
  kind: string;
  offset?: number | null;
  expectedKeyId?: string | null;
  actualKeyId?: string | null;
  detail: string;
}

export interface CalibrationUnlitKey {
  keyId: string;
  label: string;
  offset?: number | null;
}

export interface CalibrationLayoutSummary {
  id: string;
  name: string;
}

export interface CalibrationLayoutRequest {
  layoutId?: string;
  layoutJson?: string;
  deviceKey?: string;
}

export interface CalibrationLayoutResponse {
  layout: Layout;
  event: CalibrationEvent;
}

export interface CalibrationVerifyEntry {
  input: string;
  offset: number;
  verdict: 'ok' | 'wrong' | 'skip';
  expectedKeyId?: string | null;
  actualLabel?: string | null;
}

export interface CalibrationRecentEntry {
  offset: number;
  label: string;
  keyId?: string | null;
}

export interface CalibrationCapturedKey {
  vk: number;
  extended: boolean;
  makeCode: number;
  keyId?: string | null;
  label: string;
}

export interface CalibrationEvent {
  type?: string;
  phase: CalibrationPhase;
  mode: CalibrationMode;
  index: number;
  total: number;
  currentOffset: number | null;
  capturePaused: boolean;
  capturedCount: number;
  recent: CalibrationRecentEntry[];
  unlitKeys: CalibrationCapturedKey[];
  verifyInput?: string | null;
  verifyOffset?: number | null;
  verifyExpectedKeyId?: string | null;
  verifyError?: string | null;
  verifyResults?: CalibrationVerifyEntry[];
  layoutId?: string | null;
  layoutName?: string | null;
  currentKeyId?: string | null;
  currentKeyLabel?: string | null;
  keyOverrides?: Record<string, number> | null;
  conflicts?: CalibrationConflict[] | null;
  unlitLayoutKeys?: CalibrationUnlitKey[] | null;
  localOverrides?: Record<string, number> | null;
  deviceKey?: string | null;
}

export interface CalibrationStepPayload {
  action:
    | 'skip'
    | 'back'
    | 'flash'
    | 'label'
    | 'pause_capture'
    | 'resume_capture'
    | 'to_sweep'
    | 'to_verify'
    | 'verify_light'
    | 'verify_candidate'
    | 'verify_step'
    | 'verify_ok'
    | 'verify_wrong'
    | 'verify_skip'
    | 'clear_verify'
    | 'layout_ok'
    | 'layout_wrong'
    | 'layout_unlit'
    | 'apply_overrides'
    | 'restore_defaults'
    | 'to_unlit'
    | 'remove_unlit';
  mode?: 'unknown' | 'all' | 'layout';
  label?: string;
  index?: number;
}

export interface CalibrationExportResponse {
  fileName: string;
  markdown: string;
  diff: {
    added: { offset: number; label: string; keyId?: string | null }[];
    remapped: { offset: number; expectedKeyId: string; actualLabel: string; actualKeyId?: string | null }[];
    unlitRef: { offset: number; expectedKeyId: string }[];
    unlitKeys: CalibrationCapturedKey[];
  };
  layoutPatch: string;
  calibrationJson: string;
}

export interface CalibrationImportResponse {
  importedCount: number;
  totalCount: number;
  event: CalibrationEvent;
}

export type HotkeyAction = 'brightnessDown' | 'brightnessUp';

export interface HotkeyBinding {
  code: number;
  action: HotkeyAction;
}

export interface HotkeyConfig {
  enabled: boolean;
  brightnessStepPercent: number;
  systemPeekSeconds?: number;
  systemPeekContent?: string;
  systemPeekDim?: number;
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

export type EffectPackUse = 'screen' | 'audio' | 'reactive' | 'telemetry';

export interface EffectPackMeta {
  name: string;
  author?: string | null;
  description?: string | null;
  tags?: string[] | null;
}

export interface EffectPack {
  format: string;
  schemaVersion: number;
  meta: EffectPackMeta;
  uses: string[];
  keyGroups?: KeyGroup[] | null;
  layers: WireLayerState[];
}

export interface EffectPackValidationResult {
  pack: EffectPack;
  warnings: string[];
}

export interface LightingState {
  hwCap: HwCap;
  runMode: RunMode;
  powerEnv: PowerEnv;
  brightness: number;
  targetFps: number;
  globalSpeedScale?: number;
  useGlobalInput: boolean;
  idleTimeoutSeconds: number;
  idleFadeSeconds: number;
  wakeFadeSeconds: number;
  idleAction?: IdleAction;
  idleEcoMaxFps?: number;
  idleEcoBrightnessCap?: number;
  idleEcoSpeedScale?: number;
  screenBackendPref?: ScreenBackendPref;
  logLevel?: LogLevel;
  dcPolicy: DcPolicy;
  dcMaxFps?: number;
  dcBrightnessCap?: number;
  dcSpeedScale?: number;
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

export type Bootstrap = StateResponse;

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
  speed: number;
  keyHook: boolean;
  idle: number;
  idleCustom: boolean;
  idleCustomSec: number;
  idleFade: number;
  idleFadeCustom: boolean;
  wakeFade: number;
  wakeFadeCustom: boolean;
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
  id: string;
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

export type QuickMenuMode = 'compact' | 'detailed' | 'custom';

export interface ContextMenuItem {
  label: string;
  action: () => void;
  danger?: boolean;
  disabled?: boolean;
  divider?: boolean;
}
export type QuickMenuItemId =
  | 'device'
  | 'lifecycle'
  | 'brightness'
  | 'speed'
  | 'fps'
  | 'idle'
  | 'idleFade'
  | 'wakeFade'
  | 'idleAction'
  | 'battery'
  | 'batteryLimits';
