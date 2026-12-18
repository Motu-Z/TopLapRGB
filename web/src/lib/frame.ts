export const WS_FRAME_PIXEL = 0x01;
export const WS_FRAME_EVENT = 0x02;

export type WsMessage =
  | { kind: 'frame'; data: Uint8Array }
  | { kind: 'event'; data: Uint8Array };

export function parseWsMessage(buf: ArrayBuffer): WsMessage | null {
  const bytes = new Uint8Array(buf);
  if (bytes.length < 1) return null;
  if (bytes[0] === WS_FRAME_PIXEL) return { kind: 'frame', data: bytes.subarray(1) };
  if (bytes[0] === WS_FRAME_EVENT) return { kind: 'event', data: bytes.subarray(1) };
  return null;
}

export type FrameListener = (frame: Uint8Array, seq: number) => void;

let current: Uint8Array | null = null;
let seq = 0;
let redraw = 0;
const listeners = new Set<FrameListener>();

export function setFrame(frame: Uint8Array): void {
  current = frame;
  seq++;
  for (const fn of listeners) fn(current, seq);
}

export function getFrame(): Uint8Array | null {
  return current;
}

export function getSeq(): number {
  return seq;
}

export function getRedrawSeq(): number {
  return redraw;
}

export function requestRedraw(): void {
  redraw++;
}

export function onFrame(fn: FrameListener): () => void {
  listeners.add(fn);
  return () => listeners.delete(fn);
}
