<script lang="ts">
  import { BLEND_MAP, EFFECT_NAME_EN, isSimplifiedCaps, layerStyle } from '../lib/meta';
  import { gradCss, layerSwatchPalette } from '../lib/effects';
  import { BUILTIN_PRESETS, store } from '../lib/store.svelte';

  let collapsed = $state(false);
  let presetOpen = $state(false);
  let presetName = $state('');
  let presetWrapEl = $state<HTMLDivElement>();

  const builtinPresets = $derived(BUILTIN_PRESETS.filter((p) => store.isEffectSupported(store.effectOf(p.effect))));
  const isFirmwareMode = $derived(store.global.outputMode === 'firmware');
  const dev = $derived(store.active);
  const isNative = $derived(store.isNativeEffectDevice(dev));
  const simplified = $derived(isSimplifiedCaps(dev?.capabilities));
  const layerTitle = $derived(
    isFirmwareMode ? store.t('firmwareMode')
      : dev && !dev.capabilities.supportsLayers ? store.t('singleEffectTitle')
      : store.t('layersTitle')
  );

  function onDocClick(e: MouseEvent) {
    if (!presetOpen || !presetWrapEl) return;
    const path = typeof e.composedPath === 'function' ? e.composedPath() : [];
    if (!path.includes(presetWrapEl) && !presetWrapEl.contains(e.target as Node)) {
      presetOpen = false;
    }
  }

  function onKeydown(e: KeyboardEvent) {
    if (presetOpen && e.key === 'Escape') {
      presetOpen = false;
    }
  }

  function applyBuiltin(p: (typeof BUILTIN_PRESETS)[number]) {
    store.applyBuiltinPreset(p);
    presetOpen = false;
    store.showToast(store.t(p.nameKey));
  }

  function applyCustom(id: string) {
    const p = store.customPresets.find((x) => x.id === id);
    if (!p) return;
    store.applyCustomPreset(p);
    presetOpen = false;
    store.showToast(p.name);
  }

  function saveCurrentPreset() {
    store.saveCustomPreset(presetName);
    presetName = '';
    store.showToast(store.t('presetSaved'));
  }
</script>

<svelte:document onclick={onDocClick} onkeydown={onKeydown} />

<section class="console-block" class:is-collapsed={collapsed} aria-label={isFirmwareMode ? store.t('firmwareMode') : layerTitle}>
  <div class="console-head">
    <div class="sec-heading-btn">
      <h2 class="sec-heading">{layerTitle}</h2>
      <button type="button" class="sec-collapse-btn" aria-expanded={!collapsed} aria-label={store.t('toggleSection')} onclick={() => collapsed = !collapsed}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
      </button>
    </div>

    {#if !isFirmwareMode && !isNative}
      <div class="preset-menu-wrap" bind:this={presetWrapEl}>
        <button
          type="button"
          class="set-btn preset-trigger"
          aria-haspopup="true"
          aria-expanded={presetOpen}
          onclick={() => presetOpen = !presetOpen}
        >
          <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <path d="M19 21l-7-5-7 5V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z"/>
          </svg>
          <span>{store.t('presetsBtn')}</span>
        </button>

        {#if presetOpen}
          <div class="preset-popover" role="dialog" aria-label={store.t('presetsBtn')}>
            <div class="pp-group">
              <div class="pp-title">{store.t('presetHeading')}</div>
              {#each builtinPresets as p (p.id)}
                <button type="button" class="pp-item" onclick={() => applyBuiltin(p)}>
                  <span class="pp-name">{store.t(p.nameKey)}</span>
                  <span class="pp-meta">{store.t(p.metaKey)}</span>
                </button>
              {/each}
            </div>

            <div class="pp-group">
              <div class="pp-title">{store.t('customPresets')}</div>
              {#if store.customPresets.length}
                {#each store.customPresets as p (p.id)}
                  <div class="pp-custom-row">
                    <button type="button" class="pp-item" onclick={() => applyCustom(p.id)}>
                      <span class="pp-name">{p.name}</span>
                      <span class="pp-meta">{p.layers.length} {store.t('layersTitle')}</span>
                    </button>
                    <button type="button" class="icon-btn" title={store.t('del')} aria-label={store.t('del')} onclick={() => store.deleteCustomPreset(p.id)}>×</button>
                  </div>
                {/each}
              {:else}
                <p class="pp-empty">{store.t('noCustomPresets')}</p>
              {/if}

              <div class="pp-save">
                <input
                  type="text"
                  class="preset-input"
                  placeholder={store.t('presetName')}
                  aria-label={store.t('presetName')}
                  bind:value={presetName}
                  onkeydown={(e) => { if (e.key === 'Enter') saveCurrentPreset(); }}
                />
                <button type="button" class="set-btn primary" onclick={saveCurrentPreset}>{store.t('save')}</button>
              </div>
            </div>
          </div>
        {/if}
      </div>
    {/if}
  </div>

  {#if !simplified}
  {#if isFirmwareMode}
    <div class="card fw-mode-card">
      <div class="fw-mode-head">
        <div>
          <h3 class="fw-mode-title">{store.t('fwModeTitle')}</h3>
          <p class="fw-mode-sub">{store.t('firmwareNativeDesc')}</p>
        </div>
        <button type="button" class="set-btn primary" onclick={() => store.global.outputMode = 'software'}>
          {store.t('switchToSoftware')}
        </button>
      </div>
    </div>
  {:else}
    <div class="layer-list" class:insp-readonly={store.activeLinked}>
      {#each store.layers as layer, idx (layer.id)}
        {@const fx = store.effectOf(layer.fxId)}
        {@const isSingle = store.layers.length === 1}
        {@const role = idx === store.layers.length - 1 ? store.t('roleMain') : store.t('roleOverlay')}
        {@const blend = store.lang === 'en' ? BLEND_MAP[layer.blend].en : BLEND_MAP[layer.blend].zh}
        {@const stText = store.tt(layerStyle(layer, fx), fx?.id, 'style')}
        {@const title = isNative ? store.nativeEffectLabel(layer.fxId) : fx ? (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name) : layer.fxId}
        <div
          class="card entry-card"
          class:is-selected={layer.id === store.selectedId}
          class:is-hidden={!layer.enabled}
          role="button"
          tabindex="0"
          onclick={() => store.selectLayer(layer.id)}
          onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); store.selectLayer(layer.id); } }}
        >
          <span class="entry-swatch" style="background-image:{fx ? gradCss(layerSwatchPalette(layer, fx)) : 'none'}"></span>
          <div class="entry-copy">
            <h3 class="entry-title">{title}</h3>
            {#if !isNative}<p class="entry-meta">{isSingle ? `${role}${stText ? ` · ${stText}` : ''}` : `${role} · ${blend} · ${layer.opacity}%`}</p>{/if}
          </div>
          {#if !isNative}
          <div class="entry-trailing">
            <button type="button" class="icon-btn" aria-pressed={layer.enabled} title={layer.enabled ? store.t('layerHide') : store.t('layerShow')} aria-label={layer.enabled ? store.t('layerHide') : store.t('layerShow')} onclick={(e) => { e.stopPropagation(); store.toggleLayer(layer.id); }}>
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d={layer.enabled ? 'M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12z' : 'M3 3l18 18M10.6 10.6a2 2 0 0 0 2.8 2.8M6.5 6.8C4 8.5 2.5 12 2.5 12s3.5 6.5 9.5 6.5c1.8 0 3.4-.5 4.7-1.2M12 5.5c4.5 0 7.7 3.6 9.5 6.5-.5.9-1.3 2-2.4 3'} /><circle cx="12" cy="12" r={layer.enabled ? 3 : 0} /></svg>
            </button>
            {#if !isSingle}
              <button type="button" class="icon-btn" disabled={idx === 0} title={store.t('layerMoveUp')} aria-label={store.t('layerMoveUp')} onclick={(e) => { e.stopPropagation(); store.moveLayer(layer.id, -1); }}>
                <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 19V5M6 11l6-6 6 6"/></svg>
              </button>
              <button type="button" class="icon-btn" disabled={idx === store.layers.length - 1} title={store.t('layerMoveDown')} aria-label={store.t('layerMoveDown')} onclick={(e) => { e.stopPropagation(); store.moveLayer(layer.id, 1); }}>
                <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 5v14M6 13l6 6 6-6"/></svg>
              </button>
              <button type="button" class="icon-btn" title={store.t('layerDelete')} aria-label={store.t('layerDelete')} onclick={(e) => { e.stopPropagation(); store.removeLayer(layer.id); }}>
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M4.5 7h15M9.5 7V4.5h5V7M6.5 7l1 12.5h9l1-12.5"/></svg>
              </button>
            {/if}
          </div>
          {/if}
        </div>
      {/each}
    </div>
  {/if}
  {/if}
</section>
