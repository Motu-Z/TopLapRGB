<script lang="ts">
  import ColorField from './ColorField.svelte';
  import KeyboardCanvas from './KeyboardCanvas.svelte';
  import type { FirmwarePresetOptions } from '../lib/api';
  import { canonicalZoneLabel, pctFill, visibleZonesOf } from '../lib/meta';
  import { store } from '../lib/store.svelte';
  import type { FirmwarePreset, RgbColor } from '../lib/types';

  const DEFAULT_FW_PALETTE = ['#ff0000', '#ff8000', '#ffff00', '#00ff00', '#00ffff', '#0000ff', '#ff00ff'];
  // 固件只有 4 个速度档位，对应回读值 2/5/8/10。
  const FW_SPEED_LEVELS = [2, 5, 8, 10] as const;

  let { preset }: { preset: FirmwarePreset } = $props();

  function rgbHex(c: RgbColor): string {
    const part = (v: number) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0');
    return `#${part(c.r)}${part(c.g)}${part(c.b)}`;
  }

  let busy = $state(false);
  let draftKey = '';
  let fwBrightness = $state(100);
  let fwSpeedLevel = $state(2);
  let fwDirection = $state(0);
  let fwColors = $state<string[]>(['#ff0000']);

  const fw = $derived(store.firmware);
  const isActivePreset = $derived(fw?.activePreset === preset.id);
  const directionOptions = $derived.by(() => {
    const kind = preset.directionKind;
    if (kind === 'Binary') return [{ value: 0, label: store.t('fwDirRandom') }, { value: 1, label: store.t('fwDirKey') }];
    if (kind === 'Wave4') return [
      { value: 1, label: store.t('fwDirRight') }, { value: 2, label: store.t('fwDirLeft') },
      { value: 3, label: store.t('fwDirUp') }, { value: 4, label: store.t('fwDirDown') },
    ];
    return [];
  });
  const visibleZones = $derived(visibleZonesOf(store.layout?.zones, store.keys));
  const paintCount = $derived((() => { void store.paintVersion; return store.paintMap.size; })());

  $effect(() => {
    const activeId = isActivePreset ? preset.id : '';
    const params = isActivePreset ? fw?.currentParams ?? null : null;
    const key = `${activeId}|${preset.id}|${JSON.stringify(params)}`;
    if (key === draftKey) return;
    draftKey = key;
    fwBrightness = Math.max(0, Math.min(100, Math.round(params?.brightness ?? 100)));
    fwSpeedLevel = Math.max(1, Math.min(4, Math.floor((Math.round(params?.speed ?? 5) + 2) / 3)));
    fwDirection = params?.direction ?? (preset.directionKind === 'Wave4' ? 1 : 0);
    const palette = (params?.colors ?? []).map(rgbHex);
    if (preset.colorBehavior === 'Single') fwColors = [palette[0] ?? '#ff0000'];
    else if (preset.colorBehavior === 'Palette7') fwColors = palette.length ? palette.slice(0, 7) : [...DEFAULT_FW_PALETTE];
  });

  function presetOptions(): FirmwarePresetOptions {
    const options: FirmwarePresetOptions = { brightness: fwBrightness };
    if (preset.hasSpeed) options.speed = FW_SPEED_LEVELS[fwSpeedLevel - 1];
    if (preset.directionKind !== 'None') options.direction = fwDirection;
    if (preset.editableColor) options.colors = preset.colorBehavior === 'Single' ? fwColors.slice(0, 1) : fwColors.slice(0, 7);
    return options;
  }

  async function apply(persist: boolean) {
    if (busy) return;
    busy = true;
    const write = persist && !!fw?.canWritePersist;
    const err = preset.isCustom
      ? await store.saveFirmwareFrame(write)
      : await store.switchFirmwarePreset(preset.id, write, presetOptions());
    busy = false;
    if (!err) store.toast(write ? store.t('fwWriteDone') : store.t('fwPreviewApplied'));
  }

  function setFwColor(index: number, hex: string) {
    fwColors = fwColors.map((c, i) => (i === index ? hex : c));
  }

  function addFwColor() {
    if (fwColors.length < 7) fwColors = [...fwColors, '#ffffff'];
  }

  function removeFwColor(index: number) {
    if (fwColors.length > 1) fwColors = fwColors.filter((_, i) => i !== index);
  }
</script>

{#if preset.isCustom}
  {#if store.fwPaintActive}
    <p class="fw-note">{store.t('fwPaintHint')}</p>
    <div class="board-well">
      <KeyboardCanvas mode="board" />
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('brushColor')}</span>
      <div class="set-control">
        <ColorField value={store.brush} label={store.t('brushColor')} onchange={(hex) => (store.brush = hex)} />
      </div>
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('eraser')}</span>
      <div class="set-control">
        <button type="button" class="md-switch" role="switch" aria-checked={store.erase} aria-label={store.t('eraser')} onclick={() => (store.erase = !store.erase)}></button>
      </div>
    </div>
    <div class="zone-quick-bar">
      {#each visibleZones as z (z.id)}
        <button type="button" onclick={() => store.fillZone(z.id)}>{canonicalZoneLabel(z.name, z.id, store.lang)}</button>
      {/each}
      <button type="button" onclick={() => store.fillZone('all')}>{store.t('allBtn')}</button>
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('paintedPrefix')}{paintCount}{store.t('paintedSuffix')}</span>
      <div class="set-control">
        <button type="button" class="btn-text danger" onclick={() => store.clearPaint()}>{store.t('clearPaint')}</button>
      </div>
    </div>
  {:else}
    <p class="set-note">{store.t('fwPaintHint')}</p>
  {/if}
{:else}
  <div class="set-row">
    <span class="set-label">{store.t('fwBrightness')}</span>
    <div class="set-control">
      <div class="slider-wrap">
        <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={fwBrightness} style={pctFill(fwBrightness, 0, 100)} aria-label={store.t('fwBrightness')} disabled={busy} />
        <span class="slider-val">{fwBrightness}%</span>
      </div>
    </div>
  </div>
  {#if preset.hasSpeed}
    <div class="set-row">
      <span class="set-label">{store.t('fwSpeed')}</span>
      <div class="set-control">
        <div class="segmented" data-cols="4" role="group" aria-label={store.t('fwSpeed')}>
          {#each FW_SPEED_LEVELS as _, i}
            <button type="button" class="seg-pill" class:is-current={fwSpeedLevel === i + 1} disabled={busy} onclick={() => (fwSpeedLevel = i + 1)}>{i + 1}</button>
          {/each}
        </div>
      </div>
    </div>
  {/if}
  {#if directionOptions.length}
    <div class="set-row">
      <span class="set-label">{store.t('fwDirection')}</span>
      <div class="set-control">
        <div class="segmented" data-cols={directionOptions.length} role="group" aria-label={store.t('fwDirection')}>
          {#each directionOptions as opt (opt.value)}
            <button type="button" class="seg-pill" class:is-current={fwDirection === opt.value} disabled={busy} onclick={() => (fwDirection = opt.value)}>{opt.label}</button>
          {/each}
        </div>
      </div>
    </div>
  {/if}
  {#if preset.editableColor}
    <div class="set-row">
      <span class="set-label">{store.t('fwColors')}</span>
      <div class="set-control">
        <div class="palette-row">
          {#each fwColors as c, i (i)}
            <span class="swatch-chip">
              <ColorField value={c} compact label={`${store.t('fwColors')} ${i + 1}`} onchange={(hex) => setFwColor(i, hex)} />
              {#if preset.colorBehavior === 'Palette7' && fwColors.length > 1}
                <button type="button" class="swatch-remove" aria-label={store.t('removeColor')} onclick={() => removeFwColor(i)}>×</button>
              {/if}
            </span>
          {/each}
          {#if preset.colorBehavior === 'Palette7' && fwColors.length < 7}
            <button type="button" class="icon-btn" title={store.t('addColor')} aria-label={store.t('addColor')} onclick={addFwColor}>
              <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>
            </button>
          {/if}
        </div>
      </div>
    </div>
  {/if}
{/if}

<div class="fw-actions">
  <button type="button" class="set-btn" disabled={busy} title={store.t('fwPreviewHint')} onclick={() => apply(false)}>{store.t('fwPreviewAction')}</button>
  {#if fw?.canWritePersist}
    <button type="button" class="set-btn primary" disabled={busy} title={store.t('fwWriteHint')} onclick={() => apply(true)}>{store.t('fwWriteAction')}</button>
  {/if}
</div>
