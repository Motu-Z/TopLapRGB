<script lang="ts">
  import Icon from '@iconify/svelte';
  import {
    app,
    effectOf,
    moveLayerDown,
    moveLayerUp,
    removeLayer,
    selectLayer,
    toggleLayerVisible,
  } from '../lib/store.svelte';
  import { BLEND_LABEL, effectGradient } from '../lib/meta';

  const layers = $derived(app.state?.layers ?? []);
  const rows = $derived(layers.map((layer, i) => ({ layer, i })).reverse());
</script>

<section class="card-base p-4 sm:p-5" aria-label="图层叠加">
  <div class="mb-3 flex items-center gap-3">
    <h2 class="sec-title ml-3">图层叠加</h2>
    <span class="count-badge">{layers.length}</span>
  </div>

  <div class="flex flex-col gap-2">
    {#each rows as row (row.layer.id)}
      {@const L = row.layer}
      {@const fx = effectOf(L.effect)}
      <div
        class="layer-row"
        class:sel={L.id === app.selected}
        class:off={!L.visible}
        role="button"
        tabindex="0"
        aria-pressed={L.id === app.selected}
        onclick={() => selectLayer(L.id)}
        onkeydown={(e) => {
          if (e.key === 'Enter' || e.key === ' ') {
            e.preventDefault();
            selectLayer(L.id);
          }
        }}
      >
        <button
          class="layer-btn"
          title={L.visible ? '隐藏图层' : '显示图层'}
          aria-label={L.visible ? '隐藏图层' : '显示图层'}
          aria-pressed={L.visible}
          onclick={(e) => {
            e.stopPropagation();
            toggleLayerVisible(L);
          }}
        >
          <Icon
            icon={L.visible ? 'material-symbols:visibility-outline' : 'material-symbols:visibility-off-outline'}
            width="18"
          />
        </button>
        <span class="layer-bar" style="background-image: {effectGradient(fx)}"></span>
        <span class="min-w-0 flex-1 text-left">
          <span class="block truncate text-[13px] font-semibold leading-tight">{fx?.name || L.effect}</span>
          <span class="mt-0.5 block truncate text-[11.5px] text-[var(--text-50)]">
            {row.i === 0 ? '主层' : '叠加'} · {BLEND_LABEL[L.blend] || L.blend} · {Math.round(L.opacity * 100)}%
          </span>
        </span>
        <span class="layer-acts">
          <button
            class="layer-btn"
            title="上移"
            aria-label="上移图层"
            disabled={row.i >= layers.length - 1}
            onclick={(e) => {
              e.stopPropagation();
              moveLayerUp(L);
            }}
          >
            <Icon icon="material-symbols:arrow-upward" width="16" />
          </button>
          <button
            class="layer-btn"
            title="下移"
            aria-label="下移图层"
            disabled={row.i <= 0}
            onclick={(e) => {
              e.stopPropagation();
              moveLayerDown(L);
            }}
          >
            <Icon icon="material-symbols:arrow-downward" width="16" />
          </button>
          <button
            class="layer-btn danger"
            title="删除图层"
            aria-label="删除图层"
            onclick={(e) => {
              e.stopPropagation();
              removeLayer(L);
            }}
          >
            <Icon icon="material-symbols:delete-outline" width="17" />
          </button>
        </span>
      </div>
    {/each}
  </div>
</section>

<style>
  .count-badge {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    min-width: 22px;
    height: 22px;
    padding: 0 7px;
    border-radius: 0.45rem;
    background: var(--btn-regular-bg);
    color: var(--btn-content);
    font-size: 12px;
    font-weight: 700;
  }
  .layer-row {
    display: flex;
    align-items: center;
    gap: 9px;
    padding: 7px 8px;
    border-radius: 0.85rem;
    background: color-mix(in oklch, var(--btn-regular-bg) 55%, transparent);
    cursor: pointer;
    outline: none;
    transition: background-color 0.16s, box-shadow 0.16s;
  }
  .layer-row:hover {
    background: var(--btn-regular-bg);
  }
  .layer-row:focus-visible {
    box-shadow: 0 0 0 2px var(--primary);
  }
  .layer-row.sel {
    background: var(--btn-plain-bg-hover);
    box-shadow: inset 0 0 0 1px color-mix(in oklch, var(--primary) 55%, transparent);
  }
  .layer-row.off .layer-bar,
  .layer-row.off .min-w-0 {
    opacity: 0.45;
  }
  .layer-bar {
    width: 5px;
    align-self: stretch;
    border-radius: 99px;
    flex: none;
  }
  .layer-acts {
    display: inline-flex;
    align-items: center;
    gap: 1px;
    flex: none;
  }
  .layer-btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 28px;
    height: 28px;
    border: 0;
    border-radius: 0.55rem;
    background: transparent;
    color: var(--text-50);
    transition: background-color 0.15s, color 0.15s, opacity 0.15s;
  }
  .layer-btn:hover:not(:disabled) {
    background: var(--btn-regular-bg-hover);
    color: var(--text-90);
  }
  .layer-btn.danger:hover:not(:disabled) {
    background: color-mix(in oklch, var(--danger) 16%, transparent);
    color: var(--danger);
  }
  .layer-btn:disabled {
    opacity: 0.22;
    cursor: default;
  }
</style>
