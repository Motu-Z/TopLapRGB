<script lang="ts">
  import ColorField from './ColorField.svelte';
  import ParamRow from './ParamRow.svelte';
  import {
    BLEND_MODES,
    CUSTOM_ZONE_MAX,
    EFFECT_NAME_EN,
    canonicalZoneLabel,
    filterSchemaForCap,
    fmtNum,
    isCustomPaintLayer,
    isSimplifiedCaps,
    paramVisible,
    pctFill,
  } from '../lib/meta';
  import { nearestPresetColor, PRESET_COLORS } from '../lib/color';
  import { store } from '../lib/store.svelte';
  import type { ParamDef } from '../lib/types';

  let newZoneName = $state('');

  const dev = $derived(store.active);
  const caps = $derived(dev?.capabilities ?? null);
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
  const fx = $derived(store.effectOf(layer?.fxId));
  const schema = $derived(filterSchemaForCap(fx, caps?.primary));
  function allowedByCaps(p: ParamDef): boolean {
    if (!activeFxSupport) return true;
    if ((p.kind === 'color' || p.kind === 'palette') && activeFxSupport.color === 'none') return false;
    if (p.key === 'speed' && activeFxSupport.speed === false) return false;
    if (p.key === 'direction' && activeFxSupport.direction === false) return false;
    return true;
  }
  const motionDefs = $derived(schema.filter((p) => p.group === '动态' && p.key !== 'style' && paramVisible(p, layer?.params, schema) && allowedByCaps(p)));
  const styleDefs = $derived(schema.filter((p) => p.group === '动态' && p.key === 'style' && paramVisible(p, layer?.params, schema) && allowedByCaps(p)));
  const colorDefs = $derived(schema.filter((p) => p.group === '色彩' && paramVisible(p, layer?.params, schema) && allowedByCaps(p)));
  const otherDefs = $derived(schema.filter((p) => p.group !== '动态' && p.group !== '色彩' && paramVisible(p, layer?.params, schema) && allowedByCaps(p)));
  const showPaintTools = $derived(store.canEditActive && !!dev && dev.capabilities.formFactor === 'Keyboard' && isCustomPaintLayer(layer));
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

  function setParam(key: string, value: string) {
    if (!layer || !store.canEditActive) return;
    layer.params[key] = value;
  }

  function addZoneFromSelection() {
    const z = store.importSelectionAsZone(newZoneName);
    if (z) {
      newZoneName = '';
      store.showToast(`${store.t('zoneSavedPrefix')}${z.name}${store.t('zoneSavedSuffix')}`);
    }
  }
</script>

<div class="card inspector">
  {#if dev}
    {#if linked && primary}
      <div class="insp-follow-note">
        <span class="insp-follow-text">{store.t('inspFollowHint')}</span>
        <button type="button" class="btn-text" onclick={() => store.setDeviceSync(dev.deviceKey, 'independent')}>{store.t('inspEditIndependently')}</button>
      </div>
    {/if}

    {#if layer}
      <div class="insp-body" class:insp-readonly={!store.canEditActive}>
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
                  <input type="range" class="md-slider" min="0" max="1" step="0.05" value={nativeSpeed} disabled={!store.canEditActive} style={pctFill(nativeSpeed, 0, 1)} oninput={(e) => setParam('speed', (e.currentTarget as HTMLInputElement).value)} />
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
              {#each motionDefs as def (def.key)}
                <ParamRow def={def} {layer} {fx} support={activeFxSupport} editable={store.canEditActive} onchange={setParam} />
              {/each}
            </section>
          {/if}
          {#if styleDefs.length || colorDefs.length}
            <section class="insp-sec">
              {#each styleDefs as def (def.key)}
                <ParamRow def={def} {layer} {fx} support={activeFxSupport} editable={store.canEditActive} onchange={setParam} />
              {/each}
              {#if colorDefs.length}
                <h4 class:has-top={styleDefs.length > 0}>{store.t('secColor')}</h4>
                {#each colorDefs as def (def.key)}
                  <ParamRow def={def} {layer} {fx} support={activeFxSupport} editable={store.canEditActive} onchange={setParam} />
                {/each}
              {/if}
            </section>
          {/if}
        </div>

        {#if otherDefs.length}
          <section class="insp-sec span-full">
            <h4>{store.t('secOther')}</h4>
            {#each otherDefs as def (def.key)}
              <ParamRow def={def} {layer} {fx} support={activeFxSupport} editable={store.canEditActive} onchange={setParam} />
            {/each}
          </section>
        {/if}
        {/if}

        {#if showPaintTools}
          <section class="insp-sec span-full">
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

    {#if !isNative && !isSimplifiedCaps(caps) && (dev.capabilities.supportsLayers || dev.capabilities.supportsMask)}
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
                <input type="range" class="md-slider" min="0" max="100" step="1" value={layer?.opacity ?? 100} disabled={!store.canEditActive} style={pctFill(layer?.opacity ?? 100, 0, 100)} oninput={(e) => { if (layer && store.canEditActive) layer.opacity = Number((e.currentTarget as HTMLInputElement).value); }} />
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
                  <button type="button" class="btn-text" disabled={store.customZones.length >= CUSTOM_ZONE_MAX} title={store.t('zoneLimitReached')} onclick={addZoneFromSelection}>{store.t('importZoneBtn')}</button>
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
