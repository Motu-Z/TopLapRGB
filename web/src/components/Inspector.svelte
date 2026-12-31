<script lang="ts">
  import ColorField from './ColorField.svelte';
  import CustomSelect from './CustomSelect.svelte';
  import ParamRow from './ParamRow.svelte';
  import {
    BLEND_MODES,
    EFFECT_NAME_EN,
    KEY_GROUP_MAX,
    RK_FIRMWARE_DRIVER_ID,
    filterSchemaForCap,
    fmtNum,
    fwPresetLabel,
    FW_SPEED_LEVELS,
    isCustomPaintLayer,
    isSimplifiedCaps,
    paramVisible,
    pctFill,
  } from '../lib/meta';
  import { nearestPresetColor, PRESET_COLORS, rgbHex } from '../lib/color';
  import type { FirmwarePresetOptions } from '../lib/api';
  import { store, type ResolvedKeyGroup } from '../lib/store.svelte';
  import { openContextMenu } from './ContextMenu.svelte';
  import type { ContextMenuItem, ParamDef, ScreenRoi, ScreenTargetMode } from '../lib/types';

  let newGroupName = $state('');
  let saveGroupOpen = $state(false);
  let renameGroupId = $state<string | null>(null);
  let renameName = $state('');
  let foldOpen = $state(false);

  const dev = $derived(store.active);
  const caps = $derived(dev?.capabilities ?? null);
  const linked = $derived(store.activeLinked);
  const primary = $derived(store.primary);
  const layer = $derived(store.selectedLayer);
  const isNative = $derived(store.isNativeEffectDevice(dev));
  const isFirmware = $derived(!!dev && dev.controlSource === 'Firmware' && store.lifecycle === 'Active');
  const fwPresets = $derived(store.firmware?.presets ?? []);
  const fwPreset = $derived(fwPresets.find((p) => p.id === store.firmware?.activePreset) ?? null);
  const fwParams = $derived(store.firmware?.currentParams ?? null);
  const showFirmwareCard = $derived(isFirmware && dev?.driverId === RK_FIRMWARE_DRIVER_ID && fwPresets.length > 0);
  const fwBriSupported = $derived(!!fwPreset && fwParams?.brightness != null);
  const fwSpdSupported = $derived(!!fwPreset && fwParams?.speed != null);
  const fwColorSupported = $derived(!!fwPreset && !!fwParams?.colors?.length);
  const fwMixSupported = $derived(!!fwPreset && fwParams?.mix != null);
  const fwHasTuning = $derived(fwBriSupported || fwSpdSupported || fwColorSupported || fwMixSupported);
  let fwBriDraft = $state<number | null>(null);
  let fwSpdDraft = $state<number | null>(null);
  let fwColorDraft = $state<string | null>(null);
  let fwMixDraft = $state<boolean | null>(null);
  let fwColorTimer: ReturnType<typeof setTimeout> | undefined;
  let fwBusy = $state(false);
  $effect(() => { fwBriDraft = fwParams?.brightness ?? null; });
  $effect(() => {
    const speed = fwParams?.speed;
    fwSpdDraft = typeof speed === 'number' ? Math.max(1, Math.min(4, Math.floor((speed + 2) / 3))) : null;
  });
  $effect(() => { fwColorDraft = fwParams?.colors?.[0] ? rgbHex(fwParams.colors[0]) : null; });
  $effect(() => { fwMixDraft = fwParams?.mix ?? null; });
  $effect(() => () => { if (fwColorTimer) clearTimeout(fwColorTimer); });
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
  const selecting = $derived(store.boardMode === 'mask' && store.canMask());
  const allKeyGroups = $derived(store.resolvedKeyGroups);
  const keyGroups = $derived(allKeyGroups.filter((g) => !g.builtIn || g.zone === null || !store.hiddenBuiltinZones.includes(g.zone)));
  const hasHiddenBuiltin = $derived(allKeyGroups.some((g) => g.builtIn && g.zone !== null && store.hiddenBuiltinZones.includes(g.zone)));
  const showRestoreZonePresets = $derived(hasHiddenBuiltin || (keyGroups.length === 0 && allKeyGroups.length > 0));
  const renameTarget = $derived(renameGroupId ? (store.keyGroups.find((g) => g.id === renameGroupId) ?? null) : null);
  const selectedCount = $derived(
    !layer ? 0 : layer.mask === null ? totalKeys : layer.mask.size
  );
  const roleText = $derived(
    !layer ? ''
      : store.layers.length === 1 || store.layers[store.layers.length - 1]?.id === layer.id
        ? store.t('roleMain')
        : store.t('roleOverlay')
  );

  function groupState(g: ResolvedKeyGroup): 'none' | 'partial' | 'all' {
    if (!layer || g.indices.length === 0) return 'none';
    if (layer.mask === null) return 'all';
    let hit = 0;
    for (const idx of g.indices) if (layer.mask.has(idx)) hit++;
    return hit === 0 ? 'none' : hit === g.indices.length ? 'all' : 'partial';
  }

  function setBlend(id: string) {
    if (!layer || !store.canEditActive) return;
    const mode = BLEND_MODES.find((b) => b.id === id);
    if (mode) layer.blend = mode.id;
  }

  function setParam(key: string, value: string) {
    if (!layer || !store.canEditActive) return;
    layer.params[key] = value;
  }

  async function commitFwTuning(patch: { brightness?: number; speed?: number; color?: string; mix?: boolean }) {
    if (fwBusy || linked || !fwPreset) return;
    fwBusy = true;
    const options: FirmwarePresetOptions = {};
    if (patch.brightness !== undefined) options.brightness = Math.max(0, Math.min(100, Math.round(patch.brightness)));
    if (patch.speed !== undefined) options.speed = FW_SPEED_LEVELS[Math.max(1, Math.min(4, patch.speed)) - 1];
    if (patch.color !== undefined) options.colors = [patch.color];
    if (patch.mix !== undefined) options.mix = patch.mix;
    const err = await store.switchFirmwarePreset(fwPreset.id, false, options);
    fwBusy = false;
    if (err) {
      fwBriDraft = null;
      fwSpdDraft = null;
      fwColorDraft = null;
      fwMixDraft = null;
    }
  }

  function onFwColorChange(hex: string) {
    if (linked) return;
    fwColorDraft = hex;
    if (fwColorTimer) clearTimeout(fwColorTimer);
    fwColorTimer = setTimeout(() => {
      fwColorTimer = undefined;
      void commitFwTuning({ color: fwColorDraft ?? hex });
    }, 180);
  }

  function enterSelectionEdit() {
    if (!store.canMask()) return;
    saveGroupOpen = false;
    renameGroupId = null;
    foldOpen = true;
    store.setBoardMode('mask');
  }

  function finishSelectionEdit() {
    saveGroupOpen = false;
    renameGroupId = null;
    if (store.boardMode === 'mask') store.setBoardMode('trigger');
  }

  function toggleSaveGroup() {
    if (store.keyGroups.length >= KEY_GROUP_MAX) return;
    saveGroupOpen = !saveGroupOpen;
    renameGroupId = null;
  }

  function addGroupFromSelection() {
    const group = store.saveSelectionAsKeyGroup(newGroupName);
    if (group) {
      newGroupName = '';
      saveGroupOpen = false;
      store.showToast(`${store.t('kgSavedPrefix')}${group.name}${store.t('kgSavedSuffix')}`);
    }
  }

  function startRenameGroup(g: ResolvedKeyGroup) {
    renameGroupId = g.id;
    renameName = g.name;
    saveGroupOpen = false;
  }

  function cancelRenameGroup() {
    renameGroupId = null;
    renameName = '';
  }

  function commitRenameGroup() {
    if (!renameGroupId) return;
    if (!store.renameKeyGroup(renameGroupId, renameName)) return;
    cancelRenameGroup();
  }

  function updateGroupFromSelection(id: string) {
    if (!store.updateKeyGroupFromSelection(id)) return;
    store.showToast(store.t('kgUpdatedToast'));
    cancelRenameGroup();
  }

  function removeGroupChip(g: ResolvedKeyGroup) {
    if (g.builtIn) {
      if (g.zone !== null) store.hideBuiltinZonePreset(g.zone);
      return;
    }
    if (renameGroupId === g.id) cancelRenameGroup();
    store.deleteKeyGroup(g.id);
  }

  function openGroupMenu(e: MouseEvent, g: ResolvedKeyGroup) {
    e.preventDefault();
    e.stopPropagation();
    const items: ContextMenuItem[] = [
      { label: store.t('kgOnlyThis'), disabled: !store.canMask(), action: () => store.setMaskIndices(g.indices) },
    ];
    if (!g.builtIn) {
      items.push({ label: store.t('kgRename'), action: () => startRenameGroup(g) });
      items.push({ label: store.t('kgUpdateFromSelection'), action: () => updateGroupFromSelection(g.id) });
    }
    items.push({
      label: g.builtIn ? store.t('kgHide') : store.t('del'),
      danger: !g.builtIn,
      divider: true,
      action: () => removeGroupChip(g),
    });
    openContextMenu(e.clientX, e.clientY, items);
  }

  const isScreenAmbient = $derived(!!layer && layer.fxId === 'screen-ambient');
  const screenRoi = $derived(store.screen.roi ?? { x: 0, y: 0, w: 1, h: 1 });
  const screenRoiPresets = [
    { key: 'top', labelKey: 'screenRoiPresetTop', roi: { x: 0, y: 0, w: 1, h: 0.5 } },
    { key: 'bottom', labelKey: 'screenRoiPresetBottom', roi: { x: 0, y: 0.5, w: 1, h: 0.5 } },
    { key: 'center', labelKey: 'screenRoiPresetCenter', roi: { x: 0.25, y: 0.25, w: 0.5, h: 0.5 } },
    { key: 'left', labelKey: 'screenRoiPresetLeft', roi: { x: 0, y: 0, w: 0.5, h: 1 } },
    { key: 'right', labelKey: 'screenRoiPresetRight', roi: { x: 0.5, y: 0, w: 0.5, h: 1 } },
  ] as const;

  function chooseScreenMode(mode: ScreenTargetMode) {
    store.setScreenMode(mode);
  }

  function patchRoi(key: keyof ScreenRoi, value: number) {
    store.setScreenRoi({ [key]: value });
  }

  $effect(() => {
    if (selecting) foldOpen = true;
    else {
      saveGroupOpen = false;
      renameGroupId = null;
    }
  });
</script>

<div class="card inspector">
  {#if dev}
    {#if store.lifecycle === 'Idle'}
      <div class="insp-empty">{store.t('idleModeTitle')}</div>
    {:else if isFirmware && !showFirmwareCard}
      <div class="insp-body">
        <div class="insp-head">
          <h3 class="insp-title">{store.t('firmwareMode')}</h3>
        </div>
        <p class="set-note">{store.t('fwInspectorHint')}</p>
      </div>
    {:else}
    {#if linked && primary}
      <div class="insp-follow-note">
        <span class="insp-follow-text">{store.t('inspFollowHint')}</span>
        <button type="button" class="btn-text" onclick={() => store.setDeviceSync(dev.deviceKey, 'independent')}>{store.t('inspEditIndependently')}</button>
      </div>
    {/if}

    {#if showFirmwareCard}
      <div class="insp-body" class:insp-readonly={linked}>
        <div class="insp-head">
          <div>
            <h3 class="insp-title">{fwPreset ? fwPresetLabel(fwPreset, store.lang) : store.t('firmwareMode')}</h3>
            {#if fwPreset}<p class="insp-sub">{store.t('fwBuiltInPrefix')}{fwPreset.id}</p>{/if}
          </div>
        </div>
        {#if !fwPreset}
          <p class="insp-empty">{store.t('firmwareNativeDesc')}</p>
        {:else if fwHasTuning}
          <section class="insp-sec span-full">
            <h4>{store.t('secMotion')}</h4>
            {#if fwBriSupported}
              <div class="insp-row">
                <span class="insp-label">{store.t('fwBrightness')}</span>
                <div class="slider-wrap">
                  <input
                    type="range"
                    class="md-slider"
                    min="0"
                    max="100"
                    step="25"
                    value={fwBriDraft ?? fwParams?.brightness ?? 100}
                    disabled={linked}
                    style={pctFill(fwBriDraft ?? fwParams?.brightness ?? 100, 0, 100)}
                    aria-label={store.t('fwBrightness')}
                    oninput={(e) => { fwBriDraft = Number((e.currentTarget as HTMLInputElement).value); }}
                    onchange={(e) => { const v = Number((e.currentTarget as HTMLInputElement).value); fwBriDraft = v; void commitFwTuning({ brightness: v }); }}
                  />
                  <span class="slider-val">{Math.round(fwBriDraft ?? fwParams?.brightness ?? 100)}%</span>
                </div>
              </div>
            {/if}
            {#if fwSpdSupported}
              <div class="insp-row">
                <span class="insp-label">{store.t('fwSpeed')}</span>
                <div class="slider-wrap">
                  <input
                    type="range"
                    class="md-slider"
                    min="1"
                    max="4"
                    step="1"
                    value={fwSpdDraft ?? 1}
                    disabled={linked}
                    style={pctFill((fwSpdDraft ?? 1) - 1, 0, 3)}
                    aria-label={store.t('fwSpeed')}
                    oninput={(e) => { fwSpdDraft = Number((e.currentTarget as HTMLInputElement).value); }}
                    onchange={(e) => { const v = Number((e.currentTarget as HTMLInputElement).value); fwSpdDraft = v; void commitFwTuning({ speed: v }); }}
                  />
                  <span class="slider-val">{fwSpdDraft ?? 1}/4</span>
                </div>
              </div>
            {/if}
          </section>
          {#if fwColorSupported || fwMixSupported}
            <section class="insp-sec span-full">
              <h4>{store.t('secColor')}</h4>
              {#if fwColorSupported}
                <div class="insp-row">
                  <span class="insp-label">{store.t('fwColor')}</span>
                  <div class="insp-control">
                    <ColorField
                      value={fwColorDraft ?? (fwParams?.colors?.[0] ? rgbHex(fwParams.colors[0]) : '#ffffff')}
                      label={store.t('fwColor')}
                      onchange={onFwColorChange}
                    />
                  </div>
                </div>
              {/if}
              {#if fwMixSupported}
                <div class="insp-row">
                  <span class="insp-label">{store.t('fwMix')}</span>
                  <div class="insp-control">
                    <button
                      type="button"
                      class="md-switch"
                      role="switch"
                      aria-checked={!!(fwMixDraft ?? fwParams?.mix)}
                      aria-label={store.t('fwMix')}
                      disabled={linked}
                      onclick={() => { const next = !(fwMixDraft ?? fwParams?.mix); fwMixDraft = next; void commitFwTuning({ mix: next }); }}
                    ></button>
                  </div>
                </div>
              {/if}
            </section>
          {/if}
        {:else}
          <p class="insp-empty">{store.t('fwNoTunable')}</p>
        {/if}
      </div>
    {:else if layer}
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

        {#if isScreenAmbient}
          <section class="insp-sec span-full">
            <h4>{store.t('secScreenCapture')}</h4>
            {#if !store.capabilities.screenAvailable}
              <p class="set-note">{store.t('screenUnavailable')}</p>
            {/if}
            <div class="insp-row">
              <span class="insp-label">{store.t('screenTargetMode')}</span>
              <div class="insp-control">
                <div class="segmented" data-cols="3">
                  {#each ([['fullscreen', 'screenModeFull'], ['window', 'screenModeWindow'], ['roi', 'screenModeRoi']] as const) as [mode, labelKey]}
                    <button
                      type="button"
                      class="seg-pill"
                      class:is-current={store.screen.mode === mode}
                      disabled={!store.canEditActive || !store.capabilities.screenAvailable}
                      onclick={() => chooseScreenMode(mode)}
                    >{store.t(labelKey)}</button>
                  {/each}
                </div>
              </div>
            </div>
            {#if store.screen.mode === 'roi'}
              {@const roi = screenRoi}
              <div class="roi-preview" aria-hidden="true">
                <div
                  class="roi-preview-box"
                  style={`left:${roi.x * 100}%;top:${roi.y * 100}%;width:${roi.w * 100}%;height:${roi.h * 100}%`}
                ></div>
              </div>
              <div class="roi-presets">
                {#each screenRoiPresets as preset (preset.key)}
                  <button
                    type="button"
                    class="roi-preset"
                    disabled={!store.canEditActive}
                    onclick={() => store.setScreenRoi(preset.roi)}
                  >{store.t(preset.labelKey)}</button>
                {/each}
              </div>
              <div class="roi-grid">
                {#each ([
                  { key: 'x' as const, label: store.t('screenRoiX'), value: roi.x, max: 1 - roi.w, min: 0 },
                  { key: 'y' as const, label: store.t('screenRoiY'), value: roi.y, max: 1 - roi.h, min: 0 },
                  { key: 'w' as const, label: store.t('screenRoiW'), value: roi.w, max: 1 - roi.x, min: 0.05 },
                  { key: 'h' as const, label: store.t('screenRoiH'), value: roi.h, max: 1 - roi.y, min: 0.05 },
                ]) as item}
                  <div class="roi-cell">
                    <div class="roi-cell-head">
                      <span>{item.label}</span>
                      <span class="slider-val">{Math.round(item.value * 100)}%</span>
                    </div>
                    <input
                      type="range"
                      class="md-slider"
                      min={item.min}
                      max={Math.max(item.min, item.max)}
                      step="0.01"
                      value={item.value}
                      disabled={!store.canEditActive}
                      style={pctFill(item.value, 0, 1)}
                      aria-label={item.label}
                      oninput={(e) => patchRoi(item.key, Number((e.currentTarget as HTMLInputElement).value))}
                    />
                  </div>
                {/each}
              </div>
            {/if}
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
              {#each store.resolvedKeyGroups as g (g.id)}
                <button type="button" onclick={() => store.fillKeyGroup(g.id)}>{g.name}</button>
              {/each}
              <button type="button" onclick={() => store.fillZone('all')}>{store.t('allBtn')}</button>
            </div>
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

    {#if !showFirmwareCard && !isNative && !isSimplifiedCaps(caps) && (dev.capabilities.supportsLayers || dev.capabilities.supportsMask)}
      <details class="insp-fold" bind:open={foldOpen}>
        <summary>
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3.5 3.5 8 12 12.5 20.5 8 12 3.5zM3.5 12.5 12 17l8.5-4.5M3.5 16.5 12 21l8.5-4.5"/></svg>
          <span>{store.t('foldBlendMask')}</span>
          <svg class="chevron" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9.5 6 6 6-6"/></svg>
        </summary>
        <div class="insp-fold-body insp-fold-grid">
          {#if dev.capabilities.supportsMask}
            <div class="insp-fold-col" class:insp-readonly={!store.canMask()}>
              {#if !selecting}
                <div class="selection-summary">
                  <span class="insp-fold-title">{store.t('selection')}</span>
                  <span class="selection-summary-right">
                    <span class="selection-count">{selectedCount}/{totalKeys}</span>
                    <button type="button" class="set-btn selection-edit-btn" disabled={!store.canMask()} onclick={enterSelectionEdit}>{store.t('selectionEdit')}</button>
                  </span>
                </div>
              {:else}
                <div class="selection-head">
                  <span class="selection-title">
                    <span>{store.t('selection')}</span>
                    <span class="selection-count">{selectedCount}/{totalKeys}</span>
                  </span>
                  <button type="button" class="set-btn primary selection-done-btn" onclick={finishSelectionEdit}>{store.t('selectionDone')}</button>
                </div>
                <div class="selection-actions">
                  <button type="button" class="btn-text" disabled={!store.canMask()} onclick={() => store.applyMaskOp('all')}>{store.t('maskAll')}</button>
                  <button type="button" class="btn-text" disabled={!store.canMask()} onclick={() => store.applyMaskOp('clear')}>{store.t('maskClear')}</button>
                  <button type="button" class="btn-text" disabled={!store.canMask()} onclick={() => store.applyMaskOp('invert')}>{store.t('maskInvert')}</button>
                  <button
                    type="button"
                    class="btn-text"
                    disabled={!store.canMask() || store.keyGroups.length >= KEY_GROUP_MAX}
                    title={store.keyGroups.length >= KEY_GROUP_MAX ? store.t('kgLimitReached') : undefined}
                    aria-expanded={saveGroupOpen}
                    onclick={toggleSaveGroup}
                  >{store.t('kgAddNew')}</button>
                </div>
                {#if saveGroupOpen}
                  <div class="cz-add">
                    <input
                      type="text"
                      class="preset-input"
                      placeholder={store.t('kgSavePlaceholder')}
                      aria-label={store.t('kgNameAria')}
                      bind:value={newGroupName}
                      onkeydown={(e) => { if (e.key === 'Enter') addGroupFromSelection(); }}
                    />
                    <button type="button" class="btn-text" disabled={store.keyGroups.length >= KEY_GROUP_MAX} title={store.keyGroups.length >= KEY_GROUP_MAX ? store.t('kgLimitReached') : undefined} onclick={addGroupFromSelection}>{store.t('importZoneBtn')}</button>
                  </div>
                {/if}
                {#if renameTarget}
                  <div class="cz-add">
                    <input
                      type="text"
                      class="preset-input"
                      placeholder={store.t('kgNamePlaceholder')}
                      aria-label={store.t('kgNameAria')}
                      bind:value={renameName}
                      onkeydown={(e) => { if (e.key === 'Enter') commitRenameGroup(); else if (e.key === 'Escape') cancelRenameGroup(); }}
                    />
                    <button type="button" class="btn-text" onclick={commitRenameGroup}>{store.t('save')}</button>
                    <button type="button" class="btn-text" onclick={() => updateGroupFromSelection(renameTarget.id)}>{store.t('kgUpdateFromSelection')}</button>
                    <button type="button" class="btn-text" onclick={cancelRenameGroup}>{store.t('cancel')}</button>
                  </div>
                {/if}
                <div class="zone-preset-head">
                  <span class="insp-label">{store.t('kgTitle')}</span>
                  {#if showRestoreZonePresets}
                    <button type="button" class="btn-text zone-restore-btn" onclick={() => store.restoreBuiltinZonePresets()}>{store.t('zoneRestoreDefaults')}</button>
                  {/if}
                </div>
                <div class="zone-chips" role="group" aria-label={store.t('kgTitle')}>
                  {#if keyGroups.length}
                    {#each keyGroups as g (g.id)}
                      {@const state = groupState(g)}
                      <div class="zone-chip" class:is-partial={state === 'partial'} class:is-current={state === 'all'}>
                        <button
                          type="button"
                          class="zone-chip-main"
                          aria-pressed={state === 'all'}
                          title={store.t('kgToggle')}
                          aria-label={`${store.t('kgToggle')} ${g.name}`}
                          onclick={() => store.toggleKeyGroupMask(g.id)}
                          oncontextmenu={(e) => openGroupMenu(e, g)}
                        >{g.name}</button>
                      </div>
                    {/each}
                  {:else}
                    <span class="zone-empty-hint">{store.t('kgEmptyHint')}</span>
                  {/if}
                </div>
              {/if}
            </div>
          {/if}

          <div class="insp-fold-col" class:insp-readonly={!store.canEditActive}>
            <div class="insp-fold-title-row">
              <span class="insp-fold-title">{store.t('blendSection')}</span>
            </div>
            <div class="insp-row">
              <span class="insp-label">{store.t('blendMode')}</span>
              <div class="insp-control">
                <CustomSelect
                  compact
                  value={layer?.blend ?? 'normal'}
                  disabled={!store.canEditActive}
                  ariaLabel={store.t('blendMode')}
                  options={BLEND_MODES.map((b) => ({ value: b.id, label: store.lang === 'en' ? b.en : b.zh }))}
                  onchange={setBlend}
                />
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
        </div>
      </details>
    {/if}
    {/if}
  {:else}
    <div class="insp-empty">{store.t('loading')}</div>
  {/if}
</div>
