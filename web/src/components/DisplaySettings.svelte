<script lang="ts">
  import Icon from '@iconify/svelte';
  import { DEFAULT_HUE, resetHue, setAutoHue, setHue, theme } from '../lib/theme.svelte';

  let open = $state(false);
  let wrap: HTMLDivElement;

  function onDocDown(e: PointerEvent): void {
    if (open && wrap && !wrap.contains(e.target as Node)) open = false;
  }

  function onKey(e: KeyboardEvent): void {
    if (e.key === 'Escape') open = false;
  }
</script>

<svelte:window onpointerdown={onDocDown} onkeydown={onKey} />

<div class="relative" bind:this={wrap}>
  <button
    class="btn-plain scale-animation h-11 w-11 rounded-lg active:scale-90"
    class:current-theme-btn={open}
    aria-label="主题色设置"
    title="主题色"
    onclick={() => (open = !open)}
  >
    <Icon icon="material-symbols:palette-outline" width="20" />
  </button>

  <div
    id="display-setting"
    class="float-panel right-0 top-11 w-80 max-w-[calc(100vw-24px)] px-4 py-4"
    class:float-panel-closed={!open}
    inert={!open}
    role="dialog"
    aria-label="主题色设置"
  >
    <div class="mb-3 flex flex-row items-center justify-between gap-2">
      <div class="display-title relative ml-3 flex items-center gap-2 text-lg font-bold">
        主题色
        <button
          class="btn-regular h-7 w-7 rounded-md active:scale-90"
          class:opacity-0={theme.hue === DEFAULT_HUE}
          class:pointer-events-none={theme.hue === DEFAULT_HUE}
          tabindex={theme.hue === DEFAULT_HUE ? -1 : 0}
          aria-label="恢复默认主题色"
          title="恢复默认主题色"
          onclick={resetHue}
        >
          <Icon icon="fa6-solid:arrow-rotate-left" width="14" />
        </button>
      </div>
      <div class="flex gap-1">
        <div class="flex h-7 w-10 items-center justify-center rounded-md bg-[var(--btn-regular-bg)] text-sm font-bold text-[var(--btn-content)]">
          {theme.hue}
        </div>
      </div>
    </div>

    <div class="h-6 w-full select-none rounded bg-[oklch(0.80_0.10_0)] px-1 dark:bg-[oklch(0.70_0.10_0)]">
      <input
        aria-label="主题色"
        type="range"
        min="0"
        max="360"
        step="5"
        class="hue-slider"
        value={theme.hue}
        oninput={(e) => setHue(Number((e.currentTarget as HTMLInputElement).value))}
      />
    </div>

    <div class="mt-3 flex items-center justify-between gap-3 border-t border-[var(--line-divider)] pt-3">
      <span class="text-[13px] text-[var(--text-75)]">主题色跟随当前灯效主色</span>
      <input
        type="checkbox"
        class="switch"
        aria-label="主题色跟随当前灯效主色"
        checked={theme.autoHue}
        onchange={(e) => setAutoHue((e.currentTarget as HTMLInputElement).checked)}
      />
    </div>
  </div>
</div>

<style>
  .display-title::before {
    content: "";
    position: absolute;
    left: -0.75rem;
    top: 0.33rem;
    width: 4px;
    height: 1rem;
    border-radius: 0.375rem;
    background: var(--primary);
  }
</style>
