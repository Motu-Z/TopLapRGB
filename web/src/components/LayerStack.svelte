<script lang="ts">
  import { BLEND_MAP, EFFECT_NAME_EN, layerStyle } from '../lib/meta';
  import { gradCss, layerSwatchPalette } from '../lib/effects';
  import { BUILTIN_PRESETS, store } from '../lib/store.svelte';

  let collapsed = $state(false);
  let presetOpen = $state(false);
  let presetName = $state('');
  let presetWrapEl = $state<HTMLDivElement>();
  let fwBusy = $state(false);

  const FW_CUSTOM_PRESET_ID = 'fw-51';
  const builtinPresets = $derived(BUILTIN_PRESETS.filter((p) => store.isEffectSupported(store.effectOf(p.effect))));
  const isFirmwareMode = $derived(store.global.outputMode === 'firmware');
  const fwPresets = $derived(store.firmware?.presets ?? []);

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
    store.showToast(store.lang === 'en' ? 'Preset saved.' : '已保存预设。');
  }

  async function applyFwPreset(presetId: string, persist = false) {
    if (fwBusy || !presetId) return;
    fwBusy = true;
    const err = await store.switchFirmwarePreset(presetId, persist);
    fwBusy = false;
    if (!err) store.showToast(persist ? store.t('fwSaveDone') : (store.lang === 'en' ? 'Preview applied.' : '已预览应用。'));
  }
</script>

<svelte:document onclick={onDocClick} onkeydown={onKeydown} />

<section class="console-block" class:is-collapsed={collapsed} aria-label={isFirmwareMode ? store.t('modeFirmware') : store.t('layersTitle')}>
  <div class="console-head">
    <div class="sec-heading-btn">
      <h2 class="sec-heading">{isFirmwareMode ? store.t('modeFirmware') : store.t('layersTitle')}</h2>
      <button type="button" class="sec-collapse-btn" aria-expanded={!collapsed} aria-label={store.lang === 'en' ? 'Toggle section' : '折叠或展开'} onclick={() => collapsed = !collapsed}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
      </button>
    </div>

    {#if !isFirmwareMode}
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
          <span>{store.lang === 'en' ? 'Presets' : '预设'}</span>
        </button>

        {#if presetOpen}
          <div class="preset-popover" role="dialog" aria-label={store.lang === 'en' ? 'Presets' : '预设'}>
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

  {#if isFirmwareMode}
    <div class="card fw-mode-card">
      <div class="fw-mode-head">
        <div>
          <h3 class="fw-mode-title">{store.lang === 'en' ? 'Firmware native presets' : '固件内置预设'}</h3>
          <p class="fw-mode-sub">
            {store.lang === 'en'
              ? 'Software layer stack is paused while running firmware-native mode.'
              : '当前为固件原生模式，软件图层栈已暂停。列表可见 fw-51「自定义画面」（写入仅保留当前一帧静态画面，断电重启行为待实机复验）。'}
          </p>
        </div>
        <button type="button" class="set-btn primary" onclick={() => store.global.outputMode = 'software'}>
          {store.lang === 'en' ? 'Switch to Software' : '切回软件接管'}
        </button>
      </div>

      {#if fwPresets.length}
        <div class="fw-preset-list">
          {#each fwPresets as fp (fp.id)}
            <div class="fw-preset-row" class:is-active={store.firmware?.activePreset === fp.id}>
              <div class="fw-preset-info">
                <span class="fw-preset-name">{fp.name}</span>
                <span class="fw-preset-tag">{fp.id === FW_CUSTOM_PRESET_ID ? (store.lang === 'en' ? 'Custom frame · fw-51' : '自定义画面 · fw-51') : (store.lang === 'en' ? `Built-in · ${fp.id}` : `固件内置 · ${fp.id}`)}</span>
              </div>
              <div class="fw-preset-actions">
                <button type="button" class="set-btn" disabled={fwBusy} onclick={() => applyFwPreset(fp.id, false)}>
                  {store.lang === 'en' ? 'Preview' : '预览应用'}
                </button>
                <button type="button" class="set-btn" disabled={fwBusy || !store.firmware?.canWritePersist} onclick={() => applyFwPreset(fp.id, true)}>
                  {store.lang === 'en' ? 'Save to Firmware' : '保存至固件'}
                </button>
              </div>
            </div>
          {/each}
        </div>
      {:else}
        <p class="pp-empty">{store.t('fwPresetUnavailable')}</p>
      {/if}
    </div>
  {:else}
    <div class="layer-list">
      {#each store.layers as layer, idx (layer.id)}
        {@const fx = store.effectOf(layer.fxId)}
        {@const isSingle = store.layers.length === 1}
        {@const role = idx === store.layers.length - 1 ? store.t('roleMain') : store.t('roleOverlay')}
        {@const blend = store.lang === 'en' ? BLEND_MAP[layer.blend].en : BLEND_MAP[layer.blend].zh}
        {@const stText = store.tt(layerStyle(layer, fx))}
        {@const title = fx ? (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name) : layer.fxId}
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
            <p class="entry-meta">{isSingle ? `${role}${stText ? ` · ${stText}` : ''}` : `${role} · ${blend} · ${layer.opacity}%`}</p>
          </div>
          <div class="entry-trailing">
            <button type="button" class="icon-btn" aria-pressed={layer.enabled} title={layer.enabled ? '隐藏图层' : '显示图层'} aria-label={layer.enabled ? '隐藏图层' : '显示图层'} onclick={(e) => { e.stopPropagation(); store.toggleLayer(layer.id); }}>
              <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d={layer.enabled ? 'M2.5 12S6 5.5 12 5.5 21.5 12 21.5 12 18 18.5 12 18.5 2.5 12 2.5 12z' : 'M3 3l18 18M10.6 10.6a2 2 0 0 0 2.8 2.8M6.5 6.8C4 8.5 2.5 12 2.5 12s3.5 6.5 9.5 6.5c1.8 0 3.4-.5 4.7-1.2M12 5.5c4.5 0 7.7 3.6 9.5 6.5-.5.9-1.3 2-2.4 3'} /><circle cx="12" cy="12" r={layer.enabled ? 3 : 0} /></svg>
            </button>
            {#if !isSingle}
              <button type="button" class="icon-btn" disabled={idx === 0} title="上移图层" aria-label="上移图层" onclick={(e) => { e.stopPropagation(); store.moveLayer(layer.id, -1); }}>
                <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 19V5M6 11l6-6 6 6"/></svg>
              </button>
              <button type="button" class="icon-btn" disabled={idx === store.layers.length - 1} title="下移图层" aria-label="下移图层" onclick={(e) => { e.stopPropagation(); store.moveLayer(layer.id, 1); }}>
                <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 5v14M6 13l6 6 6-6"/></svg>
              </button>
              <button type="button" class="icon-btn" title="删除图层" aria-label="删除图层" onclick={(e) => { e.stopPropagation(); store.removeLayer(layer.id); }}>
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M4.5 7h15M9.5 7V4.5h5V7M6.5 7l1 12.5h9l1-12.5"/></svg>
              </button>
            {/if}
          </div>
        </div>
      {/each}
    </div>
  {/if}
</section>
