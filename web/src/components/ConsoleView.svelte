<script lang="ts">
  import KeyboardCanvas from './KeyboardCanvas.svelte';
  import AuxPreview from './AuxPreview.svelte';
  import EffectGallery from './EffectGallery.svelte';
  import LayerStack from './LayerStack.svelte';
  import Inspector from './Inspector.svelte';
  import { store } from '../lib/store.svelte';

  const isAux = $derived(!!store.active?.capabilities.effectParams);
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
      <section class="console-block" class:is-collapsed={boardCollapsed} aria-label={isAux ? store.t('previewTitle') : store.t('boardTitle')}>
        <div class="console-head">
          <div class="sec-heading-btn">
            <h2 class="sec-heading">{isAux ? store.t('previewTitle') : store.t('boardTitle')}</h2>
            <button type="button" class="sec-collapse-btn" aria-expanded={!boardCollapsed} aria-label={store.t('toggleSection')} onclick={() => boardCollapsed = !boardCollapsed}>
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
            </button>
          </div>
          {#if !isAux}
          <div class="console-tools">
            {#if store.paintSessionActive}
              <span class="paint-session-badge">
                <span>{store.t('painting')}</span>
                <button type="button" class="btn-text" onclick={() => store.savePaintSession()}>{store.t('saveAndExit')}</button>
                <button type="button" class="btn-text danger" onclick={() => store.cancelPaintSession()}>{store.t('cancel')}</button>
              </span>
            {:else}
              <div class="segmented" data-cols="2" role="group" aria-label={store.t('canvasMode')}>
                <button type="button" class="seg-pill" class:is-current={store.boardMode === 'trigger'} onclick={() => store.setBoardMode('trigger')}>{store.t('modeTrigger')}</button>
                <button type="button" class="seg-pill" class:is-current={store.boardMode === 'mask'} disabled={!store.canMask()} onclick={() => store.setBoardMode('mask')}>{store.t('modeMask')}</button>
              </div>
            {/if}

            <span class="console-brush" hidden={store.boardMode !== 'mask'}>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('all')}>{store.t('maskAll')}</button>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('invert')}>{store.t('maskInvert')}</button>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('clear')}>{store.t('maskClear')}</button>
            </span>
          </div>
          {/if}
        </div>
        {#if isAux}
          <div class="card board-card">
            <AuxPreview />
          </div>
        {:else}
          <div class="card board-card">
            <div class="board-well">
              <KeyboardCanvas mode="board" />
            </div>
          </div>
        {/if}
      </section>

      <EffectGallery />
      <LayerStack />
    </div>

    <aside class="console-side" class:is-docked={sideDocked} aria-label={store.t('inspectorAria')} bind:this={sideEl}>
      <Inspector />
    </aside>
  </div>
</section>
