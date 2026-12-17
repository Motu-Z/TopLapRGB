<script lang="ts">
  import Icon from '@iconify/svelte';
  import AmbientGlow from './AmbientGlow.svelte';
  import {
    BUILTIN_PRESETS,
    app,
    applyBuiltinPreset,
    applyCustomPreset,
    cancelSaveForm,
    deleteCustomPreset,
    effectOf,
    openSaveForm,
    saveCustomPreset,
    setRunMode,
    setSkipHome,
    setView,
  } from '../lib/store.svelte';
  import { EFFECT_GROUP, EFFECT_ICON, GROUPS, effectGradient } from '../lib/meta';
  import type { BuiltinPreset, CustomPreset } from '../lib/store.svelte';

  const layoutName = $derived(app.layout?.name || app.layout?.id || '未知布局');
  const layoutId = $derived(app.layout?.id || '');
  const fw = $derived(app.firmware);
  const deviceKind = $derived(fw?.supported ? '真机' : '虚拟画布');
  const fwText = $derived(fw?.supported ? fw.activePreset || '已就绪' : '未接入');
  const powerText = $derived.by(() => {
    const p = app.state?.powerEnv;
    return p === 'DC' ? 'DC 电池' : p === 'None' ? '无电池' : 'AC 交流电';
  });

  function builtinIcon(p: BuiltinPreset): string {
    return EFFECT_ICON[p.effect] || 'material-symbols:auto-awesome';
  }
  function builtinGrad(p: BuiltinPreset): string {
    return effectGradient(effectOf(p.effect));
  }
  function groupName(effect: string): string {
    const id = EFFECT_GROUP[effect] || 'other';
    return GROUPS.find((g) => g.id === id)?.name || '灯效';
  }
  function builtinDesc(p: BuiltinPreset): string {
    const names = p.seeds.map((s) => effectOf(s.effect)?.name || s.effect);
    return names.join(' + ');
  }
  function customIcon(p: CustomPreset): string {
    return EFFECT_ICON[p.layers[0]?.effect || ''] || 'material-symbols:auto-awesome';
  }
  function customGrad(p: CustomPreset): string {
    return effectGradient(effectOf(p.layers[0]?.effect));
  }
  function customSummary(p: CustomPreset): string {
    const n = p.layers.length;
    const names = p.layers.slice(0, 2).map((l) => effectOf(l.effect)?.name || l.effect);
    return names.join(' + ') + (n > 2 ? ` 等 ${n} 层` : n > 1 ? ' · 2 层' : '');
  }
</script>

<div class="home hero">
  <div class="home-banner" aria-hidden="true">
    <AmbientGlow />
    <div class="banner-fade"></div>
  </div>

  <div class="home-skip-row">
    <label class="skip-switch" title="下次打开时直接进入控制台">
      <span>启动时跳过首页</span>
      <input
        type="checkbox"
        class="switch"
        checked={app.skipHome}
        onchange={(e) => setSkipHome((e.currentTarget as HTMLInputElement).checked)}
      />
    </label>
  </div>

  <div class="home-inner">
    <div class="home-grid grid items-start gap-4 lg:grid-cols-[17.5rem_minmax(0,1fr)]">
      <aside aria-label="设备信息">
        <div class="card-base p-3">
          <div class="device-cover" aria-hidden="true">
            <div class="device-art">
              <Icon icon="material-symbols:keyboard-outline-rounded" width="56" />
            </div>
            <div class="device-veil">
              <Icon icon="material-symbols:keyboard-outline-rounded" width="44" />
            </div>
          </div>
          <div class="px-2 pb-1 pt-3">
            <div class="mb-1 text-center text-xl font-bold text-neutral-900 transition dark:text-neutral-50">{layoutName}</div>
            <div class="mx-auto mb-2 h-1 w-5 rounded-full bg-[var(--primary)] transition"></div>
            <div class="text-center text-sm text-neutral-400">{layoutId}</div>
            <div class="mb-2.5 text-center text-sm text-neutral-400">{deviceKind} · {fwText} · {powerText}</div>
            <div class="mb-1 flex justify-center gap-2">
              <button
                class="btn-regular h-10 gap-2 rounded-lg px-3 text-[14px] font-bold active:scale-95"
                onclick={() => setView('console')}
              >
                <Icon icon="material-symbols:tune" width="22" />
                进入控制台
              </button>
              <button
                class="btn-regular h-10 w-10 rounded-lg active:scale-90"
                title="切回固件原生"
                aria-label="切回固件原生"
                onclick={() => setRunMode('FirmwareNative')}
              >
                <Icon icon="material-symbols:memory" width="22" />
              </button>
              <button
                class="btn-regular h-10 w-10 rounded-lg active:scale-90"
                title="关闭灯效"
                aria-label="关闭灯效"
                onclick={() => setRunMode('Idle')}
              >
                <Icon icon="material-symbols:power-settings-new-rounded" width="22" />
              </button>
            </div>
          </div>
        </div>
      </aside>

      <section class="min-w-0" aria-label="场景预设">
        <div class="mb-3 flex items-center justify-between gap-3">
          <h2 class="sec-title ml-3">场景预设</h2>
          <button
            class="btn-regular h-9 rounded-lg px-3 text-[13px]"
            title="将当前图层配置保存为预设"
            onclick={openSaveForm}
          >
            <Icon icon="material-symbols:bookmark-add-outline" width="17" />
            保存当前配置
          </button>
        </div>

        {#if app.saveForm}
          <form
            class="save-form card-base mb-4 flex items-center gap-2 p-3"
            onsubmit={(e) => {
              e.preventDefault();
              saveCustomPreset(app.saveName);
            }}
          >
            <input
              class="txt min-w-0 flex-1"
              type="text"
              maxlength="24"
              aria-label="预设名称"
              placeholder="预设名称"
              bind:value={app.saveName}
            />
            <button class="btn-regular h-9 rounded-lg px-4 text-[13px] font-bold" type="submit">保存</button>
            <button class="btn-regular h-9 rounded-lg px-3 text-[13px]" type="button" onclick={cancelSaveForm}>取消</button>
          </form>
        {/if}

        <div class="flex flex-col gap-4">
          {#each BUILTIN_PRESETS as p (p.id)}
            {@const fx = effectOf(p.effect)}
            {@const grad = builtinGrad(p)}
            <article class="card-base post-card preset-card">
              <div class="post-body">
                <button class="post-title" title={`应用「${p.name}」`} onclick={() => applyBuiltinPreset(p)}>{p.name}</button>
                <div class="post-meta">
                  <div class="flex items-center">
                    <div class="meta-icon"><Icon icon={builtinIcon(p)} width="20" /></div>
                    <span class="text-sm font-medium text-50">{fx?.name || p.effect}</span>
                  </div>
                  <div class="flex items-center">
                    <div class="meta-icon"><Icon icon="material-symbols:layers-outline" width="20" /></div>
                    <span class="text-sm font-medium text-50">{p.seeds.length} 层灯效</span>
                  </div>
                  <div class="flex items-center">
                    <div class="meta-icon"><Icon icon="material-symbols:category-outline-rounded" width="20" /></div>
                    <span class="text-sm font-medium text-50">{groupName(p.effect)}</span>
                  </div>
                </div>
                <div class="text-75 mb-3.5 pr-4 text-[14px]">{builtinDesc(p)}</div>
                <div class="flex gap-4 text-sm text-30">
                  <div>内置预设</div>
                  <div>|</div>
                  <div>一键应用</div>
                </div>
              </div>
              <button
                class="enter-btn"
                title={`应用「${p.name}」`}
                aria-label={`应用${p.name}`}
                onclick={() => applyBuiltinPreset(p)}
              >
                <Icon icon="material-symbols:chevron-right-rounded" width="34" />
              </button>
              <span class="post-grad" style="background-image: {grad}"></span>
            </article>
          {/each}

          {#each app.customPresets as p (p.id)}
            {@const grad = customGrad(p)}
            <article class="card-base post-card preset-card">
              <div class="post-body">
                <button class="post-title" title={`应用「${p.name}」`} onclick={() => applyCustomPreset(p)}>{p.name}</button>
                <div class="post-meta">
                  <div class="flex items-center">
                    <div class="meta-icon"><Icon icon={customIcon(p)} width="20" /></div>
                    <span class="text-sm font-medium text-50">{customSummary(p)}</span>
                  </div>
                  <div class="flex items-center">
                    <div class="meta-icon"><Icon icon="material-symbols:layers-outline" width="20" /></div>
                    <span class="text-sm font-medium text-50">{p.layers.length} 层灯效</span>
                  </div>
                  <div class="flex items-center">
                    <div class="meta-icon"><Icon icon="material-symbols:bookmark-outline" width="20" /></div>
                    <span class="text-sm font-medium text-50">自定义</span>
                  </div>
                </div>
                <div class="text-75 mb-3.5 pr-4 text-[14px]">保存时的 {p.layers.length} 层灯效与逐键涂色配置。</div>
                <div class="flex items-center gap-4 text-sm text-30">
                  <div>自定义预设</div>
                  <div>|</div>
                  <div>点击应用</div>
                  <button
                    class="preset-del btn-plain ml-auto"
                    title={`删除预设「${p.name}」`}
                    aria-label={`删除预设${p.name}`}
                    onclick={() => deleteCustomPreset(p.id)}
                  >
                    <Icon icon="material-symbols:delete-outline" width="17" />
                    删除
                  </button>
                </div>
              </div>
              <button
                class="enter-btn"
                title={`应用「${p.name}」`}
                aria-label={`应用${p.name}`}
                onclick={() => applyCustomPreset(p)}
              >
                <Icon icon="material-symbols:chevron-right-rounded" width="34" />
              </button>
              <span class="post-grad" style="background-image: {grad}"></span>
            </article>
          {/each}
        </div>
      </section>
    </div>
  </div>
</div>

<style>
  .home {
    position: relative;
  }
  .home-banner {
    position: absolute;
    top: -4.5rem;
    left: 50%;
    z-index: 0;
    width: 100vw;
    height: calc(4.5rem + clamp(190px, 30vh, 340px));
    overflow: hidden;
    transform: translateX(-50%);
    pointer-events: none;
  }
  .home-banner::before {
    content: "";
    position: absolute;
    inset: 0;
    z-index: 1;
    background:
      radial-gradient(58% 115% at 12% -15%, color-mix(in oklch, var(--primary) 46%, transparent), transparent 70%),
      radial-gradient(46% 105% at 86% 0%, oklch(0.68 0.15 calc(var(--hue) + 70) / 0.32), transparent 72%),
      radial-gradient(40% 90% at 52% 110%, oklch(0.62 0.14 calc(var(--hue) - 45) / 0.22), transparent 70%),
      linear-gradient(180deg, color-mix(in oklch, var(--primary) 20%, var(--page-bg)) 0%, color-mix(in oklch, var(--primary) 7%, var(--page-bg)) 55%, var(--page-bg) 100%);
  }
  .home-banner :global(.ambient-glow) {
    z-index: 2;
    opacity: 0.2;
    mix-blend-mode: screen;
  }
  :global(:root.dark) .home-banner::before {
    background:
      radial-gradient(55% 110% at 18% -20%, color-mix(in oklch, var(--primary) 30%, transparent), transparent 70%),
      radial-gradient(45% 100% at 82% -10%, oklch(0.62 0.13 calc(var(--hue) + 60) / 0.2), transparent 72%),
      linear-gradient(180deg, color-mix(in oklch, var(--primary) 12%, var(--page-bg)) 0%, color-mix(in oklch, var(--primary) 5%, var(--page-bg)) 60%, var(--page-bg) 100%);
  }
  :global(:root.dark) .home-banner :global(.ambient-glow) {
    opacity: 0.14;
  }
  .banner-fade {
    position: absolute;
    inset: 0;
    z-index: 3;
    background: linear-gradient(to bottom, transparent 30%, color-mix(in oklch, var(--page-bg) 55%, transparent) 76%, var(--page-bg) 100%);
  }
  .home-skip-row {
    position: absolute;
    top: 14px;
    right: 4px;
    z-index: 5;
    display: flex;
    justify-content: flex-end;
    pointer-events: none;
  }
  .skip-switch {
    display: inline-flex;
    align-items: center;
    gap: 10px;
    padding: 6px 12px 6px 14px;
    border-radius: 999px;
    background: color-mix(in oklch, var(--card-bg) 62%, transparent);
    box-shadow: inset 0 0 0 1px var(--line-color);
    backdrop-filter: blur(10px);
    color: var(--text-75);
    font-size: 13px;
    font-weight: 500;
    white-space: nowrap;
    cursor: pointer;
    user-select: none;
    pointer-events: auto;
  }
  .home-inner {
    position: relative;
    z-index: 1;
    padding-top: clamp(104px, 17vh, 168px);
  }
  .home-grid {
    padding: 0 8px;
  }
  @media (min-width: 768px) {
    .home-grid {
      padding: 0;
    }
  }
  .device-cover {
    position: relative;
    height: 150px;
    overflow: hidden;
    border-radius: 0.75rem;
  }
  .device-art {
    position: absolute;
    inset: 0;
    display: flex;
    align-items: center;
    justify-content: center;
    color: color-mix(in oklch, var(--primary) 70%, #fff);
    background:
      radial-gradient(120% 140% at 10% 0%, color-mix(in oklch, var(--primary) 55%, var(--card-bg)), transparent 70%),
      linear-gradient(135deg, color-mix(in oklch, var(--primary) 30%, var(--card-bg)), color-mix(in oklch, var(--primary) 12%, var(--card-bg)));
  }
  .device-art::after {
    content: "";
    position: absolute;
    inset: 0;
    background-image:
      linear-gradient(to right, rgba(255, 255, 255, 0.07) 1px, transparent 1px),
      linear-gradient(to bottom, rgba(255, 255, 255, 0.07) 1px, transparent 1px);
    background-size: 22px 22px;
  }
  .device-veil {
    position: absolute;
    inset: 0;
    z-index: 2;
    display: flex;
    align-items: center;
    justify-content: center;
    background: rgba(0, 0, 0, 0);
    color: #fff;
    opacity: 0;
    transform: scale(0.9);
    transition: opacity 0.2s, transform 0.2s, background-color 0.2s;
  }
  .device-cover:hover .device-veil {
    background: rgba(0, 0, 0, 0.3);
    opacity: 1;
    transform: scale(1);
  }
  .post-card {
    position: relative;
  }
  .post-body {
    padding: 1.5rem 1.5rem 1.5rem 1.5rem;
  }
  @media (min-width: 768px) {
    .post-card::before {
      content: "";
      position: absolute;
      left: 18px;
      top: 35px;
      width: 4px;
      height: 20px;
      border-radius: 6px;
      background: var(--primary);
    }
    .post-body {
      padding: 1.75rem 0.5rem 1.5rem 2.25rem;
      width: calc(100% - 3.25rem - 12px);
    }
  }
  .post-title {
    display: block;
    width: 100%;
    margin: 0 0 0.75rem;
    padding: 0;
    border: 0;
    background: none;
    text-align: left;
    color: var(--text-90);
    font-size: clamp(1.35rem, 2.4vw, 1.8rem);
    font-weight: 700;
    line-height: 1.3;
    transition: color 0.2s;
  }
  .post-title:hover {
    color: var(--primary);
  }
  .post-meta {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 0.5rem 1rem;
    margin-bottom: 0.9rem;
    color: rgb(115 115 115);
  }
  .enter-btn {
    position: absolute;
    right: 0.75rem;
    top: 0.75rem;
    bottom: 0.75rem;
    display: none;
    align-items: center;
    justify-content: center;
    width: 3.25rem;
    border: 0;
    border-radius: 0.75rem;
    background: var(--enter-btn-bg);
    color: var(--primary);
    transition: background-color 0.18s, transform 0.12s;
  }
  .enter-btn:hover {
    background: var(--enter-btn-bg-hover);
  }
  .enter-btn:active {
    background: var(--enter-btn-bg-active);
    transform: scale(0.95);
  }
  @media (min-width: 768px) {
    .enter-btn {
      display: flex;
    }
  }
  .post-grad {
    position: absolute;
    left: 0;
    right: 0;
    bottom: 0;
    height: 3px;
    opacity: 0.75;
    background-size: cover;
  }
  .preset-del {
    height: 28px;
    gap: 4px;
    padding: 0 8px;
    border-radius: 0.5rem;
    color: var(--text-30);
    font-size: 12.5px;
  }
  .preset-del:hover {
    background: color-mix(in oklch, var(--danger) 14%, transparent);
    color: var(--danger);
  }
</style>
