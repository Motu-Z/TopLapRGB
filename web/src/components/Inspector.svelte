<script lang="ts">
  import { tick } from 'svelte';
  import { BLEND_MODES, EFFECT_NAME_EN, defaultParams, fmtNum, isPerKeyStyle, PALETTE_FALLBACK, PALETTE_MAX, PALETTE_MIN } from '../lib/meta';
  import { effectDefaultsPalette, parsePalette } from '../lib/effects';
  import { syncColoris } from '../lib/coloris';
  import { store } from '../lib/store.svelte';
  import type { LayerState, ParamDef } from '../lib/types';

  const layer = $derived(store.selectedLayer);
  const fx = $derived(store.effectOf(layer?.fxId));
  const schema = $derived(fx?.schema || []);
  const motionDefs = $derived(schema.filter((p) => p.group === '动态' && store.paramVisible(p, layer)));
  const colorDefs = $derived(schema.filter((p) => p.group === '色彩' && store.paramVisible(p, layer)));
  const otherDefs = $derived(schema.filter((p) => p.group !== '动态' && p.group !== '色彩' && store.paramVisible(p, layer)));
  const showPaintTools = $derived(isPerKeyStyle(layer) && store.supports('PerKey'));
  const styleText = $derived(layer && layer.params.style ? store.tt(layer.params.style) : '');
  const totalKeys = $derived(store.keys.length);
  const scopeText = $derived(
    !layer || layer.mask === null
      ? (store.lang === 'en' ? `All ${totalKeys}` : `全键 ${totalKeys}`)
      : (store.lang === 'en' ? `${layer.mask.size} / ${totalKeys} keys` : `${layer.mask.size} / ${totalKeys} 键`)
  );
  const pctStyle = (val: number, min: number, max: number) => `--p:${max === min ? 0 : ((val - min) / (max - min)) * 100}%`;

  $effect(() => {
    layer?.fxId;
    layer?.params?.style;
    layer?.params?.colorMode;
    layer?.params?.palette;
    store.themePref;
    tick().then(() => syncColoris(store.isDark()));
  });

  function setParam(key: string, value: string) {
    if (!layer) return;
    layer.params[key] = value;
  }

  function pickOption(def: ParamDef, opt: string) {
    if (!layer) return;
    layer.params[def.key] = opt;
    if (def.key === 'style' && layer.fxId === 'static' && opt === '逐键涂色') {
      store.normalizeBoardMode();
      store.setBoardMode('paint');
    }
  }

  function updatePaletteColor(key: string, idx: number, hex: string) {
    if (!layer) return;
    const pal = parsePalette(layer.params[key], effectDefaultsPalette(fx));
    pal[idx] = hex;
    layer.params[key] = pal.join(',');
  }
  function addPaletteColor(key: string, def: ParamDef) {
    if (!layer) return;
    const pal = parsePalette(layer.params[key], effectDefaultsPalette(fx));
    const max = Math.min(PALETTE_MAX, Math.max(PALETTE_MIN, def.max ?? PALETTE_MAX));
    if (pal.length >= max) return;
    pal.push(PALETTE_FALLBACK[pal.length % PALETTE_FALLBACK.length]);
    layer.params[key] = pal.join(',');
  }
  function delPaletteColor(key: string, idx: number, def: ParamDef) {
    if (!layer) return;
    const pal = parsePalette(layer.params[key], effectDefaultsPalette(fx));
    const min = Math.max(PALETTE_MIN, Math.min(PALETTE_MAX, def.min ?? PALETTE_MIN));
    if (pal.length <= min) return;
    pal.splice(idx, 1);
    layer.params[key] = pal.join(',');
  }

  function zoneLabel(name: string): string {
    return store.tt(name);
  }
  function sliderText(def: ParamDef, v: number, step: number): string {
    if (def.key === 'direction') return `${Math.round(v)}°`;
    return fmtNum(v, step);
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
              {store.tt(o)}
            </button>
          {/each}
        </div>
      </div>
    {:else}
      <div class="insp-row stack">
        <span class="insp-label">{label}</span>
        <select class="insp-select" value={val} onchange={(e) => setParam(def.key, (e.currentTarget as HTMLSelectElement).value)}>
          {#each opts as o}
            <option value={o}>{store.tt(o)}</option>
          {/each}
        </select>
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
    <div class="insp-row">
      <span class="insp-label">{label}</span>
      <div class="insp-control">
        <input type="text" class="color-input" data-coloris inputmode="none" autocomplete="off" value={val} aria-label={label} oninput={(e) => setParam(def.key, (e.currentTarget as HTMLInputElement).value)} />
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
            <input type="text" class="color-input" data-coloris inputmode="none" autocomplete="off" value={c} aria-label={`${label} ${i + 1}`} oninput={(e) => updatePaletteColor(def.key, i, (e.currentTarget as HTMLInputElement).value)} />
            {#if pal.length > min}
              <button type="button" class="swatch-remove" aria-label={store.lang === 'en' ? 'Remove color' : '删除颜色'} onclick={() => delPaletteColor(def.key, i, def)}>×</button>
            {/if}
          </span>
        {/each}
        {#if pal.length < max}
          <button type="button" class="icon-btn" style="width:30px;height:30px" title={store.lang === 'en' ? 'Add color' : '添加颜色'} aria-label={store.lang === 'en' ? 'Add color' : '添加颜色'} onclick={() => addPaletteColor(def.key, def)}>
            <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round"><path d="M12 5v14M5 12h14"/></svg>
          </button>
        {/if}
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
        <input type="range" class="md-slider" min={min} max={max} {step} value={numV} style={pctStyle(numV, min, max)} oninput={(e) => setParam(def.key, (e.currentTarget as HTMLInputElement).value)} />
        <span class="slider-val">{sliderText(def, numV, step)}</span>
      </div>
    </div>
  {/if}
{/snippet}

<div class="card inspector">
  {#if layer}
    <div class="insp-head">
      <div>
        <h3 class="insp-title">{fx ? (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name) : layer.fxId}</h3>
        <p class="insp-sub">
          {store.layers.length === 1 || store.layers[store.layers.length - 1]?.id === layer.id ? store.t('roleMain') : store.t('roleOverlay')}
          {styleText ? ` · ${styleText}` : ''}
        </p>
      </div>
      <button type="button" class="btn-text" onclick={() => store.resetLayer(layer)}>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M4 12a8 8 0 1 0 2.6-5.9M4 4.5V9h4.5"/></svg>
        <span>{store.t('reset')}</span>
      </button>
    </div>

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

    {#if otherDefs.length}
      <section class="insp-sec">
        <h4>{store.t('secOther')}</h4>
        {#each otherDefs as def (def.key)}{@render paramRow(def, layer)}{/each}
      </section>
    {/if}

    {#if showPaintTools}
      <section class="insp-sec">
        <h4>{store.t('secPaint')}</h4>
        <div class="insp-row">
          <span class="insp-label">{store.t('brushColor')}</span>
          <div class="insp-control">
            <input type="text" class="color-input" data-coloris inputmode="none" autocomplete="off" bind:value={store.brush} aria-label={store.t('brushColor')} />
          </div>
        </div>
        <div class="insp-row">
          <span class="insp-label">{store.t('eraser')}</span>
          <div class="insp-control">
            <button type="button" class="md-switch" role="switch" aria-checked={store.erase} aria-label={store.t('eraser')} onclick={() => store.erase = !store.erase}></button>
          </div>
        </div>
        <div class="zone-quick-bar">
          {#each store.layout?.zones || [] as z (z.id)}
            <button type="button" onclick={() => store.fillZone(z.id)}>{zoneLabel(z.name)}</button>
          {/each}
          <button type="button" onclick={() => store.fillZone('all')}>{store.lang === 'en' ? 'All' : '全部'}</button>
        </div>
        <div class="insp-row" style="margin-top:6px">
          <span class="insp-label">{(() => { void store.paintVersion; const n = store.paintMap.size; return store.lang === 'en' ? `${n} painted` : `已涂色 ${n} 键`; })()}</span>
          <div class="insp-control">
            <button type="button" class="btn-text danger" onclick={() => store.clearPaint()}>{store.t('clearPaint')}</button>
          </div>
        </div>
      </section>
    {/if}

    <section class="insp-sec">
      <h4>{store.t('secOutput')}</h4>
      <div class="insp-row">
        <span class="insp-label">{store.t('brightness')}</span>
        <div class="slider-wrap">
          <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={store.outputBrightness} style={pctStyle(store.outputBrightness, 0, 100)} />
          <span class="slider-val">{store.outputBrightness}%</span>
        </div>
      </div>
    </section>

    <details class="insp-fold">
      <summary>
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3.5 3.5 8 12 12.5 20.5 8 12 3.5zM3.5 12.5 12 17l8.5-4.5M3.5 16.5 12 21l8.5-4.5"/></svg>
        <span>{store.t('foldBlendMask')}</span>
        <svg class="chevron" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="m6 9.5 6 6 6-6"/></svg>
      </summary>
      <div class="insp-fold-body">
        <div class="insp-row stack">
          <span class="insp-label">{store.t('blendMode')}</span>
          <div class="segmented" data-cols="2">
            {#each BLEND_MODES as b}
              <button type="button" class="seg-pill" class:is-current={layer.blend === b.id} onclick={() => layer.blend = b.id}>
                {store.lang === 'en' ? b.en : b.zh}
              </button>
            {/each}
          </div>
        </div>
        <div class="insp-row" style="margin-top:10px">
          <span class="insp-label">{store.t('opacity')}</span>
          <div class="slider-wrap">
            <input type="range" class="md-slider" min="0" max="100" step="1" bind:value={layer.opacity} style={pctStyle(layer.opacity, 0, 100)} />
            <span class="slider-val">{layer.opacity}%</span>
          </div>
        </div>
        <div class="insp-row">
          <span class="insp-label">{store.t('lumaKey')}</span>
          <div class="insp-control">
            <button type="button" class="md-switch" role="switch" aria-checked={layer.lumaKey} aria-label={store.t('lumaKey')} onclick={() => layer.lumaKey = !layer.lumaKey}></button>
          </div>
        </div>
        <div class="insp-row">
          <span class="insp-label">{store.t('scope')}</span>
          <div class="insp-control"><span class="insp-strong">{scopeText}</span></div>
        </div>
        {#if (store.layout?.zones?.length || 0) > 0}
          <div class="insp-row stack" style="margin-top:8px">
            <span class="insp-label">{store.t('zones')}</span>
            <div class="segmented" data-cols={Math.min(4, store.layout?.zones?.length || 1)}>
              {#each store.layout?.zones || [] as z (z.id)}
                <button type="button" class="seg-pill" class:is-current={store.zoneOn(z.id)} onclick={() => store.toggleZoneMask(z.id)}>{zoneLabel(z.name)}</button>
              {/each}
            </div>
          </div>
        {/if}
        <div class="insp-fold-actions">
          <button type="button" class="btn-text" onclick={() => store.applyMaskOp('all')}>{store.t('maskAll')}</button>
          <button type="button" class="btn-text" onclick={() => store.applyMaskOp('invert')}>{store.t('maskInvert')}</button>
          <button type="button" class="btn-text" disabled={!store.canMask()} onclick={() => store.setBoardMode('mask')}>{store.t('editMask')}</button>
        </div>
      </div>
    </details>
  {:else}
    <div class="insp-empty">{store.t('loading')}</div>
  {/if}
</div>
