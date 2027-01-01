import type {
  Bootstrap,
  CalibrationEvent,
  CalibrationExportResponse,
  CalibrationImportResponse,
  CalibrationLayoutRequest,
  CalibrationLayoutResponse,
  CalibrationLayoutSummary,
  CalibrationMode,
  CalibrationStepPayload,
  DeviceLightingState,
  EffectPackValidationResult,
  GlobalLightingState,
  HotkeyConfig,
  MetricDescriptor,
  ScreenWindow,
  SignalEventDescriptor,
  SystemStatusPayload,
} from './types';
import { parseWsMessage } from './frame';

let token = '';

export function initToken(): void {
  const meta = document.querySelector('meta[name="token"]') as HTMLMetaElement | null;
  token = meta?.content || '';
}

export function getToken(): string {
  return token;
}

export class ApiError extends Error {
  code: string;
  constructor(message: string, code: string) {
    super(message);
    this.code = code;
  }
}

async function errorMessage(res: Response): Promise<string> {
  try {
    const data = (await res.json()) as { message?: string; error?: string };
    if (data?.message) return data.message;
    if (data?.error) return data.error;
  } catch {
    /* ignore */
  }
  return 'HTTP ' + res.status;
}

export async function validateEffectPack(body: string): Promise<EffectPackValidationResult> {
  const res = await fetch('/api/packs/validate', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body,
  });
  if (!res.ok) {
    let code = 'http_' + res.status;
    let message = 'HTTP ' + res.status;
    try {
      const data = (await res.json()) as { error?: string; message?: string };
      if (typeof data?.error === 'string' && data.error) code = data.error;
      if (typeof data?.message === 'string' && data.message) message = data.message;
      else if (typeof data?.error === 'string' && data.error) message = data.error;
    } catch {
      /* ignore */
    }
    throw new ApiError(message, code);
  }
  return res.json() as Promise<EffectPackValidationResult>;
}

export async function fetchBootstrap(): Promise<Bootstrap> {
  const res = await fetch('/api/state', { cache: 'no-store' });
  if (!res.ok) throw new Error('HTTP ' + res.status);
  return res.json() as Promise<Bootstrap>;
}

export async function fetchVersion(): Promise<string> {
  const res = await fetch('/api/version', { cache: 'no-store' });
  if (!res.ok) throw new Error('HTTP ' + res.status);
  const data = (await res.json()) as { version?: string };
  return typeof data.version === 'string' ? data.version : '';
}

export async function postGlobalState(global: GlobalLightingState): Promise<void> {
  const res = await fetch('/api/state/global', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify(global),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export async function postDeviceState(deviceKey: string, state: DeviceLightingState): Promise<void> {
  const res = await fetch('/api/devices/' + encodeURIComponent(deviceKey) + '/state', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify(state),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export async function trigger(led: number, pressed: boolean): Promise<void> {
  const res = await fetch('/api/trigger', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ led, pressed }),
  });
  if (!res.ok) throw new Error('HTTP ' + res.status);
}

export async function releaseAll(): Promise<void> {
  const res = await fetch('/api/trigger', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ releaseAll: true }),
  });
  if (!res.ok) throw new Error('HTTP ' + res.status);
}

export interface FirmwarePresetOptions {
  brightness?: number;
  speed?: number;
  direction?: number;
  colors?: string[];
  mix?: boolean;
}

export async function postFirmwarePreset(presetId: string, persist: boolean, deviceKey?: string, options?: FirmwarePresetOptions): Promise<void> {
  const res = await fetch('/api/firmware/preset', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ presetId, persist, deviceKey, ...options }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export async function postFirmwareSave(persist: boolean, deviceKey?: string, keyColors?: string[]): Promise<void> {
  const res = await fetch('/api/firmware/save', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify(keyColors ? { persist, deviceKey, keyColors } : { persist, deviceKey }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export async function postHardwareReconnect(deviceKey?: string): Promise<void> {
  const res = await fetch('/api/hardware/reconnect', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ deviceKey }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export async function endSystemPeek(): Promise<void> {
  const res = await fetch('/api/system-status/end-peek', {
    method: 'POST',
    headers: { 'X-Token': token },
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export async function fetchMetrics(): Promise<MetricDescriptor[]> {
  const res = await fetch('/api/metrics', { cache: 'no-store' });
  if (!res.ok) throw new Error(await errorMessage(res));
  const data = (await res.json()) as unknown;
  return Array.isArray(data) ? (data as MetricDescriptor[]) : [];
}

export async function fetchSignals(): Promise<SignalEventDescriptor[]> {
  const res = await fetch('/api/signals', { cache: 'no-store' });
  if (!res.ok) throw new Error(await errorMessage(res));
  const data = (await res.json()) as unknown;
  return Array.isArray(data) ? (data as SignalEventDescriptor[]) : [];
}

export async function fetchSystemStatus(): Promise<SystemStatusPayload> {
  const res = await fetch('/api/system-status', { cache: 'no-store' });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<SystemStatusPayload>;
}

export async function fetchHotkeys(): Promise<HotkeyConfig> {
  const res = await fetch('/api/hotkeys', { cache: 'no-store' });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<HotkeyConfig>;
}

export async function postHotkeys(config: HotkeyConfig): Promise<HotkeyConfig> {
  const res = await fetch('/api/hotkeys', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify(config),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<HotkeyConfig>;
}

export async function openLogDirectory(): Promise<void> {
  const res = await fetch('/api/logs/open', {
    method: 'POST',
    headers: { 'X-Token': token },
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export interface StartupState {
  supported: boolean;
  enabled: boolean;
}

export async function fetchStartupState(): Promise<StartupState> {
  const res = await fetch('/api/startup', { cache: 'no-store' });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<StartupState>;
}

export async function setStartupEnabled(enabled: boolean): Promise<StartupState> {
  const res = await fetch('/api/startup', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ enabled }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<StartupState>;
}

export async function startCalibration(mode: CalibrationMode, deviceKey?: string): Promise<CalibrationEvent> {
  const res = await fetch('/api/calibration/start', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ mode, deviceKey }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationEvent>;
}

export async function stepCalibration(payload: CalibrationStepPayload, deviceKey?: string): Promise<CalibrationEvent> {
  const res = await fetch('/api/calibration/step', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ ...payload, deviceKey }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationEvent>;
}

export async function exportCalibration(note?: string, deviceKey?: string, includeDiagnostics = false): Promise<CalibrationExportResponse> {
  const res = await fetch('/api/calibration/export', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ note, deviceKey, includeDiagnostics }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationExportResponse>;
}

export async function importCalibration(calibrationJson: string, deviceKey?: string): Promise<CalibrationImportResponse> {
  const res = await fetch('/api/calibration/import', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ calibrationJson, deviceKey }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationImportResponse>;
}

export async function fetchCalibrationLayouts(): Promise<CalibrationLayoutSummary[]> {
  const res = await fetch('/api/calibration/layouts', { cache: 'no-store' });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationLayoutSummary[]>;
}

export async function selectCalibrationLayout(payload: CalibrationLayoutRequest): Promise<CalibrationLayoutResponse> {
  const res = await fetch('/api/calibration/layout', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify(payload),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationLayoutResponse>;
}

export async function fetchScreenWindows(): Promise<ScreenWindow[]> {
  const res = await fetch('/api/screen/windows', { cache: 'no-store' });
  if (!res.ok) throw new Error(await errorMessage(res));
  const data = (await res.json()) as unknown;
  return Array.isArray(data)
    ? data.filter((w): w is ScreenWindow => !!w && typeof w === 'object' && typeof (w as ScreenWindow).handle === 'number' && typeof (w as ScreenWindow).title === 'string')
    : [];
}

export async function stopCalibration(deviceKey?: string): Promise<CalibrationEvent> {
  const res = await fetch('/api/calibration/stop', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ deviceKey }),
    keepalive: true,
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationEvent>;
}

export interface SocketHandlers {
  frame: (devIdx: number, epoch: number, frame: Uint8Array) => void;
  event: (payload: Uint8Array) => void;
  online: (online: boolean) => void;
  fps: (fps: number) => void;
}

export function createSocket(handlers: SocketHandlers): () => void {
  let socket: WebSocket | null = null;
  let closed = false;
  let retry: ReturnType<typeof setTimeout> | undefined;
  let received = 0;

  const timer = setInterval(() => {
    handlers.fps(received);
    received = 0;
  }, 1000);

  const open = () => {
    if (closed) return;
    const url = (location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws?token=' + encodeURIComponent(token);
    const ws = new WebSocket(url);
    socket = ws;
    ws.binaryType = 'arraybuffer';
    ws.onopen = () => {
      if (socket === ws) handlers.online(true);
    };
    ws.onclose = () => {
      if (socket !== ws) return;
      socket = null;
      handlers.online(false);
      if (!closed) retry = setTimeout(open, 1000);
    };
    ws.onerror = () => {
      ws.close();
    };
    ws.onmessage = (ev) => {
      if (!(ev.data instanceof ArrayBuffer)) return;
      const msg = parseWsMessage(ev.data);
      if (!msg) return;
      if (msg.kind === 'frame') {
        received++;
        handlers.frame(msg.devIdx, msg.epoch, msg.data);
      } else {
        handlers.event(msg.data);
      }
    };
  };

  open();

  return () => {
    closed = true;
    clearInterval(timer);
    if (retry) clearTimeout(retry);
    try {
      socket?.close();
    } catch {
      /* ignore */
    }
    socket = null;
  };
}
