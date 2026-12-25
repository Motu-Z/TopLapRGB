<script lang="ts">
  import KeyboardCanvas from './KeyboardCanvas.svelte';
  import EffectGallery from './EffectGallery.svelte';
  import LayerStack from './LayerStack.svelte';
  import Inspector from './Inspector.svelte';
  import DeviceIcon from './DeviceIcon.svelte';
  import { isSimplifiedCaps } from '../lib/meta';
  import { store } from '../lib/store.svelte';
  import { getFrame, getSeq } from '../lib/frame';

  let boardCollapsed = $state(false);
  let devMenuOpen = $state(false);
  let sideEl = $state<HTMLElement>();
  let sideDocked = $state(false);
  let liveColors = $state<string[]>([]);

  const dev = $derived(store.active);
  const multi = $derived(store.devices.length > 1);
  const devIsPrim = $derived(multi && !!dev && dev.deviceKey === store.primaryDeviceKey);
  const linked = $derived(!!dev && store.isLinked(dev));
  const simplified = $derived(isSimplifiedCaps(dev?.capabilities));

  const previewKind = $derived(
    dev && dev.enabled && store.runMode === 'ActiveSoftware' ? dev.capabilities.formFactor : null
  );

  function dotClass(d: (typeof store.devices)[number]): string {
    if (!d.attached || !d.enabled) return 'is-off';
    return store.isLinked(d) ? 'is-linked' : '';
  }

  function pickDevice(key: string) {
    devMenuOpen = false;
    store.selectDevice(key);
  }

  function setPrimary(e: MouseEvent, key: string) {
    e.stopPropagation();
    devMenuOpen = false;
    store.setPrimaryDevice(key);
  }

  function onDocClick(e: MouseEvent) {
    if (!devMenuOpen) return;
    const t = e.target as HTMLElement | null;
    if (!t?.closest('#dev-switch-wrap')) devMenuOpen = false;
  }
  function onKeydown(e: KeyboardEvent) {
    if (e.key === 'Escape' && devMenuOpen) devMenuOpen = false;
  }

  // 灯带 / Logo 预览直接读后端帧流。
  $effect(() => {
    const d = store.active;
    if (!d || !d.enabled || store.runMode !== 'ActiveSoftware' || (previewKind !== 'LightBar' && previewKind !== 'Logo')) {
      liveColors = [];
      return;
    }
    const idx = d.devIdx;
    const count = previewKind === 'LightBar' ? 16 : 1;
    let raf = 0;
    let lastSeq = -1;
    const tick = () => {
      raf = requestAnimationFrame(tick);
      const seq = getSeq(idx);
      if (seq === lastSeq) return;
      lastSeq = seq;
      const frame = getFrame(idx);
      const cols: string[] = [];
      for (let i = 0; i < count; i++) {
        if (frame && frame.length >= (i + 1) * 3) {
          const o = i * 3;
          cols.push(`rgb(${frame[o]},${frame[o + 1]},${frame[o + 2]})`);
        } else {
          cols.push('rgb(24,30,40)');
        }
      }
      liveColors = cols;
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  });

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

<svelte:document onclick={onDocClick} onkeydown={onKeydown} />

<section class="console-stage">
  <div class="console-inner">
    <div class="console-main">
      <section class="console-block" class:is-collapsed={boardCollapsed} aria-label={dev?.capabilities.formFactor === 'Keyboard' ? store.t('boardTitle') : store.t('previewTitle')}>
        <div class="console-head">
          <div class="console-head-left">
            <div class="sec-heading-btn">
              <h2 class="sec-heading">{dev?.capabilities.formFactor === 'Keyboard' ? store.t('boardTitle') : store.t('previewTitle')}</h2>
              <button type="button" class="sec-collapse-btn" aria-expanded={!boardCollapsed} aria-label={store.t('toggleSection')} onclick={() => boardCollapsed = !boardCollapsed}>
                <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
              </button>
            </div>

            {#if multi && dev}
              <div class="dev-switch-wrap" id="dev-switch-wrap">
                <button
                  type="button"
                  class="dev-switch-trigger"
                  aria-haspopup="true"
                  aria-expanded={devMenuOpen}
                  onclick={() => devMenuOpen = !devMenuOpen}
                >
                  <span class="dev-switch-trigger-icon">
                    <DeviceIcon form={dev.capabilities.formFactor} size={15} />
                    <span class="dev-switch-trigger-dot {dotClass(dev)}"></span>
                  </span>
                  <span class="dev-switch-trigger-name">{store.deviceLabel(dev)}</span>
                  {#if devIsPrim}<span class="dev-switch-trigger-tag">{store.t('devPrimary')}</span>{/if}
                  <span class="dev-switch-chev">
                    <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
                  </span>
                </button>

                {#if devMenuOpen}
                  <div class="dev-switch-popover" role="dialog" aria-label={store.t('devSwitchChoose')}>
                    <div class="dev-pop-header">
                      <span>{store.t('devSwitchChoose')}</span>
                      <span>{store.devices.length}{store.t('devCountSuffix')}</span>
                    </div>
                    {#each store.devices as d (d.deviceKey)}
                      {@const cur = d.deviceKey === dev.deviceKey}
                      {@const isPrim = d.deviceKey === store.primaryDeviceKey}
                      <div class="dev-pop-row" class:is-current={cur} role="button" tabindex="0" onclick={() => pickDevice(d.deviceKey)} onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pickDevice(d.deviceKey); } }}>
                        <span class="dev-pop-icon">
                          <DeviceIcon form={d.capabilities.formFactor} size={17} />
                          <span class="dev-pop-dot {dotClass(d)}"></span>
                        </span>
                        <span class="dev-pop-meta">
                          <span class="dev-pop-name">{store.deviceLabel(d)}</span>
                          <span class="dev-pop-sub">{store.deviceStatusText(d)}</span>
                        </span>
                        {#if isPrim && multi}
                          <span class="dev-primary-badge">{store.t('devPrimary')}</span>
                        {:else}
                          <button type="button" class="dev-set-primary-btn" onclick={(e) => setPrimary(e, d.deviceKey)}>{store.t('devSetPrimary')}</button>
                        {/if}
                      </div>
                    {/each}
                  </div>
                {/if}
              </div>
            {/if}
          </div>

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
                <button type="button" class="seg-pill" class:is-current={store.boardMode === 'mask'} disabled={!store.canMask() || simplified} onclick={() => store.setBoardMode('mask')}>{store.t('modeMask')}</button>
              </div>
            {/if}

            <span class="console-brush" hidden={store.boardMode !== 'mask' || simplified}>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('all')}>{store.t('maskAll')}</button>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('invert')}>{store.t('maskInvert')}</button>
              <button type="button" class="btn-text" onclick={() => store.applyMaskOp('clear')}>{store.t('maskClear')}</button>
            </span>
          </div>
        </div>

        <div class="card board-card">
          <div class="board-well" class:is-paint-target={store.boardMode === 'paint'}>
            {#if dev}
              {#if store.runMode === 'FirmwareNative'}
                <div class="mode-state-card">
                  <h3>{store.t('firmwareNativeMode')}</h3>
                  <p>{store.t('firmwareNativeDesc')}</p>
                  <button type="button" class="set-btn primary" onclick={() => store.global.outputMode = 'software'}>{store.t('switchToSoftware')}</button>
                </div>
              {:else if store.runMode === 'Idle'}
                <div class="mode-state-card">
                  <h3>{store.t('idleModeTitle')}</h3>
                  <p>{store.idleBehavior === 'HandBack' ? store.t('idleHandBackDesc') : store.t('idleBlackoutDesc')}</p>
                  <button type="button" class="set-btn primary" onclick={() => store.global.outputMode = 'software'}>{store.t('switchToSoftware')}</button>
                </div>
              {:else if !dev.enabled}
                <div class="canvas-offline-note">{store.t('deviceDisabledNote')}</div>
              {:else if dev.capabilities.formFactor === 'LightBar'}
                <div class="lightbar-preview">
                  <div class="lightbar-strip">
                    {#each Array.from({ length: 16 }, (_, i) => i) as i (i)}
                      {@const c = liveColors[i] || 'rgb(24,30,40)'}
                      <div class="lightbar-seg" style={`background:${c};box-shadow:0 0 10px ${c}`}></div>
                    {/each}
                  </div>
                  <span class="lightbar-meta">{store.deviceLabel(dev)} · 16{store.t('lightbarSuffix')}</span>
                </div>
              {:else if dev.capabilities.formFactor === 'Logo'}
                {@const c = liveColors[0] || 'rgb(24,30,40)'}
                <div class="logo-preview">
                  <div class="logo-orb" style={`color:${c};box-shadow:0 0 36px ${c}`}>
                    <svg width="64" height="64" viewBox="0 0 64 64" fill="none" aria-hidden="true">
                      <circle cx="32" cy="32" r="18" stroke="currentColor" stroke-width="5" opacity="0.9" />
                      <circle cx="32" cy="32" r="8" fill="currentColor" />
                    </svg>
                  </div>
                  <span class="logo-preview-label">{store.deviceLabel(dev)} · {store.t('logoNativeSuffix')}</span>
                </div>
              {:else}
                <KeyboardCanvas mode="board" />
              {/if}
            {/if}
          </div>
        </div>
      </section>

      <EffectGallery />
      {#if !simplified}<LayerStack />{/if}
    </div>

    <aside class="console-side" class:is-docked={sideDocked} aria-label={store.t('inspectorAria')} bind:this={sideEl}>
      <Inspector />
    </aside>
  </div>
</section>
