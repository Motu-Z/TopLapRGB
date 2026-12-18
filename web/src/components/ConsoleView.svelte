<script lang="ts">
  import KeyboardCanvas from './KeyboardCanvas.svelte';
  import EffectGallery from './EffectGallery.svelte';
  import LayerStack from './LayerStack.svelte';
  import Inspector from './Inspector.svelte';
  import { store } from '../lib/store.svelte';

  let boardCollapsed = $state(false);
  let sideEl = $state<HTMLElement>();
  let sideDocked = $state(false);

  $effect(() => {
    const el = sideEl;
    if (!el) return;
    const barHeight = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--bar-height')) || 0;
    const gap = 20;
    const sync = () => {
      sideDocked = window.innerWidth >= 1180 && el.scrollHeight + barHeight + 24 + gap <= window.innerHeight;
    };
    const observer = new ResizeObserver(sync);
    observer.observe(el);
    for (const child of el.children) observer.observe(child);
    window.addEventListener('resize', sync);
    sync();
    return () => {
      observer.disconnect();
      window.removeEventListener('resize', sync);
    };
  });
</script>

<section class="console-stage">
  <div class="console-inner">
    <div class="console-main">
      <section class="console-block" class:is-collapsed={boardCollapsed} aria-label={store.t('boardTitle')}>
        <div class="console-head">
          <div class="sec-heading-btn">
            <h2 class="sec-heading">{store.t('boardTitle')}</h2>
            <button type="button" class="sec-collapse-btn" aria-expanded={!boardCollapsed} aria-label="折叠或展开" onclick={() => boardCollapsed = !boardCollapsed}>
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
            </button>
          </div>
          <div class="console-tools">
            <div class="segmented" data-cols="3" role="group" aria-label="画布模式">
              <button type="button" class="seg-pill" class:is-current={store.boardMode === 'trigger'} onclick={() => store.setBoardMode('trigger')}>{store.t('modeTrigger')}</button>
              <button type="button" class="seg-pill" class:is-current={store.boardMode === 'paint'} disabled={!store.canPaint()} onclick={() => store.setBoardMode('paint')}>{store.t('modePaint')}</button>
              <button type="button" class="seg-pill" class:is-current={store.boardMode === 'mask'} disabled={!store.canMask()} onclick={() => store.setBoardMode('mask')}>{store.t('modeMask')}</button>
            </div>
            <span class="console-brush" hidden={store.boardMode !== 'paint'}>
              <input type="color" class="color-input" bind:value={store.brush} aria-label={store.t('brushColor')} />
              <button type="button" class="icon-btn" aria-pressed={store.erase} title={store.t('eraser')} onclick={() => store.erase = !store.erase}>
                <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"><path d="M8.5 20H20M4.6 15.4l6.3-6.3a2 2 0 0 1 2.8 0l4.6 4.6a2 2 0 0 1 0 2.8L14.6 20H9.9l-5.3-5.3a2 2 0 0 1 0-2.8z"/></svg>
              </button>
            </span>
            <span class="console-brush" hidden={store.boardMode !== 'mask'}>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('all')}>{store.t('maskAll')}</button>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('invert')}>{store.t('maskInvert')}</button>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('clear')}>{store.t('maskClear')}</button>
            </span>
          </div>
        </div>
        <div class="card board-card">
          <div class="board-well">
            <KeyboardCanvas mode="board" />
          </div>
        </div>
      </section>

      <EffectGallery />
      <LayerStack />
    </div>

    <aside class="console-side" class:is-docked={sideDocked} aria-label="灯效调节" bind:this={sideEl}>
      <Inspector />
    </aside>
  </div>
</section>
