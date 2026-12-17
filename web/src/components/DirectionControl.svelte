<script lang="ts">
  let {
    value,
    oninput,
    label = '方向',
  }: {
    value: number;
    oninput: (v: number) => void;
    label?: string;
  } = $props();

  const DIRS: [string, number][] = [
    ['右', 0],
    ['右下', 45],
    ['下', 90],
    ['左下', 135],
    ['左', 180],
    ['左上', 225],
    ['上', 270],
    ['右上', 315],
  ];

  let dial: HTMLDivElement;
  let dragging = $state(false);
  const deg = $derived(((Math.round(value) % 360) + 360) % 360);
  const rad = $derived((deg * Math.PI) / 180);
  const tipX = $derived(50 + Math.cos(rad) * 30);
  const tipY = $derived(50 + Math.sin(rad) * 30);

  function near(d: number): boolean {
    const diff = Math.abs(((deg - d + 540) % 360) - 180);
    return diff <= 22.5;
  }

  function fromEvent(e: PointerEvent): void {
    const r = dial.getBoundingClientRect();
    const cx = r.left + r.width / 2;
    const cy = r.top + r.height / 2;
    const a = (Math.atan2(e.clientY - cy, e.clientX - cx) * 180) / Math.PI;
    const next = Math.round(((a % 360) + 360) % 360);
    if (next !== deg) oninput(next);
  }

  function onDown(e: PointerEvent): void {
    if (e.button !== 0 && e.pointerType === 'mouse') return;
    dial.setPointerCapture(e.pointerId);
    dragging = true;
    fromEvent(e);
  }

  function onMove(e: PointerEvent): void {
    if (!dragging) return;
    fromEvent(e);
  }

  function onUp(): void {
    dragging = false;
  }
</script>

<div class="flex items-center gap-4 py-1.5">
  <div
    bind:this={dial}
    class="dir-dial"
    class:dragging
    role="slider"
    tabindex="0"
    aria-label={label}
    aria-valuemin="0"
    aria-valuemax="360"
    aria-valuenow={deg}
    title="拖动圆盘调整方向"
    onpointerdown={onDown}
    onpointermove={onMove}
    onpointerup={onUp}
    onpointercancel={onUp}
  >
    <svg viewBox="0 0 100 100" width="100%" height="100%" aria-hidden="true">
      <circle cx="50" cy="50" r="41" class="dial-ring" />
      {#each Array(8) as _, i}
        <circle cx={50 + Math.cos((i * Math.PI) / 4) * 41} cy={50 + Math.sin((i * Math.PI) / 4) * 41} r="1.8" class="dial-tick" />
      {/each}
      <line x1="50" y1="50" x2={tipX} y2={tipY} class="dial-arrow" />
      <circle cx={tipX} cy={tipY} r="8" class="dial-knob" />
      <circle cx="50" cy="50" r="3" class="dial-center" />
    </svg>
  </div>
  <div class="min-w-0 flex-1">
    <div class="mb-1.5 flex items-center justify-between gap-2">
      <span class="text-[12.5px] text-[var(--text-75)]">{label}</span>
      <span class="text-[12px] tabular-nums text-[var(--text-50)]">{deg}°</span>
    </div>
    <div class="grid grid-cols-4 gap-1.5">
      {#each DIRS as [name, d]}
        <button type="button" class="dir-btn" class:on={near(d)} title={`${name}向 ${d}°`} onclick={() => oninput(d)}>
          {name}
        </button>
      {/each}
    </div>
  </div>
</div>

<style>
  .dir-dial {
    width: 88px;
    height: 88px;
    flex: none;
    border-radius: 50%;
    background: var(--btn-regular-bg);
    cursor: grab;
    touch-action: none;
    transition: background-color 0.16s, box-shadow 0.16s;
  }
  .dir-dial:hover {
    background: var(--btn-regular-bg-hover);
  }
  .dir-dial.dragging {
    cursor: grabbing;
    box-shadow: 0 0 0 2px var(--primary);
  }
  .dial-ring {
    fill: none;
    stroke: var(--line-color);
    stroke-width: 1.5;
  }
  .dial-tick {
    fill: var(--text-30);
  }
  .dial-arrow {
    stroke: var(--primary);
    stroke-width: 5;
    stroke-linecap: round;
  }
  .dial-knob {
    fill: var(--primary);
    stroke: var(--card-bg);
    stroke-width: 2;
  }
  .dial-center {
    fill: var(--card-bg);
    stroke: var(--primary);
    stroke-width: 2;
  }
  .dir-btn {
    height: 24px;
    border: 0;
    border-radius: 0.45rem;
    background: var(--btn-regular-bg);
    color: var(--text-50);
    font-size: 11.5px;
    transition: background-color 0.14s, color 0.14s;
  }
  .dir-btn:hover {
    background: var(--btn-regular-bg-hover);
    color: var(--text-90);
  }
  .dir-btn.on {
    background: color-mix(in oklch, var(--primary) 20%, transparent);
    color: var(--primary);
    font-weight: 600;
  }
</style>
