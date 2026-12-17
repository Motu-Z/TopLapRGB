<script lang="ts">
  import Icon from '@iconify/svelte';
  import {
    app,
    clearKeyColors,
    commit,
    effectOf,
    invertMask,
    maskSetOf,
    resetLayer,
    selectedLayer,
    setBoardMode,
    setBrightness,
    setBrush,
    setErase,
    setMaskAll,
    setParam,
    supports,
    toggleZoneMask,
    zoneName,
  } from '../lib/store.svelte';
  import { BLEND_LABEL, EFFECT_ICON, effectGradient, fmtNum, paramVisible } from '../lib/meta';
  import type { BlendMode, LayerState, ParamDef } from '../lib/types';
  import ColorPicker from './ColorPicker.svelte';
  import DirectionControl from './DirectionControl.svelte';
  import PaletteParam from './PaletteParam.svelte';
  import SliderRow from './SliderRow.svelte';

  let advOpen = $state(false);

  const layer = $derived(selectedLayer());
  const fx = $derived(layer ? effectOf(layer.effect) : null);
  const layerIndex = $derived(layer && app.state ? app.state.layers.indexOf(layer) : -1);
  const leds = $derived(app.layout?.leds || []);
  const zones = $derived([...new Set(leds.map((l) => l.zone))].sort((a, b) => a - b));
  const paintedCount = $derived(layer ? Object.keys(layer.keyColors || {}).length : 0);
  const canPerKey = $derived(supports('PerKey'));

  const groups = $derived.by(() => {
    if (!fx || !layer) return [];
    const map = new Map<string, ParamDef[]>();
    for (const p of fx.schema || []) {
      if (!paramVisible(p, layer, fx.schema)) continue;
      const name = p.group || '参数';
      let arr = map.get(name);
      if (!arr) {
        arr = [];
        map.set(name, arr);
      }
      arr.push(p);
    }
    const rank = (name: string) => (name === '色彩' ? 0 : name === '动态' ? 1 : 2);
    const names = [...map.keys()].sort((a, b) => rank(a) - rank(b));
    return names.map((name) => ({ name, items: map.get(name) || [] }));
  });

  function pval(p: ParamDef): string {
    return layer?.params?.[p.key] ?? p.default;
  }
  function numVal(p: ParamDef): number {
    const n = Number(pval(p));
    if (Number.isFinite(n)) return n;
    const d = Number(p.default);
    return Number.isFinite(d) ? d : 0;
  }
  function boolVal(p: ParamDef): boolean {
    const v = String(pval(p)).toLowerCase();
    return v === 'true' || v === '1';
  }
  function zoneOn(L: LayerState, z: number): boolean {
    const s = maskSetOf(L, leds);
    return leds.filter((l) => l.zone === z).every((l) => s.has(l.index));
  }
  function toggleMaskBoard(): void {
    setBoardMode(app.ui.boardMode === 'mask' ? 'trigger' : 'mask');
  }
</script>

<section class="card-base inspector" aria-label="灯效调节">
  {#if layer && fx}
    <div class="flex items-center justify-between gap-3 pb-4">
      <div class="flex min-w-0 items-center gap-3">
        <span class="insp-tile" style="background-image: {effectGradient(fx)}">
          <Icon icon={EFFECT_ICON[fx.id] || 'material-symbols:auto-awesome'} width="20" />
        </span>
        <div class="min-w-0">
          <div class="truncate text-[15px] font-bold leading-tight">{fx.name || layer.effect}</div>
          <div class="mt-1 flex items-center gap-2">
            <span class="role-badge" class:main={layerIndex === 0}>
              {layerIndex === 0 ? '主灯效' : '叠加层'}
            </span>
            {#if layerIndex > 0}
              <span class="text-[11.5px] text-[var(--text-50)]">图层 {layerIndex + 1}</span>
            {/if}
          </div>
        </div>
      </div>
      <button
        class="btn-regular h-8 flex-none rounded-lg px-2.5 text-[12.5px]"
        title="重置当前灯效参数与逐键涂色"
        onclick={() => resetLayer(layer)}
      >
        <Icon icon="material-symbols:restart-alt" width="16" />
        重置
      </button>
    </div>

    {#if app.state?.runMode === 'FirmwareNative'}
      <div class="notice">
        {#if app.firmware?.supported}
          {app.firmware.activePreset ? `当前固件预设：${app.firmware.activePreset}` : '已连接真机固件'}
        {:else}
          未检测到可用固件，当前以软件渲染输出
        {/if}
      </div>
    {:else if app.state?.runMode === 'Idle'}
      <div class="notice">当前输出模式为关闭，灯效暂不下发</div>
    {/if}

    {#each groups as grp (grp.name)}
      <section class="insp-sec">
        <h3 class="insp-h">{grp.name}</h3>
        <div class="flex flex-col gap-1.5">
          {#each grp.items as p (p.key)}
            {#if p.kind === 'slider' && p.key === 'direction'}
              <DirectionControl value={numVal(p)} label={p.label} oninput={(v) => setParam(layer, p, v)} />
            {:else if p.kind === 'slider'}
              <SliderRow
                label={p.label}
                value={numVal(p)}
                min={p.min ?? 0}
                max={p.max ?? 1}
                step={p.step ?? 0.01}
                format={(v) => fmtNum(v, p.step ?? 0.01)}
                oninput={(v) => setParam(layer, p, v)}
              />
            {:else if p.kind === 'color'}
              <div class="param-row">
                <span class="param-label">{p.label}</span>
                <ColorPicker value={pval(p)} label={p.label} onchange={(hex) => setParam(layer, p, hex)} />
              </div>
            {:else if p.kind === 'bool'}
              <div class="param-row">
                <span class="param-label">{p.label}</span>
                <input
                  type="checkbox"
                  class="switch"
                  aria-label={p.label}
                  checked={boolVal(p)}
                  onchange={(e) => setParam(layer, p, (e.currentTarget as HTMLInputElement).checked)}
                />
              </div>
            {:else if p.kind === 'enum'}
              <div class="py-1">
                <div class="mb-1.5 text-[12.5px] text-[var(--text-75)]">{p.label}</div>
                <div class="seg wrap">
                  {#each p.options || [] as opt}
                    <button class:on={pval(p) === opt} onclick={() => setParam(layer, p, opt)}>{opt}</button>
                  {/each}
                </div>
              </div>
            {:else if p.kind === 'palette'}
              <PaletteParam {layer} {p} />
            {/if}
          {/each}
        </div>
      </section>
    {/each}

    {#if layer.effect === 'static' && canPerKey}
      <section class="insp-sec">
        <h3 class="insp-h">逐键涂色</h3>
        <div class="flex flex-col gap-1.5">
          <div class="param-row">
            <span class="param-label">画笔颜色</span>
            <ColorPicker value={app.ui.brush} label="画笔颜色" onchange={setBrush} />
          </div>
          <div class="param-row">
            <span class="param-label">橡皮擦</span>
            <input
              type="checkbox"
              class="switch"
              aria-label="橡皮擦"
              checked={app.ui.erase}
              onchange={(e) => setErase((e.currentTarget as HTMLInputElement).checked)}
            />
          </div>
          {#if paintedCount > 0}
            <div class="flex items-center justify-between gap-2 pt-1.5">
              <span class="text-[12px] text-[var(--text-50)]">已涂色 {paintedCount} 键</span>
              <button
                class="btn-regular h-7 rounded-lg px-2.5 text-[12px]"
                title="清除当前灯效的全部逐键涂色"
                onclick={() => clearKeyColors(layer)}
              >
                <Icon icon="material-symbols:delete-sweep-outline" width="16" />
                清除涂色
              </button>
            </div>
          {:else if app.ui.boardMode !== 'paint'}
            <button
              class="btn-regular mt-0.5 h-8 rounded-lg px-3 text-[12.5px]"
              onclick={() => setBoardMode('paint')}
            >
              <Icon icon="material-symbols:brush-outline" width="16" />
              切换到画布涂色
            </button>
          {/if}
        </div>
      </section>
    {/if}
  {:else}
    <p class="py-6 text-center text-[13px] text-[var(--text-50)]">在左侧选择一个灯效以调节参数</p>
  {/if}

  {#if app.state}
    <section class="insp-sec">
      <h3 class="insp-h">输出</h3>
      <SliderRow
        label="亮度"
        value={app.state.brightness}
        min={0}
        max={1}
        step={0.01}
        format={(v) => Math.round(v * 100) + '%'}
        oninput={setBrightness}
      />
    </section>
  {/if}

  {#if layer}
    <details class="adv-fold" bind:open={advOpen}>
      <summary class="adv-summary">
        <span class="flex items-center gap-2">
          <Icon icon="material-symbols:layers-outline" width="17" />
          混合与选区
        </span>
        <span class="adv-caret" class:open={advOpen}><Icon icon="material-symbols:expand-more" width="18" /></span>
      </summary>
      <div class="flex flex-col gap-2 pb-1 pt-2">
        <div class="param-row">
          <span class="param-label">混合模式</span>
          <select
            class="sel"
            aria-label="混合模式"
            value={layer.blend}
            onchange={(e) => {
              layer.blend = (e.currentTarget as HTMLSelectElement).value as BlendMode;
              commit();
            }}
          >
            {#each Object.entries(BLEND_LABEL) as [v, lbl]}
              <option value={v}>{lbl}</option>
            {/each}
          </select>
        </div>
        <SliderRow
          label="不透明度"
          value={layer.opacity}
          min={0}
          max={1}
          step={0.01}
          format={(v) => Math.round(v * 100) + '%'}
          oninput={(v) => {
            layer.opacity = v;
            commit();
          }}
        />
        <div class="param-row">
          <span class="param-label">亮度抠像</span>
          <input
            type="checkbox"
            class="switch"
            aria-label="亮度抠像"
            checked={layer.lumaKey}
            onchange={(e) => {
              layer.lumaKey = (e.currentTarget as HTMLInputElement).checked;
              commit();
            }}
          />
        </div>
        <div class="mt-1 flex items-center justify-between gap-2 rounded-lg bg-[var(--btn-regular-bg)] px-3 py-2">
          <span class="text-[12px] text-[var(--text-50)]">作用范围</span>
          <span class="text-[12.5px] font-semibold">
            {layer.mask ? `${layer.mask.length} / ${leds.length} 键` : `全键 (${leds.length})`}
          </span>
        </div>
        {#if zones.length > 1}
          <div class="flex flex-wrap gap-1.5">
            {#each zones as z}
              {@const on = zoneOn(layer, z)}
              <button
                class="mask-chip"
                class:on
                aria-pressed={on}
                onclick={() => toggleZoneMask(layer, z)}
              >
                {zoneName(z)}
              </button>
            {/each}
          </div>
        {/if}
        <div class="flex flex-wrap gap-2 pt-1">
          <button class="btn-regular h-8 rounded-lg px-3 text-[12.5px]" onclick={() => setMaskAll(layer)}>全部</button>
          <button class="btn-regular h-8 rounded-lg px-3 text-[12.5px]" onclick={() => invertMask(layer)}>反选</button>
          {#if canPerKey}
            <button
              class="btn-regular h-8 rounded-lg px-3 text-[12.5px]"
              class:btn-on={app.ui.boardMode === 'mask'}
              onclick={toggleMaskBoard}
            >
              <Icon icon="material-symbols:highlight-alt-outline" width="15" />
              {app.ui.boardMode === 'mask' ? '退出画布编辑' : '画布编辑遮罩'}
            </button>
          {/if}
        </div>
      </div>
    </details>
  {/if}
</section>

<style>
  .inspector {
    padding: 18px 18px 8px;
    overflow: visible;
  }
  @media (min-width: 1280px) {
    .inspector {
      max-height: calc(100dvh - 104px);
      overflow-y: auto;
      overflow-x: hidden;
      overscroll-behavior: contain;
    }
  }
  .insp-tile {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 40px;
    height: 40px;
    flex: none;
    border-radius: 0.8rem;
    color: #fff;
    box-shadow: inset 0 0 0 1px rgba(255, 255, 255, 0.18), 0 4px 10px -4px rgba(0, 0, 0, 0.35);
  }
  .role-badge {
    display: inline-flex;
    align-items: center;
    height: 20px;
    padding: 0 8px;
    border-radius: 999px;
    background: var(--btn-regular-bg);
    color: var(--text-50);
    font-size: 11.5px;
    font-weight: 600;
  }
  .role-badge.main {
    background: color-mix(in oklch, var(--primary) 16%, transparent);
    color: var(--primary);
  }
  .notice {
    margin-bottom: 4px;
    padding: 9px 12px;
    border-radius: 0.75rem;
    background: color-mix(in oklch, var(--warn) 12%, transparent);
    border: 1px solid color-mix(in oklch, var(--warn) 28%, transparent);
    color: color-mix(in oklch, var(--warn) 78%, var(--text-90));
    font-size: 12px;
    line-height: 1.45;
  }
  .insp-sec {
    padding: 13px 0;
    border-top: 1px solid var(--line-divider);
  }
  .insp-h {
    margin: 0 0 8px;
    font-size: 12px;
    font-weight: 600;
    letter-spacing: 0.02em;
    color: var(--text-50);
  }
  .param-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
    min-height: 34px;
    padding: 2px 0;
  }
  .param-label {
    font-size: 12.5px;
    color: var(--text-75);
  }
  .mask-chip {
    height: 28px;
    padding: 0 11px;
    border: 0;
    border-radius: 999px;
    background: var(--btn-regular-bg);
    color: var(--text-50);
    font-size: 12px;
    font-weight: 500;
    transition: background-color 0.15s, color 0.15s;
  }
  .mask-chip:hover {
    background: var(--btn-regular-bg-hover);
    color: var(--text-90);
  }
  .mask-chip.on {
    background: color-mix(in oklch, var(--primary) 18%, transparent);
    color: var(--primary);
    font-weight: 600;
  }
  .adv-fold {
    margin: 2px 0 14px;
    border-top: 1px solid var(--line-divider);
    padding-top: 4px;
  }
  .adv-summary {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 8px;
    padding: 9px 0 6px;
    list-style: none;
    cursor: pointer;
    font-size: 13px;
    font-weight: 600;
    color: var(--text-75);
    user-select: none;
  }
  .adv-summary::-webkit-details-marker {
    display: none;
  }
  .adv-summary:hover {
    color: var(--primary);
  }
  .adv-caret {
    display: inline-flex;
    transition: transform 0.18s;
  }
  .adv-caret.open {
    transform: rotate(180deg);
  }
</style>
