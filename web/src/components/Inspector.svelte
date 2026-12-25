<script lang="ts">
  import CustomSelect from './CustomSelect.svelte';
  import ColorField from './ColorField.svelte';
  import {
    BLEND_MODES,
    EFFECT_NAME_EN,
    canonicalZoneLabel,
    fmtNum,
    isPerKeyStyle,
    PALETTE_FALLBACK,
    PALETTE_MAX,
    PALETTE_MIN,
    PALETTE_PRESETS,
    PER_KEY_STYLE_ID,
  } from '../lib/meta';
  import { effectDefaultsPalette, parsePalette } from '../lib/effects';
  import { store } from '../lib/store.svelte';
  import type { LayerState, ParamDef } from '../lib/types';

  const PRESET_COLORS = ['#ff3b30', '#ff9500', '#ffcc00', '#34c759', '#00b7ff', '#5856d6', '#b14dff'];
  const PRESET_RGB = PRESET_COLORS.map((hex) => ({
    hex,
    rgb: [parseInt(hex.slice(1, 3), 16), parseInt(hex.slice(3, 5), 16), parseInt(hex.slice(5, 7), 16)] as const,
  }));

  // 原厂按最近预置色匹配，高亮也取最近色。
  function nearestPresetColor(value: string): string {
    const m = /^#?([0-9a-f]{6})/i.exec((value || '').trim());
    if (!m) return '';
    const r = parseInt(m[1].slice(0, 2), 16);
    const g = parseInt(m[1].slice(2, 4), 16);
    const b = parseInt(m[1].slice(4, 6), 16);
    let best = '';
    let bestDist = Infinity;
    for (const s of PRESET_RGB) {
      const dr = r - s.rgb[0], dg = g - s.rgb[1], db = b - s.rgb[2];
      const dist = dr * dr + dg * dg + db * db;
      if (dist < bestDist) { bestDist = dist; best = s.hex; }
    }
    return best;
  }

  let newZoneName = $state('');

  const dev = $derived(store.active);
  const caps = $derived(dev?.capabilities ?? null);
  const multi = $derived(store.devices.length > 1);
  const devIsPrim = $derived(multi && !!dev && dev.deviceKey === store.primaryDeviceKey);
  const linked = $derived(store.activeLinked);
  const primary = $derived(store.primary);
  const layer = $derived(store.selectedLayer);
  const isNative = $derived(store.isNativeEffectDevice(dev));
  const activeFxSupport = $derived(layer ? caps?.effectParams?.[layer.fxId] : undefined);
  const nativeColor = $derived(String(layer?.params?.['color'] ?? '#ffffff'));
  const nativeSpeed = $derived.by(() => {
    const v = parseFloat(String(layer?.params?.['speed'] ?? '0.5'));
    return Number.isFinite(v) ? Math.max(0, Math.min(1, v)) : 0.5;
  });
  const briSteps = $derived(caps?.brightnessSteps ?? null);
  const briStepPercents = $derived.by(() => {
    const n = briSteps;
    if (n == null || n <= 0) return [];
    return Array.from({ length: n + 1 }, (_, i) => Math.round((i / n) * 100));
  });
  const briSliderStep = $derived(briSteps && briSteps > 0 ? Math.round(100 / briSteps) : 1);
  const fx = $derived(store.effectOf(layer?.fxId));
  const schema = $derived(fx?.schema || []);
  function allowedByCaps(p: ParamDef): boolean {
    if (!activeFxSupport) return true;
    if ((p.kind === 'color' || p.kind === 'palette') && activeFxSupport.color === 'none') return false;
    if (p.key === 'speed' && activeFxSupport.speed === false) return false;
    if (p.key === 'direction' && activeFxSupport.direction === false) return false;
    return true;
  }
  const motionDefs = $derived(schema.filter((p) => p.group === '动态' && store.paramVisible(p, layer) && allowedByCaps(p)));
  const colorDefs = $derived(schema.filter((p) => p.group === '色彩' && store.paramVisible(p, layer) && allowedByCaps(p)));
  const otherDefs = $derived(schema.filter((p) => p.group !== '动态' && p.group !== '色彩' && store.paramVisible(p, layer) && allowedByCaps(p)));
  const showPaintTools = $derived(!!dev && dev.capabilities.formFactor === 'Keyboard' && isPerKeyStyle(layer));
  const styleText = $derived(layer && layer.params.style ? store.tt(layer.params.style, layer.fxId, 'style') : '');
  const totalKeys = $derived(store.keys.length);
  const visibleZones = $derived(
    (store.layout?.zones || []).filter((z) => {
      if (z.id === 3 || z.name === 'numpad' || z.name === '小键盘' || z.name === '数字键盘' || z.name === 'Numpad') {
        return store.keys.some((k) => k.zone === z.id);
      }
      return true;
    })
  );
  const scopeText = $derived(
    !layer || layer.mask === null
      ? `${store.t('allKeysPrefix')}${totalKeys}`
      : `${layer.mask.size} / ${totalKeys}${store.t('keysSuffix')}`
  );
  const roleText = $derived(
    !layer ? ''
      : store.layers.length === 1 || store.layers[store.layers.length - 1]?.id === layer.id
        ? store.t('roleMain')
        : store.t('roleOverlay')
  );
  const pctStyle = (val: number, min: number, max: number) => `--p:${max === min ? 0 : ((val - min) / (max - min)) * 100}%`;

  function setParam(key: string, value: string) {
    if (!layer || !store.canEditActive) return;
    layer.params[key] = value;
  }

  function pickOption(def: ParamDef, opt: string) {
    if (!layer || !store.canEditActive) return;
    layer.params[def.key] = opt;
    if (def.key === 'style' && layer.fxId === 'static' && opt !== PER_KEY_STYLE_ID && store.paintSessionActive) {
      store.savePaintSession();
    }
  }

  function updatePaletteColor(key: string, idx: number, hex: string) {
    if (!layer || !store.canEditActive) return;
    const pal = parsePalette(layer.params[key], effectDefaultsPalette(fx));
    pal[idx] = hex;
    layer.params[key] = pal.join(',');
  }
  function addPaletteColor(key: string, def: ParamDef) {
    if (!layer || !store.canEditActive) return;
    const pal = parsePalette(layer.params[key], effectDefaultsPalette(fx));
    const max = Math.min(PALETTE_MAX, Math.max(PALETTE_MIN, def.max ?? PALETTE_MAX));
    if (pal.length >= max) return;
    pal.push(PALETTE_FALLBACK[pal.length % PALETTE_FALLBACK.length]);
    layer.params[key] = pal.join(',');
  }
  function applyPalettePreset(def: ParamDef, colors: string[]) {
    if (!layer || !store.canEditActive) return;
    const max = Math.min(PALETTE_MAX, Math.max(PALETTE_MIN, def.max ?? PALETTE_MAX));
    layer.params[def.key] = colors.slice(0, max).join(',');
  }
  function delPaletteColor(key: string, idx: number, def: ParamDef) {
    if (!layer || !store.canEditActive) return;
    const pal = parsePalette(layer.params[key], effectDefaultsPalette(fx));
    const min = Math.max(PALETTE_MIN, Math.min(PALETTE_MAX, def.min ?? PALETTE_MIN));
    if (pal.length <= min) return;
    pal.splice(idx, 1);
    layer.params[key] = pal.join(',');
  }

  function addZoneFromSelection() {
    const z = store.importSelectionAsZone(newZoneName);
    if (z) {
      newZoneName = '';
      store.showToast(`${store.t('zoneSavedPrefix')}${z.name}${store.t('zoneSavedSuffix')}`);
    }
  }

  function sliderText(def: ParamDef, v: number, step: number): string {
    if (def.key === 'direction') return `${Math.round(v)}°`;
    return fmtNum(v, step);
  }

  function setDeviceBri(v: number) {
    if (!dev) return;
    store.setDeviceBrightnessPercent(dev.deviceKey, v);
  }
</script>

{#snippet paramRow(def: ParamDef, target: LayerState)}
  {@const label = store.tt(def.label)}
  {@const val = String(target.params[def.key] ?? def.default ?? '')}
  {#if def.kind === 'enum'}
    {@const opts = def.options || []}
    {#if opts.length <= 4}
      <div class="insp-row stack">
        <span class="insp-label">{label}</span>
        <div class="segmented" data-cols={opts.length}>
          {#each opts as o}
            <button type="button" class="seg-pill" class:is-current={val === o} onclick={() => pickOption(def, o)}>
              {store.tt(o, fx?.id, def.key)}
            </button>
          {/each}
        </div>
      </div>
    {:else}
      <div class="insp-row stack">
        <span class="insp-label">{label}</span>
        <CustomSelect
          compact
          value={val}
          disabled={!store.canEditActive}
          ariaLabel={label}
          options={opts.map((o) => ({ value: o, label: store.tt(o, fx?.id, def.key) }))}
          onchange={(next) => pickOption(def, next)}
        />
      </div>
    {/if}
  {:else if def.kind === 'bool'}
    <div class="insp-row">
      <span class="insp-label">{label}</span>
      <div class="insp-control">
        <button type="button" class="md-switch" role="switch" aria-checked={val === 'true'} aria-label={label} onclick={() => setParam(def.key, val === 'true' ? 'false' : 'true')}></button>
      </div>
    </div>
  {:else if def.kind === 'color'}
    <div class="insp-row" class:stack={activeFxSupport?.color === 'preset' && def.key === 'color'}>
      <span class="insp-label">
        {#if activeFxSupport?.color === 'preset' && def.key === 'color'}{label}{store.t('inspPresetColorsSuffix')}{:else}{label}{/if}
      </span>
      <div class="insp-control">
        {#if activeFxSupport?.color === 'preset' && def.key === 'color'}
          {@const currentPreset = nearestPresetColor(val)}
          <div class="preset-color-dots" role="group" aria-label={store.t('presetColors')}>
            {#each PRESET_COLORS as c}
              <button
                type="button"
                class="preset-color-dot"
                class:is-current={currentPreset === c}
                style={`background:${c}`}
                aria-label={c}
                aria-pressed={currentPreset === c}
                onclick={() => setParam(def.key, c)}
              ></button>
            {/each}
          </div>
        {:else}
          <ColorField value={val} alpha={def.key === 'bgColor'} label={label} onchange={(hex) => setParam(def.key, hex)} />
        {/if}
      </div>
    </div>
  {:else if def.kind === 'palette'}
    {@const pal = parsePalette(val, effectDefaultsPalette(fx))}
    {@const max = Math.min(PALETTE_MAX, Math.max(PALETTE_MIN, def.max ?? PALETTE_MAX))}
    {@const min = Math.max(PALETTE_MIN, Math.min(PALETTE_MAX, def.min ?? PALETTE_MIN))}
    <div class="insp-row stack">
      <span class="insp-label">{label}</span>
      <div class="palette-row">
        {#each pal as c, i}
          <span class="swatch-chip">
            <ColorField value={c} compact label={`${label} ${i + 1}`} onchange={(hex) => updatePaletteColor(def.key, i, hex)} />
            {#if pal.length > min}
              <button type="button" class="swatch-remove" aria-label={store.t('removeColor')} onclick={() => delPaletteColor(def.key, i, def)}>×</button>
            {/if}
          </span>
        {/each}
        {#if pal.length < max}
          <button type="button" class="icon-btn" title={store.t('addColor')} aria-label={store.t('addColor')} onclick={() => addPaletteColor(def.key, def)}>
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>
          </button>
        {/if}
      </div>
    </div>
    <div class="insp-row stack palette-presets-row">
      <div class="palette-presets" role="group" aria-label={store.t('palettePresets')}>
        {#each PALETTE_PRESETS as preset (preset.id)}
          {@const presetName = store.t(preset.nameKey)}
          <button
            type="button"
            class="palette-preset"
            title={presetName}
            aria-label={`${store.t('palettePresets')}: ${presetName}`}
            aria-pressed={pal.map((c) => c.toLowerCase()).join(',') === preset.colors.map((c) => c.toLowerCase()).join(',')}
            style={`--preset: linear-gradient(90deg, ${preset.colors.join(', ')})`}
            onclick={() => applyPalettePreset(def, preset.colors)}
          ></button>
        {/each}
      </div>
    </div>
  {:else}
    {@const numV = parseFloat(val) || 0}
    {@const min = def.min ?? 0}
    {@const max = def.max ?? 100}
    {@const step = def.step ?? 1}
    <div class="insp-row">
      <span class="insp-label">{label}</span>
      <div class="slider-wrap">
        <input type="range" class="md-slider" min={min} max={max} {step} value={numV} disabled={!store.canEditActive} style={pctStyle(numV, min, max)} oninput={(e) => setParam(def.key, (e.currentTarget as HTMLInputElement).value)} />
        <span class="slider-val">{sliderText(def, numV, step)}</span>
      </div>
    </div>
  {/if}
{/snippet}

<div class="card inspector">
  {#if dev}
    <section class="insp-dev-sec">
      <div class="insp-head-row">
        <h4>{store.deviceLabel(dev)}</h4>
        <div class="insp-head-actions">
          {#if multi}
            {#if devIsPrim}
              <span class="dev-primary-badge">{store.t('devPrimary')}</span>
            {:else if !linked}
              <button type="button" class="insp-chip-btn" onclick={() => store.setDeviceSync(dev.deviceKey, 'linked')}>{store.t('devFollow')}</button>
              <button type="button" class="insp-chip-btn" onclick={() => store.setPrimaryDevice(dev.deviceKey)}>{store.t('devSetPrimary')}</button>
            {/if}
          {/if}
        </div>
      </div>

      <div class="insp-row">
        <span class="insp-label">{store.t('deviceEnabled')}</span>
        <div class="insp-control">
          <button type="button" class="md-switch" role="switch" aria-checked={dev.enabled} aria-label={store.t('deviceEnabled')} onclick={() => store.setDeviceEnabled(dev.deviceKey, !dev.enabled)}></button>
        </div>
      </div>

      {#if briStepPercents.length === 5}
        <div class="insp-row stack">
          <span class="insp-label">{store.t('deviceBrightness')} <span class="aux-badge">{store.t('step4Badge')}</span></span>
          <div class="segmented step-bri-seg" data-cols="5">
            {#each briStepPercents as pct}
              <button
                type="button"
                class="seg-pill"
                class:is-current={Math.round((dev.brightness * 100) / 25) * 25 === pct}
                disabled={!dev.enabled}
                onclick={() => setDeviceBri(pct)}
              >{pct}%</button>
            {/each}
          </div>
        </div>
      {:else}
        <div class="insp-row">
          <span class="insp-label">{store.t('deviceBrightness')}</span>
          <div class="slider-wrap">
            <input
              type="range"
              class="md-slider"
              min="0"
              max="100"
              step={briSliderStep}
              value={store.deviceBrightnessPercent}
              disabled={!dev.enabled}
              style={pctStyle(store.deviceBrightnessPercent, 0, 100)}
              oninput={(e) => setDeviceBri(Number((e.currentTarget as HTMLInputElement).value))}
            />
            <span class="slider-val">{store.deviceBrightnessPercent}%</span>
          </div>
        </div>
      {/if}

      {#if !dev.capabilities.supportsLayers}
        <p class="aux-note">{store.t('auxDeviceNote')}</p>
      {/if}
    </section>

    {#if linked && primary}
      <div class="linked-banner">
        <span class="linked-banner-title">
          <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10 13a5 5 0 0 0 7.1 0l2-2a5 5 0 0 0-7.1-7.1l-1.1 1.1M14 11a5 5 0 0 0-7.1 0l-2 2a5 5 0 0 0 7.1 7.1l1.1-1.1"/></svg>
          <span>{store.t('followPrefix')}{store.deviceLabel(primary)}{store.t('followSuffix')}</span>
        </span>
        <div class="linked-banner-actions">
          <button type="button" class="set-btn primary" onclick={() => store.selectDevice(primary.deviceKey)}>{store.t('devGoPrimary')}</button>
          <button type="button" class="set-btn" onclick={() => store.setDeviceSync(dev.deviceKey, 'independent')}>{store.t('devUnlink')}</button>
          <button type="button" class="set-btn" onclick={() => store.setPrimaryDevice(dev.deviceKey)}>{store.t('devSetPrimary')}</button>
        </div>
      </div>
    {/if}

    {#if layer}
      <div class={!store.canEditActive ? 'insp-readonly' : ''}>
        <div class="insp-head">
          <div>
            <h3 class="insp-title">{isNative ? store.nativeEffectLabel(layer.fxId) : fx ? (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name) : layer.fxId}</h3>
            {#if !isNative}<p class="insp-sub">{roleText}{styleText ? ` · ${styleText}` : ''}</p>{/if}
          </div>
          {#if !isNative}
            <button type="button" class="btn-text" onclick={() => store.resetLayer(layer)}>
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M4 12a8 8 0 1 0 2.6-5.9M4 4.5V9h4.5"/></svg>
              <span>{store.t('reset')}</span>
            </button>
          {/if}
        </div>

        {#if isNative}
          {#if activeFxSupport?.color !== 'none'}
            <section class="insp-sec">
              <div class="insp-row" class:stack={activeFxSupport?.color === 'preset'}>
                <span class="insp-label">{store.t('nativeColor')}</span>
                <div class="insp-control">
                  {#if activeFxSupport?.color === 'preset'}
                    {@const currentPreset = nearestPresetColor(nativeColor)}
                    <div class="preset-color-dots" role="group" aria-label={store.t('presetColors')}>
                      {#each PRESET_COLORS as c}
                        <button type="button" class="preset-color-dot" class:is-current={currentPreset === c} style={`background:${c}`} aria-label={c} aria-pressed={currentPreset === c} onclick={() => setParam('color', c)}></button>
                      {/each}
                    </div>
                  {:else}
                    <ColorField value={nativeColor} label={store.t('nativeColor')} onchange={(hex) => setParam('color', hex)} />
                  {/if}
                </div>
              </div>
            </section>
          {/if}
          {#if activeFxSupport?.speed !== false}
            <section class="insp-sec">
              <div class="insp-row">
                <span class="insp-label">{store.t('nativeSpeed')}</span>
                <div class="slider-wrap">
                  <input type="range" class="md-slider" min="0" max="1" step="0.05" value={nativeSpeed} disabled={!store.canEditActive} style={pctStyle(nativeSpeed, 0, 1)} oninput={(e) => setParam('speed', (e.currentTarget as HTMLInputElement).value)} />
                  <span class="slider-val">{fmtNum(nativeSpeed, 0.05)}</span>
                </div>
              </div>
            </section>
          {/if}
        {:else}
        <div class="insp-param-pair">
          {#if motionDefs.length}
            <section class="insp-sec">
              <h4>{store.t('secMotion')}</h4>
              {#each motionDefs as def (def.key)}{@render paramRow(def, layer)}{/each}
            </section>
          {/if}
          {#if colorDefs.length}
            <section class="insp-sec">
              <h4>{store.t('secColor')}</h4>
              {#each colorDefs as def (def.key)}{@render paramRow(def, layer)}{/each}
            </section>
          {/if}
        </div>

        {#if otherDefs.length}
          <section class="insp-sec">
            <h4>{store.t('secOther')}</h4>
            {#each otherDefs as def (def.key)}{@render paramRow(def, layer)}{/each}
          </section>
        {/if}
        {/if}

        {#if showPaintTools}
          <section class="insp-sec">
            <h4>{store.t('secPaint')}</h4>
            <div class="paint-session-actions">
              {#if !store.paintSessionActive}
                <button type="button" class="set-btn primary" onclick={() => store.startPaintSession()}>
                  {store.paintMap.size > 0 ? store.t('continuePainting') : store.t('startPainting')}
                </button>
              {:else}
                <button type="button" class="set-btn primary" onclick={() => store.savePaintSession()}>{store.t('saveAndExit')}</button>
                <button type="button" class="set-btn" onclick={() => store.cancelPaintSession()}>{store.t('cancel')}</button>
              {/if}
            </div>
            <div class="insp-row" style="margin-top:10px">
              <span class="insp-label">{store.t('brushColor')}</span>
              <div class="insp-control">
                <ColorField value={store.brush} label={store.t('brushColor')} onchange={(hex) => (store.brush = hex)} />
              </div>
            </div>
            <div class="insp-row">
              <span class="insp-label">{store.t('eraser')}</span>
              <div class="insp-control">
                <button type="button" class="md-switch" role="switch" aria-checked={store.erase} aria-label={store.t('eraser')} onclick={() => store.erase = !store.erase}></button>
              </div>
            </div>
            <div class="zone-quick-bar">
              {#each visibleZones as z (z.id)}
                <button type="button" onclick={() => store.fillZone(z.id)}>{canonicalZoneLabel(z.name, z.id, store.lang)}</button>
              {/each}
              <button type="button" onclick={() => store.fillZone('all')}>{store.t('allBtn')}</button>
            </div>
            {#if store.customZones.length}
              <div class="zone-quick-bar" style="margin-top:6px">
                {#each store.customZones as cz (cz.id)}
                  <button type="button" onclick={() => store.fillCustomZone(cz.id)}>{cz.name}</button>
                {/each}
              </div>
            {/if}
            <div class="insp-row" style="margin-top:6px">
              <span class="insp-label">{(() => { void store.paintVersion; const n = store.paintMap.size; return `${store.t('paintedPrefix')}${n}${store.t('paintedSuffix')}`; })()}</span>
              <div class="insp-control">
                <button type="button" class="btn-text danger" onclick={() => store.clearPaint()}>{store.t('clearPaint')}</button>
              </div>
            </div>
          </section>
        {/if}
      </div>
    {:else}
      <div class="insp-empty">{store.t('loading')}</div>
    {/if}

    {#if !isNative && (dev.capabilities.supportsLayers || dev.capabilities.supportsMask)}
      <details class="insp-fold">
        <summary>
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3.5 3.5 8 12 12.5 20.5 8 12 3.5zM3.5 12.5 12 17l8.5-4.5M3.5 16.5 12 21l8.5-4.5"/></svg>
          <span>{store.t('foldBlendMask')}</span>
          <svg class="chevron" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9.5 6 6 6-6"/></svg>
        </summary>
        <div class="insp-fold-body insp-fold-grid">
          <div class="insp-fold-col" class:insp-readonly={!store.canEditActive}>
            <div class="insp-row stack">
              <span class="insp-label">{store.t('blendMode')}</span>
              <div class="segmented" data-cols="2">
                {#each BLEND_MODES as b}
                  <button type="button" class="seg-pill" class:is-current={layer?.blend === b.id} onclick={() => { if (layer && store.canEditActive) layer.blend = b.id; }}>
                    {store.lang === 'en' ? b.en : b.zh}
                  </button>
                {/each}
              </div>
            </div>
            <div class="insp-row" style="margin-top:10px">
              <span class="insp-label">{store.t('opacity')}</span>
              <div class="slider-wrap">
                <input type="range" class="md-slider" min="0" max="100" step="1" value={layer?.opacity ?? 100} disabled={!store.canEditActive} style={pctStyle(layer?.opacity ?? 100, 0, 100)} oninput={(e) => { if (layer && store.canEditActive) layer.opacity = Number((e.currentTarget as HTMLInputElement).value); }} />
                <span class="slider-val">{layer?.opacity ?? 100}%</span>
              </div>
            </div>
            <div class="insp-row">
              <span class="insp-label">{store.t('lumaKey')}</span>
              <div class="insp-control">
                <button type="button" class="md-switch" role="switch" aria-checked={layer?.lumaKey ?? false} aria-label={store.t('lumaKey')} onclick={() => { if (layer && store.canEditActive) layer.lumaKey = !layer.lumaKey; }}></button>
              </div>
            </div>
          </div>

          {#if dev.capabilities.supportsMask}
            <div class="insp-fold-col" class:insp-readonly={!store.canMask()}>
              <div class="insp-row">
                <span class="insp-label">{store.t('scope')}</span>
                <div class="insp-control"><span class="insp-strong">{scopeText}</span></div>
              </div>
              {#if visibleZones.length > 0}
                <div class="insp-row stack" style="margin-top:8px">
                  <span class="insp-label">{store.t('zones')}</span>
                  <div class="segmented" data-cols="3">
                    {#each visibleZones as z (z.id)}
                      <button type="button" class="seg-pill" class:is-current={store.zoneOn(z.id)} onclick={() => store.toggleZoneMask(z.id)}>{canonicalZoneLabel(z.name, z.id, store.lang)}</button>
                    {/each}
                  </div>
                </div>
              {/if}
              <div class="custom-zones-box">
                <div class="insp-label" style="margin-bottom:6px">{store.t('customZones')}</div>
                {#if store.customZones.length}
                  <div class="cz-list">
                    {#each store.customZones as cz (cz.id)}
                      <div class="cz-chip">
                        <button type="button" class="cz-apply" onclick={() => store.applyCustomZoneMask(cz.id)}>{cz.name} ({cz.keys.length})</button>
                        <button type="button" class="cz-del" aria-label={store.t('del')} onclick={() => store.deleteCustomZone(cz.id)}>×</button>
                      </div>
                    {/each}
                  </div>
                {/if}
                <div class="cz-add">
                  <input
                    type="text"
                    class="preset-input"
                    placeholder={store.t('saveMaskAsPlaceholder')}
                    aria-label={store.t('zoneNameAria')}
                    bind:value={newZoneName}
                    onkeydown={(e) => { if (e.key === 'Enter') addZoneFromSelection(); }}
                  />
                  <button type="button" class="btn-text" onclick={addZoneFromSelection}>{store.t('importZoneBtn')}</button>
                </div>
              </div>
              <div class="insp-fold-actions">
                <button type="button" class="btn-text" onclick={() => store.applyMaskOp('all')}>{store.t('maskAll')}</button>
                <button type="button" class="btn-text" onclick={() => store.applyMaskOp('invert')}>{store.t('maskInvert')}</button>
                <button type="button" class="btn-text" disabled={!store.canMask()} onclick={() => store.setBoardMode('mask')}>{store.t('editMask')}</button>
              </div>
            </div>
          {/if}
        </div>
      </details>
    {/if}
  {:else}
    <div class="insp-empty">{store.t('loading')}</div>
  {/if}
</div>
