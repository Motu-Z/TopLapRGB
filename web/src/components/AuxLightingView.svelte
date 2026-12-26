<script lang="ts">
  import DeviceIcon from './DeviceIcon.svelte';
  import ColorField from './ColorField.svelte';
  import CustomSelect from './CustomSelect.svelte';
  import ParamRow from './ParamRow.svelte';
  import { colorName, EFFECT_NAME_EN, filterSchemaForCap, fmtNum, nativeDirectEffect, paramVisible, pctFill } from '../lib/meta';
  import { nearestPresetColor, PRESET_COLORS } from '../lib/color';
  import { store } from '../lib/store.svelte';
  import type { LayerState, ParamDef } from '../lib/types';

  type AuxDevice = (typeof store.devices)[number];

  const auxDevices = $derived(store.auxDevices);
  const primary = $derived(store.primary);

  function layerOf(d: AuxDevice): LayerState | undefined {
    return store.mainLayerOf(d);
  }

  function layerHex(l: LayerState | undefined): string {
    if (!l) return '#ffffff';
    const raw = String(l.params.color ?? '').trim();
    if (/^#[0-9a-f]{6}$/i.test(raw)) return raw;
    const pal = String(l.params.palette ?? '').split(',').map((s) => s.trim());
    return pal.find((s) => /^#[0-9a-f]{6}$/i.test(s)) || '#ffffff';
  }

  /** 原厂直控设备优先使用后端实际下发色，保证色点与真灯一致。 */
  function displayHex(d: AuxDevice): string {
    const nc = (d.nativeColor || '').trim();
    if (store.isNativeEffectDevice(d) && /^#[0-9a-f]{6}$/i.test(nc)) return nc;
    if (store.isLinked(d) && primary) {
      const pn = (primary.nativeColor || '').trim();
      if (store.isNativeEffectDevice(primary) && /^#[0-9a-f]{6}$/i.test(pn)) return pn;
      return layerHex(layerOf(primary));
    }
    return layerHex(layerOf(d));
  }

  const RAINBOW_GRADIENT = 'linear-gradient(90deg, #ff0000, #ffa500, #ffff00, #00ff00, #00ffff, #0000ff, #8800ff)';

  /** 卡片色带 / 色点：实际下发为混色循环时显示彩虹渐变，其余显示实际下发色。 */
  function displayCss(d: AuxDevice): string {
    if (store.isNativeEffectDevice(d) && d.nativeEffect === 'color-cycle') return RAINBOW_GRADIENT;
    return displayHex(d);
  }

  function effectLabel(d: AuxDevice, fxId: string): string {
    if (store.isNativeEffectDevice(d)) return store.nativeEffectLabel(fxId, store.lang, d);
    const fx = store.effectOf(fxId);
    return fx ? (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name) : fxId;
  }

  function supportsEffect(d: AuxDevice, fxId: string): boolean {
    const supported = d.capabilities.supportedEffects || [];
    if (!supported.length) return false;
    if (store.isNativeEffectDevice(d)) {
      const mapped = nativeDirectEffect(fxId);
      return !!mapped && supported.includes(mapped);
    }
    return supported.includes(fxId);
  }

  function statusText(d: AuxDevice): string {
    if (!d.attached) return store.t('devStatusOffline');
    if (!d.enabled) return store.t('devStatusDisabled');
    if (store.isLinked(d) && primary) {
      const fxId = store.mainLayerOf(primary)?.fxId || 'static';
      if (supportsEffect(d, fxId)) return store.t('auxStatusSyncing');
      return store.t('auxStatusColorFollow');
    }
    const l = layerOf(d);
    const fxId = l?.fxId || 'static';
    const label = effectLabel(d, fxId);
    if (!store.isNativeEffectDevice(d)) return label;
    const support = d.capabilities.effectParams?.[fxId];
    if (support?.color === 'none') return label;
    return `${label} · ${colorName(displayHex(d), store.lang)}`;
  }

  function canFollow(d: AuxDevice): boolean {
    return store.devices.length > 1 && !!store.primaryDeviceKey && d.deviceKey !== store.primaryDeviceKey;
  }

  function briStepsOf(d: AuxDevice): number {
    const n = d.capabilities.brightnessSteps ?? 0;
    return n >= 1 && n <= 4 ? n : 0;
  }

  function briSliderStep(d: AuxDevice): number {
    const n = d.capabilities.brightnessSteps ?? 0;
    return n > 0 ? Math.max(1, Math.round(100 / n)) : 1;
  }

  function nativeSpeedOf(l: LayerState | undefined): number {
    const v = parseFloat(String(l?.params.speed ?? '0.5'));
    return Number.isFinite(v) ? Math.max(0, Math.min(1, v)) : 0.5;
  }

  function auxParamDefs(d: AuxDevice, l: LayerState | undefined): ParamDef[] {
    if (!l || store.isNativeEffectDevice(d)) return [];
    const fx = store.effectOf(l.fxId);
    const schema = filterSchemaForCap(fx, d.capabilities.primary);
    const support = d.capabilities.effectParams?.[l.fxId];
    return schema.filter((p) => {
      if (!paramVisible(p, l.params, schema)) return false;
      if (!support) return true;
      if ((p.kind === 'color' || p.kind === 'palette') && support.color === 'none') return false;
      if (p.key === 'speed' && support.speed === false) return false;
      if (p.key === 'direction' && support.direction === false) return false;
      return true;
    });
  }

  function setEffect(d: AuxDevice, fxId: string) {
    store.setDeviceEffect(d.deviceKey, fxId);
  }

  function setParam(d: AuxDevice, key: string, value: string) {
    store.setDeviceLayerParam(d.deviceKey, key, value);
  }

  function setBrightness(d: AuxDevice, pct: number) {
    store.setDeviceBrightnessPercent(d.deviceKey, pct);
  }
</script>

{#if auxDevices.length}
  <section class="aux-lights" aria-label={store.t('auxLightsTitle')}>
    <div class="aux-cards">
      {#each auxDevices as d (d.deviceKey)}
        {@const linked = store.isLinked(d)}
        {@const l = layerOf(d)}
        {@const colorCss = displayCss(d)}
        {@const fxId = l?.fxId || 'static'}
        {@const support = d.capabilities.effectParams?.[fxId]}
        {@const stepCount = briStepsOf(d)}
        {@const effectOpts = d.capabilities.supportedEffects || []}
        {@const nonNativeDefs = auxParamDefs(d, l)}
        <article class="aux-card" class:is-off={!d.enabled} class:is-linked={linked} style={`--aux-color:${colorCss}`}>
          <span class="aux-card-band" aria-hidden="true"></span>
          <header class="aux-card-head">
            <span class="aux-card-icon"><DeviceIcon form={d.capabilities.formFactor} size={18} /></span>
            <span class="aux-card-title">
              <span class="aux-card-name">{store.deviceLabel(d)}</span>
              <span class="aux-card-state">
                <span class="aux-dot" aria-hidden="true"></span>
                <span class="aux-state-text">{statusText(d)}</span>
              </span>
            </span>
            <button
              type="button"
              class="md-switch"
              role="switch"
              aria-checked={d.enabled}
              aria-label={`${store.deviceLabel(d)} · ${store.t('deviceEnabled')}`}
              onclick={() => store.setDeviceEnabled(d.deviceKey, !d.enabled)}
            ></button>
          </header>

          {#if canFollow(d)}
            <div class="aux-card-connect">
              <div class="segmented aux-connect" data-cols="2" role="group" aria-label={store.t('gSyncMode')}>
                <button type="button" class="seg-pill" class:is-current={linked} aria-pressed={linked} onclick={() => store.setDeviceSync(d.deviceKey, 'linked')}>{store.t('auxFollow')}</button>
                <button type="button" class="seg-pill" class:is-current={!linked} aria-pressed={!linked} onclick={() => store.setDeviceSync(d.deviceKey, 'independent')}>{store.t('auxIndependent')}</button>
              </div>
            </div>
          {/if}

          <div class="aux-card-body" class:is-disabled={!d.enabled}>
            <div class="insp-row">
              <span class="insp-label">{store.t('auxBrightness')}</span>
              <div class="insp-control">
                {#if stepCount > 0}
                  <div class="segmented aux-bri-seg" data-cols={stepCount + 1}>
                    {#each Array.from({ length: stepCount + 1 }, (_, i) => i) as i (i)}
                      {@const pct = Math.round((i / stepCount) * 100)}
                      <button type="button" class="seg-pill" class:is-current={Math.round(d.brightness * stepCount) === i} onclick={() => setBrightness(d, pct)}>{pct}%</button>
                    {/each}
                  </div>
                {:else}
                  <div class="slider-wrap">
                    <input
                      type="range"
                      class="md-slider"
                      min="0"
                      max="100"
                      step={briSliderStep(d)}
                      value={Math.round(d.brightness * 100)}
                      style={pctFill(Math.round(d.brightness * 100), 0, 100)}
                      aria-label={store.t('auxBrightness')}
                      oninput={(e) => setBrightness(d, Number((e.currentTarget as HTMLInputElement).value))}
                    />
                    <span class="slider-val">{Math.round(d.brightness * 100)}%</span>
                  </div>
                {/if}
              </div>
            </div>

            {#if linked}
              <p class="aux-linked-note">{statusText(d)}</p>
            {:else if l}
              {#if effectOpts.length > 0}
                <div class="insp-row" class:stack={effectOpts.length <= 4}>
                  <span class="insp-label">{store.t('auxEffectLabel')}</span>
                  <div class="insp-control">
                    {#if effectOpts.length <= 4}
                      <div class="segmented" data-cols={effectOpts.length}>
                        {#each effectOpts as opt (opt)}
                          <button type="button" class="seg-pill" class:is-current={fxId === opt} onclick={() => setEffect(d, opt)}>{effectLabel(d, opt)}</button>
                        {/each}
                      </div>
                    {:else}
                      <CustomSelect
                        compact
                        value={fxId}
                        ariaLabel={store.t('auxEffectLabel')}
                        options={effectOpts.map((opt) => ({ value: opt, label: effectLabel(d, opt) }))}
                        onchange={(v) => setEffect(d, v)}
                      />
                    {/if}
                  </div>
                </div>
              {/if}

              {#if store.isNativeEffectDevice(d)}
                {#if support?.color !== 'none'}
                  <div class="insp-row" class:stack={support?.color === 'preset'}>
                    <span class="insp-label">{store.t('nativeColor')}</span>
                    <div class="insp-control">
                      {#if support?.color === 'preset'}
                        {@const currentPreset = nearestPresetColor(layerHex(l))}
                        <div class="preset-color-dots" role="group" aria-label={store.t('presetColors')}>
                          {#each PRESET_COLORS as c}
                            <button type="button" class="preset-color-dot" class:is-current={currentPreset === c} style={`background:${c}`} aria-label={c} aria-pressed={currentPreset === c} onclick={() => setParam(d, 'color', c)}></button>
                          {/each}
                        </div>
                      {:else}
                        <ColorField value={layerHex(l)} label={store.t('nativeColor')} onchange={(h) => setParam(d, 'color', h)} />
                      {/if}
                    </div>
                  </div>
                {/if}
                {#if support?.speed !== false}
                  {@const sp = nativeSpeedOf(l)}
                  <div class="insp-row">
                    <span class="insp-label">{store.t('nativeSpeed')}</span>
                    <div class="slider-wrap">
                      <input type="range" class="md-slider" min="0" max="1" step="0.05" value={sp} style={pctFill(sp, 0, 1)} oninput={(e) => setParam(d, 'speed', (e.currentTarget as HTMLInputElement).value)} />
                      <span class="slider-val">{fmtNum(sp, 0.05)}</span>
                    </div>
                  </div>
                {/if}
              {:else if nonNativeDefs.length}
                {@const fx = store.effectOf(fxId)}
                {#each nonNativeDefs as def (def.key)}
                  <ParamRow {def} layer={l} {fx} support={support} editable={d.enabled} onchange={(k, v) => setParam(d, k, v)} />
                {/each}
              {/if}
            {/if}
          </div>
        </article>
      {/each}
    </div>
  </section>
{/if}
