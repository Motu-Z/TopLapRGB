<script lang="ts">
  export interface SelectOption {
    value: string;
    label: string;
    disabled?: boolean;
    meta?: string;
    group?: string;
  }

  interface Props {
    value: string;
    options: SelectOption[];
    disabled?: boolean;
    placeholder?: string;
    ariaLabel?: string;
    onchange?: (value: string) => void;
    compact?: boolean;
  }

  let {
    value = $bindable(''),
    options = [],
    disabled = false,
    placeholder = '—',
    ariaLabel = undefined,
    onchange = undefined,
    compact = false,
  }: Props = $props();

  let open = $state(false);
  let dropUp = $state(false);
  let rootEl = $state<HTMLDivElement>();

  const currentLabel = $derived(
    options.find((o) => o.value === value)?.label ?? (value || placeholder)
  );

  function measurePlacement() {
    if (!rootEl) return;
    const rect = rootEl.getBoundingClientRect();
    const needed = Math.min(260, 12 + options.length * 36);
    const below = window.innerHeight - rect.bottom;
    const above = rect.top;
    dropUp = below < needed && above > below;
  }

  function toggle() {
    if (disabled) return;
    if (!open) measurePlacement();
    open = !open;
  }

  function pick(opt: SelectOption) {
    if (opt.disabled) return;
    value = opt.value;
    open = false;
    onchange?.(opt.value);
  }

  function onDocClick(e: MouseEvent) {
    if (!open || !rootEl) return;
    const path = typeof e.composedPath === 'function' ? e.composedPath() : [];
    if (!path.includes(rootEl) && !rootEl.contains(e.target as Node)) {
      open = false;
    }
  }

  function onKeydown(e: KeyboardEvent) {
    if (!open) return;
    if (e.key === 'Escape') {
      e.stopPropagation();
      open = false;
    }
  }
</script>

<svelte:document onclick={onDocClick} onkeydown={onKeydown} />

<div class="csel" class:is-open={open} class:is-up={dropUp} class:is-compact={compact} class:is-disabled={disabled} bind:this={rootEl}>
  <button
    type="button"
    class="csel-trigger"
    aria-haspopup="listbox"
    aria-expanded={open}
    aria-label={ariaLabel}
    {disabled}
    onclick={toggle}
  >
    <span class="csel-label">{currentLabel}</span>
    <svg class="csel-arrow" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
      <path d="m6 9 6 6 6-6" />
    </svg>
  </button>

  {#if open}
    <div class="csel-menu" role="listbox" aria-label={ariaLabel}>
      {#each options as opt, i (opt.value)}
        {#if opt.group && (i === 0 || options[i - 1].group !== opt.group)}
          <div class="csel-group" role="presentation">{opt.group}</div>
        {/if}
        <button
          type="button"
          class="csel-option"
          class:is-current={opt.value === value}
          role="option"
          aria-selected={opt.value === value}
          disabled={opt.disabled}
          onclick={() => pick(opt)}
        >
          <span class="csel-opt-main">
            <span class="csel-opt-label">{opt.label}</span>
            {#if opt.meta}
              <span class="csel-opt-meta">{opt.meta}</span>
            {/if}
          </span>
          <span class="csel-check" aria-hidden="true">
            <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round">
              <path d="M5 12.5 10 17l9-10" />
            </svg>
          </span>
        </button>
      {/each}
    </div>
  {/if}
</div>
