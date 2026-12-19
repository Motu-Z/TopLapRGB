<script lang="ts">
  import CustomSelect from './CustomSelect.svelte';
  import { store, type GlobalHotkeyAction, type SettingsTab } from '../lib/store.svelte';
  import type { HotkeyConfig, ThemePref, UIRunMode } from '../lib/types';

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

  const FW_CUSTOM_PRESET_ID = 'fw-51';

  const ACTION_META: Record<GlobalHotkeyAction, { zh: string; en: string }> = {
    toggleLighting: { zh: '开关灯效', en: 'Toggle lighting' },
    nextEffect: { zh: '切换下一灯效', en: 'Next effect' },
    restoreSoftware: { zh: '恢复软件接管', en: 'Restore software mode' },
    restoreAndNextEffect: { zh: '恢复接管并切换灯效', en: 'Restore & next effect' },
  };

  const TABS: { id: SettingsTab; zh: string; en: string; icon: string }[] = [
    { id: 'general', zh: '常规与输出', en: 'General & Output', icon: 'M12 3v3M12 18v3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M3 12h3M18 12h3M4.9 19.1 7 17M17 7l2.1-2.1' },
    { id: 'input', zh: '快捷键与输入', en: 'Hotkeys & Input', icon: 'M3 7h18v10H3zM7 11h1M11 11h1M15 11h2M7 14h10' },
    { id: 'firmware', zh: '固件与硬件', en: 'Firmware & Hardware', icon: 'M9 3v3M15 3v3M9 18v3M15 18v3M3 9h3M3 15h3M18 9h3M18 15h3M7 7h10v10H7z' },
    { id: 'sources', zh: '数据源能力', en: 'Data Sources', icon: 'M4 12h4l3-7 4 14 3-7h2' },
    { id: 'desktop', zh: '桌面与系统', en: 'Desktop & System', icon: 'M4 5h16v11H4zM9 19h6M12 16v3' },
    { id: 'data', zh: '配置与诊断', en: 'Data & Diagnostics', icon: 'M12 3a9 9 0 1 0 9 9M12 8v4l3 2' },
    { id: 'about', zh: '关于与许可', en: 'About & License', icon: 'M12 11v5M12 8h.01M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0Z' },
  ];

  const capLabel = $derived(
    store.detected.cap === 'perkey' ? store.t('capPerKey')
      : store.detected.cap === '4zone' ? store.t('cap4Zone')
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
    if (fw.activePreset === FW_CUSTOM_PRESET_ID) return store.t('fwPresetCustom');
    return fw.presets.find((p) => p.id === fw.activePreset)?.name || fw.activePreset;
  });

  const diagJson = $derived(store.diagSnapshot());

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
    presetMsg = err ? store.t('fwPresetFailed') + err : (store.lang === 'en' ? 'Preview applied.' : '已预览应用。');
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
    const action = value === 'brightnessUp' ? 'brightnessUp' : 'brightnessDown';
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
    globalHotkeyMsg = err || (store.lang === 'en' ? `Updated to ${combo}.` : `已记录：${combo}`);
    recordingIdx = null;
  }

  function handleExport() {
    const blob = new Blob([store.exportJson()], { type: 'application/json' });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = 'toplaprgb-profile.json';
    a.click();
    URL.revokeObjectURL(a.href);
    setTempStatus(store.lang === 'en' ? 'Profile exported.' : '已导出当前配置。');
  }

  async function handleImport(e: Event) {
    const inp = e.currentTarget as HTMLInputElement;
    const file = inp.files?.[0];
    if (!file) return;
    const ok = store.importJson(await file.text());
    setTempStatus(ok
      ? (store.lang === 'en' ? 'Profile imported.' : '已导入配置。')
      : (store.lang === 'en' ? 'Invalid profile JSON.' : '配置格式无效，未能导入。'));
    inp.value = '';
  }

  async function copyDiag() {
    try {
      await navigator.clipboard.writeText(diagJson);
      setTempStatus(store.lang === 'en' ? 'Diagnostics copied.' : '诊断快照已复制。');
    } catch {
      setTempStatus(store.lang === 'en' ? 'Copy failed.' : '复制失败，请手动展开复制。');
    }
  }

  function handleReset() {
    if (!resetConfirm) {
      resetConfirm = true;
      setTempStatus(store.lang === 'en' ? 'Click again to confirm restoring defaults.' : '再次点击确认恢复默认配置。');
      return;
    }
    store.resetDefaults();
    resetConfirm = false;
    setTempStatus(store.lang === 'en' ? 'Defaults restored.' : '已恢复默认配置。');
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
            <span>{store.lang === 'en' ? tab.en : tab.zh}</span>
          </button>
        {/each}
      </nav>
    </aside>

    <div class="settings-body">
      {#if store.settingsTab === 'general'}
        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Appearance & Startup' : '外观与启动'}</h2>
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
            <div>
              <div class="set-label">{store.t('skipHome')}</div>
              <div class="set-desc">{store.lang === 'en' ? 'Open the console directly on launch.' : '启动时跳过欢迎页，直接进入控制台。'}</div>
            </div>
            <button type="button" class="md-switch" role="switch" aria-checked={store.skipHome} aria-label={store.t('skipHome')} onclick={() => store.setSkipHome(!store.skipHome)}></button>
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Output & Power Policy' : '输出与供电策略'}</h2>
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
              <div class="slider-wrap" style="max-width:240px">
                <input type="range" class="md-slider" min="1" max="120" step="1" bind:value={store.global.fps} style={pctStyle(store.global.fps, 1, 120)} />
                <span class="slider-val">{store.global.fps}</span>
              </div>
            </div>
          {/if}
          <div class="set-row">
            <span class="set-label">{store.t('gSpeed')}</span>
            <div class="slider-wrap" style="max-width:240px">
              <input type="range" class="md-slider" min="0.25" max="2" step="0.05" bind:value={store.global.speed} style={pctStyle(store.global.speed, 0.25, 2)} />
              <span class="slider-val">{store.global.speed.toFixed(2)}x</span>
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
          <p class="set-note">{store.lang === 'en' ? 'Default target is 15 FPS; power-save mode caps output at 30 FPS with smooth fade-out on idle.' : '默认目标帧率为 15 FPS；省电策略上限 30 FPS，空闲熄灯带渐暗过渡。'}</p>
        </div>

      {:else if store.settingsTab === 'input'}
        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Keyboard Input & ACPI' : '键盘输入与联动'}</h2>
          <div class="set-row">
            <div>
              <div class="set-label">{store.t('gKeyHook')}</div>
              <div class="set-desc">{store.lang === 'en' ? 'Required for reactive, ripple, and heatmap effects.' : '响应按键、涟漪与热力图等交互灯效。'}</div>
            </div>
            <button type="button" class="md-switch" role="switch" aria-checked={store.global.keyHook} aria-label={store.t('gKeyHook')} onclick={() => store.global.keyHook = !store.global.keyHook}></button>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('setHotkeyEnable')}</span>
            <button type="button" class="md-switch" role="switch" aria-checked={store.hotkeys.enabled} aria-label={store.t('setHotkeyEnable')} disabled={hotkeyBusy} onclick={toggleHotkeys}></button>
          </div>
          <div class="set-row">
            <span class="set-label">{store.t('setHotkeyStep')}</span>
            <span class="settings-control">
              <input type="number" class="num-input" min="1" max="100" step="1" value={store.hotkeys.brightnessStepPercent} disabled={hotkeyBusy} aria-label={store.t('setHotkeyStep')} onchange={setStep} />
              <span>%</span>
            </span>
          </div>
          {#each hotkeyBindings as b, i (b.code)}
            <div class="set-row">
              <span class="set-label">ACPI {b.code}</span>
              <div style="width:170px">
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
            <h2>{store.lang === 'en' ? 'Global Shortcuts' : '应用级全局快捷键'}</h2>
            <button type="button" class="set-btn" onclick={() => { store.resetGlobalBindings(); globalHotkeyMsg = store.lang === 'en' ? 'Shortcuts reset.' : '已恢复默认快捷键。'; }}>
              {store.lang === 'en' ? 'Reset' : '恢复默认'}
            </button>
          </div>
          <p class="set-note" style="margin-top:0;margin-bottom:12px">
            {store.lang === 'en'
              ? 'Click a shortcut button and press the desired key combination (Esc cancels). Defaults: Toggle lighting Ctrl+Alt+F9, Next effect Ctrl+Alt+F10, Restore software mode Ctrl+Shift+F6, Restore & next effect Ctrl+Shift+F7. Recorded changes and Reset are saved to the backend config.'
              : '点击键位即可录制新组合键（Esc 取消）。默认映射：开关灯效 Ctrl+Alt+F9、下一灯效 Ctrl+Alt+F10、恢复软件接管 Ctrl+Shift+F6、恢复接管并切换灯效 Ctrl+Shift+F7；录制或恢复默认后写入后端配置。'}
          </p>
          {#each store.globalBindings as gb, idx (`${idx}-${gb.action}`)}
            <div class="set-row">
              <div style="width:200px">
                <CustomSelect
                  compact
                  value={gb.action}
                  ariaLabel={store.lang === 'en' ? 'Shortcut action' : '快捷键动作'}
                  options={(Object.keys(ACTION_META) as GlobalHotkeyAction[]).map((k) => ({
                    value: k,
                    label: store.lang === 'en' ? ACTION_META[k].en : ACTION_META[k].zh,
                  }))}
                  onchange={(val) => {
                    const err = store.setGlobalBinding(idx, { action: val as GlobalHotkeyAction });
                    if (err) globalHotkeyMsg = err;
                  }}
                />
              </div>
              <button type="button" class="set-btn key-cap-btn" class:is-recording={recordingIdx === idx} onclick={() => recordingIdx = recordingIdx === idx ? null : idx}>
                {recordingIdx === idx ? (store.lang === 'en' ? 'Press keys…' : '请按键…') : gb.combo}
              </button>
            </div>
          {/each}
          {#if globalHotkeyMsg}<p class="settings-inline-status">{globalHotkeyMsg}</p>{/if}
        </div>

      {:else if store.settingsTab === 'firmware'}
        <div class="card set-section">
          <h2>{store.t('setDeviceTitle')}</h2>
          <div class="settings-kv">
            <div class="settings-kv-row"><span class="k">{store.t('gCap')}</span><span class="v">{capLabel}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('gPower')}</span><span class="v">{powerLabel}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('setFwVer')}</span><span class="v">{activePresetLabel}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('setRunMode')}</span><span class="v">{modeText}</span></div>
          </div>
          <p class="set-note">{store.t('setDetectHint')}</p>
        </div>

        <div class="card set-section">
          <h2>{store.t('setFwTitle')}</h2>
          <div class="settings-kv">
            <div class="settings-kv-row"><span class="k">{store.t('gFwSupported')}</span><span class="v">{fw?.supported ? (store.lang === 'en' ? 'Connected' : '已连接') : (store.lang === 'en' ? 'Not attached' : '未接入')}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('gFwRead')}</span><span class="v">{fw?.canRead ? '✓' : '—'}</span></div>
            <div class="settings-kv-row"><span class="k">{store.t('gFwPersist')}</span><span class="v">{fw?.canWritePersist ? '✓' : '—'}</span></div>
            <div class="settings-kv-row">
              <span class="k">{store.t('gFwPreset')}</span>
              {#if presetAvailable}
                <div style="width:220px">
                  <CustomSelect
                    compact
                    value={fw?.activePreset ?? ''}
                    disabled={presetBusy}
                    placeholder={store.t('fwPresetNone')}
                    ariaLabel={store.t('gFwPreset')}
                    options={fwPresets.map((p) => ({
                      value: p.id,
                      label: `${p.name} (${p.id})`,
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
          <p class="set-note">
            {store.lang === 'en'
              ? 'fw-51 (Custom Frame) is visible in the list and stores a single static frame when written; power-loss behavior is pending hardware verification.'
              : '列表中可见 fw-51「自定义画面」，写入仅保留当前一帧静态画面（断电重启后行为待实机复验）。'}
          </p>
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
          <h2>{store.lang === 'en' ? 'Screen Capture Backend' : '屏幕采样通道'}</h2>
          <div class="set-row">
            <div>
              <div class="set-label">{store.lang === 'en' ? 'Capture source' : '采样方式'}</div>
              <div class="set-desc">{store.lang === 'en' ? 'GDI is the low-overhead default. DXGI and WGC are planned.' : 'GDI 为低耗默认；DXGI 规划中；指定窗口/区域与 WGC 为大后期计划。'}</div>
            </div>
            <div style="width:190px">
              <CustomSelect
                compact
                value={store.screenCaptureMode}
                ariaLabel={store.lang === 'en' ? 'Capture source' : '采样方式'}
                options={[
                  { value: 'gdi', label: store.lang === 'en' ? 'GDI (Default)' : 'GDI（默认）' },
                  { value: 'dxgi', label: store.lang === 'en' ? 'DXGI (Planned)' : 'DXGI（规划）' },
                  { value: 'wgc', label: store.lang === 'en' ? 'WGC (Late stage)' : 'WGC（大后期）' },
                ]}
                onchange={(v) => { store.screenCaptureMode = v as 'gdi' | 'dxgi' | 'wgc'; store.saveUiPrefs(); }}
              />
            </div>
          </div>
        </div>

      {:else if store.settingsTab === 'desktop'}
        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Tray & Host' : '系统托盘与宿主'}</h2>
          <div class="set-row">
            <div>
              <div class="set-label">{store.lang === 'en' ? 'System tray icon' : '托盘常驻'}</div>
              <div class="set-desc">{store.lang === 'en' ? 'Minimize to the notification area (TF-08).' : '关闭窗口时最小化至系统托盘（TF-08）。'}</div>
            </div>
            <button type="button" class="md-switch" role="switch" aria-checked={store.trayEnabled} aria-label="托盘常驻" onclick={() => { store.trayEnabled = !store.trayEnabled; store.saveUiPrefs(); }}></button>
          </div>
          <div class="set-row">
            <div>
              <div class="set-label">{store.lang === 'en' ? 'Start with Windows' : '开机静默自启'}</div>
              <div class="set-desc">{store.lang === 'en' ? 'Launch silently to tray after login.' : '登录后自动在后台启动服务。'}</div>
            </div>
            <button type="button" class="md-switch" role="switch" aria-checked={store.autoStart} aria-label="开机静默自启" onclick={() => { store.autoStart = !store.autoStart; store.saveUiPrefs(); }}></button>
          </div>
          <p class="set-note">{store.lang === 'en' ? 'Embedded WebView2 shell is planned in TF-05.' : '内嵌 WebView2 桌面壳将在 TF-05 阶段接入。'}</p>
        </div>

      {:else if store.settingsTab === 'data'}
        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Backup & Restore' : '配置备份与恢复'}</h2>
          <div class="settings-actions" style="margin-top:0">
            <button type="button" class="set-btn" onclick={handleExport}>{store.t('exportCfg')}</button>
            <button type="button" class="set-btn" onclick={() => fileInput?.click()}>{store.t('importCfg')}</button>
            <input type="file" bind:this={fileInput} accept="application/json,.json" hidden onchange={handleImport} />
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Diagnostics, Logs & Feedback' : '诊断、日志与反馈'}</h2>
          <div class="set-row">
            <span class="set-label">{store.lang === 'en' ? 'Log level' : '日志记录级别'}</span>
            <div style="width:150px">
              <CustomSelect
                compact
                value={store.logLevel}
                ariaLabel={store.lang === 'en' ? 'Log level' : '日志记录级别'}
                options={[
                  { value: 'info', label: 'Info' },
                  { value: 'debug', label: 'Debug' },
                  { value: 'warn', label: 'Warn' },
                  { value: 'error', label: 'Error' },
                ]}
                onchange={(v) => { store.logLevel = v as 'info' | 'debug' | 'warn' | 'error'; store.saveUiPrefs(); }}
              />
            </div>
          </div>
          <div class="settings-actions">
            <button type="button" class="set-btn" onclick={() => diagOpen = !diagOpen}>
              {diagOpen ? (store.lang === 'en' ? 'Hide Snapshot' : '收起诊断快照') : (store.lang === 'en' ? 'Preview TopLapRgb.Diag' : '预览诊断快照')}
            </button>
            <button type="button" class="set-btn" onclick={copyDiag}>{store.lang === 'en' ? 'Copy JSON' : '复制诊断 JSON'}</button>
            <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB/issues" target="_blank" rel="noreferrer">
              <span>{store.lang === 'en' ? 'Report Issue' : '提交 Issue'}</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
          </div>
          {#if diagOpen}
            <pre class="diag-preview">{diagJson}</pre>
          {/if}
        </div>

        <div class="card set-section">
          <h2>{store.t('resetAllCfg')}</h2>
          <p class="set-note" style="margin-top:0">{store.lang === 'en' ? 'Restores default layers and global output settings.' : '将图层与输出参数重置为默认状态。'}</p>
          <div class="settings-actions">
            <button type="button" class="set-btn danger" onclick={handleReset}>
              {resetConfirm ? (store.lang === 'en' ? 'Confirm Reset' : '确认恢复默认') : store.t('resetAllCfg')}
            </button>
          </div>
          {#if statusMsg}<p class="settings-inline-status">{statusMsg}</p>{/if}
        </div>

      {:else if store.settingsTab === 'about'}
        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Project & Version' : '项目与版本'}</h2>
          <div class="settings-kv">
            <div class="settings-kv-row"><span class="k">{store.lang === 'en' ? 'Application' : '项目'}</span><span class="v">TopLapRGB</span></div>
            <div class="settings-kv-row"><span class="k">{store.lang === 'en' ? 'License' : '开源许可'}</span><span class="v">Apache-2.0</span></div>
            <div class="settings-kv-row"><span class="k">{store.lang === 'en' ? 'Hardware target' : '目标硬件'}</span><span class="v">048D:600B · tongfang-ansi-101</span></div>
          </div>
          <div class="settings-actions">
            <a class="set-btn primary" href="https://github.com/Motu-Z/TopLapRGB/releases" target="_blank" rel="noreferrer">
              <span>{store.lang === 'en' ? 'Check Releases' : '查看更新'}</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
            <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB/blob/main/docs/COMPATIBILITY_MATRIX.md" target="_blank" rel="noreferrer">
              <span>{store.lang === 'en' ? 'Compatibility Matrix' : '兼容矩阵'}</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.lang === 'en' ? 'Maintainer & Community' : '开发者与社区'}</h2>
          <div class="wa-author">
            <div class="wa-avatar" aria-hidden="true">M</div>
            <div class="wa-author-meta">
              <div class="wa-author-name">@Motu-Z</div>
              <div class="wa-author-sub">{store.lang === 'en' ? 'Local avatar placeholder (no external requests).' : '本地头像占位，零运行时外网请求。'}</div>
            </div>
          </div>
          <div class="settings-actions">
            <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer">
              <span>GitHub</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
            <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer">
              <span>{store.lang === 'en' ? 'Star on GitHub' : '点个 Star'}</span>
              <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
            </a>
          </div>
        </div>

        <div class="card set-section">
          <h2>{store.t('aboutCreditsTitle')}</h2>
          <p class="set-note" style="margin-top:0">{store.t('aboutCredits')}</p>
          <div class="wa-oss-list" style="margin-top:12px">
            <span>BetterRGB (MIT)</span>
            <span>Mechrevo-control-center-linux-main</span>
            <span>FastLED (Fire2012)</span>
            <span>Svelte 5</span>
            <span>Coloris (MIT)</span>
            <span>NAudio</span>
            <span>Vortice</span>
          </div>
        </div>
      {/if}
    </div>
  </div>
</section>
