<script lang="ts">
  import { untrack } from 'svelte';
  import type { HsvaColor, RgbaColor } from 'svelte-awesome-color-picker';
  import { store } from '../lib/store.svelte';

  interface Props {
    isAlpha: boolean;
    rgb: RgbaColor;
    hsv: HsvaColor;
    hex: string;
    textInputModes: Array<'hex' | 'rgb' | 'hsv'>;
    texts: {
      label: { h: string; s: string; v: string; r: string; g: string; b: string; a: string; hex: string };
      color: { rgb: string; hsv: string; hex: string };
    };
    onInput: (color: { hsv?: HsvaColor; rgb?: RgbaColor; hex?: string }) => void;
  }

  let { isAlpha, rgb = $bindable(), hsv = $bindable(), hex = $bindable(), textInputModes, texts, onInput }: Props = $props();

  let mode = $state<'hex' | 'rgb' | 'hsv'>(untrack(() => textInputModes[0] || 'hex'));
  const canPick = typeof window !== 'undefined' && 'EyeDropper' in window;

  let h = $derived(Math.round(hsv.h));
  let s = $derived(Math.round(hsv.s));
  let v = $derived(Math.round(hsv.v));
  let a = $derived(hsv.a === undefined ? 1 : Math.round(hsv.a * 100) / 100);

  const HEX_COLOR_REGEX = /^#?([0-9a-f]{6}|[0-9a-f]{8})$/i;

  type InputEvent = Event & { currentTarget: EventTarget & HTMLInputElement };

  function updateHex(e: InputEvent) {
    const raw = e.currentTarget.value.trim();
    if (!HEX_COLOR_REGEX.test(raw)) return;
    onInput({ hex: raw.startsWith('#') ? raw : `#${raw}` });
  }

  function updateRgb(property: string) {
    return (e: InputEvent) => {
      const value = parseFloat(e.currentTarget.value);
      onInput({ rgb: { ...rgb, [property]: Number.isNaN(value) ? 0 : value } });
    };
  }

  function updateHsv(property: string) {
    return (e: InputEvent) => {
      const value = parseFloat(e.currentTarget.value);
      onInput({ hsv: { ...hsv, [property]: Number.isNaN(value) ? 0 : value } });
    };
  }

  async function pickFromScreen() {
    type EyeDropperCtor = new () => { open(): Promise<{ sRGBHex: string }> };
    const ctor = (window as unknown as { EyeDropper?: EyeDropperCtor }).EyeDropper;
    if (!ctor) return;
    try {
      const picked = await new ctor().open();
      const m = /^#?([0-9a-f]{6})$/i.exec(picked.sRGBHex);
      if (!m) return;
      const base = `#${m[1].toLowerCase()}`;
      if (!isAlpha) {
        onInput({ hex: base });
        return;
      }
      const alpha = hsv.a ?? rgb.a ?? 1;
      const byte = Math.max(0, Math.min(255, Math.round(alpha * 255))).toString(16).padStart(2, '0');
      onInput({ hex: `${base}${byte}` });
    } catch {
      /* 用户取消 */
    }
  }
</script>

<div class="text-input">
  <div class="input-container">
    {#if mode === 'hex'}
      <input aria-label={texts.label.hex} value={hex} oninput={updateHex} />
    {:else if mode === 'rgb'}
      <input aria-label={texts.label.r} value={rgb.r} type="number" min="0" max="255" oninput={updateRgb('r')} />
      <input aria-label={texts.label.g} value={rgb.g} type="number" min="0" max="255" oninput={updateRgb('g')} />
      <input aria-label={texts.label.b} value={rgb.b} type="number" min="0" max="255" oninput={updateRgb('b')} />
    {:else}
      <input aria-label={texts.label.h} value={h} type="number" min="0" max="360" oninput={updateHsv('h')} />
      <input aria-label={texts.label.s} value={s} type="number" min="0" max="100" oninput={updateHsv('s')} />
      <input aria-label={texts.label.v} value={v} type="number" min="0" max="100" oninput={updateHsv('v')} />
    {/if}
    {#if isAlpha}
      <span class="cp-inline-num">
        <input
          aria-label={texts.label.a}
          value={a}
          type="number"
          min="0"
          max="1"
          step="0.01"
          oninput={mode === 'hsv' ? updateHsv('a') : updateRgb('a')}
        />
        <span class="cp-inline-unit" aria-hidden="true">A</span>
      </span>
    {/if}
  </div>

  <div class="cp-mode-row">
    <div class="cp-mode-seg" role="group" aria-label={store.t('cpInputFormat')}>
      {#each textInputModes as m}
        <button type="button" class:is-current={mode === m} aria-pressed={mode === m} onclick={() => (mode = m)}>
          {texts.color[m]}
        </button>
      {/each}
    </div>
    {#if canPick}
      <button type="button" class="cp-eyedrop" onclick={pickFromScreen} aria-label={store.t('cpEyedropper')} title={store.t('cpEyedropperTitle')}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
          <path d="m2 22 1-1h3l9-9" />
          <path d="M3 21v-3l9-9" />
          <path d="m15 6 3.4-3.4a2.1 2.1 0 1 1 3 3L18 9l.4.4a2.1 2.1 0 1 1-3 3l-3.8-3.8a2.1 2.1 0 1 1 3-3l.4.4Z" />
        </svg>
      </button>
    {/if}
  </div>
</div>
