<script lang="ts">
  import { FX_ICONS } from '../lib/fx-icons';
  import { CUSTOM_PAINT_ID, EFFECT_NAME_EN, GROUPS, RK_FIRMWARE_DRIVER_ID, effectDesc, effectGradient, fwPresetLabel, groupOf, isSimplifiedCaps, nativeEffectName } from '../lib/meta';
  import { store, type PaintPreset } from '../lib/store.svelte';
  import type { EffectDef } from '../lib/types';

  let collapsed = $state(false);
  let fwBusy = $state(false);
  let fileInput = $state<HTMLInputElement>();

  const FACTORY_GROUP = { id: 'factory', zh: '内置', en: 'Built-in' };
  const FW_ICON: Record<string, string> = {
    'rk-1': 'static-solid',
    'rk-2': 'breathing',
    'rk-3': 'rainbow',
    'rk-4': 'reactive-key',
    'rk-5': 'rain',
    'rk-6': 'color-cycle',
    'rk-7': 'ripple',
    'rk-8': 'sparkle',
    'rk-9': 'scan',
    'rk-10': 'flow',
    'rk-11': 'wave',
    'rk-12': 'beam',
    'rk-13': 'audio-viz',
    'rk-14': 'vortex',
    'rk-15': 'meteor',
    'rk-16': 'aurora',
    'rk-18': 'power',
  };
  // 与软件效果同名的预设直接复用其渐变底色；其余用对应软件灯效的调色板。
  const FW_SOFT_FX: Record<string, string> = {
    'rk-1': 'static-solid',
    'rk-2': 'breathing',
    'rk-3': 'rainbow',
    'rk-4': 'reactive-key',
    'rk-5': 'rain',
    'rk-6': 'rainbow',
    'rk-7': 'ripple',
    'rk-8': 'sparkle',
    'rk-9': 'scan',
    'rk-10': 'flow',
    'rk-11': 'wave',
    'rk-12': 'beam',
    'rk-13': 'audio-viz',
    'rk-14': 'vortex',
    'rk-15': 'rainbow',
    'rk-16': 'fire',
  };
  const FW_GRADIENT: Record<string, string> = {
    'rk-18': 'linear-gradient(135deg,#9aa4ad,#5c6670)',
  };
  const fwGradient = (presetId: string): string =>
    FW_GRADIENT[presetId] ?? effectGradient(store.effectOf(FW_SOFT_FX[presetId] ?? 'static-solid'));
  const isRkFirmware = $derived(store.active?.driverId === RK_FIRMWARE_DRIVER_ID && (store.firmware?.presets.length ?? 0) > 0);
  const isFirmwareMode = $derived(isRkFirmware && store.lifecycle === 'Active' && store.active?.controlSource === 'Firmware');
  const isNative = $derived(store.isNativeEffectDevice());
  const simplified = $derived(isSimplifiedCaps(store.active?.capabilities));
  const nativeList = $derived.by(() => {
    const ne = store.active?.capabilities?.nativeEffects;
    if (!isNative || !ne) return [] as { id: string; name: string; label: string }[];
    const supported = new Set(store.active?.capabilities.supportedEffects || []);
    return Object.entries(ne)
      .filter(([id]) => supported.size === 0 || supported.has(id))
      .map(([id, label]) => ({ id, label, name: nativeEffectName(label, store.lang) }));
  });
  const supported = $derived(store.effects.filter((fx) => store.isEffectSupported(fx)));
  const softwareGroups = $derived(GROUPS.filter((g) =>
    g.id === 'all' || (g.id === 'custom' && !simplified && !isNative) || supported.some((f) => groupOf(f) === g.id)
  ));
  const fwPresets = $derived(isRkFirmware ? (store.firmware?.presets ?? []) : []);
  const visibleGroups = $derived(
    isNative ? [] : isFirmwareMode ? [FACTORY_GROUP] : fwPresets.length ? [...softwareGroups, FACTORY_GROUP] : softwareGroups
  );
  const activeGroup = $derived(visibleGroups.some((g) => g.id === store.group) ? store.group : (isFirmwareMode ? 'factory' : 'all'));
  const showFactory = $derived(activeGroup === 'factory');
  const showCustom = $derived(!isFirmwareMode && !isNative && !simplified && activeGroup === 'custom');
  const list = $derived((activeGroup === 'all' ? supported : supported.filter((f) => groupOf(f) === activeGroup)).filter((f) => f.id !== CUSTOM_PAINT_ID));

  const fxName = (fx: EffectDef) => (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name);
  const presetTag = (fp: { id: string; isCustom?: boolean }) =>
    fp.isCustom ? store.t('fwCustomFrame') : `${store.t('fwBuiltInPrefix')}${fp.id}`;

  async function applyFwPreset(presetId: string) {
    if (fwBusy || store.activeLinked) return;
    fwBusy = true;
    const err = await store.switchFirmwarePreset(presetId, false);
    fwBusy = false;
    if (!err) store.showToast(store.t('fwPresetApplied'));
  }

  function exportPaintPreset(p: PaintPreset) {
    const json = JSON.stringify({ format: 'toplaprgb-paint', version: 1, name: p.name, keyColors: p.keyColors }, null, 2);
    const url = URL.createObjectURL(new Blob([json], { type: 'application/json' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = `toplaprgb-paint-${p.name}.json`;
    a.click();
    URL.revokeObjectURL(url);
  }

  async function onImportFile(e: Event) {
    const input = e.currentTarget as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;
    const text = await file.text();
    if (!store.importPaintPresetJson(text)) store.toast(store.t('setProfileInvalid'));
  }
</script>

<section class="console-block" class:is-collapsed={collapsed} aria-label={store.t('galleryTitle')}>
  <div class="console-head">
    <div class="sec-heading-btn">
      <h2 class="sec-heading">{store.t('galleryTitle')}</h2>
      <button type="button" class="sec-collapse-btn" aria-expanded={!collapsed} aria-label={store.t('toggleSection')} onclick={() => collapsed = !collapsed}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
      </button>
    </div>
    {#if !isNative}
      <div class="segmented wrap" role="group" aria-label={store.t('galleryCategories')}>
        {#each visibleGroups as g (g.id)}
          <button
            type="button"
            class="seg-pill"
            class:is-current={activeGroup === g.id}
            onclick={() => store.group = g.id}
          >
            {store.lang === 'en' ? g.en : g.zh}
          </button>
        {/each}
      </div>
    {/if}
  </div>

  {#if isNative}
    <div class="fx-grid" class:insp-readonly={store.activeLinked}>
      {#each nativeList as item (item.id)}
        {@const fx = store.effectOf(item.id)}
        {@const active = store.selectedLayer?.fxId === item.id}
        {@const icon = FX_ICONS[item.id]}
        <div
          class="card entry-card"
          class:is-selected={active}
          role="button"
          tabindex="0"
          title={item.name}
          onclick={() => store.applyEffectToSelected(item.id)}
          onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); store.applyEffectToSelected(item.id); } }}
        >
          <span class="entry-swatch" style={fx ? `background-image:${effectGradient(fx)}` : ''} aria-hidden="true">
            {#if icon}
              <svg width="22" height="22" viewBox={`0 0 ${icon.width} ${icon.height}`} aria-hidden="true">{@html icon.body}</svg>
            {/if}
          </span>
          <div class="entry-copy">
            <h3 class="entry-title">{item.name}</h3>
          </div>
        </div>
      {/each}
    </div>
  {:else if showFactory}
    {#if fwPresets.length}
      <div class="fx-grid" class:insp-readonly={store.activeLinked}>
        {#each fwPresets as fp (fp.id)}
          {@const active = isFirmwareMode && store.firmware?.activePreset === fp.id}
          {@const icon = FX_ICONS[FW_ICON[fp.id] ?? 'static']}
          <div
            class="card entry-card"
            class:is-selected={active}
            role="button"
            tabindex="0"
            title={fwPresetLabel(fp, store.lang)}
            aria-busy={fwBusy}
            onclick={() => applyFwPreset(fp.id)}
            onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); applyFwPreset(fp.id); } }}
          >
            <span class="entry-swatch" style="background-image:{fwGradient(fp.id)}" aria-hidden="true">
              {#if icon}
                <svg width="22" height="22" viewBox={`0 0 ${icon.width} ${icon.height}`} aria-hidden="true">{@html icon.body}</svg>
              {/if}
            </span>
            <div class="entry-copy">
              <h3 class="entry-title">{fwPresetLabel(fp, store.lang)}</h3>
              <p class="entry-meta">{presetTag(fp)}</p>
            </div>
          </div>
        {/each}
      </div>
    {:else}
      <p class="pp-empty">{store.t('fwPresetUnavailable')}</p>
    {/if}
  {:else if showCustom}
    <div class="cp-panel">
      {#if !store.layers.some((l) => l.fxId === CUSTOM_PAINT_ID)}
        <p class="cp-empty">{store.t('customEmptyTitle')}</p>
      {/if}
      <div class="cp-actions">
        <button type="button" class="set-btn primary" onclick={() => store.createCustomPaintLayer()}>{store.t('newPaintLayerBtn')}</button>
        <button type="button" class="set-btn" onclick={() => fileInput?.click()}>{store.t('importLabel')}</button>
        <button type="button" class="set-btn" onclick={() => store.saveCurrentPaintPreset('')}>{store.t('savePaintPresetBtn')}</button>
        <input bind:this={fileInput} type="file" accept=".json,application/json" hidden onchange={onImportFile} />
      </div>
      {#if store.paintPresets.length}
        <div class="cp-list">
          {#each store.paintPresets as p (p.id)}
            <div class="cp-row">
              <span class="cp-name">{p.name}</span>
              <div class="cp-row-actions">
                <button type="button" class="btn-text" onclick={() => store.applyPaintPreset(p)}>{store.t('paintApply')}</button>
                <button type="button" class="btn-text" onclick={() => store.overlayPaintPreset(p)}>{store.t('paintOverlay')}</button>
                <button type="button" class="btn-text" onclick={() => exportPaintPreset(p)}>{store.t('exportLabel')}</button>
                <button type="button" class="btn-text danger" onclick={() => store.deletePaintPreset(p.id)}>{store.t('del')}</button>
              </div>
            </div>
          {/each}
        </div>
      {/if}
    </div>
  {:else}
    <div class="fx-grid" class:insp-readonly={store.activeLinked}>
      {#each list as fx (fx.id)}
        {@const active = store.selectedLayer?.fxId === fx.id}
        {@const name = fxName(fx)}
        {@const icon = FX_ICONS[fx.id]}
        <div
          class="card entry-card"
          class:is-selected={active}
          role="button"
          tabindex="0"
          title={name}
          onclick={() => store.applyEffectToSelected(fx.id)}
          onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); store.applyEffectToSelected(fx.id); } }}
        >
          <span class="entry-swatch" style="background-image:{effectGradient(fx)}" aria-hidden="true">
            {#if icon}
              <svg width="22" height="22" viewBox={`0 0 ${icon.width} ${icon.height}`} aria-hidden="true">{@html icon.body}</svg>
            {/if}
          </span>
          <div class="entry-copy">
            <h3 class="entry-title">{name}</h3>
            <p class="entry-meta">{effectDesc(fx, store.lang)}</p>
          </div>
          {#if store.active?.capabilities.supportsLayers && !simplified}
            <div class="entry-trailing">
              <button
                type="button"
                class="icon-btn"
                aria-label={`${store.t('overlayAddPrefix')}${name}`}
                title={`${store.t('overlayAddTitlePrefix')}${name}`}
                onclick={(e) => { e.stopPropagation(); store.addOverlayLayer(fx.id); }}
              >
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>
              </button>
            </div>
          {/if}
        </div>
      {/each}
    </div>
  {/if}
</section>

<style>
  .cp-panel { padding: 10px 12px 14px; }
  .cp-empty { margin: 0 0 12px; font-size: var(--text-body); color: var(--muted); }
  .cp-actions { display: flex; flex-wrap: wrap; gap: 8px; }
  .cp-list { margin-top: 12px; display: grid; gap: 6px; }
  .cp-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 8px 12px;
    border: 1px solid var(--line);
    border-radius: var(--radius-control);
  }
  .cp-name { font-size: var(--text-body); font-weight: 600; color: var(--ink); }
  .cp-row-actions { display: flex; flex-wrap: wrap; gap: 4px; }
</style>
