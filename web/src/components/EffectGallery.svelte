<script lang="ts">
  import { FX_ICONS } from '../lib/fx-icons';
  import { EFFECT_NAME_EN, GROUPS, effectDesc, effectGradient, groupOf } from '../lib/meta';
  import { store } from '../lib/store.svelte';
  import type { EffectDef } from '../lib/types';

  let collapsed = $state(false);

  const supported = $derived(store.effects.filter((fx) => store.isEffectSupported(fx)));
  const visibleGroups = $derived(GROUPS.filter((g) => g.id === 'all' || supported.some((f) => groupOf(f) === g.id)));
  const list = $derived(store.group === 'all' ? supported : supported.filter((f) => groupOf(f) === store.group));

  const fxName = (fx: EffectDef) => (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name);
</script>

<section class="console-block" class:is-collapsed={collapsed} aria-label={store.t('galleryTitle')}>
  <div class="console-head">
    <div class="sec-heading-btn">
      <h2 class="sec-heading">{store.t('galleryTitle')}</h2>
      <button type="button" class="sec-collapse-btn" aria-expanded={!collapsed} aria-label="折叠或展开" onclick={() => collapsed = !collapsed}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
      </button>
    </div>
    <div class="segmented wrap" role="group" aria-label="灯效分类">
      {#each visibleGroups as g (g.id)}
        <button type="button" class="seg-pill" class:is-current={store.group === g.id} onclick={() => store.group = g.id}>
          {store.lang === 'en' ? g.en : g.zh}
        </button>
      {/each}
    </div>
  </div>

  <div class="fx-grid">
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
        <div class="entry-trailing">
          <button
            type="button"
            class="icon-btn"
            aria-label={`叠加 ${name}`}
            title={`叠加为新图层：${name}`}
            onclick={(e) => { e.stopPropagation(); store.addOverlayLayer(fx.id); }}
          >
            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>
          </button>
        </div>
      </div>
    {/each}
  </div>
</section>
