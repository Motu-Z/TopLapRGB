<script lang="ts">
  import CustomSelect from './CustomSelect.svelte';
  import DeviceIcon from './DeviceIcon.svelte';
  import MultiDeviceCanvas from './MultiDeviceCanvas.svelte';
  import KeyCalibrationModal from './KeyCalibrationModal.svelte';
  import { fetchCalibrationLayouts, fetchStartupState, setStartupEnabled } from '../lib/api';
  import { EFFECT_NAME_EN, FPS_PRESETS, pctFill } from '../lib/meta';
  import { IDLE_SLIDER_MAX, formatIdleSec, idleSecToSlider, idleSliderToSec } from '../lib/idleTime';
  import AboutSettingsTab from './AboutSettingsTab.svelte';
  import DiagnosticsCard from './DiagnosticsCard.svelte';
  import FirmwareSettingsTab from './FirmwareSettingsTab.svelte';
  import { store, type CustomPreset, type GlobalHotkeyAction, type SettingsTab } from '../lib/store.svelte';
  import type { CalibrationLayoutSummary, DeviceIdleBehavior, DeviceIdleOverride, EffectDef, HotkeyBinding, HotkeyConfig, ParamDef, QuickMenuItemId, SystemRule, SystemRuleComposition, SystemRuleLifecycle, SystemRuleOperator, ThemePref } from '../lib/types';

  type DeviceUi = (typeof store.devices)[number];

  let fileInput = $state<HTMLInputElement>();
  let resetConfirm = $state(false);
  let hotkeyMsg = $state('');
  let hotkeyBusy = $state(false);
  let globalHotkeyMsg = $state('');
  let recordingIdx = $state<number | null>(null);
  let stepDraft = $state<number | null>(null);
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
    peekSystemRule: 'setActPeekSystemRule',
    toggleSystemRule: 'setActToggleSystemRule',
  };

  const OPERATOR_OPTIONS: { value: SystemRuleOperator; labelKey: string }[] = [
    { value: 'lt', labelKey: 'setRuleOperatorLt' },
    { value: 'gte', labelKey: 'setRuleOperatorGte' },
  ];
  const RULE_TRIGGER_OPTIONS = [
    { value: 'metric', labelKey: 'setRuleTriggerMetric' },
    { value: 'event', labelKey: 'setRuleTriggerEvent' },
  ];
  const RULE_COMPOSE_OPTIONS = [
    { value: 'replace', labelKey: 'setRuleComposeReplace' },
    { value: 'overlay', labelKey: 'setRuleComposeOverlay' },
  ];
  const RULE_LIFECYCLE_OPTIONS = [
    { value: 'once', labelKey: 'setRuleLifecycleOnce' },
    { value: 'hold', labelKey: 'setRuleLifecycleHold' },
    { value: 'toggle', labelKey: 'setRuleLifecycleToggle' },
  ];
  const EVENT_VALUE_LABELS: Record<string, { value: string; labelKey: string }[]> = {
    'system.power': [
      { value: '', labelKey: 'setRuleEventAny' },
      { value: 'ac', labelKey: 'setRuleEventAc' },
      { value: 'dc', labelKey: 'setRuleEventDc' },
    ],
  };

  type CustomPresetLike = CustomPreset;

  function ruleMetricLabel(id: string): string {
    const m = store.metrics.find((x) => x.id === id);
    return m ? store.tt(m.label, 'system-status', 'metric') : id;
  }

  function ruleMetricOptions(cur: string): { value: string; label: string; group?: string }[] {
    const out: { value: string; label: string; group?: string }[] = [];
    const seen = new Set<string>();
    for (const m of store.metrics) {
      seen.add(m.id);
      out.push({ value: m.id, label: ruleMetricLabel(m.id), group: m.group ? store.tt(m.group, 'system-status', 'group') : undefined });
    }
    if (cur && !seen.has(cur)) out.push({ value: cur, label: cur });
    return out;
  }

  function ruleMetricOffline(id: string): boolean {
    return store.metrics.length > 0 && !!id && !store.metrics.some((m) => m.id === id);
  }

  function ruleEventOptions(cur: string): { value: string; label: string }[] {
    const out = store.signals.map((s) => ({ value: s.id, label: store.tt(s.label, 'system-status', 'event') }));
    if (cur && !out.some((o) => o.value === cur)) out.push({ value: cur, label: cur });
    if (!out.length) out.push({ value: '', label: '—' });
    return out;
  }

  function ruleEventValueOptions(eventId: string, cur: string): { value: string; label: string }[] {
    const presets = EVENT_VALUE_LABELS[eventId] || [{ value: '', labelKey: 'setRuleEventAny' }];
    const out = presets.map((o) => ({ value: o.value, label: store.t(o.labelKey) }));
    if (cur && !out.some((o) => o.value === cur)) out.push({ value: cur, label: cur });
    return out;
  }

  function sameParams(a?: Record<string, string> | null, b?: Record<string, string> | null): boolean {
    const ao = Object.entries(a || {}).filter(([, v]) => typeof v === 'string');
    const bo = b || {};
    if (ao.length !== Object.keys(bo).length) return false;
    return ao.every(([k, v]) => bo[k] === v);
  }

  function presetLayer(p: CustomPresetLike): CustomPresetLike['layers'][number] | null {
    return p.layers.find((l) => l.enabled) || p.layers[0] || null;
  }

  function ruleActionValue(rule: SystemRule): string {
    const match = store.customPresets.find((p) => {
      const l = presetLayer(p);
      return !!l && l.fxId === rule.effectId && sameParams(l.params, rule.params);
    });
    return match ? `preset:${match.id}` : `fx:${rule.effectId}`;
  }

  function ruleActionOptions(rule: SystemRule): { value: string; label: string; group?: string }[] {
    const out: { value: string; label: string; group?: string }[] = [];
    for (const p of store.customPresets) out.push({ value: `preset:${p.id}`, label: p.name, group: store.t('setRulePresetGroup') });
    const fxLabel = (fx: EffectDef) => (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name);
    const seen = new Set<string>();
    for (const fx of store.effects) {
      seen.add(fx.id);
      out.push({ value: `fx:${fx.id}`, label: fxLabel(fx), group: store.t('setRuleQuickGroup') });
    }
    if (!seen.has(rule.effectId)) out.push({ value: `fx:${rule.effectId}`, label: rule.effectId, group: store.t('setRuleQuickGroup') });
    return out;
  }

  function setRuleTrigger(rule: SystemRule, trigger: string): void {
    if (trigger === 'event') {
      store.updateSystemRule(rule.id, { trigger: 'event', eventId: rule.eventId || store.signals[0]?.id || 'system.power' });
    } else {
      store.updateSystemRule(rule.id, { trigger: 'metric' });
    }
  }

  function setRuleAction(rule: SystemRule, value: string): void {
    if (value.startsWith('preset:')) {
      const p = store.customPresets.find((x) => x.id === value.slice(7));
      const l = p ? presetLayer(p) : null;
      if (l) store.updateSystemRule(rule.id, { effectId: l.fxId, params: { ...l.params } });
      return;
    }
    const effectId = value.startsWith('fx:') ? value.slice(3) : value;
    store.updateSystemRule(rule.id, { effectId });
  }

  function setRuleNumber(rule: SystemRule, field: 'threshold' | 'durationSeconds' | 'actionSeconds', e: Event): void {
    const raw = Number((e.currentTarget as HTMLInputElement).value);
    if (!Number.isFinite(raw)) return;
    store.updateSystemRule(rule.id, { [field]: raw });
  }

  function setRuleDimPct(rule: SystemRule, e: Event): void {
    const raw = Number((e.currentTarget as HTMLInputElement).value);
    if (!Number.isFinite(raw)) return;
    store.updateSystemRule(rule.id, { dim: Math.max(0, Math.min(1, raw / 100)) });
  }

  const TABS: { id: SettingsTab; labelKey: string; icon: string }[] = [
    { id: 'general', labelKey: 'setTabGeneral', icon: '<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M2 12h3M19 12h3M4.9 19.1 7 17M17 7l2.1-2.1"/>' },
    { id: 'output', labelKey: 'setTabOutput', icon: '<path d="M13 2 4 14h7l-1 8 9-12h-7l1-8Z"/>' },
    { id: 'devices', labelKey: 'setTabDevices', icon: '<rect x="3" y="6" width="18" height="11" rx="2"/><path d="M8 21h8M12 17v4"/>' },
    { id: 'input', labelKey: 'setTabInput', icon: '<rect x="3" y="7" width="18" height="10" rx="2"/><path d="M7 11h.01M11 11h.01M15 11h2M7 14h10"/>' },
    { id: 'rules', labelKey: 'setTabRules', icon: '<path d="M6 4v6m0 4v6M12 4v10m0 4v2M18 4v2m0 4v10"/><circle cx="6" cy="12" r="2"/><circle cx="12" cy="16" r="2"/><circle cx="18" cy="8" r="2"/>' },
    { id: 'sources', labelKey: 'setTabSources', icon: '<path d="M3 12h4l3-7 4 14 3-7h4"/>' },
    { id: 'firmware', labelKey: 'setTabFirmware', icon: '<rect x="6.5" y="6.5" width="11" height="11" rx="2"/><path d="M9.5 3v3.5M14.5 3v3.5M9.5 17.5V21M14.5 17.5V21M3 9.5h3.5M3 14.5h3.5M17.5 9.5H21M17.5 14.5H21"/>' },
    { id: 'config', labelKey: 'setTabConfig', icon: '<path d="M4 20h16M7 16V8m5 8V4m5 12v-5"/>' },
    { id: 'about', labelKey: 'setTabAbout', icon: '<circle cx="12" cy="12" r="9"/><path d="M12 16v-4M12 8h.01"/>' },
  ];

  const QUICK_ITEM_DEFS: { key: QuickMenuItemId; labelKey: string }[] = [
    { key: 'device', labelKey: 'qmDevice' },
    { key: 'lifecycle', labelKey: 'qmLifecycle' },
    { key: 'brightness', labelKey: 'gMasterBrightness' },
    { key: 'speed', labelKey: 'qmSpeed' },
    { key: 'fps', labelKey: 'qmFps' },
    { key: 'idle', labelKey: 'qmIdle' },
    { key: 'idleFade', labelKey: 'qmIdleFade' },
    { key: 'wakeFade', labelKey: 'qmWakeFade' },
    { key: 'idleAction', labelKey: 'gIdleBehavior' },
    { key: 'battery', labelKey: 'qmBattery' },
    { key: 'batteryLimits', labelKey: 'qmBatLimits' },
  ];

  $effect(() => {
    if (store.settingsTab === 'devices') void store.refreshState();
  });
  $effect(() => {
    if (store.settingsTab === 'general') void loadAutoStart();
  });
  $effect(() => {
    if (store.settingsTab !== 'rules') return;
    void store.refreshSignals();
    void store.refreshSystemStatus();
    const timer = setInterval(() => { void store.refreshSystemStatus(); }, 1500);
    return () => clearInterval(timer);
  });
  const caps = $derived(store.capabilities);
  const hotkeyBindings = $derived(store.hotkeys.bindings ?? []);
  const actualBackend = $derived.by(() => {
    const b = store.capabilities.screenBackend;
    if (b && b !== 'None') return b;
    if (store.capabilities.screenAvailable) return store.screenBackendPref === 'GDI' ? 'GDI' : 'DXGI';
    return '';
  });
  const screenBackendFallback = $derived(
    !!actualBackend && store.screenBackendPref !== 'Auto' && store.screenBackendPref !== actualBackend,
  );
  const screenBackendOptions = $derived.by(() => {
    const opts: { value: 'Auto' | 'DXGI' | 'GDI'; label: string }[] = [
      { value: 'Auto', label: store.t('screenPrefAuto') },
    ];
    if (store.capabilities.screenDxgiAvailable !== false) opts.push({ value: 'DXGI', label: 'DXGI' });
    opts.push({ value: 'GDI', label: 'GDI' });
    return opts;
  });
  const primaryCandidates = $derived(store.primaryCandidates);
  function customFpsFor(d: DeviceUi): number {
    const max = store.maxFpsOf(d);
    return [20, 12, 10].find((v) => v <= max && !FPS_PRESETS.includes(v)) ?? Math.max(1, max - 1);
  }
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
  }

  function isPrimary(d: DeviceUi): boolean {
    return store.primaryCandidates.length > 1 && store.primary?.deviceKey === d.deviceKey;
  }

  function deviceBriStep(d: DeviceUi): number {
    const steps = d.capabilities.brightnessSteps;
    return steps && steps > 0 ? 100 / steps : 1;
  }

  function patchIdleOverride(d: DeviceUi, patch: Partial<DeviceIdleOverride>): void {
    if (!d.idleOverride) return;
    store.setDeviceIdleOverride(d.deviceKey, { ...d.idleOverride, ...patch });
  }

  function enableCustomIdle(d: DeviceUi): void {
    if (d.idleOverride) return;
    store.setDeviceIdleOverride(d.deviceKey, {
      timeoutSeconds: store.idleTimeoutSeconds > 0 ? store.idleTimeoutSeconds : 10,
      behavior: store.idleTimeoutBehavior === 'eco' ? 'Eco' : 'Blackout',
      idleFadeSeconds: null,
      wakeFadeSeconds: null,
    });
  }

  function setIdleTimeout(d: DeviceUi, timeoutSeconds: number): void {
    patchIdleOverride(d, { timeoutSeconds });
  }

  function setIdleBehavior(d: DeviceUi, behavior: DeviceIdleBehavior): void {
    patchIdleOverride(d, { behavior });
  }

  function idleFadeOf(d: DeviceUi, kind: 'idle' | 'wake'): number {
    const ov = d.idleOverride;
    if (!ov) return 0;
    return (kind === 'idle' ? ov.idleFadeSeconds : ov.wakeFadeSeconds) ?? (kind === 'idle' ? store.idleFadeSeconds : store.wakeFadeSeconds);
  }

  function idleEcoOf(d: DeviceUi, kind: 'fps' | 'brightness' | 'speed'): number {
    const ov = d.idleOverride;
    if (kind === 'fps') return Math.min(ov?.idleEcoMaxFps ?? store.idleEcoMaxFps, Math.min(30, store.maxFpsOf(d)));
    if (kind === 'brightness') return ov?.idleEcoBrightnessCap ?? store.idleEcoBrightnessCap;
    return ov?.idleEcoSpeedScale ?? store.idleEcoSpeedScale;
  }

  function normalizeStep(raw: number): number {
    const v = Number.isFinite(raw) ? Math.round(raw / 5) * 5 : 25;
    return Math.max(5, Math.min(25, v || 25));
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
                  <div class="segmented" data-cols="3">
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
                  <div class="segmented" data-cols="2">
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
                    class="set-input port-input"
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
                  <div class="segmented" data-cols="3">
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
                  <div class="slider-wrap">
                    <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={store.masterBrightness} style={pctFill(store.masterBrightness, 0, 100)} />
                    <span class="slider-val">{store.masterBrightness}%</span>
                  </div>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gLifecycle')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="2">
                    <button type="button" class="seg-pill" class:is-current={store.lifecycle === 'Active'} onclick={() => store.setLifecycle('Active')}>{store.t('lifecycleActive')}</button>
                    <button type="button" class="seg-pill" class:is-current={store.lifecycle === 'Idle'} onclick={() => store.setLifecycle('Idle')}>{store.t('lifecyclePaused')}</button>
                  </div>
                </div>
              </div>
              <div class="set-row">
                <span class="set-label">{store.t('gSpeed')}</span>
                <div class="set-control">
                  <div class="slider-wrap">
                    <input type="range" class="md-slider" min="0.25" max="2" step="0.05" bind:value={store.globalSpeedScale} style={pctFill(store.globalSpeedScale, 0.25, 2)} aria-label={store.t('gSpeed')} />
                    <span class="slider-val">{store.globalSpeedScale.toFixed(2)}x</span>
                  </div>
                </div>
              </div>
            </div>

            <div class="card set-card">
              <h2>{store.t('secIdle')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('gIdle')}</span>
                <div class="set-control">
                  <div class="segmented" data-cols="4">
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
                    <div class="slider-wrap">
                      <input
                        type="range"
                        class="md-slider"
                        min="0"
                        max={IDLE_SLIDER_MAX}
                        step="1"
                        value={idleSecToSlider(store.idleTimeoutSeconds)}
                        style={pctFill(idleSecToSlider(store.idleTimeoutSeconds), 0, IDLE_SLIDER_MAX)}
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
                  <span class="set-label">{store.t('gIdleBehavior')}</span>
                  <div class="set-control">
                    <div class="segmented" data-cols="2">
                      <button type="button" class="seg-pill" class:is-current={store.idleTimeoutBehavior === 'eco'} onclick={() => (store.idleTimeoutBehavior = 'eco')}>{store.t('idleActionEco')}</button>
                      <button type="button" class="seg-pill" class:is-current={store.idleTimeoutBehavior === 'blackout'} onclick={() => (store.idleTimeoutBehavior = 'blackout')}>{store.t('idleActionOff')}</button>
                    </div>
                  </div>
                </div>
                {#if store.idleTimeoutBehavior === 'eco'}
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoMaxFps')}</span>
                    <div class="set-control">
                      <div class="slider-wrap">
                        <input type="range" class="md-slider" min="1" max="30" step="1" value={store.idleEcoMaxFps} style={pctFill(store.idleEcoMaxFps, 1, 30)} aria-label={store.t('gEcoMaxFps')} oninput={(e) => (store.idleEcoMaxFps = num(e))} />
                        <span class="slider-val">{store.idleEcoMaxFps} FPS</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoBrightnessCap')}</span>
                    <div class="set-control">
                      <div class="slider-wrap">
                        <input type="range" class="md-slider" min="5" max="100" step="5" value={Math.round(store.idleEcoBrightnessCap * 100)} style={pctFill(Math.round(store.idleEcoBrightnessCap * 100), 5, 100)} aria-label={store.t('gEcoBrightnessCap')} oninput={(e) => (store.idleEcoBrightnessCap = num(e) / 100)} />
                        <span class="slider-val">{Math.round(store.idleEcoBrightnessCap * 100)}%</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gEcoSpeedScale')}</span>
                    <div class="set-control">
                      <div class="slider-wrap">
                        <input type="range" class="md-slider" min="0.2" max="1.5" step="0.05" value={store.idleEcoSpeedScale} style={pctFill(store.idleEcoSpeedScale, 0.2, 1.5)} aria-label={store.t('gEcoSpeedScale')} oninput={(e) => (store.idleEcoSpeedScale = num(e))} />
                        <span class="slider-val">{store.idleEcoSpeedScale.toFixed(2)}x</span>
                      </div>
                    </div>
                  </div>
                {/if}
                <div class="set-row">
                  <span class="set-label">{store.t('gIdleFade')}</span>
                  <div class="set-control">
                    <div class="slider-wrap">
                      <input type="range" class="md-slider" min="0" max="10" step="1" value={store.idleFadeSeconds} style={pctFill(store.idleFadeSeconds, 0, 10)} aria-label={store.t('gIdleFade')} oninput={(e) => (store.global.idleFade = num(e))} />
                      <span class="slider-val">{store.idleFadeSeconds}s</span>
                    </div>
                  </div>
                </div>
                <div class="set-row">
                  <span class="set-label">{store.t('gWakeFade')}</span>
                  <div class="set-control">
                    <div class="slider-wrap">
                      <input type="range" class="md-slider" min="0" max="10" step="1" value={store.wakeFadeSeconds} style={pctFill(store.wakeFadeSeconds, 0, 10)} aria-label={store.t('gWakeFade')} oninput={(e) => (store.global.wakeFade = num(e))} />
                      <span class="slider-val">{store.wakeFadeSeconds}s</span>
                    </div>
                  </div>
                </div>
              {/if}
            </div>

            {#if store.detected.hasBattery}
              <div class="card set-card">
                <h2>{store.t('secBattery')}</h2>
                <div class="set-row">
                  <span class="set-label">{store.t('gOnBattery')}</span>
                  <div class="set-control">
                    <div class="segmented" data-cols="3">
                      {#each ([['Normal', 'batNormal'], ['PowerSave', 'batEco'], ['Off', 'batOff']] as const) as [v, key]}
                        <button type="button" class="seg-pill" class:is-current={store.dcPolicy === v} onclick={() => (store.dcPolicy = v)}>{store.t(key)}</button>
                      {/each}
                    </div>
                  </div>
                </div>
                {#if store.dcPolicy === 'PowerSave'}
                  <div class="set-row">
                    <span class="set-label">{store.t('gBatFps')}</span>
                    <div class="set-control">
                      <div class="slider-wrap">
                        <input type="range" class="md-slider" min="1" max="30" step="1" bind:value={store.dcMaxFps} style={pctFill(store.dcMaxFps, 1, 30)} aria-label={store.t('gBatFps')} />
                        <span class="slider-val">{store.dcMaxFps} FPS</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gBatBri')}</span>
                    <div class="set-control">
                      <div class="slider-wrap">
                        <input type="range" class="md-slider" min="5" max="100" step="5" value={Math.round(store.dcBrightnessCap * 100)} style={pctFill(Math.round(store.dcBrightnessCap * 100), 5, 100)} aria-label={store.t('gBatBri')} oninput={(e) => (store.dcBrightnessCap = num(e) / 100)} />
                        <span class="slider-val">{Math.round(store.dcBrightnessCap * 100)}%</span>
                      </div>
                    </div>
                  </div>
                  <div class="set-row">
                    <span class="set-label">{store.t('gBatSpeed')}</span>
                    <div class="set-control">
                      <div class="slider-wrap">
                        <input type="range" class="md-slider" min="0.2" max="1.5" step="0.05" bind:value={store.dcSpeedScale} style={pctFill(store.dcSpeedScale, 0.2, 1.5)} aria-label={store.t('gBatSpeed')} />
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
              {#if primaryCandidates.length > 1}
                <div class="set-row">
                  <span class="set-label">{store.t('gPrimaryDevice')}</span>
                  <div class="set-control">
                    <div class="segmented wrap">
                      {#each primaryCandidates as d (d.deviceKey)}
                        <button type="button" class="seg-pill" class:is-current={isPrimary(d)} onclick={() => store.setPrimaryDevice(d.deviceKey)}>{store.deviceLabel(d)}</button>
                      {/each}
                    </div>
                  </div>
                </div>
              {:else if primaryCandidates.length === 1}
                <div class="set-row">
                  <span class="set-label">{store.t('gPrimaryDevice')}</span>
                  <div class="set-control"><span class="set-sub">{store.deviceLabel(primaryCandidates[0])}</span></div>
                </div>
              {/if}
              <div class="set-dev-list">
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
                      <span class="set-label">{store.t('deviceBrightness')}</span>
                      <div class="set-control">
                        <div class="slider-wrap">
                          <input
                            type="range"
                            class="md-slider"
                            min="0"
                            max="100"
                            step={deviceBriStep(d)}
                            value={Math.round(d.brightness * 100)}
                            style={pctFill(Math.round(d.brightness * 100), 0, 100)}
                            aria-label={`${store.deviceLabel(d)} · ${store.t('deviceBrightness')}`}
                            oninput={(e) => store.setDeviceBrightnessPercent(d.deviceKey, num(e))}
                          />
                          <span class="slider-val">{Math.round(d.brightness * 100)}%</span>
                        </div>
                      </div>
                    </div>
                    {#if store.supportsFrameRate(d) && d.controlSource === 'Software'}
                      <div class="set-row">
                        <span class="set-label">{store.t('gDeviceFps')}</span>
                        <div class="set-control">
                          <div class="segmented" data-cols="4">
                            {#each FPS_PRESETS as f}
                              <button type="button" class="seg-pill" class:is-current={d.targetFps === f} onclick={() => store.setDeviceTargetFps(d.deviceKey, f)}>{f}</button>
                            {/each}
                            <button type="button" class="seg-pill" class:is-current={!FPS_PRESETS.includes(d.targetFps)} onclick={() => store.setDeviceTargetFps(d.deviceKey, customFpsFor(d))}>{store.t('custom')}</button>
                          </div>
                        </div>
                      </div>
                      {#if !FPS_PRESETS.includes(d.targetFps)}
                        <div class="set-row">
                          <span class="set-label">{store.t('gCustomFps')}</span>
                          <div class="set-control">
                            <div class="slider-wrap">
                              <input
                                type="range"
                                class="md-slider"
                                min="1"
                                max={store.maxFpsOf(d)}
                                step="1"
                                value={d.targetFps}
                                style={pctFill(d.targetFps, 1, store.maxFpsOf(d))}
                                aria-label={`${store.deviceLabel(d)} · ${store.t('gCustomFps')}`}
                                oninput={(e) => store.setDeviceTargetFps(d.deviceKey, num(e))}
                              />
                              <span class="slider-val">{d.targetFps}</span>
                            </div>
                          </div>
                        </div>
                      {/if}
                    {/if}
                    {#if d.controlSource === 'Firmware'}
                      <div class="set-row">
                        <span class="set-label">{store.t('devIdlePolicy')}</span>
                        <div class="set-control">
                          <span class="set-sub">{store.t('firmwareMode')}</span>
                        </div>
                      </div>
                    {:else}
                      <div class="set-row">
                        <span class="set-label">{store.t('devIdlePolicy')}</span>
                        <div class="set-control">
                          <div class="segmented" data-cols="2">
                            <button type="button" class="seg-pill" class:is-current={!d.idleOverride} onclick={() => store.setDeviceIdleOverride(d.deviceKey, null)}>{store.t('devIdleFollowGlobal')}</button>
                            <button type="button" class="seg-pill" class:is-current={!!d.idleOverride} onclick={() => enableCustomIdle(d)}>{store.t('custom')}</button>
                          </div>
                        </div>
                      </div>
                      {#if d.idleOverride}
                        <div class="set-subgroup">
                          <div class="set-row">
                            <span class="set-label">{store.t('devIdleTimeout')}</span>
                            <div class="set-control">
                              <div class="segmented" data-cols="4">
                                <button type="button" class="seg-pill" class:is-current={d.idleOverride.timeoutSeconds === 0} onclick={() => setIdleTimeout(d, 0)}>{store.t('idleOff')}</button>
                                <button type="button" class="seg-pill" class:is-current={d.idleOverride.timeoutSeconds === 10} onclick={() => setIdleTimeout(d, 10)}>10s</button>
                                <button type="button" class="seg-pill" class:is-current={d.idleOverride.timeoutSeconds === 180} onclick={() => setIdleTimeout(d, 180)}>3m</button>
                                <button
                                  type="button"
                                  class="seg-pill"
                                  class:is-current={d.idleOverride.timeoutSeconds !== 0 && d.idleOverride.timeoutSeconds !== 10 && d.idleOverride.timeoutSeconds !== 180}
                                  onclick={() => {
                                    if (!d.idleOverride) return;
                                    const t = d.idleOverride.timeoutSeconds;
                                    if (t === 0 || t === 10 || t === 180) setIdleTimeout(d, 60);
                                  }}
                                >{store.t('custom')}</button>
                              </div>
                            </div>
                          </div>
                          {#if d.idleOverride.timeoutSeconds !== 0 && d.idleOverride.timeoutSeconds !== 10 && d.idleOverride.timeoutSeconds !== 180}
                            <div class="set-row">
                              <span class="set-label">{store.t('gCustomIdle')}</span>
                              <div class="set-control">
                                <div class="slider-wrap">
                                  <input
                                    type="range"
                                    class="md-slider"
                                    min="0"
                                    max={IDLE_SLIDER_MAX}
                                    step="1"
                                    value={idleSecToSlider(d.idleOverride.timeoutSeconds)}
                                    style={pctFill(idleSecToSlider(d.idleOverride.timeoutSeconds), 0, IDLE_SLIDER_MAX)}
                                    aria-label={`${store.deviceLabel(d)} · ${store.t('devIdleTimeout')}`}
                                    oninput={(e) => setIdleTimeout(d, idleSliderToSec(Number((e.currentTarget as HTMLInputElement).value)))}
                                  />
                                  <span class="slider-val">{formatIdleSec(d.idleOverride.timeoutSeconds)}</span>
                                </div>
                              </div>
                            </div>
                          {/if}
                          {#if d.idleOverride.timeoutSeconds > 0}
                            <div class="set-row">
                              <span class="set-label">{store.t('gIdleBehavior')}</span>
                              <div class="set-control">
                                <div class="segmented" data-cols="2">
                                  <button type="button" class="seg-pill" class:is-current={d.idleOverride.behavior === 'Eco'} onclick={() => setIdleBehavior(d, 'Eco')}>{store.t('idleActionEco')}</button>
                                  <button type="button" class="seg-pill" class:is-current={d.idleOverride.behavior === 'Blackout'} onclick={() => setIdleBehavior(d, 'Blackout')}>{store.t('idleActionOff')}</button>
                                </div>
                              </div>
                            </div>
                            {#if d.idleOverride.behavior === 'Eco' && d.controlSource === 'Software'}
                              <div class="set-row">
                                <span class="set-label">{store.t('gEcoMaxFps')}</span>
                                <div class="set-control">
                                  <div class="slider-wrap">
                                    <input
                                      type="range"
                                      class="md-slider"
                                      min="1"
                                      max={Math.min(30, store.maxFpsOf(d))}
                                      step="1"
                                      value={idleEcoOf(d, 'fps')}
                                      style={pctFill(idleEcoOf(d, 'fps'), 1, Math.min(30, store.maxFpsOf(d)))}
                                      aria-label={`${store.deviceLabel(d)} · ${store.t('gEcoMaxFps')}`}
                                      oninput={(e) => patchIdleOverride(d, { idleEcoMaxFps: num(e) })}
                                    />
                                    <span class="slider-val">{idleEcoOf(d, 'fps')} FPS</span>
                                  </div>
                                </div>
                              </div>
                              <div class="set-row">
                                <span class="set-label">{store.t('gEcoBrightnessCap')}</span>
                                <div class="set-control">
                                  <div class="slider-wrap">
                                    <input
                                      type="range"
                                      class="md-slider"
                                      min="5"
                                      max="100"
                                      step="5"
                                      value={Math.round(idleEcoOf(d, 'brightness') * 100)}
                                      style={pctFill(Math.round(idleEcoOf(d, 'brightness') * 100), 5, 100)}
                                      aria-label={`${store.deviceLabel(d)} · ${store.t('gEcoBrightnessCap')}`}
                                      oninput={(e) => patchIdleOverride(d, { idleEcoBrightnessCap: num(e) / 100 })}
                                    />
                                    <span class="slider-val">{Math.round(idleEcoOf(d, 'brightness') * 100)}%</span>
                                  </div>
                                </div>
                              </div>
                              <div class="set-row">
                                <span class="set-label">{store.t('gEcoSpeedScale')}</span>
                                <div class="set-control">
                                  <div class="slider-wrap">
                                    <input
                                      type="range"
                                      class="md-slider"
                                      min="0.2"
                                      max="1.5"
                                      step="0.05"
                                      value={idleEcoOf(d, 'speed')}
                                      style={pctFill(idleEcoOf(d, 'speed'), 0.2, 1.5)}
                                      aria-label={`${store.deviceLabel(d)} · ${store.t('gEcoSpeedScale')}`}
                                      oninput={(e) => patchIdleOverride(d, { idleEcoSpeedScale: num(e) })}
                                    />
                                    <span class="slider-val">{idleEcoOf(d, 'speed').toFixed(2)}x</span>
                                  </div>
                                </div>
                              </div>
                            {/if}
                            {#if d.controlSource === 'Software'}
                              <div class="set-row">
                                <span class="set-label">{store.t('gIdleFade')}</span>
                                <div class="set-control">
                                  <div class="slider-wrap">
                                    <input
                                      type="range"
                                      class="md-slider"
                                      min="0"
                                      max="10"
                                      step="1"
                                      value={idleFadeOf(d, 'idle')}
                                      style={pctFill(idleFadeOf(d, 'idle'), 0, 10)}
                                      aria-label={`${store.deviceLabel(d)} · ${store.t('gIdleFade')}`}
                                      oninput={(e) => patchIdleOverride(d, { idleFadeSeconds: num(e) })}
                                    />
                                    <span class="slider-val">{idleFadeOf(d, 'idle')}s</span>
                                  </div>
                                </div>
                              </div>
                              <div class="set-row">
                                <span class="set-label">{store.t('gWakeFade')}</span>
                                <div class="set-control">
                                  <div class="slider-wrap">
                                    <input
                                      type="range"
                                      class="md-slider"
                                      min="0"
                                      max="10"
                                      step="1"
                                      value={idleFadeOf(d, 'wake')}
                                      style={pctFill(idleFadeOf(d, 'wake'), 0, 10)}
                                      aria-label={`${store.deviceLabel(d)} · ${store.t('gWakeFade')}`}
                                      oninput={(e) => patchIdleOverride(d, { wakeFadeSeconds: num(e) })}
                                    />
                                    <span class="slider-val">{idleFadeOf(d, 'wake')}s</span>
                                  </div>
                                </div>
                              </div>
                            {/if}
                          {/if}
                        </div>
                      {/if}
                    {/if}
                    {#if store.devices.length > 1 && d.deviceKey !== store.primaryDeviceKey && !isPrimary(d)}
                      <div class="set-row">
                        <span class="set-label">{store.t('gSyncMode')}</span>
                        <div class="set-control">
                          <div class="segmented" data-cols="2">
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

            <MultiDeviceCanvas />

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
                    <div class="slider-wrap">
                      <input
                        type="range"
                        class="md-slider"
                        min="5"
                        max="25"
                        step="5"
                        value={stepValue}
                        style={pctFill(stepValue, 5, 25)}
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
                      <div class="set-control">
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
                  <div class="set-control shortcut-row">
                    <div class="shortcut-action">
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
                      {recordingIdx === idx ? store.t('setPressKeys') : (gb.combo || store.t('setShortcutUnbound'))}
                    </button>
                  </div>
                </div>
              {/each}
              {#if globalHotkeyMsg}<p class="settings-inline-status">{globalHotkeyMsg}</p>{/if}
            </div>

          {:else if store.settingsTab === 'rules'}
            <div class="card set-card">
              <div class="set-sec-head">
                <h2>{store.t('setTabRules')}</h2>
                <div class="rule-head-actions">
                  {#if store.peekActive}
                    <button type="button" class="set-btn" onclick={() => void store.endSystemPeek()}>{store.t('setRuleEndPeek')}</button>
                  {/if}
                  <button type="button" class="set-btn" onclick={() => store.addSystemRule()}>{store.t('setRuleAdd')}</button>
                </div>
              </div>
              {#if store.systemRules.length === 0}
                <div class="set-sub">{store.t('setRuleEmpty')}</div>
              {:else}
                {#each store.systemRules as rule, idx (rule.id)}
                  <div class="rule-row">
                    <button
                      type="button"
                      class="md-switch"
                      role="switch"
                      aria-checked={rule.enabled}
                      aria-label={`${store.t('setRuleTitle')} ${idx + 1}`}
                      onclick={() => store.updateSystemRule(rule.id, { enabled: !rule.enabled })}
                    ></button>
                    <span class="rule-word">{store.t('setRuleWhen')}</span>
                    <div class="rule-cell">
                      <CustomSelect
                        compact
                        value={rule.trigger}
                        ariaLabel={store.t('setRuleCondition')}
                        options={RULE_TRIGGER_OPTIONS.map((o) => ({ value: o.value, label: store.t(o.labelKey) }))}
                        onchange={(v) => setRuleTrigger(rule, v)}
                      />
                    </div>
                    {#if rule.trigger === 'event'}
                      <div class="rule-cell wide">
                        <CustomSelect
                          compact
                          value={rule.eventId}
                          ariaLabel={store.t('setRuleTriggerEvent')}
                          options={ruleEventOptions(rule.eventId)}
                          onchange={(v) => store.updateSystemRule(rule.id, { eventId: v, eventValue: '' })}
                        />
                      </div>
                      <div class="rule-cell">
                        <CustomSelect
                          compact
                          value={rule.eventValue}
                          ariaLabel={store.t('setRuleTriggerEvent')}
                          options={ruleEventValueOptions(rule.eventId, rule.eventValue)}
                          onchange={(v) => store.updateSystemRule(rule.id, { eventValue: v })}
                        />
                      </div>
                    {:else}
                      <div class="rule-cell wide">
                        <CustomSelect
                          compact
                          value={rule.metric}
                          ariaLabel={store.t('setRuleCondition')}
                          options={ruleMetricOptions(rule.metric)}
                          onchange={(v) => store.updateSystemRule(rule.id, { metric: v })}
                        />
                      </div>
                      {#if ruleMetricOffline(rule.metric)}
                        <span class="rule-offline">{store.t('setRuleOffline')}</span>
                      {/if}
                      <div class="rule-cell narrow">
                        <CustomSelect
                          compact
                          value={rule.operator}
                          ariaLabel={store.t('setRuleCondition')}
                          options={OPERATOR_OPTIONS.map((o) => ({ value: o.value, label: store.t(o.labelKey) }))}
                          onchange={(v) => store.updateSystemRule(rule.id, { operator: v as SystemRuleOperator })}
                        />
                      </div>
                      <span class="rule-num">
                        <input
                          type="number"
                          class="set-input sys-num"
                          min="0"
                          max="100"
                          step="1"
                          value={rule.threshold}
                          aria-label={store.t('setRuleThreshold')}
                          onchange={(e) => setRuleNumber(rule, 'threshold', e)}
                        />
                        <span class="sys-unit">%</span>
                      </span>
                      <span class="rule-num">
                        <input
                          type="number"
                          class="set-input sys-num"
                          min="0"
                          max="3600"
                          step="1"
                          value={rule.durationSeconds}
                          aria-label={store.t('setRuleDurationAria')}
                          onchange={(e) => setRuleNumber(rule, 'durationSeconds', e)}
                        />
                        <span class="sys-unit">{store.t('setRuleSeconds')}</span>
                      </span>
                    {/if}
                    <span class="rule-arrow" aria-hidden="true">→</span>
                    <div class="rule-cell">
                      <CustomSelect
                        compact
                        value={rule.composition}
                        ariaLabel={store.t('setRulePlay')}
                        options={RULE_COMPOSE_OPTIONS.map((o) => ({ value: o.value, label: store.t(o.labelKey) }))}
                        onchange={(v) => store.updateSystemRule(rule.id, { composition: v as SystemRuleComposition })}
                      />
                    </div>
                    {#if rule.composition === 'overlay'}
                      <span class="rule-num">
                        <input
                          type="number"
                          class="set-input sys-num"
                          min="0"
                          max="100"
                          step="5"
                          value={Math.round(rule.dim * 100)}
                          aria-label={store.t('setRuleDimAria')}
                          onchange={(e) => setRuleDimPct(rule, e)}
                        />
                        <span class="sys-unit">%</span>
                      </span>
                    {/if}
                    <span class="rule-arrow" aria-hidden="true">→</span>
                    <span class="rule-word">{store.t('setRulePlay')}</span>
                    <div class="rule-cell action">
                      <CustomSelect
                        compact
                        value={ruleActionValue(rule)}
                        ariaLabel={store.t('setRulePlay')}
                        options={ruleActionOptions(rule)}
                        onchange={(v) => setRuleAction(rule, v)}
                      />
                    </div>
                    <span class="rule-arrow" aria-hidden="true">→</span>
                    <div class="rule-cell">
                      <CustomSelect
                        compact
                        value={rule.lifecycle}
                        ariaLabel={store.t('setRuleTitle')}
                        options={RULE_LIFECYCLE_OPTIONS.map((o) => ({ value: o.value, label: store.t(o.labelKey) }))}
                        onchange={(v) => store.updateSystemRule(rule.id, { lifecycle: v as SystemRuleLifecycle })}
                      />
                    </div>
                    {#if rule.lifecycle === 'once'}
                      <span class="rule-num">
                        <input
                          type="number"
                          class="set-input sys-num"
                          min="1"
                          max="30"
                          step="1"
                          value={rule.actionSeconds}
                          aria-label={store.t('setRuleActionSecondsAria')}
                          onchange={(e) => setRuleNumber(rule, 'actionSeconds', e)}
                        />
                        <span class="sys-unit">{store.t('setRuleSeconds')}</span>
                      </span>
                    {/if}
                    <button type="button" class="btn-text rule-del" onclick={() => store.removeSystemRule(rule.id)}>{store.t('setRuleRemove')}</button>
                  </div>
                {/each}
              {/if}
            </div>

          {:else if store.settingsTab === 'sources'}
            <div class="card set-card">
              <h2>{store.t('secSourcesStatus')}</h2>
              <div class="set-row">
                <span class="set-label">{store.t('capScreenCapture')}</span>
                <div class="set-control">
                  {#if caps.screenAvailable}
                    <span class="dev-primary-badge">{actualBackend}</span>
                    {#if screenBackendFallback}
                      <span class="set-sub">{store.t('screenBackendFallbackNote').replace('{pref}', store.screenBackendPref)}</span>
                    {/if}
                  {:else}
                    <span class="set-sub">{store.t('capUnavailable')}</span>
                  {/if}
                </div>
              </div>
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
                  <div class="segmented" data-cols={screenBackendOptions.length}>
                    {#each screenBackendOptions as opt (opt.value)}
                      <button
                        type="button"
                        class="seg-pill"
                        class:is-current={store.screenBackendPref === opt.value}
                        disabled={!caps.screenAvailable}
                        onclick={() => (store.screenBackendPref = opt.value)}
                      >{opt.label}</button>
                    {/each}
                  </div>
                </div>
              </div>
            </div>

          {:else if store.settingsTab === 'firmware'}
            <FirmwareSettingsTab />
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
                <div class="set-control">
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

            <DiagnosticsCard />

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
            <AboutSettingsTab />
          {/if}
        </div>
      {/key}
    </div>
  </div>
</section>

{#if calOpen}
  <KeyCalibrationModal open={calOpen} onclose={() => (calOpen = false)} />
{/if}
