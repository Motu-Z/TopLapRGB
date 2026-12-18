<script lang="ts">
  import { store } from '../lib/store.svelte';
  import type { HotkeyConfig } from '../lib/types';

  let fileInput = $state<HTMLInputElement>();
  let statusMsg = $state('');
  let presetMsg = $state('');
  let presetBusy = $state(false);
  let saveMsg = $state('');
  let saveBusy = $state(false);
  let savePersist = $state(false);
  let hotkeyMsg = $state('');
  let hotkeyBusy = $state(false);

  const FW_CUSTOM_PRESET_ID = 'fw-51';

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
  const idleText = $derived(() => {
    const v = store.effectiveIdleTimeout;
    return v === 0 ? store.t('idleOff') : (v % 60 === 0 ? `${v / 60}m` : `${v}s`);
  });
  const batText = $derived(
    store.global.batMode === 'powersave' ? store.t('batEco')
      : store.global.batMode === 'off' ? store.t('batOff')
      : store.t('batNormal')
  );
  const fw = $derived(store.firmware);
  const caps = $derived(store.capabilities);
  const hotkeyBindings = $derived(store.hotkeys.bindings ?? []);
  const missingSources = $derived(!caps.audioAvailable || !caps.screenAvailable || !caps.telemetryAvailable);
  const nativePresets = $derived((fw?.presets ?? []).filter((p) => p.id !== FW_CUSTOM_PRESET_ID));
  const presetAvailable = $derived(!!fw?.supported && nativePresets.length > 0);
  const activePresetLabel = $derived.by(() => {
    if (!fw?.supported) return '—';
    if (!fw.activePreset) return store.t('fwPresetNone');
    if (fw.activePreset === FW_CUSTOM_PRESET_ID) return store.t('fwPresetCustom');
    return fw.presets.find((p) => p.id === fw.activePreset)?.name || fw.activePreset;
  });

  function normalizeStep(raw: number): number {
    const v = Number.isFinite(raw) ? Math.round(raw) : 25;
    return Math.max(1, Math.min(100, v));
  }

  async function applyPreset(e: Event) {
    const presetId = (e.currentTarget as HTMLSelectElement).value;
    if (!presetId || presetId === FW_CUSTOM_PRESET_ID || presetId === store.firmware?.activePreset || presetBusy) return;
    presetBusy = true;
    presetMsg = '';
    const err = await store.switchFirmwarePreset(presetId, false);
    presetBusy = false;
    if (err) presetMsg = store.t('fwPresetFailed') + err;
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

  function setBindingAction(index: number, e: Event) {
    const action = (e.currentTarget as HTMLSelectElement).value === 'brightnessUp' ? 'brightnessUp' : 'brightnessDown';
    const bindings = hotkeyBindings.map((b, i) => (i === index ? { ...b, action } : b));
    void commitHotkeys({ ...store.hotkeys, bindings });
  }

  function handleExport() {
    const blob = new Blob([store.exportJson()], { type: 'application/json' });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = 'toplaprgb-profile.json';
    a.click();
    URL.revokeObjectURL(a.href);
    statusMsg = store.lang === 'en' ? 'Profile exported.' : '已导出当前配置。';
  }
  async function handleImport(e: Event) {
    const inp = e.currentTarget as HTMLInputElement;
    const file = inp.files?.[0];
    if (!file) return;
    const ok = store.importJson(await file.text());
    statusMsg = ok
      ? (store.lang === 'en' ? 'Profile imported.' : '已导入配置。')
      : (store.lang === 'en' ? 'Invalid profile JSON.' : '配置格式无效，未能导入。');
    inp.value = '';
  }
  function handleReset() {
    store.resetDefaults();
    statusMsg = store.lang === 'en' ? 'Defaults restored.' : '已恢复默认配置。';
  }
</script>

<section>
  <div class="about-wrap">
    <div class="card about-hero">
      <h1>{store.t('settingsTitle')}</h1>
      <p>{store.t('settingsLead')}</p>
    </div>

    <div class="about-grid">
      <div class="card about-card">
        <h2>{store.t('setDeviceTitle')}</h2>
        <div class="settings-kv">
          <div class="settings-kv-row"><span class="k">{store.t('gCap')}</span><span class="v">{capLabel}</span></div>
          <div class="settings-kv-row"><span class="k">{store.t('gPower')}</span><span class="v">{powerLabel}</span></div>
          <div class="settings-kv-row"><span class="k">{store.t('setFwVer')}</span><span class="v">{activePresetLabel}</span></div>
          <div class="settings-kv-row"><span class="k">{store.t('setRunMode')}</span><span class="v">{modeText}</span></div>
        </div>
        <p class="settings-hint">{store.t('setDetectHint')}</p>
      </div>

      <div class="card about-card">
        <h2>{store.t('setInputTitle')}</h2>
        <div class="settings-kv">
          <div class="settings-kv-row">
            <span class="k">{store.t('gKeyHook')}</span>
            <button type="button" class="md-switch" role="switch" aria-checked={store.global.keyHook} aria-label={store.t('gKeyHook')} onclick={() => store.global.keyHook = !store.global.keyHook}></button>
          </div>
          <div class="settings-kv-row"><span class="k">{store.t('gTargetFps')}</span><span class="v">{store.global.fps} FPS</span></div>
          <div class="settings-kv-row"><span class="k">{store.t('gIdle')}</span><span class="v">{idleText()}</span></div>
          {#if store.detected.hasBattery}
            <div class="settings-kv-row"><span class="k">{store.t('gBatMode')}</span><span class="v">{batText}</span></div>
          {/if}
        </div>
        <p class="settings-hint">{store.t('setInputHint')}</p>
      </div>
    </div>

    <div class="card about-card">
      <h2>{store.t('setFwTitle')}</h2>
      <div class="settings-kv">
        <div class="settings-kv-row"><span class="k">{store.t('gFwSupported')}</span><span class="v">{fw?.supported ? (store.lang === 'en' ? 'Connected' : '已连接') : (store.lang === 'en' ? 'Not attached' : '未接入')}</span></div>
        <div class="settings-kv-row"><span class="k">{store.t('gFwRead')}</span><span class="v">{fw?.canRead ? '✓' : '—'}</span></div>
        <div class="settings-kv-row"><span class="k">{store.t('gFwPersist')}</span><span class="v">{fw?.canWritePersist ? '✓' : '—'}</span></div>
        <div class="settings-kv-row">
          <span class="k">{store.t('gFwPreset')}</span>
          {#if presetAvailable}
            <span class="settings-control">
              <select class="settings-select" value={fw?.activePreset ?? ''} disabled={presetBusy} aria-label={store.t('gFwPreset')} onchange={applyPreset}>
                {#if fw?.activePreset === FW_CUSTOM_PRESET_ID}
                  <option value={FW_CUSTOM_PRESET_ID} disabled>{store.t('fwPresetCustom')}</option>
                {:else if !fw?.activePreset}
                  <option value="" disabled>{store.t('fwPresetNone')}</option>
                {/if}
                {#each nativePresets as p (p.id)}
                  <option value={p.id}>{p.name} ({p.id})</option>
                {/each}
              </select>
            </span>
          {:else}
            <span class="v">{activePresetLabel}</span>
          {/if}
        </div>
        <div class="settings-kv-row">
          <span class="k">{store.t('fwSavePersist')}</span>
          <span class="settings-control">
            <button type="button" class="md-switch" role="switch" aria-checked={savePersist && !!fw?.canWritePersist} aria-label={store.t('fwSavePersist')} disabled={saveBusy || !fw?.canWritePersist} onclick={() => savePersist = !savePersist}></button>
          </span>
        </div>
      </div>
      {#if !presetAvailable}
        <p class="fw-note">{store.t('fwPresetUnavailable')}</p>
      {/if}
      <p class="settings-hint">{store.t('setFwHint')}</p>
      <p class="settings-inline-status">{presetMsg}</p>
      <div class="settings-actions">
        <button type="button" class="btn-tonal" disabled={saveBusy || !fw?.supported} onclick={saveFirmware}>{store.t('fwSaveAction')}</button>
      </div>
      <p class="settings-inline-status">{saveMsg}</p>
    </div>

    <div class="card about-card">
      <h2>{store.t('setHotkeyTitle')}</h2>
      <div class="settings-kv">
        <div class="settings-kv-row">
          <span class="k">{store.t('setHotkeyEnable')}</span>
          <button type="button" class="md-switch" role="switch" aria-checked={store.hotkeys.enabled} aria-label={store.t('setHotkeyEnable')} disabled={hotkeyBusy} onclick={toggleHotkeys}></button>
        </div>
        <div class="settings-kv-row">
          <span class="k">{store.t('setHotkeyStep')}</span>
          <span class="settings-control">
            <input type="number" class="num-input" min="1" max="100" step="1" value={store.hotkeys.brightnessStepPercent} disabled={hotkeyBusy} aria-label={store.t('setHotkeyStep')} onchange={setStep} />
            <span>%</span>
          </span>
        </div>
        {#each hotkeyBindings as b, i (b.code)}
          <div class="settings-kv-row">
            <span class="k">ACPI {b.code}</span>
            <select class="settings-select" value={b.action} disabled={hotkeyBusy} aria-label={`ACPI ${b.code}`} onchange={(e) => setBindingAction(i, e)}>
              <option value="brightnessDown">{store.t('hotkeyActionDown')}</option>
              <option value="brightnessUp">{store.t('hotkeyActionUp')}</option>
            </select>
          </div>
        {/each}
      </div>
      <p class="settings-hint">{store.t('setHotkeyHint')}</p>
      <p class="settings-inline-status">{hotkeyMsg}</p>
    </div>

    <div class="card about-card">
      <h2>{store.t('setSignalTitle')}</h2>
      <div class="settings-kv">
        <div class="settings-kv-row"><span class="k">{store.t('capAudio')}</span><span class="v">{caps.audioAvailable ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
        <div class="settings-kv-row"><span class="k">{store.t('capScreen')}</span><span class="v">{caps.screenAvailable ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
        <div class="settings-kv-row"><span class="k">{store.t('capTelemetry')}</span><span class="v">{caps.telemetryAvailable ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
        <div class="settings-kv-row"><span class="k">{store.t('capFirmwareRead')}</span><span class="v">{caps.firmwareRead ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
        <div class="settings-kv-row"><span class="k">{store.t('capFirmwarePersist')}</span><span class="v">{caps.firmwarePersist ? store.t('capAvailable') : store.t('capUnavailable')}</span></div>
      </div>
      {#if missingSources}
        <p class="fw-note">{store.t('fxUnavailableNotice')}</p>
      {/if}
      <p class="settings-hint">{store.t('setSignalHint')}</p>
    </div>

    <div class="card about-card">
      <h2>{store.t('setDataTitle')}</h2>
      <div class="settings-actions">
        <button type="button" class="btn-tonal" onclick={handleExport}>{store.t('exportCfg')}</button>
        <button type="button" class="btn-tonal" onclick={() => fileInput?.click()}>{store.t('importCfg')}</button>
        <button type="button" class="btn-text danger" onclick={handleReset}>{store.t('resetAllCfg')}</button>
        <input type="file" bind:this={fileInput} accept="application/json,.json" hidden onchange={handleImport} />
      </div>
      <p class="settings-inline-status">{statusMsg}</p>
    </div>
  </div>
</section>
