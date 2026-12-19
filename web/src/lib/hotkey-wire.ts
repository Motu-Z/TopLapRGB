import type { HotkeyConfig } from './types';
import type { GlobalHotkeyAction } from './store.svelte';

/** 后端 `/api/hotkeys` 的全局绑定线格式（见 HotkeyConfig.GlobalBindings）。 */
export interface WireGlobalBinding {
  modifiers: number;
  virtualKey: number;
  action: GlobalHotkeyAction;
}

export type HotkeyConfigWithGlobal = HotkeyConfig & { globalBindings?: WireGlobalBinding[] };

// Win32 RegisterHotKey 修饰键位掩码（MOD_ALT / MOD_CONTROL / MOD_SHIFT / MOD_WIN），对应后端 1..15 约束。
const MOD_ALT = 0x0001;
const MOD_CONTROL = 0x0002;
const MOD_SHIFT = 0x0004;
const MOD_WIN = 0x0008;

const NAMED_KEYS: Record<string, number> = {
  SPACE: 0x20,
  TAB: 0x09,
  ENTER: 0x0D,
  ESCAPE: 0x1B,
  ESC: 0x1B,
  BACKSPACE: 0x08,
  DELETE: 0x2E,
  DEL: 0x2E,
  INSERT: 0x2D,
  INS: 0x2D,
  HOME: 0x24,
  END: 0x23,
  PAGEUP: 0x21,
  PAGEDOWN: 0x22,
  ARROWLEFT: 0x25,
  LEFT: 0x25,
  ARROWUP: 0x26,
  UP: 0x26,
  ARROWRIGHT: 0x27,
  RIGHT: 0x27,
  ARROWDOWN: 0x28,
  DOWN: 0x28,
};

const NAMED_KEYS_REVERSE: [number, string][] = [
  [0x20, 'Space'],
  [0x09, 'Tab'],
  [0x0D, 'Enter'],
  [0x1B, 'Escape'],
  [0x08, 'Backspace'],
  [0x2E, 'Delete'],
  [0x2D, 'Insert'],
  [0x24, 'Home'],
  [0x23, 'End'],
  [0x21, 'PageUp'],
  [0x22, 'PageDown'],
  [0x25, 'ArrowLeft'],
  [0x26, 'ArrowUp'],
  [0x27, 'ArrowRight'],
  [0x28, 'ArrowDown'],
];

function keyTokenToVirtualKey(token: string): number | null {
  const trimmed = token.trim();
  if (!trimmed) return null;
  if (trimmed === ' ') return 0x20;
  const upper = trimmed.toUpperCase();
  const fn = /^F([1-9]|1\d|2[0-4])$/.exec(upper);
  if (fn) return 0x70 + Number(fn[1]) - 1;
  if (/^[A-Z]$/.test(upper)) return upper.charCodeAt(0);
  if (/^[0-9]$/.test(upper)) return 0x30 + Number(upper);
  return NAMED_KEYS[upper] ?? null;
}

function virtualKeyToKeyName(vk: number): string | null {
  if (vk >= 0x70 && vk <= 0x87) return 'F' + (vk - 0x70 + 1);
  if (vk >= 0x41 && vk <= 0x5A) return String.fromCharCode(vk);
  if (vk >= 0x30 && vk <= 0x39) return String.fromCharCode(vk);
  for (const [code, name] of NAMED_KEYS_REVERSE) if (code === vk) return name;
  return null;
}

/** 前端 combo（如 "Ctrl+Alt+F9"）转后端 { modifiers, virtualKey, action }；无修饰键或无法识别返回 null。 */
export function comboToWire(combo: string, action: GlobalHotkeyAction): WireGlobalBinding | null {
  const raw = combo.trim();
  if (!raw) return null;
  const parts = raw.split('+').map((p) => p.trim());
  if (parts.some((p) => !p)) return null;
  const keyToken = parts[parts.length - 1];
  let modifiers = 0;
  for (let i = 0; i < parts.length - 1; i++) {
    const token = parts[i].toLowerCase();
    if (token === 'ctrl' || token === 'control') modifiers |= MOD_CONTROL;
    else if (token === 'alt') modifiers |= MOD_ALT;
    else if (token === 'shift') modifiers |= MOD_SHIFT;
    else if (token === 'win' || token === 'meta' || token === 'super') modifiers |= MOD_WIN;
    else return null;
  }
  if (modifiers < 1 || modifiers > 15) return null;
  const virtualKey = keyTokenToVirtualKey(keyToken);
  if (virtualKey === null || virtualKey < 1 || virtualKey > 254) return null;
  return { modifiers, virtualKey, action };
}

/** 后端全局绑定转前端 combo；修饰键为 0 或键码无法识别返回 null。 */
export function wireToCombo(binding: Pick<WireGlobalBinding, 'modifiers' | 'virtualKey'>): string | null {
  const modifiers = binding.modifiers;
  const virtualKey = binding.virtualKey;
  if (!Number.isInteger(modifiers) || modifiers < 1 || modifiers > 15) return null;
  if (!Number.isInteger(virtualKey) || virtualKey < 1 || virtualKey > 254) return null;
  const keyName = virtualKeyToKeyName(virtualKey);
  if (!keyName) return null;
  const parts: string[] = [];
  if (modifiers & MOD_CONTROL) parts.push('Ctrl');
  if (modifiers & MOD_ALT) parts.push('Alt');
  if (modifiers & MOD_SHIFT) parts.push('Shift');
  if (modifiers & MOD_WIN) parts.push('Meta');
  parts.push(keyName);
  return parts.join('+');
}
