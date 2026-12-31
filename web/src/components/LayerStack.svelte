<script lang="ts">
  import { BLEND_MAP, EFFECT_NAME_EN, isSimplifiedCaps, layerStyle } from '../lib/meta';
  import { FX_ICONS } from '../lib/fx-icons';
  import { store } from '../lib/store.svelte';
  import { ApiError, validateEffectPack } from '../lib/api';
  import { openContextMenu } from './ContextMenu.svelte';
  import type { ContextMenuItem, EffectPackValidationResult, LayerState } from '../lib/types';

  let collapsed = $state(false);
  let presetOpen = $state(false);
  let presetName = $state('');
  let presetWrapEl = $state<HTMLDivElement>();
  let packInput = $state<HTMLInputElement>();
  let packResult = $state<EffectPackValidationResult | null>(null);
  let packBusy = $state(false);

  const PACK_ERR_KEYS: Record<string, string> = {
    invalid_json: 'packErrJson',
    invalid_layers: 'packErrJson',
    invalid_format: 'packErrFormat',
    unsupported_schema: 'packErrVersion',
    invalid_schema_version: 'packErrVersion',
    pack_too_large: 'packErrTooLarge',
    no_valid_layers: 'packErrEmpty',
    too_many_layers: 'packErrLayers',
  };
  const PACK_USE_KEYS: Record<string, string> = {
    screen: 'packUseScreen', audio: 'packUseAudio', reactive: 'packUseReactive', telemetry: 'packUseTelemetry',
  };

  const dev = $derived(store.active);
  const isNative = $derived(store.isNativeEffectDevice(dev));
  const simplified = $derived(isSimplifiedCaps(dev?.capabilities));
  const layerTitle = $derived(
    dev && !dev.capabilities.supportsLayers ? store.t('singleEffectTitle') : store.t('layersTitle')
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

  function packFileName(name: string): string {
    const clean = name.trim().replace(/[\\/:*?"<>|]+/g, '_').replace(/\s+/g, ' ').slice(0, 60) || 'effect-pack';
    return clean.endsWith('.json') ? clean : clean + '.tlrpack.json';
  }

  function exportPack() {
    const fallback = store.t('packDefaultName');
    const json = store.exportEffectPack(fallback);
    let name = fallback;
    try {
      const parsed = JSON.parse(json) as { meta?: { name?: string } };
      if (parsed.meta?.name) name = parsed.meta.name;
    } catch { /* ignore */ }
    const blob = new Blob([json], { type: 'application/json' });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = packFileName(name);
    a.click();
    URL.revokeObjectURL(a.href);
    store.showToast(store.t('packExported'));
  }

  async function onPackFile(e: Event) {
    const inp = e.currentTarget as HTMLInputElement;
    const file = inp.files?.[0];
    inp.value = '';
    if (!file || packBusy) return;
    packResult = null;
    if (file.size > 512 * 1024) {
      store.showToast(store.t('packErrTooLarge'));
      return;
    }
    packBusy = true;
    try {
      const result = await validateEffectPack(await file.text());
      packResult = result;
      if (result.warnings.length) {
        const extra = result.warnings.length > 1 ? ` (+${result.warnings.length - 1})` : '';
        store.showToast(result.warnings[0] + extra);
      }
    } catch (err) {
      const key = err instanceof ApiError ? PACK_ERR_KEYS[err.code] : undefined;
      store.showToast(key ? store.t(key) : store.t('packImportFailed') + (err instanceof Error ? err.message : String(err)));
    } finally {
      packBusy = false;
    }
  }

  function applyPack() {
    if (!packResult) return;
    if (!store.applyEffectPack(packResult.pack)) {
      store.showToast(store.t('packApplyBlocked'));
      return;
    }
    store.showToast(store.t('packApplied'));
    packResult = null;
    presetOpen = false;
  }

  function savePackPreset() {
    if (!packResult) return;
    if (!store.saveEffectPackAsPreset(packResult.pack)) {
      store.showToast(store.t('packErrEmpty'));
      return;
    }
    store.showToast(store.t('packSavedPreset'));
    packResult = null;
    presetOpen = false;
  }

  function packUsesText(uses: string[]): string {
    return uses.map((u) => (PACK_USE_KEYS[u] ? store.t(PACK_USE_KEYS[u]) : u)).join(' · ');
  }

  function openLayerMenu(e: MouseEvent, layer: LayerState, idx: number) {
    e.preventDefault();
    e.stopPropagation();
    if (isNative) return;
    const single = store.layers.length === 1;
    const items: ContextMenuItem[] = [
      { label: layer.enabled ? store.t('layerHide') : store.t('layerShow'), action: () => store.toggleLayer(layer.id) },
      { label: store.t('layerMoveUp'), disabled: idx === 0, action: () => store.moveLayer(layer.id, -1) },
      { label: store.t('layerMoveDown'), disabled: idx === store.layers.length - 1, action: () => store.moveLayer(layer.id, 1) },
      { label: store.t('layerDelete'), danger: true, divider: true, disabled: single || store.activeLinked, action: () => store.removeLayer(layer.id) },
    ];
    openContextMenu(e.clientX, e.clientY, items);
  }
</script>

<svelte:document onclick={onDocClick} onkeydown={onKeydown} />

<section class="console-block" class:is-collapsed={collapsed} aria-label={layerTitle}>
  <div class="console-head layer-head">
    <div class="sec-heading-btn">
      <h2 class="sec-heading">{layerTitle}</h2>
      <button type="button" class="sec-collapse-btn" aria-expanded={!collapsed} aria-label={store.t('toggleSection')} onclick={() => collapsed = !collapsed}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
      </button>
    </div>

    {#if !isNative}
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
              <div class="pp-title">{store.t('customPresets')}</div>
              {#if store.customPresets.length}
                <div class="pp-list">
                  {#each store.customPresets as p (p.id)}
                    <div class="pp-row">
                      <button type="button" class="pp-item" onclick={() => applyCustom(p.id)}>
                        <span class="pp-name">{p.name}</span>
                        <span class="pp-meta">{p.layers.length} {store.t('layersTitle')}</span>
                      </button>
                      <button type="button" class="pp-del" title={store.t('del')} aria-label={store.t('del')} onclick={() => store.deleteCustomPreset(p.id)}>×</button>
                    </div>
                  {/each}
                </div>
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
                <button type="button" class="btn-text" onclick={saveCurrentPreset}>{store.t('save')}</button>
              </div>

              <div class="pp-pack">
                <div class="pp-pack-actions">
                  <button type="button" class="btn-text" onclick={exportPack}>{store.t('packExport')}</button>
                  <button type="button" class="btn-text" onclick={() => packInput?.click()} disabled={packBusy}>{store.t('packImport')}</button>
                </div>
                <input type="file" bind:this={packInput} accept="application/json,.json,.tlrpack.json" hidden onchange={onPackFile} />
                {#if packResult}
                  <div class="pp-pack-result">
                    <div class="pp-pack-head">
                      <span class="pp-name">{packResult.pack.meta.name}</span>
                      <span class="pp-meta">{packResult.pack.layers.length} {store.t('layersTitle')}</span>
                    </div>
                    {#if packResult.pack.uses.length}
                      <p class="pp-pack-uses">{packUsesText(packResult.pack.uses)}</p>
                    {/if}
                    {#if packResult.warnings.length}
                      <ul class="pp-pack-warn">
                        {#each packResult.warnings as w}
                          <li>{w}</li>
                        {/each}
                      </ul>
                    {/if}
                    <div class="pp-pack-actions">
                      <button type="button" class="btn-text pp-apply" onclick={applyPack}>{store.t('packApply')}</button>
                      <button type="button" class="btn-text" onclick={savePackPreset}>{store.t('packSavePreset')}</button>
                    </div>
                  </div>
                {/if}
              </div>
            </div>
          </div>
        {/if}
      </div>
    {/if}
  </div>

  {#if !simplified}
    <div class="layer-list" class:insp-readonly={store.activeLinked}>
      {#each store.layers as layer, idx (layer.id)}
        {@const fx = store.effectOf(layer.fxId)}
        {@const isSingle = store.layers.length === 1}
        {@const role = idx === store.layers.length - 1 ? store.t('roleMain') : store.t('roleOverlay')}
        {@const blend = store.lang === 'en' ? BLEND_MAP[layer.blend].en : BLEND_MAP[layer.blend].zh}
        {@const stText = store.tt(layerStyle(layer, fx), fx?.id, 'style')}
        {@const title = isNative ? store.nativeEffectLabel(layer.fxId) : fx ? (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name) : layer.fxId}
        {@const swatchIcon = FX_ICONS[layer.fxId] ?? FX_ICONS['static']}
        <div
          class="card entry-card"
          class:is-selected={layer.id === store.selectedId}
          class:is-hidden={!layer.enabled}
          role="button"
          tabindex="0"
          onclick={() => store.selectLayer(layer.id)}
          oncontextmenu={(e) => openLayerMenu(e, layer, idx)}
          onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); store.selectLayer(layer.id); } }}
        >
          <span class="entry-swatch" aria-hidden="true">
            {#if swatchIcon}
              <svg width="22" height="22" viewBox={`0 0 ${swatchIcon.width} ${swatchIcon.height}`} aria-hidden="true">{@html swatchIcon.body}</svg>
            {/if}
          </span>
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
</section>
