<script lang="ts">
  import ColorField from './ColorField.svelte';
  import CustomSelect from './CustomSelect.svelte';
  import DeviceIcon from './DeviceIcon.svelte';
  import KeyCalibrationModal from './KeyCalibrationModal.svelte';
  import ReferenceProjects from './ReferenceProjects.svelte';
  import { fetchCalibrationLayouts, fetchStartupState, openLogDirectory, setStartupEnabled, type FirmwarePresetOptions } from '../lib/api';
  import { FPS_PRESETS, fwPresetLabel } from '../lib/meta';
  import { IDLE_SLIDER_MAX, formatIdleSec, idleSecToSlider, idleSliderToSec } from '../lib/idleTime';
  import { store, type GlobalHotkeyAction, type SettingsTab } from '../lib/store.svelte';
  import type { CalibrationLayoutSummary, HotkeyBinding, HotkeyConfig, QuickMenuItemId, RgbColor, ThemePref } from '../lib/types';
  import avatarUrl from '../assets/ZMotu.png';

  type DeviceUi = (typeof store.devices)[number];

  const DEFAULT_FW_PALETTE = ['#ff0000', '#ff8000', '#ffff00', '#00ff00', '#00ffff', '#0000ff', '#ff00ff'];

  function rgbHex(c: RgbColor): string {
    const part = (v: number) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0');
    return `#${part(c.r)}${part(c.g)}${part(c.b)}`;
  }

  let fileInput = $state<HTMLInputElement>();
  let resetConfirm = $state(false);
  let presetMsg = $state('');
  let presetBusy = $state(false);
  let saveMsg = $state('');
  let saveBusy = $state(false);
  let savePersist = $state(false);
  let fwBrightness = $state(100);
  let fwSpeed = $state(5);
  let fwDirection = $state(0);
  let fwColors = $state<string[]>(['#ff0000']);
  let fwDraftKey = '';
  let hotkeyMsg = $state('');
  let hotkeyBusy = $state(false);
  let globalHotkeyMsg = $state('');
  let recordingIdx = $state<number | null>(null);
  let stepDraft = $state<number | null>(null);
  let diagOpen = $state(false);
  let logDirBusy = $state(false);
  let calOpen = $state(false);
  let layoutList = $state<CalibrationLayoutSummary[]>([]);
  let layoutBusy = $state(false);
  let autoStartSupported = $state(false);
  let autoStartEnabled = $state(false);
  let autoStartBusy = $state(false);

  const ACTION_META: Record<GlobalHotkeyAction, string> = {
    toggleLighting: 'setActToggleLighting',
    nextEffect: 'setActNextEffect',
    restoreSoftware: 'setActRestoreSoftware',
    restoreAndNextEffect: 'setActRestoreAndNextEffect',
  };

  const TABS: { id: SettingsTab; labelKey: string; icon: string }[] = [
    { id: 'general', labelKey: 'setTabGeneral', icon: '<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M2 12h3M19 12h3M4.9 19.1 7 17M17 7l2.1-2.1"/>' },
    { id: 'output', labelKey: 'setTabOutput', icon: '<path d="M13 2 4 14h7l-1 8 9-12h-7l1-8Z"/>' },
    { id: 'devices', labelKey: 'setTabDevices', icon: '<rect x="3" y="6" width="18" height="11" rx="2"/><path d="M8 21h8M12 17v4"/>' },
    { id: 'input', labelKey: 'setTabInput', icon: '<rect x="3" y="7" width="18" height="10" rx="2"/><path d="M7 11h.01M11 11h.01M15 11h2M7 14h10"/>' },
    { id: 'sources', labelKey: 'setTabSources', icon: '<path d="M3 12h4l3-7 4 14 3-7h4"/>' },
    { id: 'firmware', labelKey: 'setTabFirmware', icon: '<rect x="6.5" y="6.5" width="11" height="11" rx="2"/><path d="M9.5 3v3.5M14.5 3v3.5M9.5 17.5V21M14.5 17.5V21M3 9.5h3.5M3 14.5h3.5M17.5 9.5H21M17.5 14.5H21"/>' },
    { id: 'config', labelKey: 'setTabConfig', icon: '<path d="M4 20h16M7 16V8m5 8V4m5 12v-5"/>' },
    { id: 'about', labelKey: 'setTabAbout', icon: '<circle cx="12" cy="12" r="9"/><path d="M12 16v-4M12 8h.01"/>' },
  ];

  const QUICK_ITEM_DEFS: { key: QuickMenuItemId; labelKey: string }[] = [
    { key: 'device', labelKey: 'qmDevice' },
    { key: 'runMode', labelKey: 'qmRunMode' },
    { key: 'brightness', labelKey: 'gMasterBrightness' },
    { key: 'speed', labelKey: 'qmSpeed' },
    { key: 'fps', labelKey: 'qmFps' },
    { key: 'idle', labelKey: 'qmIdle' },
    { key: 'idleFade', labelKey: 'qmIdleFade' },
    { key: 'wakeFade', labelKey: 'qmWakeFade' },
    { key: 'idleAction', labelKey: 'gIdleAction' },
    { key: 'battery', labelKey: 'qmBattery' },
    { key: 'batteryLimits', labelKey: 'qmBatLimits' },
  ];

  const deviceOptions = $derived((store.keyboards.length ? store.keyboards : store.devices).map((d) => ({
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

  $effect(() => {
    if (store.settingsTab === 'devices') void store.refreshState();
  });
  $effect(() => {
    if (store.settingsTab === 'general') void loadAutoStart();
  });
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
    return active ? fwPresetLabel(active, store.lang) : fw.activePreset;
  });
  const activeFwPreset = $derived(fwPresets.find((p) => p.id === fw?.activePreset) ?? null);
  const fwNativePreset = $derived(activeFwPreset && !activeFwPreset.isCustom ? activeFwPreset : null);
  const fwDirectionOptions = $derived.by(() => {
    const kind = fwNativePreset?.directionKind ?? 'None';
    if (kind === 'Binary') return [{ value: 0, label: store.t('fwDirRandom') }, { value: 1, label: store.t('fwDirKey') }];
    if (kind === 'Wave4') return [
      { value: 1, label: store.t('fwDirRight') }, { value: 2, label: store.t('fwDirLeft') },
      { value: 3, label: store.t('fwDirUp') }, { value: 4, label: store.t('fwDirDown') },
    ];
    return [];
  });

  $effect(() => {
    const preset = fwNativePreset;
    const activeId = fw?.activePreset ?? '';
    const params = fw?.currentParams ?? null;
    if (!preset) {
      fwDraftKey = '';
      return;
    }
    const key = `${activeId}|${JSON.stringify(params)}`;
    if (key === fwDraftKey) return;
    fwDraftKey = key;
    fwBrightness = Math.max(0, Math.min(100, Math.round(params?.brightness ?? 100)));
    fwSpeed = Math.max(1, Math.min(10, Math.round(params?.speed ?? 5)));
    fwDirection = params?.direction ?? (preset.directionKind === 'Wave4' ? 1 : 0);
    const palette = (params?.colors ?? []).map(rgbHex);
    if (preset.colorBehavior === 'Single') fwColors = [palette[0] ?? '#ff0000'];
    else if (preset.colorBehavior === 'Palette7') fwColors = palette.length ? palette.slice(0, 7) : [...DEFAULT_FW_PALETTE];
  });

  const brightnessSteps = $derived(Math.max(0, Math.round(store.active?.capabilities.brightnessSteps ?? 0)));
  const brightnessStepIndex = $derived(brightnessSteps > 0 ? Math.round(store.brightness * brightnessSteps) : 0);
  const diagJson = $derived(store.diagSnapshot());
  const actualBackend = $derived.by(() => {
    const b = store.capabilities.screenBackend;
    if (b && b !== 'None') return b;
    if (store.capabilities.screenAvailable) return store.screenBackendPref === 'GDI' ? 'GDI' : 'DXGI';
    return '';
  });
  const showActualBackend = $derived(
    !!actualBackend && (store.screenBackendPref === 'Auto' || store.screenBackendPref !== actualBackend),
  );
  const layoutOptions = $derived.by(() => {
    const curId = store.layout?.id ?? '';
    const list = layoutList.map((l) => ({
      value: l.id,
      label: l.name && l.name !== l.id ? `${l.name} (${l.id})` : l.id,
    }));
    if (curId && !list.some((o) => o.value === curId)) {
      const curName = store.layout?.name;
      list.unshift({ value: curId, label: curName && curName !== curId ? `${curName} (${curId})` : curId });
    }
    return list;
  });
  const portFallbackVisible = $derived(
    store.serverInfo.portFallback
      || (store.serverInfo.preferredPort > 0 && store.serverInfo.actualPort !== store.serverInfo.preferredPort),
  );
  const stepValue = $derived(stepDraft ?? store.hotkeys.brightnessStepPercent);

  $effect(() => {
    if (store.settingsTab !== 'config') return;
    let cancelled = false;
    fetchCalibrationLayouts()
      .then((list) => { if (!cancelled) layoutList = list; })
      .catch(() => { /* 布局列表加载失败时保留当前布局选项 */ });
    return () => { cancelled = true; };
  });

  function num(e: Event): number {
    return Number((e.currentTarget as HTMLInputElement).value);
  }

  function selectTab(tab: SettingsTab) {
    store.settingsTab = tab;
    recordingIdx = null;
    resetConfirm = false;
    diagOpen = false;
  }

  function pctStyle(val: number, min: number, max: number) {
    return `--p:${max === min ? 0 : ((val - min) / (max - min)) * 100}%`;
  }

  function isPrimary(d: DeviceUi): boolean {
    return store.devices.length > 1 && store.primary?.deviceKey === d.deviceKey;
  }

  function deviceBriStep(d: DeviceUi): number {
    const steps = d.capabilities.brightnessSteps;
    return steps && steps > 0 ? Math.round(100 / steps) : 1;
  }

  function normalizeStep(raw: number): number {
    const v = Number.isFinite(raw) ? Math.round(raw / 5) * 5 : 25;
    return Math.max(5, Math.min(25, v || 25));
  }

  async function applyPreset(presetId: string) {
    if (!presetId || presetId === store.firmware?.activePreset || presetBusy) return;
    presetBusy = true;
    presetMsg = '';
    const err = await store.switchFirmwarePreset(presetId, false);
    presetBusy = false;
    presetMsg = err ? store.t('fwPresetFailed') + err : store.t('fwPreviewApplied');
  }

  async function applyFirmwareParams(persist: boolean) {
    const preset = fwNativePreset;
    if (!preset || presetBusy) return;
    presetBusy = true;
    presetMsg = '';
    const options: FirmwarePresetOptions = { brightness: fwBrightness };
    if (preset.hasSpeed) options.speed = fwSpeed;
    if (preset.directionKind !== 'None') options.direction = fwDirection;
    if (preset.editableColor) options.colors = preset.colorBehavior === 'Single' ? fwColors.slice(0, 1) : fwColors.slice(0, 7);
    const write = persist && !!fw?.canWritePersist;
    const err = await store.switchFirmwarePreset(preset.id, write, options);
    presetBusy = false;
    if (err) {
      presetMsg = (write ? store.t('fwWriteFailed') : store.t('fwPresetFailed')) + err;
      return;
    }
    presetMsg = write ? store.t('fwWriteDone') : store.t('fwPreviewApplied');
  }

  function setFwColor(index: number, hex: string) {
    fwColors = fwColors.map((c, i) => (i === index ? hex : c));
  }

  function addFwColor() {
    if (fwColors.length < 7) fwColors = [...fwColors, '#ffffff'];
  }

  function removeFwColor(index: number) {
    if (fwColors.length > 1) fwColors = fwColors.filter((_, i) => i !== index);
  }

  async function saveFirmware() {
    if (saveBusy) return;
    saveBusy = true;
    saveMsg = '';
    const err = await store.saveFirmwareFrame(savePersist && !!fw?.canWritePersist);
    saveBusy = false;
    saveMsg = err ? store.t('fwSaveFailed') + err : store.t('fwSaveDone');
  }

  async function pickLayout(layoutId: string) {
    if (!layoutId || layoutId === store.layout?.id || layoutBusy) return;
    layoutBusy = true;
    const err = await store.switchLayout(layoutId);
    layoutBusy = false;
    if (!err) store.showToast(store.t('layoutChanged'));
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
    stepDraft = null;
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
    store.showToast(store.t('setProfileExported'));
  }

  async function handleImport(e: Event) {
    const inp = e.currentTarget as HTMLInputElement;
    const file = inp.files?.[0];
    if (!file) return;
    const ok = store.importJson(await file.text());
    store.showToast(ok ? store.t('setProfileImported') : store.t('setProfileInvalid'));
    inp.value = '';
  }

  async function copyDiag() {
    try {
      await navigator.clipboard.writeText(diagJson);
      store.showToast(store.t('setDiagCopied'));
    } catch {
      store.showToast(store.t('setDiagCopyFailed'));
    }
  }

  async function openLogs() {
    if (logDirBusy) return;
    logDirBusy = true;
    try {
      await openLogDirectory();
      store.showToast(store.t('setOpenLogDirDone'));
    } catch (e) {
      const detail = e instanceof Error ? e.message.trim() : '';
      store.showToast(detail || store.t('setOpenLogDirFailed'));
    } finally {
      logDirBusy = false;
    }
  }

  async function loadAutoStart() {
    try {
      const state = await fetchStartupState();
      autoStartSupported = state.supported;
      autoStartEnabled = state.enabled;
    } catch {
      autoStartSupported = false;
    }
  }

  async function toggleAutoStart() {
    if (autoStartBusy) return;
    autoStartBusy = true;
    try {
      const state = await setStartupEnabled(!autoStartEnabled);
      autoStartEnabled = state.enabled;
    } catch (e) {
      const detail = e instanceof Error ? e.message.trim() : '';
      store.showToast(detail || store.t('setAutoStartFailed'));
    } finally {
      autoStartBusy = false;
    }
  }

  function askReset() {
    resetConfirm = true;
  }

  function confirmReset() {
    resetConfirm = false;
    store.resetDefaults();
    store.showToast(store.t('setDefaultsRestored'));
  }
</script>

<svelte:window onkeydown={onGlobalKeydown} />

{#snippet extIcon()}
  <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8" /></svg>
{/snippet}

<section class="settings-stage">
  <div class="settings-inner">
    <h1 class="settings-page-title">{store.t('settingsTitle')}</h1>
    <div class="settings-layout">
      <nav class="settings-nav" aria-label={store.t('settingsTitle')}>
        {#each TABS as tab (tab.id)}
          <button
            type="button"
            class="settings-nav-btn"
            class:is-current={store.settingsTab === tab.id}
            aria-current={store.settingsTab === tab.id ? 'page' : 'false'}
            onclick={() => selectTab(tab.id)}
          >
            <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">{@html tab.icon}</svg>
            <span>{store.t(tab.labelKey)}</span>
          </button>
        {/each}
      </nav>

      {#key store.settingsTab}
        <div class="tab-enter">
          {#if store.settingsTab === 'general'}
            <div class="card set-card">
              <h2>{store.t('secInterface')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('themeLabel')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="3" style="width:210px">
                    {#each (['auto', 'light', 'dark'] as ThemePref[]) as pref}
                      <button type="button" class="seg-pill" class:is-current={store.themePref === pref} onclick={() => store.setThemePref(pref)}>
                        {pref === 'auto' ? store.t('themeAuto') : pref === 'light' ? store.t('themeLight') : store.t('themeDark')}
                      </button>
                    {/each}
                  </div>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('langLabel')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="2" style="width:180px">
                    <button type="button" class="seg-pill" class:is-current={store.lang === 'zh'} onclick={() => store.setLang('zh')}>简体中文</button>
                    <button type="button" class="seg-pill" class:is-current={store.lang === 'en'} onclick={() => store.setLang('en')}>English</button>
                  </div>
                </div>
              </div>
            </div>

            <div class="card set-card">
              <h2>{store.t('secStartup')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('skipHome')}</span>
                <div class="set-control">
                  <button type="button" class="md-switch" role="switch" aria-checked={store.skipHome} aria-label={store.t('skipHome')} onclick={() => store.setSkipHome(!store.skipHome)}></button>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('setOpenInAppWindow')}</span>
                <div class="set-control">
                  <button type="button" class="md-switch" role="switch" aria-checked={store.openInAppWindow} aria-label={store.t('setOpenInAppWindow')} onclick={() => (store.openInAppWindow = !store.openInAppWindow)}></button>
                </div>
              </div>
              {#if autoStartSupported}
                <div class="set-row">
                  <span class="set-label" title={store.t('setAutoStartHint')}>{store.t('setAutoStart')}</span>
                  <div class="set-control">
                    <button type="button" class="md-switch" role="switch" aria-checked={autoStartEnabled} aria-label={store.t('setAutoStart')} title={store.t('setAutoStartHint')} onclick={toggleAutoStart}></button>
                  </div>
                </div>
              {/if}
              <div class="set-row">
                <span class="set-label" title={store.t('setLocalPortHint')}>{store.t('setLocalPort')}</span>
                <div class="set-control">
                  <input
                    type="number"
                    class="set-input"
                    style="width:110px"
                    min="0"
                    max="65535"
                    step="1"
                    value={store.preferredPort}
                    aria-label={store.t('setLocalPort')}
                    title={store.t('setLocalPortHint')}
                    onkeydown={(e) => {
                      if (e.key === 'Enter') (e.currentTarget as HTMLInputElement).blur();
                    }}
                    onchange={(e) => {
                      const inp = e.currentTarget as HTMLInputElement;
                      const raw = Number(inp.value);
                      const valid = Number.isInteger(raw) && (raw === 0 || (raw >= 1024 && raw <= 65535));
                      if (valid) {
                        store.preferredPort = raw;
                      } else {
                        store.showToast(store.t('setLocalPortInvalid'));
                        inp.value = String(store.preferredPort);
                      }
                    }}
                  />
                </div>
              </div>
              {#if portFallbackVisible}
                <div class="set-warn">{store.t('portFallbackWarn').replace('{port}', String(store.serverInfo.actualPort))}</div>
              {/if}
            </div>

            <div class="card set-card">
              <h2>{store.t('setSecQuickMenu')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('quickMenuMode')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="3" style="width:236px">
                    <button type="button" class="seg-pill" class:is-current={store.quickMenuMode === 'compact'} onclick={() => store.setQuickMenuMode('compact')}>{store.t('quickModeCompact')}</button>
                    <button type="button" class="seg-pill" class:is-current={store.quickMenuMode === 'detailed'} onclick={() => store.setQuickMenuMode('detailed')}>{store.t('quickModeDetailed')}</button>
                    <button type="button" class="seg-pill" class:is-current={store.quickMenuMode === 'custom'} onclick={() => store.setQuickMenuMode('custom')}>{store.t('quickModeCustom')}</button>
                  </div>
                </div>
              </div>
              {#if store.quickMenuMode === 'custom'}
                <div class="quick-custom-grid">
                  {#each QUICK_ITEM_DEFS as it (it.key)}
                    <div class="quick-custom-item">
                      <span>{store.t(it.labelKey)}</span>
                      <button
                        type="button"
                        class="md-switch"
                        role="switch"
                        aria-checked={store.showQuickItem(it.key)}
                        aria-label={store.t(it.labelKey)}
                        onclick={() => store.toggleQuickMenuItem(it.key)}
                      ></button>
                    </div>
                  {/each}
                </div>
              {/if}
            </div>

          {:else if store.settingsTab === 'output'}
            <div class="card set-card">
              <h2>{store.t('secOutput')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('gMasterBrightness')}</span>
                <div class="set-control">
                  <div class="slider-wrap" style="width:220px">
                    <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={store.masterBrightness} style={pctStyle(store.masterBrightness, 0, 100)} />
                    <span class="slider-val">{store.masterBrightness}%</span>
                  </div>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gOutputMode')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="3" style="width:220px">
                    {#each ([['ActiveSoftware', 'modeSoftware'], ['FirmwareNative', 'modeFirmware'], ['Idle', 'modeOff']] as const) as [m, key]}
                      <button type="button" class="seg-pill" class:is-current={store.runMode === m} onclick={() => (store.runMode = m)}>{store.t(key)}</button>
                    {/each}
                  </div>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gIdleBehavior')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="2" style="width:210px">
                    {#each ([['Blackout', 'idleBlackout'], ['HandBack', 'idleHandBack']] as const) as [v, key]}
                      <button type="button" class="seg-pill" class:is-current={store.idleBehavior === v} onclick={() => (store.idleBehavior = v)}>{store.t(key)}</button>
                    {/each}
                  </div>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gTargetFps')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="4" style="width:264px">
                    {#each FPS_PRESETS as f}
                      <button type="button" class="seg-pill" class:is-current={!store.global.fpsCustom && store.global.fps === f} onclick={() => { store.global.fpsCustom = false; store.global.fps = f; }}>{f}</button>
                    {/each}
                    <button type="button" class="seg-pill" class:is-current={store.global.fpsCustom} onclick={() => (store.global.fpsCustom = true)}>{store.t('custom')}</button>
                  </div>
                </div>
              </div>
              {#if store.global.fpsCustom}
                <div class="set-row">
                  <span class="set-label">{store.t('gCustomFps')}</span>
                  <div class="set-control">
                    <div class="slider-wrap" style="width:220px">
                      <input type="range" class="md-slider" min="1" max="60" step="1" bind:value={store.global.fps} style={pctStyle(store.global.fps, 1, 60)} />
                      <span class="slider-val">{store.global.fps} FPS</span>
                    </div>
                  </div>
                </div>
              {/if}
              <div class="set-row">
                <span class="set-label">{store.t('gSpeed')}</span>
                <div class="set-control">
                  <div class="slider-wrap" style="width:220px">
                    <input type="range" class="md-slider" min="0.25" max="2" step="0.05" bind:value={store.global.speed} style={pctStyle(store.global.speed, 0.25, 2)} />
                    <span class="slider-val">{store.global.speed.toFixed(2)}x</span>
                  </div>
                </div>
              </div>
            </div>

            <div class="card set-card">
              <h2>{store.t('secIdle')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('idleShort')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="4" style="width:264px">
                    <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 0} onclick={() => { store.global.idleCustom = false; store.global.idle = 0; }}>{store.t('idleOff')}</button>
                    <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 10} onclick={() => { store.global.idleCustom = false; store.global.idle = 10; }}>10s</button>
                    <button type="button" class="seg-pill" class:is-current={!store.global.idleCustom && store.global.idle === 180} onclick={() => { store.global.idleCustom = false; store.global.idle = 180; }}>3m</button>
                    <button type="button" class="seg-pill" class:is-current={store.global.idleCustom} onclick={() => (store.global.idleCustom = true)}>{store.t('custom')}</button>
                  </div>
                </div>
              </div>
              {#if store.global.idleCustom}
                <div class="set-row">
                  <span class="set-label">{store.t('gCustomIdle')}</span>
                  <div class="set-control">
                    <div class="slider-wrap" style="width:220px">
                      <input
                        type="range"
                        class="md-slider"
                        min="0"
                        max={IDLE_SLIDER_MAX}
                        step="1"
                        value={idleSecToSlider(store.idleTimeoutSeconds)}
                        style={pctStyle(idleSecToSlider(store.idleTimeoutSeconds), 0, IDLE_SLIDER_MAX)}
                        aria-label={store.t('gCustomIdle')}
                        oninput={(e) => (store.global.idleCustomSec = idleSliderToSec(Number((e.currentTarget as HTMLInputElement).value)))}
                      />
                      <span class="slider-val">{formatIdleSec(store.idleTimeoutSeconds)}</span>
                    </div>
                  </div>
                </div>
              {/if}
              {#if store.idleTimeoutSeconds > 0}
                <div class="set-row">
                  <span class="set-label">{store.t('gIdleFade')}</span>
                  <div class="set-control">
                    <div class="slider-wrap" style="width:220px">
                      <input type="range" class="md-slider" min="0" max="10" step="1" value={store.idleFadeSeconds} style={pctStyle(store.idleFadeSeconds, 0, 10)} oninput={(e) => (store.global.idleFade = num(e))} />
                      <span class="slider-val">{store.idleFadeSeconds}s</span>
                    </div>
                  </div>
                </div>
                <div class="set-row">
                  <span class="set-label">{store.t('gWakeFade')}</span>
                  <div class="set-control">
                    <div class="slider-wrap" style="width:220px">
                      <input type="range" class="md-slider" min="0" max="10" step="1" value={store.wakeFadeSeconds} style={pctStyle(store.wakeFadeSeconds, 0, 10)} oninput={(e) => (store.global.wakeFade = num(e))} />
                      <span class="slider-val">{store.wakeFadeSeconds}s</span>
                    </div>
                  </div>
                </div>
                <div class="set-row">
                  <span class="set-label">{store.t('gIdleAction')}</span>
                  <div class="set-control">
                    <div class="segmented" data-cols="2" style="width:190px">
                      {#each ([['eco', 'idleActionEco'], ['off', 'idleActionOff']] as const) as [v, key]}
                        <button type="button" class="seg-pill" class:is-current={store.idleAction === v} onclick={() => (store.idleAction = v)}>{store.t(key)}</button>
                      {/each}
                    </div>
                  </div>
                </div>
                {#if store.idleAction === 'eco'}
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoMaxFps')}</span>
                    <div class="set-control">
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="1" max="30" step="1" value={store.idleEcoMaxFps} style={pctStyle(store.idleEcoMaxFps, 1, 30)} oninput={(e) => (store.idleEcoMaxFps = num(e))} />
                        <span class="slider-val">{store.idleEcoMaxFps} FPS</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoBrightnessCap')}</span>
                    <div class="set-control">
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="5" max="100" step="5" value={Math.round(store.idleEcoBrightnessCap * 100)} style={pctStyle(Math.round(store.idleEcoBrightnessCap * 100), 5, 100)} oninput={(e) => (store.idleEcoBrightnessCap = num(e) / 100)} />
                        <span class="slider-val">{Math.round(store.idleEcoBrightnessCap * 100)}%</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoSpeedScale')}</span>
                    <div class="set-control">
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="0.2" max="1.5" step="0.05" value={store.idleEcoSpeedScale} style={pctStyle(store.idleEcoSpeedScale, 0.2, 1.5)} oninput={(e) => (store.idleEcoSpeedScale = num(e))} />
                        <span class="slider-val">{store.idleEcoSpeedScale.toFixed(2)}x</span>
                      </div>
                    </div>
                  </div>
                {/if}
              {/if}
            </div>

            {#if store.detected.hasBattery}
              <div class="card set-card">
                <h2>{store.t('secBattery')}</h2>
                <div class="set-row">
                  <span class="set-label">{store.t('gOnBattery')}</span>
                  <div class="set-control">
                    <div class="segmented" data-cols="3" style="width:210px">
                      {#each ([['Normal', 'batNormal'], ['PowerSave', 'batEco'], ['Off', 'batOff']] as const) as [v, key]}
                        <button type="button" class="seg-pill" class:is-current={store.dcPolicy === v} onclick={() => (store.dcPolicy = v)}>{store.t(key)}</button>
                      {/each}
                    </div>
                  </div>
                </div>
                {#if store.dcPolicy === 'PowerSave'}
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoMaxFps')}</span>
                    <div class="set-control">
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="1" max="30" step="1" value={store.dcMaxFps} style={pctStyle(store.dcMaxFps, 1, 30)} oninput={(e) => (store.dcMaxFps = num(e))} />
                        <span class="slider-val">{store.dcMaxFps} FPS</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoBrightnessCap')}</span>
                    <div class="set-control">
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="5" max="100" step="5" value={Math.round(store.dcBrightnessCap * 100)} style={pctStyle(Math.round(store.dcBrightnessCap * 100), 5, 100)} oninput={(e) => (store.dcBrightnessCap = num(e) / 100)} />
                        <span class="slider-val">{Math.round(store.dcBrightnessCap * 100)}%</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoSpeedScale')}</span>
                    <div class="set-control">
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="0.2" max="1.5" step="0.05" value={store.dcSpeedScale} style={pctStyle(store.dcSpeedScale, 0.2, 1.5)} oninput={(e) => (store.dcSpeedScale = num(e))} />
                        <span class="slider-val">{store.dcSpeedScale.toFixed(2)}x</span>
                      </div>
                    </div>
                  </div>
                {/if}
              </div>
            {/if}

          {:else if store.settingsTab === 'devices'}
            <div class="card set-card">
              <h2>{store.t('secDevices')}</h2>
              {#if store.devices.length > 1}
                <div class="set-row">
                  <span class="set-label">{store.t('gPrimaryDevice')}</span>
                  <div class="set-control">
                    <div class="segmented wrap">
                      {#each store.devices as d (d.deviceKey)}
                        <button type="button" class="seg-pill" class:is-current={isPrimary(d)} onclick={() => store.setPrimaryDevice(d.deviceKey)}>{store.deviceLabel(d)}</button>
                      {/each}
                    </div>
                  </div>
                </div>
              {/if}
              <div style="margin-top:12px">
                {#each store.devices as d (d.deviceKey)}
                  <div class="set-dev-card">
                    <div class="set-dev-head">
                      <div class="set-dev-title">
                        <DeviceIcon form={d.capabilities.formFactor} size={17} />
                        <span>{store.deviceLabel(d)}</span>
                        {#if isPrimary(d)}
                          <span class="dev-primary-badge">{store.t('devPrimary')}</span>
                        {/if}
                      </div>
                      <button
                        type="button"
                        class="md-switch"
                        role="switch"
                        aria-checked={d.enabled}
                        aria-label={`${store.deviceLabel(d)} · ${store.t('deviceEnabled')}`}
                        onclick={() => store.setDeviceEnabled(d.deviceKey, !d.enabled)}
                      ></button>
                    </div>
                    <div class="set-row">
                      <span class="set-label">{store.t('gDeviceAlias')}</span>
                      <div class="set-control">
                        <input
                          type="text"
                          class="set-input"
                          placeholder={d.capabilities.defaultName || d.deviceKey}
                          value={d.alias ?? ''}
                          aria-label={`${store.deviceLabel(d)} · ${store.t('gDeviceAlias')}`}
                          oninput={(e) => store.setDeviceAlias(d.deviceKey, (e.currentTarget as HTMLInputElement).value)}
                        />
                      </div>
                    </div>
                    <div class="set-row">
                      <span class="set-label">
                        {store.t('deviceBrightness')}{#if d.capabilities.brightnessSteps && d.capabilities.brightnessSteps > 0} ({d.capabilities.brightnessSteps}{store.t('stepUnit')}){/if}
                      </span>
                      <div class="set-control">
                        <div class="slider-wrap" style="width:200px">
                          <input
                            type="range"
                            class="md-slider"
                            min="0"
                            max="100"
                            step={deviceBriStep(d)}
                            value={Math.round(d.brightness * 100)}
                            style={pctStyle(Math.round(d.brightness * 100), 0, 100)}
                            aria-label={`${store.deviceLabel(d)} · ${store.t('deviceBrightness')}`}
                            oninput={(e) => store.setDeviceBrightnessPercent(d.deviceKey, num(e))}
                          />
                          <span class="slider-val">{Math.round(d.brightness * 100)}%</span>
                        </div>
                      </div>
                    </div>
                    {#if store.devices.length > 1 && !isPrimary(d)}
                      <div class="set-row">
                        <span class="set-label">{store.t('gSyncMode')}</span>
                        <div class="set-control">
                          <div class="segmented" data-cols="2" style="width:190px">
                            <button type="button" class="seg-pill" class:is-current={d.syncMode === 'linked'} onclick={() => store.setDeviceSync(d.deviceKey, 'linked')}>{store.t('syncLinked')}</button>
                            <button type="button" class="seg-pill" class:is-current={d.syncMode !== 'linked'} onclick={() => store.setDeviceSync(d.deviceKey, 'independent')}>{store.t('syncIndependent')}</button>
                          </div>
                        </div>
                      </div>
                    {/if}
                  </div>
                {/each}
              </div>
            </div>

            <details class="card set-card set-unadapted">
              <summary class="set-unadapted-summary">
                <span class="set-unadapted-chev" aria-hidden="true">
                  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m9 6 6 6-6 6"/></svg>
                </span>
                <span>{store.t('setUnadaptedTitle')}</span>
                {#if store.unadaptedDevices.length}<span class="set-unadapted-count">{store.unadaptedDevices.length}</span>{/if}
              </summary>
              <div class="set-unadapted-list">
                {#if store.unadaptedDevices.length}
                  {#each store.unadaptedDevices as d (`${d.vendorId}:${d.productId}:${d.name}`)}
                    <div class="set-unadapted-item">
                      <span class="set-unadapted-icon"><DeviceIcon form="Keyboard" size={17} /></span>
                      <div class="set-unadapted-meta">
                        <div class="set-unadapted-name">{d.name}</div>
                        <div class="set-unadapted-sub">{d.vendorId}:{d.productId} · {store.t('setUnadaptedNotice')}</div>
                      </div>
                    </div>
                  {/each}
                {:else}
                  <div class="set-unadapted-empty">{store.t('setUnadaptedEmpty')}</div>
                {/if}
              </div>
            </details>

          {:else if store.settingsTab === 'input'}
            <div class="card set-card">
              <h2>{store.t('secInput')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('gKeyHook')}</span>
                <div class="set-control">
                  <button type="button" class="md-switch" role="switch" aria-checked={store.useGlobalInput} aria-label={store.t('gKeyHook')} onclick={() => (store.useGlobalInput = !store.useGlobalInput)}></button>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('setHotkeyEnable')}</span>
                <div class="set-control">
                  <button type="button" class="md-switch" role="switch" aria-checked={store.hotkeys.enabled} aria-label={store.t('setHotkeyEnable')} disabled={hotkeyBusy} onclick={toggleHotkeys}></button>
                </div>
              </div>
              {#if store.hotkeys.enabled}
                <div class="set-row">
                  <span class="set-label">{store.t('setHotkeyStep')}</span>
                  <div class="set-control">
                    <div class="slider-wrap" style="width:200px">
                      <input
                        type="range"
                        class="md-slider"
                        min="5"
                        max="25"
                        step="5"
                        value={stepValue}
                        style={pctStyle(stepValue, 5, 25)}
                        aria-label={store.t('setHotkeyStep')}
                        disabled={hotkeyBusy}
                        oninput={(e) => (stepDraft = num(e))}
                        onchange={setStep}
                      />
                      <span class="slider-val">{stepValue}%</span>
                    </div>
                  </div>
                </div>
                {#if hotkeyBindings.length > 0}
                  {#each hotkeyBindings as b, i (b.code)}
                    <div class="set-row">
                      <span class="set-label">{store.t('gAcpiHotkeyPrefix')}{i + 1}（{b.code}）</span>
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
                {:else if caps.acpiKeys.length > 0}
                  {#each caps.acpiKeys as code, i (code)}
                    <div class="set-row">
                      <span class="set-label">{store.t('gAcpiHotkeyPrefix')}{i + 1}（{code}）</span>
                      <div class="set-control"><span class="set-sub">{i === 0 ? store.t('hotkeyActionDown') : store.t('hotkeyActionUp')}</span></div>
                    </div>
                  {/each}
                {:else}
                  <div class="set-warn">{store.t('noAcpiKeys')}</div>
                {/if}
              {/if}
              {#if hotkeyMsg}<p class="settings-inline-status">{hotkeyMsg}</p>{/if}
            </div>

            <div class="card set-card">
              <div class="set-sec-head">
                <h2 title={store.t('setShortcutsTooltip')}>{store.t('setSecGlobalShortcuts')}</h2>
                <button
                  type="button"
                  class="set-btn"
                  onclick={() => { store.resetGlobalBindings(); globalHotkeyMsg = store.t('setShortcutsResetDone'); }}
                >{store.t('setResetDefaults')}</button>
              </div>
              {#each store.globalBindings as gb, idx (`${idx}-${gb.action}`)}
                <div class="set-row">
                  <div class="set-control" style="width:200px;margin-left:0">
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
                  <button
                    type="button"
                    class="set-btn key-cap-btn"
                    class:is-recording={recordingIdx === idx}
                    disabled={recordingIdx !== null && recordingIdx !== idx}
                    onclick={() => (recordingIdx = recordingIdx === idx ? null : idx)}
                  >
                    {recordingIdx === idx ? store.t('setPressKeys') : gb.combo}
                  </button>
                </div>
              {/each}
              {#if globalHotkeyMsg}<p class="settings-inline-status">{globalHotkeyMsg}</p>{/if}
            </div>

          {:else if store.settingsTab === 'sources'}
            <div class="card set-card">
              <h2>{store.t('secSourcesStatus')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('capAudioWasapi')}</span>
                <div class="set-control">
                  {#if caps.audioAvailable}
                    <span class="dev-primary-badge">{store.t('capReady')}</span>
                  {:else}
                    <span class="set-sub">{store.t('capUnavailable')}</span>
                  {/if}
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('capScreenCapture')}</span>
                <div class="set-control">
                  {#if caps.screenAvailable}
                    <span class="dev-primary-badge">{actualBackend}</span>
                  {:else}
                    <span class="set-sub">{store.t('capUnavailable')}</span>
                  {/if}
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('capTelemetryShort')}</span>
                <div class="set-control">
                  {#if caps.telemetryAvailable}
                    <span class="dev-primary-badge">{store.t('capReady')}</span>
                  {:else}
                    <span class="set-sub">{store.t('capUnavailable')}</span>
                  {/if}
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('screenCaptureBackend')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="3" style="width:210px">
                    {#each ([['Auto', store.t('screenPrefAuto')], ['DXGI', 'DXGI'], ['GDI', 'GDI']] as const) as [v, label]}
                      <button type="button" class="seg-pill" class:is-current={store.screenBackendPref === v} onclick={() => (store.screenBackendPref = v)}>{label}</button>
                    {/each}
                  </div>
                </div>
              </div>
              {#if showActualBackend}
                <div class="set-row">
                  <span class="set-label">{store.t('currentBackend')}</span>
                  <div class="set-control"><span class="set-sub">{actualBackend}</span></div>
                </div>
              {/if}
              {#if missingSources}
                <div class="set-warn">{store.t('fxUnavailableNotice')}</div>
              {/if}
            </div>

          {:else if store.settingsTab === 'firmware'}
            <div class="card set-card">
              <h2>{store.t('setDeviceTitle')}</h2>
              {#if store.devices.length > 0}
                <div class="set-row">
                  <span class="set-label">{store.t('gDevice')}</span>
                  <div class="set-control" style="width:220px">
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
                <div class="set-row">
                  <span class="set-label">{store.t('deviceEnabled')}</span>
                  <div class="set-control">
                    <button type="button" class="md-switch" role="switch" aria-checked={store.activeEnabled} aria-label={store.t('deviceEnabled')} onclick={() => (store.activeEnabled = !store.activeEnabled)}></button>
                  </div>
                </div>
                <div class="set-row">
                  <span class="set-label">{store.t('deviceBrightness')}</span>
                  <div class="set-control">
                    {#if brightnessSteps > 0}
                      <div class="segmented" data-cols={brightnessSteps + 1} style={`width:${brightnessSteps > 2 ? 280 : 210}px`}>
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
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={store.deviceBrightnessPercent} style={pctStyle(store.deviceBrightnessPercent, 0, 100)} />
                        <span class="slider-val">{store.deviceBrightnessPercent}%</span>
                      </div>
                    {/if}
                  </div>
                </div>
              {/if}
              <div class="set-row">
                <span class="set-label">{store.t('gCap')}</span>
                <div class="set-control"><span class="set-sub">{capLabel}</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gPower')}</span>
                <div class="set-control"><span class="set-sub">{powerLabel}</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('setRunMode')}</span>
                <div class="set-control"><span class="set-sub">{modeText}</span></div>
              </div>
            </div>

            <div class="card set-card">
              <h2>{store.t('setFwTitle')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('gFwSupported')}</span>
                <div class="set-control"><span class="set-sub">{fw?.supported ? store.t('setFwConnected') : store.t('setFwNotAttached')}</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gFwRead')}</span>
                <div class="set-control"><span class="set-sub">{fw?.canRead ? '✓' : '—'}</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gFwPersist')}</span>
                <div class="set-control"><span class="set-sub">{fw?.canWritePersist ? '✓' : '—'}</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gFwPreset')}</span>
                {#if presetAvailable}
                  <div class="set-control" style="width:220px">
                    <CustomSelect
                      compact
                      value={fw?.activePreset ?? ''}
                      disabled={presetBusy}
                      placeholder={store.t('fwPresetNone')}
                      ariaLabel={store.t('gFwPreset')}
                      options={fwPresets.map((p) => ({
                        value: p.id,
                        label: p.isCustom ? store.t('fwPresetCustom') : fwPresetLabel(p, store.lang),
                      }))}
                      onchange={applyPreset}
                    />
                  </div>
                {:else}
                  <div class="set-control"><span class="set-sub">{activePresetLabel}</span></div>
                {/if}
              </div>
              {#if fwNativePreset}
                <div class="set-row">
                  <span class="set-label">{store.t('fwBrightness')}</span>
                  <div class="set-control">
                    <div class="slider-wrap" style="width:220px">
                      <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={fwBrightness} style={pctStyle(fwBrightness, 0, 100)} aria-label={store.t('fwBrightness')} />
                      <span class="slider-val">{fwBrightness}%</span>
                    </div>
                  </div>
                </div>
                {#if fwNativePreset.hasSpeed}
                  <div class="set-row">
                    <span class="set-label">{store.t('fwSpeed')}</span>
                    <div class="set-control">
                      <div class="slider-wrap" style="width:220px">
                        <input type="range" class="md-slider" min="1" max="10" step="1" bind:value={fwSpeed} style={pctStyle(fwSpeed, 1, 10)} aria-label={store.t('fwSpeed')} />
                        <span class="slider-val">{fwSpeed}</span>
                      </div>
                    </div>
                  </div>
                {/if}
                {#if fwDirectionOptions.length}
                  <div class="set-row">
                    <span class="set-label">{store.t('fwDirection')}</span>
                    <div class="set-control">
                      <div class="segmented" data-cols={fwDirectionOptions.length} style={`width:${fwDirectionOptions.length > 2 ? 280 : 210}px`} role="group" aria-label={store.t('fwDirection')}>
                        {#each fwDirectionOptions as opt (opt.value)}
                          <button type="button" class="seg-pill" class:is-current={fwDirection === opt.value} onclick={() => (fwDirection = opt.value)}>{opt.label}</button>
                        {/each}
                      </div>
                    </div>
                  </div>
                {/if}
                {#if fwNativePreset.editableColor}
                  <div class="set-row">
                    <span class="set-label">{store.t('fwColors')}</span>
                    <div class="set-control">
                      <div class="palette-row">
                        {#each fwColors as c, i (i)}
                          <span class="swatch-chip">
                            <ColorField value={c} compact label={`${store.t('fwColors')} ${i + 1}`} onchange={(hex) => setFwColor(i, hex)} />
                            {#if fwColors.length > 1}
                              <button type="button" class="swatch-remove" aria-label={store.t('removeColor')} onclick={() => removeFwColor(i)}>×</button>
                            {/if}
                          </span>
                        {/each}
                        {#if fwNativePreset.colorBehavior === 'Palette7' && fwColors.length < 7}
                          <button type="button" class="icon-btn" title={store.t('addColor')} aria-label={store.t('addColor')} onclick={addFwColor}>
                            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>
                          </button>
                        {/if}
                      </div>
                    </div>
                  </div>
                {/if}
                <div class="set-row">
                  <span class="set-label">{store.t('fwPreviewAction')}</span>
                  <div class="set-control">
                    <span class="set-sub">{store.t('fwPreviewHint')}</span>
                    <button type="button" class="set-btn" disabled={presetBusy} onclick={() => applyFirmwareParams(false)}>{store.t('fwPreviewAction')}</button>
                  </div>
                </div>
                {#if fw?.canWritePersist}
                  <div class="set-row">
                    <span class="set-label">{store.t('fwWriteAction')}</span>
                    <div class="set-control">
                      <span class="set-sub">{store.t('fwWriteHint')}</span>
                      <button type="button" class="set-btn primary" disabled={presetBusy} onclick={() => applyFirmwareParams(true)}>{store.t('fwWriteAction')}</button>
                    </div>
                  </div>
                {/if}
              {/if}
              <div class="set-row">
                <span class="set-label">{store.t('fwSavePersist')}</span>
                <div class="set-control">
                  <button
                    type="button"
                    class="md-switch"
                    role="switch"
                    aria-checked={savePersist && !!fw?.canWritePersist}
                    aria-label={store.t('fwSavePersist')}
                    disabled={saveBusy || !fw?.canWritePersist}
                    onclick={() => (savePersist = !savePersist)}
                  ></button>
                </div>
              </div>
              <div class="set-row">
                <div class="set-control">
                  <button type="button" class="set-btn primary" disabled={saveBusy || !fw?.supported} onclick={saveFirmware}>{store.t('fwSaveAction')}</button>
                </div>
              </div>
              {#if presetMsg}<p class="settings-inline-status">{presetMsg}</p>{/if}
              {#if saveMsg}<p class="settings-inline-status">{saveMsg}</p>{/if}
            </div>

          {:else if store.settingsTab === 'config'}
            <div class="card set-card">
              <h2>{store.t('setSecBackup')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('backupActionLabel')}</span>
                <div class="set-control">
                  <button type="button" class="set-btn" onclick={handleExport}>{store.t('exportCfg')}</button>
                  <button type="button" class="set-btn" onclick={() => fileInput?.click()}>{store.t('importCfg')}</button>
                  <input type="file" bind:this={fileInput} accept="application/json,.json" hidden onchange={handleImport} />
                </div>
              </div>
            </div>

            <div class="card set-card">
              <h2>{store.t('secLayoutCal')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('gCurrentLayout')}</span>
                <div class="set-control" style="width:280px">
                  <CustomSelect
                    compact
                    value={store.layout?.id ?? ''}
                    disabled={layoutBusy}
                    ariaLabel={store.t('gCurrentLayout')}
                    options={layoutOptions}
                    onchange={pickLayout}
                  />
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('setSecCalibration')}</span>
                <div class="set-control">
                  <button
                    type="button"
                    class="set-btn primary"
                    disabled={!store.capabilities.supportsCalibration}
                    onclick={() => (calOpen = true)}
                  >{store.t('calOpenConfigBtn')}</button>
                </div>
              </div>
            </div>

            <div class="card set-card">
              <h2>{store.t('secDiagFeedback')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('gLogLevel')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="4" style="width:260px">
                    {#each (['debug', 'info', 'warn', 'error'] as const) as level}
                      <button type="button" class="seg-pill" class:is-current={store.logLevel === level} onclick={() => (store.logLevel = level)}>{level}</button>
                    {/each}
                  </div>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('setLogDirectory')}</span>
                <div class="set-control">
                  <button type="button" class="set-btn" disabled={logDirBusy} onclick={openLogs}>{store.t('setOpenLogDir')}</button>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gDiagSnapshot')}</span>
                <div class="set-control">
                  <button type="button" class="set-btn" aria-expanded={diagOpen} onclick={() => (diagOpen = !diagOpen)}>{diagOpen ? store.t('diagHide') : store.t('diagView')}</button>
                  <button type="button" class="set-btn" onclick={copyDiag}>{store.t('setDiagCopy')}</button>
                  <a
                    class="set-btn"
                    href="https://github.com/Motu-Z/TopLapRGB/issues/new?template=app_report.yml"
                    target="_blank"
                    rel="noreferrer"
                    onclick={() => void copyDiag()}
                  >
                    <span>{store.t('setDiagReport')}</span>
                    {@render extIcon()}
                  </a>
                </div>
              </div>
              {#if diagOpen}
                <pre class="diag-pre">{diagJson}</pre>
              {/if}
            </div>

            <div class="card set-card">
              <h2>{store.t('resetAllCfg')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('resetAllLabel')}</span>
                <div class="set-control">
                  {#if resetConfirm}
                    <button type="button" class="set-btn danger" onclick={confirmReset}>{store.t('setResetConfirmBtn')}</button>
                    <button type="button" class="set-btn" onclick={() => (resetConfirm = false)}>{store.t('cancel')}</button>
                  {:else}
                    <button type="button" class="set-btn danger" onclick={askReset}>{store.t('resetAllCfg')}</button>
                  {/if}
                </div>
              </div>
            </div>

          {:else if store.settingsTab === 'about'}
            <div class="card set-card">
              <h2>{store.t('setSecProject')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('appProjectName')}</span>
                <div class="set-control"><span class="set-sub">TopLapRGB</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('appVersionLabel')}</span>
                <div class="set-control"><span class="set-sub">{store.appVersion || '—'}</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('appLicense')}</span>
                <div class="set-control"><span class="set-sub">Apache-2.0</span></div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('appLinks')}</span>
                <div class="set-control">
                  <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer"><span>GitHub</span>{@render extIcon()}</a>
                  <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB/releases" target="_blank" rel="noreferrer"><span>{store.t('aboutViewReleases')}</span>{@render extIcon()}</a>
                  <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB/blob/main/docs/COMPATIBILITY_MATRIX.md" target="_blank" rel="noreferrer"><span>{store.t('aboutCompatMatrix')}</span>{@render extIcon()}</a>
                </div>
              </div>
            </div>

            <div class="card set-card">
              <h2>{store.t('aboutDevSection')}</h2>
              <a class="wa-author" href="https://github.com/Motu-Z" target="_blank" rel="noreferrer" title="GitHub · Motu-Z">
                <div class="wa-avatar"><img src={avatarUrl} alt="ZMotu" /></div>
                <div class="wa-author-meta">
                  <div class="wa-author-name">ZMotu</div>
                  <div class="wa-author-sub">{store.t('setMaintainerRole')}</div>
                </div>
              </a>
            </div>

            <div class="card set-card">
              <h2>{store.t('aboutCreditsTitle')}</h2>
              <ReferenceProjects />
            </div>
          {/if}
        </div>
      {/key}
    </div>
  </div>
</section>

{#if calOpen}
  <KeyCalibrationModal open={calOpen} onclose={() => (calOpen = false)} />
{/if}
