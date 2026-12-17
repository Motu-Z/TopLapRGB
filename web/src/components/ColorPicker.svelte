<script lang="ts">
  import { hexToHsl, hslToHex, isHexColor } from '../lib/meta';

  let {
    value,
    onchange,
    label = '选择颜色',
    small = false,
  }: {
    value: string;
    onchange: (hex: string) => void;
    label?: string;
    small?: boolean;
  } = $props();

  let open = $state(false);
  let h = $state(0);
  let s = $state(100);
  let l = $state(50);
  let btn: HTMLButtonElement;
  let pop = $state<HTMLDivElement | undefined>(undefined);
  let pos = $state({ left: 0, top: 0 });

  const PRESETS = [
    '#ffffff', '#ffd7a8', '#ffcc00', '#ff9500', '#ff3b30', '#ff2d55',
    '#ff2d92', '#af52de', '#5856d6', '#007aff', '#00b7ff', '#32ade6',
    '#00c7be', '#34c759', '#a2845e', '#8e8e93', '#5c6678', '#111318',
  ];
  const current = $derived(isHexColor(value) ? value.toLowerCase() : '#ffffff');
  const hueTrack =
    'linear-gradient(to right, hsl(0 100% 50%), hsl(60 100% 50%), hsl(120 100% 50%), hsl(180 100% 50%), hsl(240 100% 50%), hsl(300 100% 50%), hsl(360 100% 50%))';

  function syncFrom(v: string): void {
    const [hh, ss, ll] = hexToHsl(v);
    h = hh;
    s = ss;
    l = ll;
  }

  function place(): void {
    if (!btn) return;
    const r = btn.getBoundingClientRect();
    const pw = 240;
    const ph = 306;
    let left = r.left;
    if (left + pw > innerWidth - 10) left = innerWidth - pw - 10;
    left = Math.max(10, left);
    let top = r.bottom + 8;
    if (top + ph > innerHeight - 10) top = Math.max(10, r.top - ph - 8);
    pos = { left, top };
  }

  function toggle(): void {
    if (open) {
      open = false;
      return;
    }
    syncFrom(current);
    open = true;
    place();
  }

  function setHsl(nh: number, ns: number, nl: number): void {
    h = nh;
    s = ns;
    l = nl;
    onchange(hslToHex(h, s, l));
  }

  function pickPreset(c: string): void {
    syncFrom(c);
    onchange(c);
    open = false;
  }

  function onDocDown(e: PointerEvent): void {
    if (!open) return;
    const t = e.target as Node;
    if (btn?.contains(t)) return;
    if (pop?.contains(t)) return;
    open = false;
  }

  function onKey(e: KeyboardEvent): void {
    if (e.key === 'Escape' && open) open = false;
  }

  $effect(() => {
    if (!open) return;
    const close = () => {
      open = false;
    };
    const opts: AddEventListenerOptions = { capture: true, passive: true };
    window.addEventListener('scroll', close, opts);
    window.addEventListener('resize', close);
    return () => {
      window.removeEventListener('scroll', close, opts);
      window.removeEventListener('resize', close);
    };
  });
</script>

<svelte:window onpointerdown={onDocDown} onkeydown={onKey} />

<button
  bind:this={btn}
  type="button"
  class="cp-trigger"
  class:small
  aria-label={label}
  title={label}
  onclick={toggle}
>
  <span class="cp-swatch" style="background: {current}"></span>
</button>

{#if open}
  <div
    bind:this={pop}
    class="float-panel cp-pop"
    style="position: fixed; left: {pos.left}px; top: {pos.top}px; width: 240px;"
  >
    <div class="mb-3 grid grid-cols-6 gap-1.5">
      {#each PRESETS as c}
        <button
          type="button"
          class="cp-dot"
          class:active={current === c}
          style="background: {c}"
          aria-label={c}
          title={c}
          onclick={() => pickPreset(c)}
        ></button>
      {/each}
    </div>
    <div class="space-y-2">
      <label class="cp-slider-row" title="色相">
        <span>色相</span>
        <input
          type="range"
          class="hsl-slider"
          min="0"
          max="360"
          step="1"
          value={h}
          style="--track: {hueTrack}"
          oninput={(e) => setHsl(Number((e.currentTarget as HTMLInputElement).value), s, l)}
        />
      </label>
      <label class="cp-slider-row" title="饱和度">
        <span>饱和</span>
        <input
          type="range"
          class="hsl-slider"
          min="0"
          max="100"
          step="1"
          value={s}
          style="--track: linear-gradient(to right, hsl({h} 0% {l}%), hsl({h} 100% {l}%))"
          oninput={(e) => setHsl(h, Number((e.currentTarget as HTMLInputElement).value), l)}
        />
      </label>
      <label class="cp-slider-row" title="明度">
        <span>明度</span>
        <input
          type="range"
          class="hsl-slider"
          min="0"
          max="100"
          step="1"
          value={l}
          style="--track: linear-gradient(to right, #000, hsl({h} {s}% 50%), #fff)"
          oninput={(e) => setHsl(h, s, Number((e.currentTarget as HTMLInputElement).value))}
        />
      </label>
    </div>
    <div class="mt-3 flex items-center gap-2">
      <span class="cp-preview" style="background: {current}"></span>
      <span class="text-[12px] tabular-nums tracking-wide text-[var(--text-50)]">{current.toUpperCase()}</span>
    </div>
  </div>
{/if}

<style>
  .cp-trigger {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 40px;
    height: 32px;
    flex: none;
    border: 0;
    border-radius: 0.6rem;
    background: var(--btn-regular-bg);
    padding: 0 6px;
    transition: background-color 0.16s;
  }
  .cp-trigger:hover {
    background: var(--btn-regular-bg-hover);
  }
  .cp-trigger.small {
    width: 30px;
    height: 24px;
    border-radius: 0.45rem;
    padding: 0 4px;
  }
  .cp-swatch {
    display: block;
    width: 100%;
    height: 100%;
    border-radius: 0.42rem;
    box-shadow: inset 0 0 0 1px rgba(255, 255, 255, 0.25), inset 0 0 0 1px rgba(0, 0, 0, 0.1);
  }
  .cp-trigger.small .cp-swatch {
    border-radius: 0.32rem;
  }
  .cp-pop {
    padding: 14px;
    z-index: 120;
  }
  .cp-dot {
    width: 100%;
    aspect-ratio: 1;
    border: 0;
    border-radius: 0.45rem;
    box-shadow: inset 0 0 0 1px rgba(128, 128, 128, 0.28);
    transition: transform 0.12s;
  }
  .cp-dot:hover {
    transform: scale(1.1);
  }
  .cp-dot.active {
    box-shadow: 0 0 0 2px var(--float-panel-bg), 0 0 0 3.5px var(--primary);
  }
  .cp-slider-row {
    display: grid;
    grid-template-columns: 30px 1fr;
    align-items: center;
    gap: 8px;
    font-size: 11.5px;
    color: var(--text-50);
  }
  input[type='range'].hsl-slider {
    -webkit-appearance: none;
    appearance: none;
    width: 100%;
    height: 14px;
    margin: 0;
    padding: 0;
    border-radius: 99px;
    background-image: var(--track);
    background-size: 100% 100%;
    cursor: pointer;
  }
  input[type='range'].hsl-slider::-webkit-slider-runnable-track {
    height: 14px;
    background: transparent;
  }
  input[type='range'].hsl-slider::-webkit-slider-thumb {
    -webkit-appearance: none;
    appearance: none;
    width: 12px;
    height: 12px;
    margin-top: 1px;
    border: 0;
    border-radius: 50%;
    background: #fff;
    box-shadow: 0 1px 4px rgba(0, 0, 0, 0.4);
  }
  input[type='range'].hsl-slider::-moz-range-track {
    height: 14px;
    background: transparent;
  }
  input[type='range'].hsl-slider::-moz-range-thumb {
    width: 12px;
    height: 12px;
    border: 0;
    border-radius: 50%;
    background: #fff;
    box-shadow: 0 1px 4px rgba(0, 0, 0, 0.4);
  }
  .cp-preview {
    width: 22px;
    height: 22px;
    border-radius: 0.4rem;
    box-shadow: inset 0 0 0 1px rgba(128, 128, 128, 0.3);
  }
</style>
