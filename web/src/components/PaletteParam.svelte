<script lang="ts">
  import Icon from '@iconify/svelte';
  import ColorPicker from './ColorPicker.svelte';
  import { DEFAULT_PALETTE, getPalette } from '../lib/meta';
  import { setPalette } from '../lib/store.svelte';
  import type { LayerState, ParamDef } from '../lib/types';

  let { layer, p }: { layer: LayerState; p: ParamDef } = $props();

  const arr = $derived(getPalette(layer.params?.[p.key] ?? p.default, p));
  const maxC = $derived(Math.min(6, Number(p.max) || 6));
  const minC = $derived(Math.max(2, Number(p.min) || 2));

  function setAt(idx: number, hex: string): void {
    const next = [...arr];
    next[idx] = hex;
    setPalette(layer, p, next);
  }
  function add(): void {
    if (arr.length >= maxC) return;
    setPalette(layer, p, [...arr, DEFAULT_PALETTE[arr.length % DEFAULT_PALETTE.length]]);
  }
  function remove(): void {
    if (arr.length <= minC) return;
    setPalette(layer, p, arr.slice(0, -1));
  }
</script>

<div class="py-1">
  <div class="mb-2 flex items-center justify-between gap-2">
    <span class="text-[12.5px] text-[var(--text-75)]">{p.label}</span>
    <div class="flex items-center gap-1.5">
      <button
        class="btn-regular h-7 w-7 rounded-lg"
        title="添加颜色"
        aria-label="添加颜色"
        disabled={arr.length >= maxC}
        onclick={add}
      >
        <Icon icon="material-symbols:add" width="16" />
      </button>
      <button
        class="btn-regular h-7 w-7 rounded-lg"
        title="删除末尾颜色"
        aria-label="删除颜色"
        disabled={arr.length <= minC}
        onclick={remove}
      >
        <Icon icon="material-symbols:remove" width="16" />
      </button>
    </div>
  </div>
  <div class="grid grid-cols-2 gap-2">
    {#each arr as c, idx (idx)}
      <div class="palette-item">
        <ColorPicker value={c} label={`${p.label} 颜色 ${idx + 1}`} small onchange={(hex) => setAt(idx, hex)} />
        <span class="truncate text-[11.5px] tabular-nums text-[var(--text-50)]">{c.toUpperCase()}</span>
      </div>
    {/each}
  </div>
</div>
