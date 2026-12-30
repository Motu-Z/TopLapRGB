<script lang="ts">
  import TrLogo from './TrLogo.svelte';
  import CustomSelect from './CustomSelect.svelte';
  import { EFFECT_NAME_EN, FPS_PRESETS, pctFill } from '../lib/meta';
  import { IDLE_SLIDER_MAX, formatIdleSec, idleSecToSlider, idleSliderToSec } from '../lib/idleTime';
  import { store } from '../lib/store.svelte';
  import type { BatteryMode, ThemePref, ViewId } from '../lib/types';

  let drawerEl = $state<HTMLDialogElement>();
  let globalEl = $state<HTMLDetailsElement>();
  let themeEl = $state<HTMLDetailsElement>();
  let langEl = $state<HTMLDetailsElement>();

  const isIdle = $derived(store.lifecycle === 'Idle');
  const modeLabel = $derived(isIdle ? store.t('connPaused') : store.t('connOn'));
  const virtualPreview = $derived(!store.hardwareAttached);
  const writeFailed = $derived(store.sync === 'error');
  const syncing = $derived(store.sync === 'pending' || store.sync === 'saving');
  const linkLost = $derived(store.ready && !store.online);
  const idleActive = $derived(store.global.idleCustom || store.global.idle > 0);
  const showLifecycle = $derived(store.showQuickItem('lifecycle'));
  const keyboards = $derived(store.keyboards);
  const auxDevices = $derived(store.auxDevices);
  const fpsVisibleFor = (d: (typeof store.devices)[number] | undefined) =>
    store.showQuickItem('fps') && !!d && store.lifecycle === 'Active'
      && d.controlSource === 'Software' && store.supportsFrameRate(d);
  const showOutputRows = $derived(
    store.showQuickItem('brightness') || store.showQuickItem('speed') || store.showQuickItem('idle')
    || (idleActive && (store.showQuickItem('idleFade') || store.showQuickItem('wakeFade') || store.showQuickItem('idleAction')))
  );
  const showBatteryMode = $derived(store.detected.hasBattery && store.showQuickItem('battery'));
  const showBatteryLimits = $derived(store.detected.hasBattery && store.global.batMode === 'powersave' && store.showQuickItem('batteryLimits'));
  const quickTabs = $derived([
    { id: 'global', label: store.t('qmGlobal') },
    ...keyboards.map((d) => ({ id: `dev:${d.deviceKey}`, label: store.deviceLabel(d) })),
    ...(auxDevices.length ? [{ id: 'aux', label: store.t('qmAux') }] : []),
  ]);
  let quickTab = $state('global');
  const activeQuickTab = $derived(quickTabs.some((t) => t.id === quickTab) ? quickTab : 'global');
  const quickDevice = $derived(
    activeQuickTab.startsWith('dev:') ? keyboards.find((d) => `dev:${d.deviceKey}` === activeQuickTab) : undefined
  );
  let auxQuickKey = $state('');
  const auxQuick = $derived(auxDevices.find((d) => d.deviceKey === auxQuickKey) ?? auxDevices[0]);
  const showQuickPanel = $derived(showLifecycle || showOutputRows || showBatteryMode || showBatteryLimits || quickTabs.length > 1);
  const connLabel = $derived(
    writeFailed ? store.t('connFail')
      : store.hardwareFaulted ? store.t('connHwFault')
      : linkLost ? store.t('connLost')
      : syncing ? store.t('connSync')
      : virtualPreview ? store.t('connVirtual')
      : modeLabel
  );
  const dotClass = $derived(
    writeFailed || store.hardwareFaulted ? 'is-error'
      : linkLost || syncing ? 'is-warn'
      : virtualPreview || isIdle ? 'is-off'
      : ''
  );
  const statusTitle = $derived(
    writeFailed ? `${store.t('connFail')}${store.syncError ? `：${store.syncError}` : ''}`
      : store.hardwareFaulted ? (store.leaseWarning ? `${store.t('connHwFault')}：${store.leaseWarning}` : store.t('statusHwFaultTitle'))
      : virtualPreview ? (store.leaseWarning ? `${store.t('statusLeasePrefix')}${store.leaseWarning}` : store.t('statusVirtualTitle'))
      : modeLabel
  );

  function pickNav(v: ViewId) {
    store.setView(v);
    drawerEl?.close();
  }
  function pickTheme(p: ThemePref) {
    store.setThemePref(p);
    if (themeEl) themeEl.open = false;
  }
  function pickLang(l: 'zh' | 'en') {
    store.setLang(l);
    if (langEl) langEl.open = false;
  }
  function onDocClick(e: MouseEvent) {
    const path = typeof e.composedPath === 'function' ? e.composedPath() : [];
    const target = e.target as Node;
    for (const d of [globalEl, themeEl, langEl]) {
      if (d?.open && !path.includes(d) && !d.contains(target)) d.open = false;
    }
  }
  function onKeydown(e: KeyboardEvent) {
    if (e.key === 'Escape') {
      for (const d of [globalEl, themeEl, langEl]) if (d) d.open = false;
    }
  }
</script>

<svelte:document onclick={onDocClick} onkeydown={onKeydown} />

<header class="site-header">
  {#if !store.embed}
    <div class="brand-wrap">
      <button type="button" class="brand" onclick={() => pickNav('home')} aria-label="TopLapRGB">
        <TrLogo variant="full" size={24} class="site-mark" />
        <span>TopLapRGB</span>
      </button>
      <button
        type="button"
        class="brand-status"
        class:is-reconnecting={store.reconnecting}
        title={`${statusTitle} · ${store.t('reconnectHint')}`}
        aria-label={store.t('reconnectHardware')}
        disabled={store.reconnecting}
        onclick={() => void store.reconnectHardware()}
      >
        <span class="status-dot {dotClass}" aria-hidden="true"></span>
        <span>
          {#if store.reconnecting}
            {store.t('reconnecting')}
          {:else}
            {connLabel}{#if !writeFailed && !store.hardwareFaulted && !linkLost && !virtualPreview && store.lifecycle === 'Active' && !!store.active && store.active.controlSource === 'Software' && store.supportsFrameRate(store.active)}<span class="status-extra"> · {store.effectiveFps} FPS</span>{/if}
          {/if}
        </span>
      </button>
    </div>
  {/if}

  <div class="header-trailing">
    {#if !store.embed}
      <nav class="main-nav" aria-label={store.t('navAria')}>
        <button type="button" class="nav-item" aria-current={store.view === 'home' ? 'page' : 'false'} onclick={() => pickNav('home')}>
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M2.8 10.5 12 3l9.2 7.5M5.3 9.1v11.1h13.4V9.1"/><path d="M9.3 20v-7.2h5.4V20Z"/></svg>
          <span>{store.t('navHome')}</span>
        </button>
        <button type="button" class="nav-item" aria-current={store.view === 'console' ? 'page' : 'false'} onclick={() => pickNav('console')}>
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3.5" y="6.2" width="17" height="11.6" rx="2"/><path d="M7.2 10.2h1.6M11.2 10.2h1.6M15.2 10.2h1.6M7.2 14h9.6"/></svg>
          <span>{store.t('navConsole')}</span>
        </button>
        <button type="button" class="nav-item" aria-current={store.view === 'settings' ? 'page' : 'false'} onclick={() => pickNav('settings')}>
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33h.01a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51h.01a1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82v.01a1.65 1.65 0 0 0 1.51 1H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>
          <span>{store.t('navSettings')}</span>
        </button>
      </nav>
    {/if}

    <div class="header-actions">
      {#if showQuickPanel}
      <details class="header-menu console-global" bind:this={globalEl}>
        <summary class="header-action-trigger" title={store.t('quickControls')} aria-label={store.t('quickControls')}>
          <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <path d="M4 7h10M18 7h2M4 17h4M12 17h8M14 4.5v5M8 14.5v5"/>
          </svg>
        </summary>
        <div class="header-menu-panel quick-panel" role="group" aria-label={store.t('quickControls')}>
          {#if quickTabs.length > 1}
            <CustomSelect
              compact
              value={activeQuickTab}
              ariaLabel={store.t('quickControls')}
              options={quickTabs.map((t) => ({ value: t.id, label: t.label }))}
              onchange={(v) => (quickTab = v)}
            />
          {/if}

          {#if activeQuickTab === 'global'}
            {#if showLifecycle}
            <div class="console-gsec">
              <div class="segmented" data-cols="2">
                <button type="button" class="seg-pill" class:is-current={store.lifecycle === 'Active'} onclick={() => store.setLifecycle('Active')}>{store.t('lifecycleActive')}</button>
                <button type="button" class="seg-pill" class:is-current={store.lifecycle === 'Idle'} onclick={() => store.setLifecycle('Idle')}>{store.t('lifecyclePaused')}</button>
              </div>
            </div>
            {/if}

            {#if showOutputRows}
            <div class="console-gsec">
              {#if store.showQuickItem('brightness')}
              <div class="g-row">
                <span class="insp-label">{store.t('gMasterBrightness')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={store.masterBrightness} style={pctFill(store.masterBrightness, 0, 100)} />
                  <span class="slider-val">{store.masterBrightness}%</span>
                </div>
              </div>
              {/if}
              {#if store.showQuickItem('speed')}
              <div class="g-row">
                <span class="insp-label">{store.t('qmSpeed')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="0.25" max="2" step="0.05" bind:value={store.globalSpeedScale} style={pctFill(store.globalSpeedScale, 0.25, 2)} aria-label={store.t('qmSpeed')} />
                  <span class="slider-val">{store.globalSpeedScale.toFixed(2)}x</span>
                </div>
              </div>
              {/if}
              {#if store.showQuickItem('idle')}
              <div class="g-row stack">
                <span class="insp-label">{store.t('qmIdle')}</span>
                <div class="segmented" data-cols="4">
                  <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 0} onclick={() => { store.global.idleCustom = false; store.global.idle = 0; }}>{store.t('idleOff')}</button>
                  <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 10} onclick={() => { store.global.idleCustom = false; store.global.idle = 10; }}>10s</button>
                  <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 180} onclick={() => { store.global.idleCustom = false; store.global.idle = 180; }}>3m</button>
                  <button type="button" class="seg-pill" class:is-current={store.global.idleCustom} onclick={() => { store.global.idleCustom = true; }}>{store.t('custom')}</button>
                </div>
              </div>
              {#if store.global.idleCustom}
              <div class="g-row">
                <span class="insp-label">{store.t('gCustomIdle')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="0" max={IDLE_SLIDER_MAX} step="1" value={idleSecToSlider(store.global.idle)} style={pctFill(idleSecToSlider(store.global.idle), 0, IDLE_SLIDER_MAX)} oninput={(e) => (store.global.idleCustomSec = idleSliderToSec(Number((e.currentTarget as HTMLInputElement).value)))} />
                  <span class="slider-val">{formatIdleSec(store.global.idle)}</span>
                </div>
              </div>
              {/if}
              {/if}
              {#if idleActive && store.showQuickItem('idleAction')}
              <div class="g-row stack">
                <span class="insp-label">{store.t('gIdleBehavior')}</span>
                <div class="segmented" data-cols="2">
                  <button type="button" class="seg-pill" class:is-current={store.idleTimeoutBehavior === 'eco'} onclick={() => (store.idleTimeoutBehavior = 'eco')}>{store.t('idleActionEco')}</button>
                  <button type="button" class="seg-pill" class:is-current={store.idleTimeoutBehavior === 'blackout'} onclick={() => (store.idleTimeoutBehavior = 'blackout')}>{store.t('idleActionOff')}</button>
                </div>
              </div>
              {/if}
              {#if idleActive && store.idleTimeoutBehavior === 'eco' && store.showQuickItem('idleAction')}
              <div class="g-row">
                <span class="insp-label">{store.t('gEcoMaxFps')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="1" max="30" step="1" value={store.idleEcoMaxFps} style={pctFill(store.idleEcoMaxFps, 1, 30)} aria-label={store.t('gEcoMaxFps')} oninput={(e) => (store.idleEcoMaxFps = Number((e.currentTarget as HTMLInputElement).value))} />
                  <span class="slider-val">{store.idleEcoMaxFps} FPS</span>
                </div>
              </div>
              <div class="g-row">
                <span class="insp-label">{store.t('gEcoBrightnessCap')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="5" max="100" step="5" value={Math.round(store.idleEcoBrightnessCap * 100)} style={pctFill(Math.round(store.idleEcoBrightnessCap * 100), 5, 100)} aria-label={store.t('gEcoBrightnessCap')} oninput={(e) => (store.idleEcoBrightnessCap = Number((e.currentTarget as HTMLInputElement).value) / 100)} />
                  <span class="slider-val">{Math.round(store.idleEcoBrightnessCap * 100)}%</span>
                </div>
              </div>
              <div class="g-row">
                <span class="insp-label">{store.t('gEcoSpeedScale')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="0.2" max="1.5" step="0.05" value={store.idleEcoSpeedScale} style={pctFill(store.idleEcoSpeedScale, 0.2, 1.5)} aria-label={store.t('gEcoSpeedScale')} oninput={(e) => (store.idleEcoSpeedScale = Number((e.currentTarget as HTMLInputElement).value))} />
                  <span class="slider-val">{store.idleEcoSpeedScale.toFixed(2)}x</span>
                </div>
              </div>
              {/if}
              {#if idleActive && store.showQuickItem('idleFade')}
              <div class="g-row stack">
                <span class="insp-label">{store.t('gIdleFade')}</span>
                <div class="segmented" data-cols="4">
                  <button type="button" class="seg-pill" class:is-current={!store.global.idleFadeCustom && store.global.idleFade === 0} onclick={() => { store.global.idleFadeCustom = false; store.global.idleFade = 0; }}>{store.t('fadeOff')}</button>
                  <button type="button" class="seg-pill" class:is-current={!store.global.idleFadeCustom && store.global.idleFade === 2} onclick={() => { store.global.idleFadeCustom = false; store.global.idleFade = 2; }}>2s</button>
                  <button type="button" class="seg-pill" class:is-current={!store.global.idleFadeCustom && store.global.idleFade === 5} onclick={() => { store.global.idleFadeCustom = false; store.global.idleFade = 5; }}>5s</button>
                  <button type="button" class="seg-pill" class:is-current={store.global.idleFadeCustom} onclick={() => store.global.idleFadeCustom = true}>{store.t('custom')}</button>
                </div>
              </div>
              {#if store.global.idleFadeCustom}
              <div class="g-row">
                <span class="insp-label">{store.t('gCustomFade')}</span>
                <span class="num-field">
                  <input type="number" min="1" max="60" step="1" bind:value={store.global.idleFade} aria-label={store.t('gCustomFade')} />
                  <span class="num-unit">{store.t('secondsUnit')}</span>
                </span>
              </div>
              {/if}
              {/if}
              {#if idleActive && store.showQuickItem('wakeFade')}
              <div class="g-row stack">
                <span class="insp-label">{store.t('gWakeFade')}</span>
                <div class="segmented" data-cols="4">
                  <button type="button" class="seg-pill" class:is-current={!store.global.wakeFadeCustom && store.global.wakeFade === 0} onclick={() => { store.global.wakeFadeCustom = false; store.global.wakeFade = 0; }}>{store.t('fadeOff')}</button>
                  <button type="button" class="seg-pill" class:is-current={!store.global.wakeFadeCustom && store.global.wakeFade === 2} onclick={() => { store.global.wakeFadeCustom = false; store.global.wakeFade = 2; }}>2s</button>
                  <button type="button" class="seg-pill" class:is-current={!store.global.wakeFadeCustom && store.global.wakeFade === 5} onclick={() => { store.global.wakeFadeCustom = false; store.global.wakeFade = 5; }}>5s</button>
                  <button type="button" class="seg-pill" class:is-current={store.global.wakeFadeCustom} onclick={() => store.global.wakeFadeCustom = true}>{store.t('custom')}</button>
                </div>
              </div>
              {#if store.global.wakeFadeCustom}
              <div class="g-row">
                <span class="insp-label">{store.t('gCustomWakeFade')}</span>
                <span class="num-field">
                  <input type="number" min="1" max="60" step="1" bind:value={store.global.wakeFade} aria-label={store.t('gCustomWakeFade')} />
                  <span class="num-unit">{store.t('secondsUnit')}</span>
                </span>
              </div>
              {/if}
              {/if}
            </div>
            {/if}

            {#if showBatteryMode || showBatteryLimits}
              <div class="console-gsec">
                {#if showBatteryMode}
                <div class="g-row stack">
                  <span class="insp-label">{store.t('qmBattery')}</span>
                  <div class="segmented" data-cols="3">
                    {#each (['normal', 'powersave', 'off'] as BatteryMode[]) as bm}
                      <button type="button" class="seg-pill" class:is-current={store.global.batMode === bm} onclick={() => store.global.batMode = bm}>
                        {bm === 'normal' ? store.t('batNormal') : bm === 'powersave' ? store.t('batEco') : store.t('batOff')}
                      </button>
                    {/each}
                  </div>
                </div>
                {/if}
                {#if showBatteryLimits}
                <div class="dc-policy-detail" class:is-flush={!showBatteryMode}>
                  <div class="g-row">
                    <span class="insp-label">{store.t('gBatFps')}</span>
                    <div class="slider-wrap">
                      <input type="range" class="md-slider" min="1" max="30" step="1" bind:value={store.global.batFps} style={pctFill(store.global.batFps, 1, 30)} aria-label={store.t('gBatFps')} />
                      <span class="slider-val">{store.global.batFps}</span>
                    </div>
                  </div>
                  <div class="g-row">
                    <span class="insp-label">{store.t('gBatBri')}</span>
                    <div class="slider-wrap">
                      <input type="range" class="md-slider" min="5" max="100" step="5" bind:value={store.global.batBri} style={pctFill(store.global.batBri, 5, 100)} aria-label={store.t('gBatBri')} />
                      <span class="slider-val">{store.global.batBri}%</span>
                    </div>
                  </div>
                  <div class="g-row">
                    <span class="insp-label">{store.t('gBatSpeed')}</span>
                    <div class="slider-wrap">
                      <input type="range" class="md-slider" min="0.2" max="1.5" step="0.05" bind:value={store.global.batSpeed} style={pctFill(store.global.batSpeed, 0.2, 1.5)} aria-label={store.t('gBatSpeed')} />
                      <span class="slider-val">{store.global.batSpeed.toFixed(2)}x</span>
                    </div>
                  </div>
                </div>
                {/if}
              </div>
            {/if}
          {:else if quickDevice}
            {@const qfpsOk = fpsVisibleFor(quickDevice)}
            {@const qmax = store.maxFpsOf(quickDevice)}
            <div class="console-gsec">
              <div class="g-row">
                <span class="insp-label">{store.t('deviceEnabled')}</span>
                <button type="button" class="md-switch" role="switch" aria-checked={quickDevice.enabled} aria-label={`${store.deviceLabel(quickDevice)} · ${store.t('deviceEnabled')}`} onclick={() => store.setDeviceEnabled(quickDevice.deviceKey, !quickDevice.enabled)}></button>
              </div>
              <div class="g-row">
                <span class="insp-label">{store.t('deviceBrightness')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="0" max="100" step="1" value={Math.round(quickDevice.brightness * 100)} style={pctFill(Math.round(quickDevice.brightness * 100), 0, 100)} aria-label={`${store.deviceLabel(quickDevice)} · ${store.t('deviceBrightness')}`} oninput={(e) => store.setDeviceBrightnessPercent(quickDevice.deviceKey, Number((e.currentTarget as HTMLInputElement).value))} />
                  <span class="slider-val">{Math.round(quickDevice.brightness * 100)}%</span>
                </div>
              </div>
              {#if qfpsOk}
              {@const isCustomFps = !FPS_PRESETS.includes(quickDevice.targetFps)}
              <div class="g-row stack">
                <span class="insp-label">{store.t('gDeviceFps')}</span>
                <div class="segmented" data-cols="4">
                  {#each FPS_PRESETS as f}
                    <button type="button" class="seg-pill" class:is-current={!isCustomFps && quickDevice.targetFps === f} onclick={() => store.setDeviceTargetFps(quickDevice.deviceKey, f)}>{f}</button>
                  {/each}
                  <button type="button" class="seg-pill" class:is-current={isCustomFps} onclick={() => store.setDeviceTargetFps(quickDevice.deviceKey, [20, 12, 10].find((v) => v <= qmax && !FPS_PRESETS.includes(v)) ?? Math.max(1, qmax - 1))}>{store.t('custom')}</button>
                </div>
              </div>
              {#if isCustomFps}
              <div class="g-row">
                <span class="insp-label">{store.t('gCustomFps')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="1" max={qmax} step="1" value={quickDevice.targetFps} style={pctFill(quickDevice.targetFps, 1, qmax)} aria-label={store.t('gCustomFps')} oninput={(e) => store.setDeviceTargetFps(quickDevice.deviceKey, Number((e.currentTarget as HTMLInputElement).value))} />
                  <span class="slider-val">{quickDevice.targetFps}</span>
                </div>
              </div>
              {/if}
              {/if}
            </div>
          {:else if activeQuickTab === 'aux' && auxQuick}
            {@const aLinked = store.isLinked(auxQuick)}
            {@const aCanFollow = store.devices.length > 1 && !!store.primaryDeviceKey && auxQuick.deviceKey !== store.primaryDeviceKey}
            {@const aEffects = auxQuick.capabilities.supportedEffects || []}
            <div class="console-gsec">
              {#if auxDevices.length > 1}
              <CustomSelect
                compact
                value={auxQuick.deviceKey}
                ariaLabel={store.t('qmAux')}
                options={auxDevices.map((d) => ({ value: d.deviceKey, label: store.deviceLabel(d) }))}
                onchange={(v) => (auxQuickKey = v)}
              />
              {/if}
              <div class="g-row">
                <span class="insp-label">{store.t('deviceEnabled')}</span>
                <button type="button" class="md-switch" role="switch" aria-checked={auxQuick.enabled} aria-label={`${store.deviceLabel(auxQuick)} · ${store.t('deviceEnabled')}`} onclick={() => store.setDeviceEnabled(auxQuick.deviceKey, !auxQuick.enabled)}></button>
              </div>
              {#if aCanFollow}
              <div class="g-row stack">
                <span class="insp-label">{store.t('gSyncMode')}</span>
                <div class="segmented" data-cols="2">
                  <button type="button" class="seg-pill" class:is-current={aLinked} onclick={() => store.setDeviceSync(auxQuick.deviceKey, 'linked')}>{store.t('auxFollow')}</button>
                  <button type="button" class="seg-pill" class:is-current={!aLinked} onclick={() => store.setDeviceSync(auxQuick.deviceKey, 'independent')}>{store.t('auxIndependent')}</button>
                </div>
              </div>
              {/if}
              <div class="g-row">
                <span class="insp-label">{store.t('auxBrightness')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="0" max="100" step="1" value={Math.round(auxQuick.brightness * 100)} style={pctFill(Math.round(auxQuick.brightness * 100), 0, 100)} aria-label={`${store.deviceLabel(auxQuick)} · ${store.t('auxBrightness')}`} oninput={(e) => store.setDeviceBrightnessPercent(auxQuick.deviceKey, Number((e.currentTarget as HTMLInputElement).value))} />
                  <span class="slider-val">{Math.round(auxQuick.brightness * 100)}%</span>
                </div>
              </div>
              {#if !aLinked && aEffects.length}
              <div class="g-row stack">
                <span class="insp-label">{store.t('auxEffectLabel')}</span>
                <div class="segmented wrap">
                  {#each aEffects as fxId}
                    <button type="button" class="seg-pill" class:is-current={(store.mainLayerOf(auxQuick)?.fxId || aEffects[0]) === fxId} onclick={() => store.setDeviceEffect(auxQuick.deviceKey, fxId)}>{store.isNativeEffectDevice(auxQuick) ? store.nativeEffectLabel(fxId, store.lang, auxQuick) : (store.lang === 'en' ? EFFECT_NAME_EN[fxId] || store.effectOf(fxId)?.name || fxId : store.effectOf(fxId)?.name || fxId)}</button>
                  {/each}
                </div>
              </div>
              {/if}
            </div>
          {/if}
        </div>
      </details>
      {/if}

      <details class="header-menu theme-menu" bind:this={themeEl}>
        <summary class="header-action-trigger" title={store.t('themeLabel')} aria-label={store.t('themeLabel')}>
          <svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M4.93 19.07l1.41-1.41M17.66 6.34l1.41-1.41"/>
          </svg>
        </summary>
        <div class="header-menu-panel">
          {#each (['auto', 'light', 'dark'] as ThemePref[]) as pref}
            <button type="button" class="header-menu-option" class:is-current={store.themePref === pref} onclick={() => pickTheme(pref)}>
              <span>{pref === 'auto' ? store.t('themeAuto') : pref === 'light' ? store.t('themeLight') : store.t('themeDark')}</span>
              <span class="header-menu-check">✓</span>
            </button>
          {/each}
        </div>
      </details>

      <details class="header-menu language-menu" bind:this={langEl}>
        <summary class="header-action-trigger" title={store.t('langLabel')} aria-label={store.t('langLabel')}>
          <svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
            <path d="m5 8 6 6M4 14l6-6 2-3M2 5h12M7 2h1M22 22l-5-10-5 10M14 18h6"/>
          </svg>
        </summary>
        <div class="header-menu-panel">
          <button type="button" class="header-menu-option" class:is-current={store.lang === 'zh'} onclick={() => pickLang('zh')}>
            <span>简体中文</span><span class="header-menu-check">✓</span>
          </button>
          <button type="button" class="header-menu-option" class:is-current={store.lang === 'en'} onclick={() => pickLang('en')}>
            <span>English</span><span class="header-menu-check">✓</span>
          </button>
        </div>
      </details>

      {#if !store.embed}
        <button type="button" class="drawer-trigger" aria-label={store.t('openMenu')} onclick={() => drawerEl?.showModal()}>
          <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M3 6h18M3 12h18M3 18h12"/></svg>
        </button>
      {/if}
    </div>
  </div>
</header>

<dialog id="site-drawer" bind:this={drawerEl} onclick={(e) => { if (e.target === drawerEl) drawerEl?.close(); }}>
  <div class="drawer-panel">
    <div class="drawer-heading">
      <span class="brand">
        <TrLogo variant="full" size={22} class="site-mark" />
        <span>TopLapRGB</span>
      </span>
      <button type="button" class="icon-btn" aria-label={store.t('closeMenu')} onclick={() => drawerEl?.close()}>✕</button>
    </div>
    <nav class="drawer-nav">
      <button type="button" class="nav-item" aria-current={store.view === 'home' ? 'page' : 'false'} onclick={() => pickNav('home')}>{store.t('navHome')}</button>
      <button type="button" class="nav-item" aria-current={store.view === 'console' ? 'page' : 'false'} onclick={() => pickNav('console')}>{store.t('navConsole')}</button>
      <button type="button" class="nav-item" aria-current={store.view === 'settings' ? 'page' : 'false'} onclick={() => pickNav('settings')}>{store.t('navSettings')}</button>
    </nav>
    <div class="drawer-utility-group">
      <span class="drawer-utility-label">{store.t('themeLabel')}</span>
      <div class="segmented" data-cols="3">
        {#each (['auto', 'light', 'dark'] as ThemePref[]) as pref}
          <button type="button" class="seg-pill" class:is-current={store.themePref === pref} onclick={() => pickTheme(pref)}>
            {pref === 'auto' ? store.t('themeAuto') : pref === 'light' ? store.t('themeLight') : store.t('themeDark')}
          </button>
        {/each}
      </div>
    </div>
    <div class="drawer-utility-group">
      <span class="drawer-utility-label">{store.t('langLabel')}</span>
      <div class="segmented" data-cols="2">
        <button type="button" class="seg-pill" class:is-current={store.lang === 'zh'} onclick={() => pickLang('zh')}>简体中文</button>
        <button type="button" class="seg-pill" class:is-current={store.lang === 'en'} onclick={() => pickLang('en')}>English</button>
      </div>
    </div>
  </div>
</dialog>
