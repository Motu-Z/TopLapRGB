import type {
  Bootstrap,
  CalibrationEvent,
  CalibrationExportResponse,
  CalibrationLayoutRequest,
  CalibrationLayoutResponse,
  CalibrationLayoutSummary,
  CalibrationMode,
  CalibrationStepPayload,
  HotkeyConfig,
  LightingState,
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

export async function postState(state: LightingState): Promise<void> {
  const res = await fetch('/api/state', {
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

export async function postFirmwarePreset(presetId: string, persist: boolean): Promise<void> {
  const res = await fetch('/api/firmware/preset', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ presetId, persist }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
}

export async function postFirmwareSave(persist: boolean): Promise<void> {
  const res = await fetch('/api/firmware/save', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ persist }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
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

export async function startCalibration(mode: CalibrationMode): Promise<CalibrationEvent> {
  const res = await fetch('/api/calibration/start', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ mode }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationEvent>;
}

export async function stepCalibration(payload: CalibrationStepPayload): Promise<CalibrationEvent> {
  const res = await fetch('/api/calibration/step', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify(payload),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationEvent>;
}

export async function exportCalibration(note?: string): Promise<CalibrationExportResponse> {
  const res = await fetch('/api/calibration/export', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify({ note }),
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationExportResponse>;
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

export async function stopCalibration(): Promise<CalibrationEvent> {
  const res = await fetch('/api/calibration/stop', {
    method: 'POST',
    headers: { 'X-Token': token },
    keepalive: true,
  });
  if (!res.ok) throw new Error(await errorMessage(res));
  return res.json() as Promise<CalibrationEvent>;
}

export interface SocketHandlers {
  frame: (frame: Uint8Array) => void;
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
        handlers.frame(msg.data);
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
