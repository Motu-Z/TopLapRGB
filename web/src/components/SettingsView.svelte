<script lang="ts">
  import CustomSelect from './CustomSelect.svelte';
  import KeyCalibrationModal from './KeyCalibrationModal.svelte';
  import ReferenceProjects from './ReferenceProjects.svelte';
  import { store, type GlobalHotkeyAction, type SettingsTab } from '../lib/store.svelte';
  import type { HotkeyBinding, HotkeyConfig, ThemePref, UIRunMode } from '../lib/types';
  import avatarUrl from '../assets/ZMotu.png';

  let fileInput = $state<HTMLInputElement>();
  let statusMsg = $state('');
  let statusTimer: ReturnType<typeof setTimeout> | undefined;
  let resetConfirm = $state(false);
  let presetMsg = $state('');
  let presetBusy = $state(false);
  let saveMsg = $state('');
  let saveBusy = $state(false);
  let savePersist = $state(false);
  let hotkeyMsg = $state('');
  let hotkeyBusy = $state(false);
  let globalHotkeyMsg = $state('');
  let recordingIdx = $state<number | null>(null);
  let diagOpen = $state(false);
  let calOpen = $state(false);

  const ACTION_META: Record<GlobalHotkeyAction, string> = {
    toggleLighting: 'setActToggleLighting',
    nextEffect: 'setActNextEffect',
    restoreSoftware: 'setActRestoreSoftware',
    restoreAndNextEffect: 'setActRestoreAndNextEffect',
  };

  const TABS: { id: SettingsTab; labelKey: string; icon: string }[] = [
    { id: 'general', labelKey: 'setTabGeneral', icon: 'M12 3v3M12 18v3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M3 12h3M18 12h3M4.9 19.1 7 17M17 7l2.1-2.1' },
    { id: 'input', labelKey: 'setTabInput', icon: 'M3 7h18v10H3zM7 11h1M11 11h1M15 11h2M7 14h10' },
    { id: 'firmware', labelKey: 'setTabFirmware', icon: 'M9 3v3M15 3v3M9 18v3M15 18v3M3 9h3M3 15h3M18 9h3M18 15h3M7 7h10v10H7z' },
    { id: 'sources', labelKey: 'setTabSources', icon: 'M4 12h4l3-7 4 14 3-7h2' },
    { id: 'data', labelKey: 'setTabData', icon: 'M12 3a9 9 0 1 0 9 9M12 8v4l3 2' },
    { id: 'about', labelKey: 'setTabAbout', icon: 'M12 11v5M12 8h.01M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0Z' },
  ];

  const deviceOptions = $derived(store.devices.map((d) => ({
    value: d.deviceKey,
    label: d.attached ? store.deviceLabel(d) : `${store.deviceLabel(d)} · ${store.t('deviceVirtual')}`,
  })));
  const capLabel = $derived(
    store.detected.cap === 'perkey' ? store.t('capPerKey')
      : store.detected.cap === '4zone' ? store.t('cap4Zone')
      : store.detected.cap === 'none' ? store.t('capNone')
      : store.t('cap1Zone')
  );
  const powerLabel = $derived(
    store.detected.hasBattery && store.detected.power === 'dc' ? store.t('powerDC') : store.t('powerAC')
  );
  const modeText = $derived(
    store.global.outputMode === 'firmware' ? store.t('modeFirmware')
      : store.global.outputMode === 'idle' ? store.t('modeOff')
      : store.t('modeSoftware')
  );
  const fw = $derived(store.firmware);
  const caps = $derived(store.capabilities);
  const hotkeyBindings = $derived(store.hotkeys.bindings ?? []);
  const missingSources = $derived(!caps.audioAvailable || !caps.screenAvailable || !caps.telemetryAvailable);
  const fwPresets = $derived(fw?.presets ?? []);
  const presetAvailable = $derived(!!fw?.supported && fwPresets.length > 0);
  const activePresetLabel = $derived.by(() => {
    if (!fw?.supported) return '—';
    if (!fw.activePreset) return store.t('fwPresetNone');
    const active = fw.presets.find((p) => p.id === fw.activePreset);
    if (active?.isCustom) return store.t('fwPresetCustom');
    return active?.name || fw.activePreset;
  });

  const brightnessSteps = $derived(Math.max(0, Math.round(store.active?.capabilities.brightnessSteps ?? 0)));
  const brightnessStepIndex = $derived(brightnessSteps > 0 ? Math.round(store.brightness * brightnessSteps) : 0);
  const diagJson = $derived(store.diagSnapshot());
  const deviceText = $derived.by(() => {
    const parts = [store.device.key, store.device.layoutId].filter(Boolean);
    return parts.length ? parts.join(' · ') : (store.layout?.id || '—');
  });

  function setTempStatus(msg: string) {
    statusMsg = msg;
    clearTimeout(statusTimer);
    statusTimer = setTimeout(() => {
      statusMsg = '';
      resetConfirm = false;
    }, 3200);
  }

  function clearTempStatus() {
    clearTimeout(statusTimer);
    statusMsg = '';
    resetConfirm = false;
  }

  function selectTab(tab: SettingsTab) {
    store.settingsTab = tab;
    recordingIdx = null;
    clearTempStatus();
  }

  function pctStyle(val: number, min: number, max: number) {
    return `--p:${max === min ? 0 : ((val - min) / (max - min)) * 100}%`;
  }

  function normalizeStep(raw: number): number {
    const v = Number.isFinite(raw) ? Math.round(raw) : 25;
    return Math.max(1, Math.min(100, v));
  }

  async function applyPreset(presetId: string) {
    if (!presetId || presetId === store.firmware?.activePreset || presetBusy) return;
    presetBusy = true;
    presetMsg = '';
    const err = await store.switchFirmwarePreset(presetId, false);
    presetBusy = false;
    presetMsg = err ? store.t('fwPresetFailed') + err : store.t('setFwPreviewApplied');
  }

  async function saveFirmware() {
    if (saveBusy) return;
    saveBusy = true;
    saveMsg = '';
    const err = await store.saveFirmwareFrame(savePersist && !!fw?.canWritePersist);
    saveBusy = false;
    saveMsg = err ? store.t('fwSaveFailed') + err : store.t('fwSaveDone');
  }

  async function commitHotkeys(next: HotkeyConfig) {
    if (hotkeyBusy) return;
    hotkeyBusy = true;
    hotkeyMsg = '';
    const err = await store.saveHotkeys(next);
    hotkeyBusy = false;
    if (err) hotkeyMsg = err;
  }

  function toggleHotkeys() {
    if (hotkeyBusy) return;
    void commitHotkeys({ ...store.hotkeys, bindings: hotkeyBindings, enabled: !store.hotkeys.enabled });
  }

  function setStep(e: Event) {
    const inp = e.currentTarget as HTMLInputElement;
    const next = normalizeStep(Number(inp.value));
    inp.value = String(next);
    if (next === store.hotkeys.brightnessStepPercent) return;
    void commitHotkeys({ ...store.hotkeys, bindings: hotkeyBindings, brightnessStepPercent: next });
  }

  function setBindingAction(index: number, value: string) {
    const action: HotkeyBinding['action'] = value === 'brightnessUp' ? 'brightnessUp' : 'brightnessDown';
    const bindings = hotkeyBindings.map((b, i) => (i === index ? { ...b, action } : b));
    void commitHotkeys({ ...store.hotkeys, bindings });
  }

  function onGlobalKeydown(e: KeyboardEvent) {
    if (recordingIdx === null) return;
    e.preventDefault();
    e.stopPropagation();
    if (e.key === 'Escape') {
      recordingIdx = null;
      return;
    }
    if (['Control', 'Alt', 'Shift', 'Meta'].includes(e.key)) return;
    const parts: string[] = [];
    if (e.ctrlKey) parts.push('Ctrl');
    if (e.altKey) parts.push('Alt');
    if (e.shiftKey) parts.push('Shift');
    if (e.metaKey) parts.push('Meta');
    const keyName = e.key.length === 1 ? e.key.toUpperCase() : e.key;
    parts.push(keyName);
    const combo = parts.join('+');
    const err = store.setGlobalBinding(recordingIdx, { combo });
    globalHotkeyMsg = err || `${store.t('setShortcutRecordedPrefix')}${combo}${store.t('setShortcutRecordedSuffix')}`;
    recordingIdx = null;
  }

  function handleExport() {
    const blob = new Blob([store.exportJson()], { type: 'application/json' });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = 'toplaprgb-profile.json';
    a.click();
    URL.revokeObjectURL(a.href);
    setTempStatus(store.t('setProfileExported'));
  }

  async function handleImport(e: Event) {
    const inp = e.currentTarget as HTMLInputElement;
    const file = inp.files?.[0];
    if (!file) return;
    const ok = store.importJson(await file.text());
    setTempStatus(ok ? store.t('setProfileImported') : store.t('setProfileInvalid'));
    inp.value = '';
  }

  async function copyDiag() {
    try {
      await navigator.clipboard.writeText(diagJson);
      setTempStatus(store.t('setDiagCopied'));
    } catch {
      setTempStatus(store.t('setDiagCopyFailed'));
    }
  }

  function handleReset() {
    if (!resetConfirm) {
      resetConfirm = true;
      setTempStatus(store.t('setResetConfirmHint'));
      return;
    }
    store.resetDefaults();
    resetConfirm = false;
    setTempStatus(store.t('setDefaultsRestored'));
  }
</script>

<svelte:window onkeydown={onGlobalKeydown} />

<section class="settings-stage">
  <div class="settings-shell">
    <aside class="settings-rail" aria-label={store.t('settingsTitle')}>
      <h1 class="settings-page-title">{store.t('settingsTitle')}</h1>
      <nav class="settings-nav">
        {#each TABS as tab (tab.id)}
          <button
            type="button"
            class="settings-nav-item"
            class:is-current={store.settingsTab === tab.id}
            aria-current={store.settingsTab === tab.id ? 'page' : 'false'}
            onclick={() => selectTab(tab.id)}
          >
            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <path d={tab.icon} />
            </svg>
            <span>{store.t(tab.labelKey)}</span>
          </button>
        {/each}
      </nav>
    </aside>

    <div class="settings-body">
      {#key store.settingsTab}
      <div class="settings-tab-pane tab-enter">
      {#if store.settingsTab === 'general'}
        <div class="card set-section">
          <h2>{store.t('setSecAppearance')}</h2>
          <div class="set-row">
            <span class="set-label">{store.t('themeLabel')}</span>
            <div class="segmented" data-cols="3">
              {#each (['auto', 'light', 'dark'] as ThemePref[]) as pref}
                <button type="button" class="seg-pill" class:is-current={store.themePref === pref} onclick={() => store.setThemePref(pref)}>
                  {pref === 'auto' ? store.t('themeAuto') : pref === 'light' ? store.t('themeLight') : store.t('themeDark')}
                </button>
              {/each}
            </div>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('langLabel')}</span>
            <div class="segmented" data-cols="2">
              <button type="button" class="seg-pill" class:is-current={store.lang === 'zh'} onclick={() => store.setLang('zh')}>简体中文</button>
              <button type="button" class="seg-pill" class:is-current={store.lang === 'en'} onclick={() => store.setLang('en')}>English</button>
            </div>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('skipHome')}</span>
            <button type="button" class="md-switch" role="switch" aria-checked={store.skipHome} aria-label={store.t('skipHome')} onclick={() => store.setSkipHome(!store.skipHome)}></button>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('setOpenInAppWindow')}</span>
            <button type="button" class="md-switch" role="switch" aria-checked={store.openInAppWindow} aria-label={store.t('setOpenInAppWindow')} onclick={() => store.openInAppWindow = !store.openInAppWindow}></button>
          </div>
          <div class="set-row">
            <div class="set-label-col">
              <span class="set-label">{store.t('setLocalPort')}</span>
              <p class="set-note">
                {store.t('setLocalPortHint')}{#if store.serverInfo.portFallback || (store.serverInfo.preferredPort > 0 && store.serverInfo.actualPort !== store.serverInfo.preferredPort)}{' '}{store.t('setLocalPortFallbackPrefix')}{store.serverInfo.actualPort}{/if}
              </p>
            </div>
            <div class="set-control">
              <span class="num-field is-wide">
                <input
                  type="number"
                  min="0"
                  max="65535"
                  step="1"
                  value={store.preferredPort}
                  aria-label={store.t('setLocalPort')}
                  onkeydown={(e) => {
                    if (e.key === 'Enter') (e.currentTarget as HTMLInputElement).blur();
                  }}
                  onchange={(e) => {
                    const raw = Number((e.currentTarget as HTMLInputElement).value);
                    const valid = Number.isInteger(raw) && (raw === 0 || (raw >= 1024 && raw <= 65535));
                    if (valid) {
                      store.preferredPort = raw;
                    } else {
                      store.showToast(store.t('setLocalPortInvalid'));
                      (e.currentTarget as HTMLInputElement).value = String(store.preferredPort);
                    }
                  }}
                />
              </span>
            </div>
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.t('setSecQuickMenu')}</h2>
          <div class="set-row">
            <span class="set-label">{store.t('quickMenuMode')}</span>
            <div class="segmented" data-cols="3">
              <button type="button" class="seg-pill" class:is-current={store.quickMenuMode === 'simple'} onclick={() => store.setQuickMenuMode('simple')}>{store.t('quickModeSimple')}</button>
              <button type="button" class="seg-pill" class:is-current={store.quickMenuMode === 'detailed'} onclick={() => store.setQuickMenuMode('detailed')}>{store.t('quickModeDetailed')}</button>
              <button type="button" class="seg-pill" class:is-current={store.quickMenuMode === 'custom'} onclick={() => store.setQuickMenuMode('custom')}>{store.t('quickModeCustom')}</button>
            </div>
          </div>
          {#each ([
            ['outputMode', 'qmOutputMode'],
            ['brightness', 'qmBrightness'],
            ['speed', 'qmSpeed'],
            ['targetFps', 'qmTargetFps'],
            ['idle', 'qmIdle'],
            ['idleFade', 'qmIdleFade'],
            ['wakeFade', 'qmWakeFade'],
            ['batMode', 'qmBatMode'],
            ['batLimits', 'qmBatLimits'],
          ] as const) as [id, labelKey]}
            <div class="set-row">
              <span class="set-label">{store.t(labelKey)}</span>
              <button
                type="button"
                class="md-switch"
                role="switch"
                aria-checked={store.showQuickItem(id)}
                aria-label={store.t(labelKey)}
                onclick={() => store.toggleQuickMenuItem(id)}
              ></button>
            </div>
          {/each}
        </div>

        <div class="card set-section">
          <h2>{store.t('setSecOutputPolicy')}</h2>
          <div class="set-row">
            <span class="set-label">{store.t('gOutputMode')}</span>
            <div class="segmented" data-cols="3">
              {#each (['software', 'firmware', 'idle'] as UIRunMode[]) as m}
                <button type="button" class="seg-pill" class:is-current={store.global.outputMode === m} onclick={() => store.global.outputMode = m}>
                  {m === 'software' ? store.t('modeSoftware') : m === 'firmware' ? store.t('modeFirmware') : store.t('modeOff')}
                </button>
              {/each}
            </div>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('gIdleBehavior')}</span>
            <div class="segmented" data-cols="2">
              <button type="button" class="seg-pill" class:is-current={store.global.idleBehavior === 'Blackout'} onclick={() => store.global.idleBehavior = 'Blackout'}>{store.t('idleBlackout')}</button>
              <button type="button" class="seg-pill" class:is-current={store.global.idleBehavior === 'HandBack'} onclick={() => store.global.idleBehavior = 'HandBack'}>{store.t('idleHandBack')}</button>
            </div>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('gTargetFps')}</span>
            <div class="segmented" data-cols="4">
              {#each [15, 30, 60] as f}
                <button type="button" class="seg-pill" class:is-current={!store.global.fpsCustom && store.global.fps === f} onclick={() => { store.global.fpsCustom = false; store.global.fps = f; }}>{f}</button>
              {/each}
              <button type="button" class="seg-pill" class:is-current={store.global.fpsCustom} onclick={() => store.global.fpsCustom = true}>{store.t('custom')}</button>
            </div>
          </div>
          {#if store.global.fpsCustom}
            <div class="set-row">
              <span class="set-label">{store.t('gCustomFps')}</span>
              <div class="set-control">
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="1" max="60" step="1" bind:value={store.global.fps} style={pctStyle(store.global.fps, 1, 60)} />
                  <span class="slider-val">{store.global.fps}</span>
                </div>
              </div>
            </div>
          {/if}
          <div class="set-row">
            <span class="set-label">{store.t('gSpeed')}</span>
            <div class="set-control">
              <div class="slider-wrap">
                <input type="range" class="md-slider" min="0.25" max="2" step="0.05" bind:value={store.global.speed} style={pctStyle(store.global.speed, 0.25, 2)} />
                <span class="slider-val">{store.global.speed.toFixed(2)}x</span>
              </div>
            </div>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('gIdle')}</span>
            <div class="segmented" data-cols="4">
              <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 0} onclick={() => { store.global.idleCustom = false; store.global.idle = 0; }}>{store.t('idleOff')}</button>
              <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 10} onclick={() => { store.global.idleCustom = false; store.global.idle = 10; }}>10s</button>
              <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 180} onclick={() => { store.global.idleCustom = false; store.global.idle = 180; }}>3m</button>
              <button type="button" class="seg-pill" class:is-current={store.global.idleCustom} onclick={() => store.global.idleCustom = true}>{store.t('custom')}</button>
            </div>
          </div>
          {#if store.global.idleCustom || store.global.idle > 0}
          <div class="set-row">
            <span class="set-label">{store.t('gIdleFade')}</span>
            <div class="segmented" data-cols="4">
              <button type="button" class="seg-pill" class:is-current={!store.global.idleFadeCustom && store.global.idleFade === 0} onclick={() => { store.global.idleFadeCustom = false; store.global.idleFade = 0; }}>{store.t('fadeOff')}</button>
              <button type="button" class="seg-pill" class:is-current={!store.global.idleFadeCustom && store.global.idleFade === 2} onclick={() => { store.global.idleFadeCustom = false; store.global.idleFade = 2; }}>2s</button>
              <button type="button" class="seg-pill" class:is-current={!store.global.idleFadeCustom && store.global.idleFade === 5} onclick={() => { store.global.idleFadeCustom = false; store.global.idleFade = 5; }}>5s</button>
              <button type="button" class="seg-pill" class:is-current={store.global.idleFadeCustom} onclick={() => store.global.idleFadeCustom = true}>{store.t('custom')}</button>
            </div>
          </div>
          <div class="set-row" hidden={!store.global.idleFadeCustom}>
            <span class="set-label">{store.t('gCustomFade')}</span>
            <div class="set-control">
              <span class="num-field">
                <input type="number" min="1" max="60" step="1" bind:value={store.global.idleFade} aria-label={store.t('gCustomFade')} />
                <span class="num-unit">{store.t('secondsUnit')}</span>
              </span>
            </div>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('gWakeFade')}</span>
            <div class="segmented" data-cols="4">
              <button type="button" class="seg-pill" class:is-current={!store.global.wakeFadeCustom && store.global.wakeFade === 0} onclick={() => { store.global.wakeFadeCustom = false; store.global.wakeFade = 0; }}>{store.t('fadeOff')}</button>
              <button type="button" class="seg-pill" class:is-current={!store.global.wakeFadeCustom && store.global.wakeFade === 2} onclick={() => { store.global.wakeFadeCustom = false; store.global.wakeFade = 2; }}>2s</button>
              <button type="button" class="seg-pill" class:is-current={!store.global.wakeFadeCustom && store.global.wakeFade === 5} onclick={() => { store.global.wakeFadeCustom = false; store.global.wakeFade = 5; }}>5s</button>
              <button type="button" class="seg-pill" class:is-current={store.global.wakeFadeCustom} onclick={() => store.global.wakeFadeCustom = true}>{store.t('custom')}</button>
            </div>
          </div>
          <div class="set-row" hidden={!store.global.wakeFadeCustom}>
            <span class="set-label">{store.t('gCustomWakeFade')}</span>
            <div class="set-control">
              <span class="num-field">
                <input type="number" min="1" max="60" step="1" bind:value={store.global.wakeFade} aria-label={store.t('gCustomWakeFade')} />
                <span class="num-unit">{store.t('secondsUnit')}</span>
              </span>
            </div>
          </div>
          {/if}
        </div>

      {:else if store.settingsTab === 'input'}
        <div class="card set-section">
          <h2>{store.t('setSecKeyboardInput')}</h2>
          <div class="set-row">
            <span class="set-label">{store.t('gKeyHook')}</span>
            <button type="button" class="md-switch" role="switch" aria-checked={store.global.keyHook} aria-label={store.t('gKeyHook')} onclick={() => store.global.keyHook = !store.global.keyHook}></button>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('setHotkeyEnable')}</span>
            <button type="button" class="md-switch" role="switch" aria-checked={store.hotkeys.enabled} aria-label={store.t('setHotkeyEnable')} disabled={hotkeyBusy} onclick={toggleHotkeys}></button>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('setHotkeyStep')}</span>
            <div class="set-control">
              <span class="num-field">
                <input type="number" min="1" max="100" step="1" value={store.hotkeys.brightnessStepPercent} disabled={hotkeyBusy} aria-label={store.t('setHotkeyStep')} onchange={setStep} />
                <span class="num-unit">%</span>
              </span>
            </div>
          </div>
          {#each hotkeyBindings as b, i (b.code)}
            <div class="set-row">
              <span class="set-label">ACPI {b.code}</span>
              <div class="set-control" style="width:170px">
                <CustomSelect
                  compact
                  value={b.action}
                  disabled={hotkeyBusy}
                  ariaLabel={`ACPI ${b.code}`}
                  options={[
                    { value: 'brightnessDown', label: store.t('hotkeyActionDown') },
                    { value: 'brightnessUp', label: store.t('hotkeyActionUp') },
                  ]}
                  onchange={(v) => setBindingAction(i, v)}
                />
              </div>
            </div>
          {/each}
          {#if hotkeyMsg}<p class="settings-inline-status">{hotkeyMsg}</p>{/if}
        </div>

        <div class="card set-section">
          <div class="set-sec-head">
            <h2 title={store.t('setShortcutsTooltip')}>
              {store.t('setSecGlobalShortcuts')}
            </h2>
            <button type="button" class="set-btn" onclick={() => { store.resetGlobalBindings(); globalHotkeyMsg = store.t('setShortcutsResetDone'); }}>
              {store.t('setResetDefaults')}
            </button>
          </div>
          {#each store.globalBindings as gb, idx (`${idx}-${gb.action}`)}
            <div class="set-row">
              <div class="set-control" style="width:200px">
                <CustomSelect
                  compact
                  value={gb.action}
                  ariaLabel={store.t('setShortcutActionAria')}
                  options={(Object.keys(ACTION_META) as GlobalHotkeyAction[]).map((k) => ({
                    value: k,
                    label: store.t(ACTION_META[k]),
                  }))}
                  onchange={(val) => {
                    const err = store.setGlobalBinding(idx, { action: val as GlobalHotkeyAction });
                    if (err) globalHotkeyMsg = err;
                  }}
                />
              </div>
              <button type="button" class="set-btn key-cap-btn" class:is-recording={recordingIdx === idx} onclick={() => recordingIdx = recordingIdx === idx ? null : idx}>
                {recordingIdx === idx ? store.t('setPressKeys') : gb.combo}
              </button>
            </div>
          {/each}
          {#if globalHotkeyMsg}<p class="settings-inline-status">{globalHotkeyMsg}</p>{/if}
        </div>

      {:else if store.settingsTab === 'firmware'}
        <div class="card set-section">
          <h2>{store.t('setDeviceTitle')}</h2>
          <div class="settings-kv">
            {#if store.devices.length > 0}
              <div class="settings-kv-row">
                <span class="k">{store.t('gDevice')}</span>
                <div class="settings-kv-control" style="width:220px">
                  <CustomSelect
                    compact
                    value={store.activeDeviceKey}
                    ariaLabel={store.t('gDevice')}
                    options={deviceOptions}
                    onchange={(v) => store.selectDevice(v)}
                  />
                </div>
              </div>
            {/if}
            {#if store.active}
              <div class="settings-kv-row">
                <span class="k">{store.t('deviceEnabled')}</span>
                <button type="button" class="md-switch" role="switch" aria-checked={store.activeEnabled} aria-label={store.t('deviceEnabled')} onclick={() => (store.activeEnabled = !store.activeEnabled)}></button>
              </div>
              <div class="settings-kv-row">
                <span class="k">{store.t('deviceBrightness')}</span>
                <div class="settings-kv-control" style={`width:${brightnessSteps > 0 ? 280 : 220}px`}>
                  {#if brightnessSteps > 0}
                    <div class="segmented" data-cols={brightnessSteps + 1}>
                      {#each Array.from({ length: brightnessSteps + 1 }, (_, i) => i) as step}
                        <button
                          type="button"
                          class="seg-pill"
                          class:is-current={brightnessStepIndex === step}
                          onclick={() => (store.brightness = step / brightnessSteps)}
                        >{Math.round((step / brightnessSteps) * 100)}%</button>
                      {/each}
                    </div>
                  {:else}
                    <div class="slider-wrap">
                      <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={store.deviceBrightnessPercent} style={pctStyle(store.deviceBrightnessPercent, 0, 100)} />
                      <span class="slider-val">{store.deviceBrightnessPercent}%</span>
                    </div>
                  {/if}
                </div>
              </div>
            {/if}
            <div class="settings-kv-row"><span class="k">{store.t('gCap')}</span><span class="v">{capLabel}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('gPower')}</span><span class="v">{powerLabel}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('setRunMode')}</span><span class="v">{modeText}</span></div>
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.t('setFwTitle')}</h2>
          <div class="settings-kv">
            <div class="settings-kv-row"><span class="k">{store.t('gFwSupported')}</span><span class="v">{fw?.supported ? store.t('setFwConnected') : store.t('setFwNotAttached')}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('gFwRead')}</span><span class="v">{fw?.canRead ? '✓' : '—'}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('gFwPersist')}</span><span class="v">{fw?.canWritePersist ? '✓' : '—'}</span></div>
            <div class="settings-kv-row">
              <span class="k">{store.t('gFwPreset')}</span>
              {#if presetAvailable}
                <div class="settings-kv-control" style="width:220px">
                  <CustomSelect
                    compact
                    value={fw?.activePreset ?? ''}
                    disabled={presetBusy}
                    placeholder={store.t('fwPresetNone')}
                    ariaLabel={store.t('gFwPreset')}
                    options={fwPresets.map((p) => ({
                      value: p.id,
                      label: p.isCustom ? store.t('fwPresetCustom') : `${p.name} (${p.id})`,
                    }))}
                    onchange={applyPreset}
                  />
                </div>
              {:else}
                <span class="v">{activePresetLabel}</span>
              {/if}
            </div>
            <div class="settings-kv-row">
              <span class="k">{store.t('fwSavePersist')}</span>
              <button type="button" class="md-switch" role="switch" aria-checked={savePersist && !!fw?.canWritePersist} aria-label={store.t('fwSavePersist')} disabled={saveBusy || !fw?.canWritePersist} onclick={() => savePersist = !savePersist}></button>
            </div>
          </div>
          {#if presetMsg}<p class="settings-inline-status">{presetMsg}</p>{/if}
          <div class="settings-actions">
            <button type="button" class="set-btn primary" disabled={saveBusy || !fw?.supported} onclick={saveFirmware}>{store.t('fwSaveAction')}</button>
          </div>
          {#if saveMsg}<p class="settings-inline-status">{saveMsg}</p>{/if}
        </div>

      {:else if store.settingsTab === 'sources'}
        <div class="card set-section">
          <h2>{store.t('setSignalTitle')}</h2>
          <div class="settings-kv">
            <div class="settings-kv-row"><span class="k">{store.t('capAudio')}</span><span class="v">{caps.audioAvailable ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('capScreen')}</span><span class="v">{caps.screenAvailable ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('capTelemetry')}</span><span class="v">{caps.telemetryAvailable ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('capFirmwareRead')}</span><span class="v">{caps.firmwareRead ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('capFirmwarePersist')}</span><span class="v">{caps.firmwarePersist ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
          </div>
          {#if missingSources}
            <p class="fw-note" style="margin-top:12px">{store.t('fxUnavailableNotice')}</p>
          {/if}
        </div>

        <div class="card set-section">
          <h2>{store.t('setSecScreenBackend')}</h2>
          <div class="settings-kv">
            <div class="settings-kv-row"><span class="k">{store.t('setCaptureSource')}</span><span class="v">{caps.screenBackend || 'None'}</span></div>
          </div>
        </div>

      {:else if store.settingsTab === 'data'}
        <div class="card set-section">
          <div class="set-row-head">
            <div class="set-label-col">
              <h2>{store.t('setSecBackup')}</h2>
              <p class="set-note">{store.t('setSecBackupDesc')}</p>
            </div>
            <div class="set-inline-actions">
              <button type="button" class="set-btn" onclick={() => fileInput?.click()}>{store.t('importCfg')}</button>
              <button type="button" class="set-btn" onclick={handleExport}>{store.t('exportCfg')}</button>
              <input type="file" bind:this={fileInput} accept="application/json,.json" hidden onchange={handleImport} />
            </div>
          </div>
        </div>

        {#if store.capabilities.supportsCalibration}
          <div class="card set-section">
            <div class="set-row-head">
              <div class="set-label-col">
                <h2>{store.t('setSecCalibration')}</h2>
                <p class="set-note">{store.t('setSecCalibrationDesc')}</p>
              </div>
              <div class="set-inline-actions">
                <button type="button" class="set-btn" onclick={() => calOpen = true}>{store.t('calOpenBtn')}</button>
              </div>
            </div>
          </div>
        {/if}

        <div class="card set-section">
          <div class="set-row-head">
            <div class="set-label-col">
              <h2>{store.t('setSecDiagnostics')}</h2>
              <p class="set-note">{store.t('setSecDiagnosticsDesc')}</p>
            </div>
            <div class="set-inline-actions">
              <button type="button" class="set-btn" onclick={copyDiag}>{store.t('setDiagCopy')}</button>
              <a
                class="set-btn"
                href="https://github.com/Motu-Z/TopLapRGB/issues/new?template=app_report.yml"
                target="_blank"
                rel="noreferrer"
                onclick={() => void copyDiag()}
              >
                <span>{store.t('setDiagReport')}</span>
                <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
              </a>
            </div>
          </div>
          <button type="button" class="diag-toggle" aria-expanded={diagOpen} onclick={() => diagOpen = !diagOpen}>
            <span>{diagOpen ? store.t('setDiagHide') : store.t('setDiagToggle')}</span>
            <svg class="diag-toggle-arrow" class:is-open={diagOpen} width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
          </button>
          {#if diagOpen}
            <pre class="diag-preview">{diagJson}</pre>
          {/if}
        </div>
        {#if calOpen}
          <KeyCalibrationModal open={calOpen} onclose={() => calOpen = false} />
        {/if}

        <div class="card set-section">
          <div class="set-row-head">
            <div class="set-label-col">
              <h2>{store.t('resetAllCfg')}</h2>
              <p class="set-note">{store.t('setResetDesc')}</p>
            </div>
            <div class="set-inline-actions">
              <button type="button" class="set-btn danger" onclick={handleReset}>
                {resetConfirm ? store.t('setResetConfirmBtn') : store.t('resetAllCfg')}
              </button>
            </div>
          </div>
          {#if statusMsg}<p class="settings-inline-status">{statusMsg}</p>{/if}
        </div>

      {:else if store.settingsTab === 'about'}
        <div class="card set-section">
          <h2>{store.t('setSecProject')}</h2>
          <div class="settings-kv">
            <div class="settings-kv-row"><span class="k">{store.t('setAppLabel')}</span><span class="v">TopLapRGB</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('setVersionLabel')}</span><span class="v">{store.appVersion || '—'}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('setLicenseLabel')}</span><span class="v">Apache-2.0</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('setHardwareTarget')}</span><span class="v">{deviceText}</span></div>
          </div>
          <div class="settings-actions">
            <a class="set-btn primary" href="https://github.com/Motu-Z/TopLapRGB/releases" target="_blank" rel="noreferrer">
              <span>{store.t('setCheckReleases')}</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
            <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB/blob/main/docs/COMPATIBILITY_MATRIX.md" target="_blank" rel="noreferrer">
              <span>{store.t('setCompatMatrix')}</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.t('setSecMaintainer')}</h2>
          <a class="wa-author" href="https://github.com/Motu-Z" target="_blank" rel="noreferrer" title="GitHub · Motu-Z">
            <div class="wa-avatar"><img src={avatarUrl} alt="ZMotu" /></div>
            <div class="wa-author-meta">
              <div class="wa-author-name">ZMotu</div>
              <div class="wa-author-sub">{store.t('setMaintainerRole')}</div>
            </div>
          </a>
          <div class="settings-actions">
            <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer">
              <span>GitHub</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
            <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer">
              <span>{store.t('setStarGithub')}</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.t('aboutCreditsTitle')}</h2>
          <ReferenceProjects />
        </div>
      {/if}
      </div>
      {/key}
    </div>
  </div>
</section>
