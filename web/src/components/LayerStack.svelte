<script lang="ts">
  import { BLEND_MAP, EFFECT_NAME_EN, layerStyle } from '../lib/meta';
  import { gradCss, layerSwatchPalette } from '../lib/effects';
  import { store } from '../lib/store.svelte';

  let collapsed = $state(false);
</script>

<section class="console-block" class:is-collapsed={collapsed} aria-label={store.t('layersTitle')}>
  <div class="console-head">
    <div class="sec-heading-btn">
      <h2 class="sec-heading">{store.t('layersTitle')}</h2>
      <button type="button" class="sec-collapse-btn" aria-expanded={!collapsed} aria-label="折叠或展开" onclick={() => collapsed = !collapsed}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
      </button>
    </div>
  </div>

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
</section>
