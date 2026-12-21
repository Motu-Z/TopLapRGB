<script lang="ts">
  import { untrack } from 'svelte';
  import ColorPicker, { ChromeVariant, type RgbaColor } from 'svelte-awesome-color-picker';
  import ColorTrigger from './ColorTrigger.svelte';
  import SwatchTrigger from './SwatchTrigger.svelte';
  import ColorTextInput from './ColorTextInput.svelte';
  import { store } from '../lib/store.svelte';

  interface Props {
    value: string;
    label: string;
    alpha?: boolean;
    compact?: boolean;
    onchange: (hex: string) => void;
  }

  let { value, label, alpha = false, compact = false, onchange }: Props = $props();

  const SWATCHES = ['#ff3b30', '#ff9500', '#ffcc00', '#34c759', '#00b7ff', '#5856d6', '#b14dff', '#ff2d92'];
  const pickerTexts = $derived({
    label: {
      h: store.t('cpHue'), s: store.t('cpSat'), v: store.t('cpVal'),
      r: store.t('cpRed'), g: store.t('cpGreen'), b: store.t('cpBlue'),
      a: store.t('cpAlpha'), hex: store.t('cpHex'), withoutColor: store.t('cpNoColor'),
    },
    color: { rgb: 'RGB', hsv: 'HSV', hex: 'HEX' },
    changeTo: store.t('cpChangeTo'),
    swatch: {
      ariaTitle: store.t('cpSwatchTitle'),
      ariaLabel: (color: string) => `${store.t('cpSelectColor')}${color}`,
    },
  });

  let pickerHex = $state(toPickerHex(untrack(() => value), untrack(() => alpha)));
  let lastEmitted: string | null = null;

  $effect(() => {
    if (value === lastEmitted) return;
    pickerHex = toPickerHex(value, alpha);
  });

  const components = $derived(
    compact
      ? { wrapper: ChromeVariant.wrapper, input: SwatchTrigger, textInput: ColorTextInput }
      : { wrapper: ChromeVariant.wrapper, input: ColorTrigger, textInput: ColorTextInput }
  );

  function expandHex(raw: string): { rgb: string; alpha: number } | null {
    const s = (raw || '').trim();
    if (/^#[0-9a-f]{8}$/i.test(s)) return { rgb: s.slice(0, 7).toLowerCase(), alpha: parseInt(s.slice(7, 9), 16) / 255 };
    if (/^#[0-9a-f]{6}$/i.test(s)) return { rgb: s.toLowerCase(), alpha: 1 };
    if (/^#[0-9a-f]{4}$/i.test(s)) {
      const r = s[1], g = s[2], b = s[3];
      return { rgb: `#${r}${r}${g}${g}${b}${b}`, alpha: parseInt(s[4] + s[4], 16) / 255 };
    }
    if (/^#[0-9a-f]{3}$/i.test(s)) {
      const r = s[1], g = s[2], b = s[3];
      return { rgb: `#${r}${r}${g}${g}${b}${b}`, alpha: 1 };
    }
    return null;
  }

  function toPickerHex(raw: string, withAlpha: boolean): string {
    const p = expandHex(raw);
    if (!p) return withAlpha ? '#000000ff' : '#000000';
    if (!withAlpha) return p.rgb;
    return `${p.rgb}${Math.round(p.alpha * 255).toString(16).padStart(2, '0')}`;
  }

  function byteHex(v: number): string {
    return Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0');
  }

  function serialize(rgb: RgbaColor, withAlpha: boolean): string {
    const base = `#${byteHex(rgb.r)}${byteHex(rgb.g)}${byteHex(rgb.b)}`;
    if (!withAlpha) return base;
    const a = typeof rgb.a === 'number' && Number.isFinite(rgb.a) ? Math.max(0, Math.min(1, rgb.a)) : 1;
    return `${base}${byteHex(a * 255)}`;
  }

  function handleInput(color: { rgb: RgbaColor | null }) {
    if (!color.rgb) return;
    const out = serialize(color.rgb, alpha);
    if (out === toPickerHex(value, alpha)) return;
    lastEmitted = out;
    onchange(out);
  }
</script>

<div class="cp-field" class:is-compact={compact}>
  <ColorPicker
    bind:hex={pickerHex}
    {label}
    isAlpha={alpha}
    {components}
    position="responsive"
    sliderDirection="horizontal"
    textInputModes={['hex', 'rgb', 'hsv']}
    texts={pickerTexts}
    swatches={SWATCHES}
    onInput={handleInput}
  />
</div>
