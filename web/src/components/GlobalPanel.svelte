<script lang="ts">
  import Icon from '@iconify/svelte';
  import {
    app,
    enableCustomFps,
    setDcBrightnessCap,
    setDcMaxFps,
    setDcPolicy,
    setDcSpeedScale,
    setFpsPreset,
    setGlobalSpeedScale,
    setHwCap,
    setIdleTimeout,
    setPowerEnv,
    setRunMode,
    setTargetFps,
    setUseGlobalInput,
  } from '../lib/store.svelte';
  import { IDLE_PRESETS } from '../lib/meta';
  import SliderRow from './SliderRow.svelte';
  import type { DcPolicy, HwCap, PowerEnv, RunMode } from '../lib/types';

  let open = $state(false);
  let wrap: HTMLDivElement;

  const MODES: [RunMode, string][] = [
    ['ActiveSoftware', '软件'],
    ['FirmwareNative', '固件'],
    ['Idle', '关闭'],
  ];
  const HW: [HwCap, string][] = [
    ['PerKey', '逐键'],
    ['FourZone', '4 分区'],
    ['OneZone', '单区'],
  ];
  const PWR: [PowerEnv, string][] = [
    ['AC', 'AC'],
    ['DC', 'DC'],
    ['None', '无电池'],
  ];
  const DCP: [DcPolicy, string][] = [
    ['Normal', '保持运行'],
    ['PowerSave', '降帧省电'],
    ['Off', '关闭灯效'],
  ];
  const IDLE_LABEL: Record<number, string> = { 0: '不熄灭', 30: '30 秒', 60: '1 分钟', 300: '5 分钟', 900: '15 分钟' };
  const FPS_PRESETS = [15, 30, 60];

  const idleValue = $derived.by(() => {
    const v = app.state?.idleTimeoutSeconds ?? 0;
    return IDLE_PRESETS.includes(v) ? v : 0;
  });
  const statusText = $derived(
    !app.online
      ? '重连中…'
      : `已连接 · ${app.fps} FPS${app.state?.powerEnv === 'DC' ? ' · DC' : ''}`,
  );

  function onDocDown(e: PointerEvent): void {
    if (open && wrap && !wrap.contains(e.target as Node)) open = false;
  }

  function onKey(e: KeyboardEvent): void {
    if (e.key === 'Escape') open = false;
  }
</script>

<svelte:window onpointerdown={onDocDown} onkeydown={onKey} />

<div class="relative" bind:this={wrap}>
  <button
    class="btn-plain scale-animation h-11 w-11 rounded-lg active:scale-90"
    class:current-theme-btn={open}
    aria-label="电源与全局设置"
    title="电源与全局设置"
    onclick={() => (open = !open)}
  >
    <Icon icon="material-symbols:tune" width="20" />
  </button>

  <div
    class="float-panel right-0 top-11 max-h-[min(78dvh,720px)] w-[340px] max-w-[calc(100vw-24px)] overflow-y-auto p-4"
    class:float-panel-closed={!open}
    inert={!open}
    role="dialog"
    aria-label="电源与全局设置"
  >
    {#if app.state}
      <section class="gp-sec">
        <h3>输出模式</h3>
        <div class="seg" role="group" aria-label="输出模式">
          {#each MODES as [m, lbl]}
            <button class:on={app.state.runMode === m} onclick={() => setRunMode(m)}>{lbl}</button>
          {/each}
        </div>
        <div class="gp-row" title={app.sync === 'error' ? '保存失败：' + app.syncError : '状态已同步'}>
          <span>状态</span>
          <span class="status-txt">{statusText}</span>
        </div>
      </section>

      <section class="gp-sec">
        <h3>硬件灯效能力</h3>
        <div class="seg" role="group" aria-label="硬件灯效能力">
          {#each HW as [val, lbl]}
            <button class:on={app.state.hwCap === val} onclick={() => setHwCap(val)}>{lbl}</button>
          {/each}
        </div>
      </section>

      <section class="gp-sec">
        <h3>供电环境</h3>
        <div class="seg" role="group" aria-label="供电环境">
          {#each PWR as [val, lbl]}
            <button class:on={app.state.powerEnv === val} onclick={() => setPowerEnv(val)}>{lbl}</button>
          {/each}
        </div>
      </section>

      <section class="gp-sec">
        <h3>输出</h3>
        <div class="gp-row">
          <span>目标帧率</span>
          <div class="seg">
            {#each FPS_PRESETS as v}
              <button class:on={!app.ui.fpsCustom && app.state.targetFps === v} onclick={() => setFpsPreset(v)}>{v}</button>
            {/each}
            <button class:on={app.ui.fpsCustom} onclick={enableCustomFps}>自定义</button>
          </div>
        </div>
        {#if app.ui.fpsCustom}
          <div class="gp-row justify-end">
            <input
              type="number"
              class="num w-[74px] text-right"
              min="1"
              max="120"
              step="1"
              aria-label="自定义目标帧率"
              value={app.state.targetFps}
              onchange={(e) => setTargetFps(Number((e.currentTarget as HTMLInputElement).value))}
            />
            <span class="text-[12px] text-[var(--text-50)]">FPS</span>
          </div>
        {/if}
        <SliderRow
          label="全局速度倍率"
          value={app.state.globalSpeedScale}
          min={0.25}
          max={2}
          step={0.05}
          format={(v) => v.toFixed(2) + 'x'}
          oninput={setGlobalSpeedScale}
        />
        <div class="gp-row">
          <span>全局按键监听</span>
          <input
            type="checkbox"
            class="switch"
            aria-label="全局按键监听"
            checked={app.state.useGlobalInput}
            onchange={(e) => setUseGlobalInput((e.currentTarget as HTMLInputElement).checked)}
          />
        </div>
        <div class="gp-row">
          <span>无操作自动熄灯</span>
          <select
            class="sel"
            aria-label="无操作自动熄灯"
            value={String(idleValue)}
            onchange={(e) => setIdleTimeout(Number((e.currentTarget as HTMLSelectElement).value))}
          >
            {#each IDLE_PRESETS as s}
              <option value={String(s)}>{IDLE_LABEL[s]}</option>
            {/each}
          </select>
        </div>
      </section>

      {#if app.state.powerEnv !== 'None'}
        <section class="gp-sec">
          <h3>电池省电策略</h3>
          <div class="gp-row">
            <span>电池模式</span>
            <div class="seg">
              {#each DCP as [val, lbl]}
                <button class:on={app.state.dcPolicy === val} onclick={() => setDcPolicy(val)}>{lbl}</button>
              {/each}
            </div>
          </div>
          <SliderRow
            label="电池帧率上限"
            value={app.state.dcMaxFps}
            min={1}
            max={120}
            step={1}
            format={(v) => Math.round(v) + ' FPS'}
            oninput={setDcMaxFps}
          />
          <SliderRow
            label="电池亮度上限"
            value={app.state.dcBrightnessCap}
            min={0}
            max={1}
            step={0.05}
            format={(v) => Math.round(v * 100) + '%'}
            oninput={setDcBrightnessCap}
          />
          <SliderRow
            label="电池速度倍率"
            value={app.state.dcSpeedScale}
            min={0.1}
            max={2}
            step={0.05}
            format={(v) => v.toFixed(2) + 'x'}
            oninput={setDcSpeedScale}
          />
        </section>
      {/if}
    {/if}
  </div>
</div>

<style>
  .gp-sec {
    padding: 11px 0;
    border-bottom: 1px solid var(--line-divider);
  }
  .gp-sec:first-child {
    padding-top: 0;
  }
  .gp-sec:last-child {
    border-bottom: 0;
    padding-bottom: 0;
  }
  .gp-sec h3 {
    margin: 0 0 8px;
    font-size: 13px;
    font-weight: 700;
    color: var(--text-75);
  }
  .gp-row {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 10px;
    padding: 5px 0;
    font-size: 12.5px;
    color: var(--text-75);
  }
  .status-txt {
    color: var(--text-50);
  }
</style>
