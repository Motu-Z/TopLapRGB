<script lang="ts">
  import Icon from '@iconify/svelte';
  import {
    app,
    canMask,
    canPaint,
    invertMask,
    selectedLayer,
    setBoardMode,
    setBrush,
    setErase,
    setMaskAll,
    triggerDemo,
  } from '../lib/store.svelte';
  import ColorPicker from './ColorPicker.svelte';
  import EffectGallery from './EffectGallery.svelte';
  import Inspector from './Inspector.svelte';
  import KeyboardBoard from './KeyboardBoard.svelte';
  import LayerStack from './LayerStack.svelte';

  const layer = $derived(selectedLayer());
</script>

<div class="console" class:embed={app.embed}>
  <div class="grid items-start gap-4 xl:grid-cols-[minmax(0,1fr)_360px]">
    <div class="flex min-w-0 flex-col gap-4">
      <section class="card-base p-4 sm:p-5" aria-label="键位预览">
        <div class="mb-3 flex flex-wrap items-center justify-between gap-x-3 gap-y-2.5">
          <div class="flex min-w-0 items-center gap-3">
            <h2 class="sec-title ml-3">键位预览</h2>
            <span class="truncate text-[13px] text-[var(--text-50)]">{app.layout?.name || ''}</span>
          </div>

          <div class="flex flex-wrap items-center gap-2">
            {#if app.ui.boardMode === 'paint'}
              <div class="flex items-center gap-1 rounded-full bg-[var(--btn-regular-bg)] p-1">
                <ColorPicker value={app.ui.brush} onchange={setBrush} label="画笔颜色" small />
                <button
                  class="tool-icon-btn"
                  class:on={app.ui.erase}
                  title="橡皮擦（右键或按住 Alt 同样擦除）"
                  aria-label="橡皮擦"
                  aria-pressed={app.ui.erase}
                  onclick={() => setErase(!app.ui.erase)}
                >
                  <Icon icon="material-symbols:ink-eraser-outline" width="16" />
                </button>
              </div>
            {:else if app.ui.boardMode === 'mask' && layer}
              <div class="flex items-center gap-1.5">
                <button class="btn-regular h-8 rounded-lg px-3 text-[12.5px]" onclick={() => setMaskAll(layer)}>全部</button>
                <button class="btn-regular h-8 rounded-lg px-3 text-[12.5px]" onclick={() => invertMask(layer)}>反选</button>
              </div>
            {/if}

            <div class="seg" role="group" aria-label="画布模式">
              <button
                class:on={app.ui.boardMode === 'trigger'}
                title="点击或拖过按键触发按下与抬起"
                onclick={() => setBoardMode('trigger')}
              >
                触发测试
              </button>
              <button
                class:on={app.ui.boardMode === 'paint'}
                disabled={!canPaint()}
                title={canPaint() ? '点击或拖过按键涂色' : '仅「静态」灯效且逐键灯效能力可用'}
                onclick={() => setBoardMode('paint')}
              >
                逐键涂色
              </button>
              <button
                class:on={app.ui.boardMode === 'mask'}
                disabled={!canMask()}
                title={canMask() ? '点击或拖过按键选择作用范围' : '需要逐键灯效能力并选中灯效'}
                onclick={() => setBoardMode('mask')}
              >
                选区遮罩
              </button>
            </div>

            <button
              class="btn-regular h-8 rounded-lg px-3 text-[12.5px]"
              title="随机模拟一次按键按下与抬起"
              onclick={triggerDemo}
            >
              <Icon icon="material-symbols:touch-app" width="16" />
              模拟按键
            </button>
          </div>
        </div>

        <KeyboardBoard />
      </section>

      <EffectGallery />
      <LayerStack />
    </div>

    <aside class="min-w-0 xl:sticky xl:top-[88px]">
      <Inspector />
    </aside>
  </div>
</div>

<style>
  .console {
    padding-top: 4px;
  }
  .console.embed {
    padding-top: 0;
  }
  .tool-icon-btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 28px;
    height: 28px;
    border: 0;
    border-radius: 999px;
    background: transparent;
    color: var(--text-50);
    transition: background-color 0.15s, color 0.15s;
  }
  .tool-icon-btn:hover {
    background: var(--btn-regular-bg-hover);
    color: var(--text-90);
  }
  .tool-icon-btn.on {
    background: var(--primary);
    color: var(--on-primary);
  }
</style>
