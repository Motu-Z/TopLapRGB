export const WS_FRAME_PIXEL = 0x01;
export const WS_FRAME_EVENT = 0x02;

export type WsMessage =
  | { kind: 'frame'; devIdx: number; epoch: number; data: Uint8Array }
  | { kind: 'event'; data: Uint8Array };

export function parseWsMessage(buf: ArrayBuffer): WsMessage | null {
  const bytes = new Uint8Array(buf);
  if (bytes.length < 1) return null;
  if (bytes[0] === WS_FRAME_PIXEL) {
    if (bytes.length < 3) return null;
    return { kind: 'frame', devIdx: bytes[1], epoch: bytes[2], data: bytes.subarray(3) };
  }
  if (bytes[0] === WS_FRAME_EVENT) return { kind: 'event', data: bytes.subarray(1) };
  return null;
}

interface FrameSlot {
  data: Uint8Array;
  seq: number;
}

const frames = new Map<number, FrameSlot>();
let seqCounter = 0;
let expectedEpoch = -1;

export function setExpectedEpoch(epoch: number, reset = false): void {
  expectedEpoch = epoch & 0xff;
  if (reset) frames.clear();
}

/** 只接受与 bootstrap.topologyEpoch 一致的帧；失步帧直接丢弃。 */
export function setFrame(devIdx: number, epoch: number, frame: Uint8Array): boolean {
  if (expectedEpoch >= 0 && (epoch & 0xff) !== expectedEpoch) return false;
  frames.set(devIdx, { data: frame, seq: ++seqCounter });
  return true;
}

export function getFrame(devIdx: number): Uint8Array | null {
  return frames.get(devIdx)?.data ?? null;
}

export function getSeq(devIdx: number): number {
  return frames.get(devIdx)?.seq ?? 0;
}
