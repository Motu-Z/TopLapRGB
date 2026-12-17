<script lang="ts">
  import Icon from '@iconify/svelte';
  import { theme, setMode, type ThemeMode } from '../lib/theme.svelte';

  const SEQ: ThemeMode[] = ['light', 'dark', 'auto'];
  const LABELS: Record<ThemeMode, string> = { light: '浅色', dark: '深色', auto: '跟随系统' };
  const ICONS: Record<ThemeMode, string> = {
    light: 'material-symbols:wb-sunny-outline-rounded',
    dark: 'material-symbols:dark-mode-outline-rounded',
    auto: 'material-symbols:radio-button-partial-outline',
  };

  let open = $state(false);
  let wrap: HTMLDivElement;

  function showPanel(): void {
    open = true;
  }
  function hidePanel(): void {
    open = false;
  }
  function toggleScheme(): void {
    const i = SEQ.indexOf(theme.mode);
    setMode(SEQ[(i + 1) % SEQ.length]);
  }
  function onDocDown(e: PointerEvent): void {
    if (open && wrap && !wrap.contains(e.target as Node)) open = false;
  }
  function onKey(e: KeyboardEvent): void {
    if (e.key === 'Escape') open = false;
  }
</script>

<svelte:window onpointerdown={onDocDown} onkeydown={onKey} />

<div class="relative z-50" role="menu" tabindex="-1" bind:this={wrap} onmouseleave={hidePanel}>
  <button
    class="btn-plain scale-animation relative h-11 w-11 rounded-lg active:scale-90"
    aria-label="外观模式"
    title={`外观：${LABELS[theme.mode]}（点击切换）`}
    onclick={toggleScheme}
    onmouseenter={showPanel}
  >
    <span class="absolute flex" class:opacity-0={theme.mode !== 'light'}>
      <Icon icon={ICONS.light} width="20" />
    </span>
    <span class="absolute flex" class:opacity-0={theme.mode !== 'dark'}>
      <Icon icon={ICONS.dark} width="20" />
    </span>
    <span class="absolute flex" class:opacity-0={theme.mode !== 'auto'}>
      <Icon icon={ICONS.auto} width="20" />
    </span>
  </button>

  <div
    id="light-dark-panel"
    class="light-dark-panel"
    class:float-panel-closed={!open}
  >
    <div class="ld-panel card-base p-2">
      {#each SEQ as m}
        <button
          class="btn-plain scale-animation mb-0.5 flex h-9 w-full items-center justify-start whitespace-nowrap rounded-lg px-3 text-[14px] font-medium last:mb-0"
          class:current-theme-btn={theme.mode === m}
          role="menuitem"
          onclick={() => setMode(m)}
        >
          <Icon icon={ICONS[m]} width="20" />
          <span class="ml-3">{LABELS[m]}</span>
        </button>
      {/each}
    </div>
  </div>
</div>

<style>
  .light-dark-panel {
    position: absolute;
    top: 2.75rem;
    right: -0.5rem;
    z-index: 60;
    padding-top: 1.25rem;
    transition: transform 0.2s cubic-bezier(0.22, 1, 0.36, 1), opacity 0.18s ease;
  }
  .light-dark-panel.float-panel-closed {
    transform: translateY(-4px);
    opacity: 0;
    pointer-events: none;
  }
  .ld-panel {
    background: var(--float-panel-bg);
    border-radius: var(--radius-large);
    box-shadow: var(--shadow-float);
  }
  @media (max-width: 1023px) {
    .light-dark-panel {
      display: none;
    }
  }
</style>
