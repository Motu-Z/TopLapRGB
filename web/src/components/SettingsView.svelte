<script lang="ts">
  import { store } from '../lib/store.svelte';

  let fileInput = $state<HTMLInputElement>();
  let statusMsg = $state('');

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
          <div class="settings-kv-row"><span class="k">{store.t('setFwVer')}</span><span class="v">{fw?.supported ? (fw.activePreset || '—') : '—'}</span></div>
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
        <div class="settings-kv-row"><span class="k">{store.t('gFwPreset')}</span><span class="v">{fw?.activePreset || '—'}</span></div>
      </div>
      <p class="settings-hint">{store.t('setFwHint')}</p>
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
