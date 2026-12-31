<script lang="ts">
  import FirmwarePresetControls from './FirmwarePresetControls.svelte';
  import { fwPresetLabel } from '../lib/meta';
  import { store } from '../lib/store.svelte';
  import type { FirmwarePreset, RgbColor } from '../lib/types';

  const DEFAULT_SINGLE_COLOR = '#ff0000';

  const fw = $derived(store.firmware);
  const dev = $derived(store.active);
  const capable = $derived(store.isFirmwareCapable(dev));
  const presets = $derived(fw?.presets ?? []);
  const paused = $derived(store.lifecycle === 'Idle');
  const activePreset = $derived(presets.find((p) => p.id === fw?.activePreset) ?? null);
  let selectedId = $state<string | null>(null);
  const selected = $derived(presets.find((p) => p.id === selectedId) ?? activePreset ?? presets[0] ?? null);

  function rgbHex(c: RgbColor): string {
    const part = (v: number) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0');
    return `#${part(c.r)}${part(c.g)}${part(c.b)}`;
  }

  function singleColor(p: FirmwarePreset): string {
    if (p.colorBehavior !== 'Single') return '';
    const params = activePreset?.id === p.id ? fw?.currentParams ?? null : null;
    const palette = (params?.colors ?? []).map(rgbHex);
    return palette[0] ?? DEFAULT_SINGLE_COLOR;
  }

  function dirLabel(p: FirmwarePreset, dir: number): string {
    if (p.directionKind === 'Binary') return store.t(dir === 1 ? 'fwDirKey' : 'fwDirRandom');
    if (p.directionKind === 'Wave4') return store.t(dir === 2 ? 'fwDirLeft' : dir === 3 ? 'fwDirUp' : dir === 4 ? 'fwDirDown' : 'fwDirRight');
    return '';
  }

  function summaryText(p: FirmwarePreset): string {
    const active = activePreset?.id === p.id;
    const params = active ? fw?.currentParams ?? null : null;
    const parts: string[] = [];
    parts.push(active ? `${store.t('fwBrightness')} ${Math.max(0, Math.min(100, Math.round(params?.brightness ?? 100)))}%` : store.t('fwBrightness'));
    if (p.hasSpeed) {
      if (active) {
        const level = Math.max(1, Math.min(4, Math.floor((Math.round(params?.speed ?? 5) + 2) / 3)));
        parts.push(`${store.t('fwSpeed')} ${level}/4`);
      } else {
        parts.push(store.t('fwSpeed4'));
      }
    }
    if (p.directionKind !== 'None') {
      if (active) {
        const dir = params?.direction ?? (p.directionKind === 'Wave4' ? 1 : 0);
        parts.push(`${store.t('fwDirection')} ${dirLabel(p, dir)}`);
      } else {
        parts.push(store.t('fwDirection'));
      }
    }
    return parts.join(' · ');
  }

  function pickPreset(p: FirmwarePreset) {
    selectedId = p.id;
    if (p.isCustom && !store.fwPaintActive) store.selectFirmwareCustomPreset();
  }
</script>

<div class="card set-card">
  <h2>{store.t('setFwTitle')}</h2>
  {#if dev}
    <div class="set-row">
      <span class="set-label">{store.t('gDevice')}</span>
      <div class="set-control"><span class="set-sub">{store.deviceLabel(dev)}</span></div>
    </div>
  {/if}
  <div class="set-row">
    <span class="set-label">{store.t('gFwSupported')}</span>
    <div class="set-control"><span class="set-sub">{fw?.supported ? store.t('setFwConnected') : store.t('setFwNotAttached')}</span></div>
  </div>
  <div class="set-row">
    <span class="set-label">{store.t('gFwRead')}</span>
    <div class="set-control"><span class="set-sub">{fw?.canRead ? '✓' : '—'}</span></div>
  </div>
  <div class="set-row">
    <span class="set-label">{store.t('gFwPersist')}</span>
    <div class="set-control"><span class="set-sub">{fw?.canWritePersist ? '✓' : '—'}</span></div>
  </div>
  {#if paused}
    <p class="fw-note">{store.t('fwPausedNote')}</p>
  {/if}
</div>

{#if capable}
  <div class="card set-card">
    <h2>{store.t('fwPresetTitle')}</h2>
    {#if presets.length}
      <div class="fx-grid" class:insp-readonly={paused}>
        {#each presets as p (p.id)}
          {@const active = selected?.id === p.id}
          <div
            class="card entry-card"
            class:is-selected={active}
            role="button"
            tabindex="0"
            title={fwPresetLabel(p, store.lang)}
            onclick={() => pickPreset(p)}
            onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pickPreset(p); } }}
          >
            <span class="entry-swatch" aria-hidden="true">
              <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
                <rect x="6.5" y="6.5" width="11" height="11" rx="2" />
                <path d="M9.5 3v3.5M14.5 3v3.5M9.5 17.5V21M14.5 17.5V21M3 9.5h3.5M3 14.5h3.5M17.5 9.5H21M17.5 14.5H21" />
              </svg>
              {#if singleColor(p)}
                <span class="entry-color-dot" style={`background:${singleColor(p)}`}></span>
              {/if}
            </span>
            <div class="entry-copy">
              <h3 class="entry-title">{fwPresetLabel(p, store.lang)}</h3>
              <p class="entry-meta">{p.isCustom ? store.t('fwCustomFrame') : summaryText(p)}</p>
            </div>
          </div>
        {/each}
      </div>
    {:else}
      <p class="set-note">{store.t('fwPresetUnavailable')}</p>
    {/if}
  </div>

  {#if selected && !paused}
    <div class="card set-card">
      <h2>{fwPresetLabel(selected, store.lang)}</h2>
      <FirmwarePresetControls preset={selected} />
    </div>
  {/if}
{:else}
  <div class="card set-card">
    <p class="set-note">{store.t('fwNoDevice')}</p>
  </div>
{/if}
