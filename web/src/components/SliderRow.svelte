<script lang="ts">
  let {
    label,
    value,
    min,
    max,
    step = 1,
    format,
    oninput,
  }: {
    label: string;
    value: number;
    min: number;
    max: number;
    step?: number;
    format?: (v: number) => string;
    oninput: (v: number) => void;
  } = $props();

  const p = $derived(Math.max(0, Math.min(100, max === min ? 0 : ((value - min) / (max - min)) * 100)) + '%');
  const shown = $derived(format ? format(value) : String(value));
</script>

<div class="py-1.5">
  <div class="mb-1 flex items-center justify-between gap-3">
    <span class="text-[12.5px] text-[var(--text-75)]">{label}</span>
    <span class="text-[12px] tabular-nums text-[var(--text-50)]">{shown}</span>
  </div>
  <input
    type="range"
    class="slider"
    aria-label={label}
    {min}
    {max}
    {step}
    {value}
    style="--p: {p}"
    oninput={(e) => oninput(Number((e.currentTarget as HTMLInputElement).value))}
  />
</div>
