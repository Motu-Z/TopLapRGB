export type FrameListener = (frame: Uint8Array, seq: number) => void;

let current: Uint8Array | null = null;
let seq = 0;
let redraw = 0;
const listeners = new Set<FrameListener>();

export function setFrame(buf: ArrayBuffer): void {
  current = new Uint8Array(buf);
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
