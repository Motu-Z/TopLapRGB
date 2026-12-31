<script lang="ts">
  import KeyboardCanvas from './KeyboardCanvas.svelte';
  import AuxLightingView from './AuxLightingView.svelte';
  import EffectGallery from './EffectGallery.svelte';
  import LayerStack from './LayerStack.svelte';
  import Inspector from './Inspector.svelte';
  import DeviceIcon from './DeviceIcon.svelte';
  import { isSimplifiedCaps } from '../lib/meta';
  import { AUX_VIEW_KEY, store } from '../lib/store.svelte';
  import type { DeviceFormFactor } from '../lib/types';

  let boardCollapsed = $state(false);
  let devMenuOpen = $state(false);
  let sideEl = $state<HTMLElement>();
  let sideDocked = $state(false);

  const keyboards = $derived(store.keyboards);
  const hasKeyboard = $derived(keyboards.length > 0);
  const dev = $derived(store.active);
  const auxDevices = $derived(store.auxDevices);
  const auxActive = $derived(
    auxDevices.length > 0
      && (store.activeKey === AUX_VIEW_KEY
        || (!!dev && dev.capabilities.formFactor !== 'Keyboard'))
  );
  const multi = $derived(keyboards.length > 1);
  const canvasAvailable = $derived(store.canvasKeyboards.length > 1);
  const devIsPrim = $derived(multi && !!dev && dev.deviceKey === store.primaryDeviceKey);
  const simplified = $derived(isSimplifiedCaps(dev?.capabilities));
  const solo = $derived(auxActive);
  // 四区 / 单区与无选区能力的键盘不提供触发、选区与蒙版工具条。
  const perKey = $derived(
    !solo && hasKeyboard && !!dev && dev.capabilities.formFactor === 'Keyboard' && !simplified
      && store.lifecycle === 'Active' && dev.controlSource === 'Software'
  );
  const triggerForm = $derived((auxActive
    ? 'LightBar'
    : dev?.capabilities.formFactor ?? 'Other') as DeviceFormFactor);
  const triggerName = $derived(auxActive
    ? store.t('auxLightsTitle')
    : dev
      ? store.deviceLabel(dev)
      : store.t('boardTitle'));
  const firmwareControlled = $derived(!!dev && dev.controlSource === 'Firmware');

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

  $effect(() => {
    const el = sideEl;
    if (!el) return;
    const barHeight = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--bar-height')) || 0;
    const gap = 20;
    const sync = () => {
      sideDocked = window.innerWidth >= 1200 && el.scrollHeight + barHeight + 24 + gap <= window.innerHeight;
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
  <div class="console-inner" class:is-solo={solo}>
    <div class="console-main">
      <section class="console-block" class:is-collapsed={boardCollapsed && !solo} aria-label={store.t('boardTitle')}>
        <div class="console-head">
          <div class="console-head-left">
            <div class="dev-switch-wrap" id="dev-switch-wrap">
              <button
                type="button"
                class="dev-switch-trigger"
                aria-haspopup="true"
                aria-expanded={devMenuOpen}
                onclick={() => devMenuOpen = !devMenuOpen}
              >
                <span class="dev-switch-trigger-icon">
                  <DeviceIcon form={triggerForm} size={15} />
                  {#if !solo && dev}<span class="dev-switch-trigger-dot {dotClass(dev)}"></span>{/if}
                </span>
                <span class="dev-switch-trigger-name">{triggerName}</span>
                {#if !solo && devIsPrim}<span class="dev-switch-trigger-tag">{store.t('devPrimary')}</span>{/if}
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
                  <div class="dev-pop-scroll">
                    {#each keyboards as d (d.deviceKey)}
                      {@const cur = !auxActive && d.deviceKey === dev?.deviceKey}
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
                        {#if multi}
                          {#if isPrim}
                            <span class="dev-primary-badge">{store.t('devPrimary')}</span>
                          {:else}
                            <span class="dev-pop-tag">{d.capabilities.isBuiltIn ? store.t('devTagBuiltIn') : store.t('devTagExternal')}</span>
                            <button type="button" class="dev-set-primary-btn" onclick={(e) => setPrimary(e, d.deviceKey)}>{store.t('devSetPrimary')}</button>
                          {/if}
                        {/if}
                      </div>
                    {/each}

                    {#if auxDevices.length}
                      <div class="dev-pop-sep" aria-hidden="true"></div>
                      <div class="dev-pop-row" class:is-current={auxActive} role="button" tabindex="0" onclick={() => pickDevice(AUX_VIEW_KEY)} onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); pickDevice(AUX_VIEW_KEY); } }}>
                        <span class="dev-pop-icon">
                          <DeviceIcon form="LightBar" size={17} />
                        </span>
                        <span class="dev-pop-meta">
                          <span class="dev-pop-name">{store.t('auxLightsTitle')}</span>
                          <span class="dev-pop-sub">{auxDevices.map((d) => store.deviceLabel(d)).join(' · ')}</span>
                        </span>
                        <span class="dev-pop-count">{auxDevices.length}{store.t('devCountSuffix')}</span>
                      </div>
                    {/if}

                    {#if canvasAvailable}
                      <div class="dev-pop-sep" aria-hidden="true"></div>
                      <div class="dev-pop-row" role="button" tabindex="0" onclick={() => { devMenuOpen = false; store.setView('settings', 'devices'); }} onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); devMenuOpen = false; store.setView('settings', 'devices'); } }}>
                        <span class="dev-pop-icon">
                          <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="4" width="8" height="7" rx="1.6"/><rect x="13" y="4" width="8" height="7" rx="1.6"/><rect x="3" y="13" width="8" height="7" rx="1.6"/><rect x="13" y="13" width="8" height="7" rx="1.6"/></svg>
                        </span>
                        <span class="dev-pop-meta">
                          <span class="dev-pop-name">{store.t('canvasTitle')}</span>
                          <span class="dev-pop-sub">{store.t('canvasEntryDesc')}</span>
                        </span>
                      </div>
                    {/if}
                  </div>
                </div>
              {/if}
            </div>

            {#if !solo}
              <button type="button" class="sec-collapse-btn" aria-expanded={!boardCollapsed} aria-label={store.t('toggleSection')} onclick={() => boardCollapsed = !boardCollapsed}>
                <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9 6 6 6-6"/></svg>
              </button>
            {/if}
          </div>

          {#if perKey}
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

        {#if auxActive && store.lifecycle === 'Active'}
          <AuxLightingView />
        {:else}
          <div class="card board-card">
            <div class="board-well" class:is-paint-target={store.boardMode === 'paint' || store.fwPaintActive}>
              {#if store.lifecycle === 'Idle'}
                <div class="mode-state-card">
                  <h3>{store.t('idleModeTitle')}</h3>
                  <p>{store.t('idlePausedDesc')}</p>
                  <button type="button" class="set-btn primary" onclick={() => store.setLifecycle('Active')}>{store.t('resumeRunning')}</button>
                </div>
              {:else if !hasKeyboard}
                <div class="board-empty">
                  <span class="board-empty-icon">
                    <svg width="30" height="30" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="2.5" y="6" width="19" height="12" rx="2.2"/><path d="M6.5 10h1M10 10h1M13.5 10h1M17 10h.5M7 14h10"/></svg>
                  </span>
                  <h3>{store.t('noKeyboardTitle')}</h3>
                  <p>{store.t('noKeyboardDesc')}</p>
                </div>
              {:else if !dev}
                <div class="canvas-offline-note">{store.t('loading')}</div>
              {:else if !dev.enabled}
                <div class="canvas-offline-note">{store.t('deviceDisabledNote')}</div>
              {:else if firmwareControlled}
                <div class="mode-state-card">
                  <h3>{store.t('firmwareMode')}</h3>
                  <p>{store.t('fwConsoleDesc')}</p>
                  <div class="fw-actions">
                    <button type="button" class="set-btn primary" onclick={() => store.setActiveControlSource('Software')}>{store.t('fwRestoreSoftware')}</button>
                    <button type="button" class="set-btn" onclick={() => { store.settingsTab = 'firmware'; store.setView('settings'); }}>{store.t('fwOpenSettings')}</button>
                  </div>
                </div>
              {:else}
                <KeyboardCanvas mode="board" />
              {/if}
            </div>
          </div>
        {/if}
      </section>

      {#if !solo && hasKeyboard && !firmwareControlled}
        <EffectGallery />
        {#if !simplified && store.lifecycle === 'Active' && dev?.controlSource === 'Software'}<LayerStack />{/if}
      {/if}
    </div>

    {#if !solo}
      <aside class="console-side" class:is-docked={sideDocked} aria-label={store.t('inspectorAria')} bind:this={sideEl}>
        <Inspector />
      </aside>
    {/if}
  </div>
</section>
