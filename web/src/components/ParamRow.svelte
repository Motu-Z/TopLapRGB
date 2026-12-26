<script lang="ts">
  import CustomSelect from './CustomSelect.svelte';
  import ColorField from './ColorField.svelte';
  import { effectDefaultsPalette, parsePalette } from '../lib/effects';
  import { formatSliderValue, PALETTE_FALLBACK, PALETTE_MAX, PALETTE_MIN, pctFill } from '../lib/meta';
  import { nearestPresetColor, PRESET_COLORS } from '../lib/color';
  import { store } from '../lib/store.svelte';
  import type { EffectDef, EffectParamSupport, LayerState, ParamDef } from '../lib/types';

  let {
    def,
    layer,
    fx,
    support = null,
    editable,
    onchange,
  }: {
    def: ParamDef;
    layer: LayerState;
    fx: EffectDef | null;
    support?: EffectParamSupport | null;
    editable: boolean;
    onchange: (key: string, value: string) => void;
  } = $props();

  const label = $derived(store.tt(def.label));
  const val = $derived(String(layer.params[def.key] ?? def.default ?? ''));
  const palette = $derived(def.kind === 'palette' ? parsePalette(val, effectDefaultsPalette(fx)) : []);

  function setPalette(next: string[]) {
    onchange(def.key, next.join(','));
  }

  function updatePaletteColor(idx: number, hex: string) {
    const next = [...palette];
    next[idx] = hex;
    setPalette(next);
  }

  function addPaletteColor() {
    const max = Math.min(PALETTE_MAX, Math.max(PALETTE_MIN, def.max ?? PALETTE_MAX));
    if (palette.length >= max) return;
    setPalette([...palette, PALETTE_FALLBACK[palette.length % PALETTE_FALLBACK.length]]);
  }

  function delPaletteColor(idx: number) {
    const min = Math.max(PALETTE_MIN, Math.min(PALETTE_MAX, def.min ?? PALETTE_MIN));
    if (palette.length <= min) return;
    setPalette(palette.filter((_, i) => i !== idx));
  }
</script>

{#if def.kind === 'enum'}
  {@const opts = def.options || []}
  {#if opts.length <= 4}
    <div class="insp-row stack">
      <span class="insp-label">{label}</span>
      <div class="segmented" data-cols={opts.length}>
        {#each opts as o}
          <button type="button" class="seg-pill" class:is-current={val === o} onclick={() => onchange(def.key, o)}>
            {store.tt(o, fx?.id, def.key)}
          </button>
        {/each}
      </div>
    </div>
  {:else}
    <div class="insp-row stack">
      <span class="insp-label">{label}</span>
      <CustomSelect
        compact
        value={val}
        disabled={!editable}
        ariaLabel={label}
        options={opts.map((o) => ({ value: o, label: store.tt(o, fx?.id, def.key) }))}
        onchange={(next) => onchange(def.key, next)}
      />
    </div>
  {/if}
{:else if def.kind === 'bool'}
  <div class="insp-row">
    <span class="insp-label">{label}</span>
    <div class="insp-control">
      <button type="button" class="md-switch" role="switch" aria-checked={val === 'true'} aria-label={label} onclick={() => onchange(def.key, val === 'true' ? 'false' : 'true')}></button>
    </div>
  </div>
{:else if def.kind === 'color'}
  <div class="insp-row" class:stack={support?.color === 'preset' && def.key === 'color'}>
    <span class="insp-label">
      {#if support?.color === 'preset' && def.key === 'color'}{label}{store.t('inspPresetColorsSuffix')}{:else}{label}{/if}
    </span>
    <div class="insp-control">
      {#if support?.color === 'preset' && def.key === 'color'}
        {@const currentPreset = nearestPresetColor(val)}
        <div class="preset-color-dots" role="group" aria-label={store.t('presetColors')}>
          {#each PRESET_COLORS as c}
            <button
              type="button"
              class="preset-color-dot"
              class:is-current={currentPreset === c}
              style={`background:${c}`}
              aria-label={c}
              aria-pressed={currentPreset === c}
              onclick={() => onchange(def.key, c)}
            ></button>
          {/each}
        </div>
      {:else}
        <ColorField value={val} alpha={def.key === 'bgColor'} label={label} onchange={(hex) => onchange(def.key, hex)} />
      {/if}
    </div>
  </div>
{:else if def.kind === 'palette'}
  {@const max = Math.min(PALETTE_MAX, Math.max(PALETTE_MIN, def.max ?? PALETTE_MAX))}
  {@const min = Math.max(PALETTE_MIN, Math.min(PALETTE_MAX, def.min ?? PALETTE_MIN))}
  <div class="insp-row stack">
    {#if def.label !== '调色盘'}
      <span class="insp-label">{label}</span>
    {/if}
    <div class="palette-row">
      {#each palette as c, i}
        <span class="swatch-chip">
          <ColorField value={c} compact label={`${label} ${i + 1}`} onchange={(hex) => updatePaletteColor(i, hex)} />
          {#if palette.length > min}
            <button type="button" class="swatch-remove" aria-label={store.t('removeColor')} onclick={() => delPaletteColor(i)}>×</button>
          {/if}
        </span>
      {/each}
      {#if palette.length < max}
        <button type="button" class="icon-btn" title={store.t('addColor')} aria-label={store.t('addColor')} onclick={addPaletteColor}>
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>
        </button>
      {/if}
    </div>
  </div>
{:else}
  {@const numV = parseFloat(val) || 0}
  {@const min = def.min ?? 0}
  {@const max = def.max ?? 100}
  {@const step = def.step ?? 1}
  <div class="insp-row">
    <span class="insp-label">{label}</span>
    <div class="slider-wrap">
      <input type="range" class="md-slider" min={min} max={max} {step} value={numV} disabled={!editable} style={pctFill(numV, min, max)} oninput={(e) => onchange(def.key, (e.currentTarget as HTMLInputElement).value)} />
      <span class="slider-val">{formatSliderValue(fx?.id, def, numV, store.lang)}</span>
    </div>
  </div>
{/if}
