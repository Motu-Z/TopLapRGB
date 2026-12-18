import type { Bootstrap, LightingState } from './types';

let token = '';

export function initToken(): void {
  const meta = document.querySelector('meta[name="token"]') as HTMLMetaElement | null;
  token = meta?.content || '';
}

export function getToken(): string {
  return token;
}

export async function fetchBootstrap(): Promise<Bootstrap> {
  const res = await fetch('/api/state', { cache: 'no-store' });
  if (!res.ok) throw new Error('HTTP ' + res.status);
  return res.json() as Promise<Bootstrap>;
}

export async function postState(state: LightingState): Promise<void> {
  const res = await fetch('/api/state', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Token': token },
    body: JSON.stringify(state),
  });
  if (!res.ok) throw new Error('HTTP ' + res.status);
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

export interface SocketHandlers {
  frame: (frame: Uint8Array) => void;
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
      if (ev.data instanceof ArrayBuffer) {
        received++;
        handlers.frame(new Uint8Array(ev.data));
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
