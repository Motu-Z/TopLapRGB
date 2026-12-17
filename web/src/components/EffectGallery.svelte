<script lang="ts">
  import Icon from '@iconify/svelte';
  import { app, addOverlay, setMainEffect, supports } from '../lib/store.svelte';
  import { EFFECT_GROUP, EFFECT_ICON, GROUPS, effectGradient } from '../lib/meta';
  import type { EffectDef } from '../lib/types';

  const supported = $derived((app.effects || []).filter((e) => supports(e.minCap)));
  const groupOf = (fx: EffectDef) => EFFECT_GROUP[fx.id] || 'other';
  const tabs = $derived(GROUPS.filter((g) => g.id === 'all' || supported.some((e) => groupOf(e) === g.id)));
  const mainEffect = $derived(app.state?.layers?.[0]?.effect || '');
  const blocks = $derived.by(() => {
    const gid = app.ui.group;
    const targets = gid === 'all' ? GROUPS.filter((g) => g.id !== 'all') : GROUPS.filter((g) => g.id === gid);
    return targets
      .map((g) => ({ ...g, list: supported.filter((e) => groupOf(e) === g.id) }))
      .filter((g) => g.list.length > 0);
  });

  function setGroup(id: string): void {
    app.ui.group = id;
  }
</script>

<section class="card-base p-5 sm:p-6" aria-label="灯效库">
  <div class="mb-4 flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
    <h2 class="sec-title ml-3">灯效库</h2>
    <div class="flex flex-wrap items-center gap-0.5" role="tablist" aria-label="灯效分类">
      {#each tabs as g (g.id)}
        <button
          class="cat-chip"
          class:on={app.ui.group === g.id}
          role="tab"
          aria-selected={app.ui.group === g.id}
          onclick={() => setGroup(g.id)}
        >
          {g.name}
        </button>
      {/each}
    </div>
  </div>

  {#each blocks as blk (blk.id)}
    <div class="mb-5 last:mb-0">
      <h3 class="mb-2 pl-0.5 text-[13px] font-semibold text-[var(--text-50)]">{blk.name}</h3>
      <div class="fx-grid">
        {#each blk.list as fx (fx.id)}
          {@const grad = effectGradient(fx)}
          <div class="fx-card" class:on={mainEffect === fx.id}>
            <button class="fx-main" title={`设为主灯效：${fx.name}`} onclick={() => setMainEffect(fx.id)}>
              <span class="fx-tile" style="background-image: {grad}">
                <Icon icon={EFFECT_ICON[fx.id] || 'material-symbols:auto-awesome'} width="19" />
              </span>
              <span class="fx-name">{fx.name}</span>
            </button>
            <button
              class="fx-plus"
              title="叠加到当前灯效之上"
              aria-label={`叠加${fx.name}`}
              onclick={() => addOverlay(fx.id)}
            >
              <Icon icon="material-symbols:add" width="18" />
            </button>
            <span class="fx-bar" style="background-image: {grad}"></span>
          </div>
        {/each}
      </div>
    </div>
  {/each}
</section>

<style>
  .cat-chip {
    height: 30px;
    padding: 0 12px;
    border: 0;
    border-radius: 0.55rem;
    background: transparent;
    color: var(--text-50);
    font-size: 13px;
    font-weight: 500;
    white-space: nowrap;
    transition: background-color 0.16s, color 0.16s;
  }
  .cat-chip:hover {
    background: var(--btn-plain-bg-hover);
    color: var(--primary);
  }
  .cat-chip.on {
    background: var(--btn-plain-bg-hover);
    color: var(--primary);
    font-weight: 600;
  }
  .fx-grid {
    display: grid;
    grid-template-columns: repeat(auto-fill, minmax(152px, 1fr));
    gap: 10px;
  }
  .fx-card {
    position: relative;
    overflow: hidden;
    border-radius: 0.95rem;
    background: var(--btn-regular-bg);
    transition: background-color 0.18s, box-shadow 0.18s;
  }
  .fx-card:hover {
    background: var(--btn-regular-bg-hover);
  }
  .fx-card.on {
    background: color-mix(in oklch, var(--primary) 12%, var(--card-bg));
    box-shadow: inset 0 0 0 1.5px var(--primary);
  }
  .fx-main {
    display: flex;
    align-items: center;
    gap: 10px;
    width: 100%;
    padding: 10px 34px 12px 10px;
    border: 0;
    background: none;
    text-align: left;
  }
  .fx-tile {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 34px;
    height: 34px;
    flex: none;
    border-radius: 0.65rem;
    color: #fff;
    box-shadow: inset 0 0 0 1px rgba(255, 255, 255, 0.18), 0 3px 8px -3px rgba(0, 0, 0, 0.32);
  }
  .fx-name {
    font-size: 13px;
    font-weight: 600;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .fx-plus {
    position: absolute;
    top: 50%;
    right: 7px;
    transform: translateY(-50%);
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 24px;
    height: 24px;
    border: 0;
    border-radius: 0.55rem;
    background: transparent;
    color: var(--text-50);
    opacity: 0.6;
    transition: opacity 0.15s, background-color 0.15s, color 0.15s;
  }
  .fx-card:hover .fx-plus,
  .fx-plus:focus-visible {
    opacity: 1;
  }
  .fx-plus:hover {
    background: var(--btn-regular-bg-active);
    color: var(--primary);
  }
  .fx-bar {
    position: absolute;
    left: 0;
    right: 0;
    bottom: 0;
    height: 3px;
    opacity: 0.9;
  }
</style>
