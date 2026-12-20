<script lang="ts">
  interface Props {
    labelElement?: HTMLLabelElement;
    hex: string | null;
    label: string;
    name?: string;
    dir?: 'ltr' | 'rtl';
  }

  let { labelElement = $bindable(), hex, label, dir = 'ltr' }: Props = $props();
  let buttonEl = $state<HTMLButtonElement>();

  $effect(() => {
    if (!buttonEl) return;
    // 库内部只把该引用当作弹层定位锚点与点击判定目标。
    labelElement = buttonEl as unknown as HTMLLabelElement;
    return () => { labelElement = undefined; };
  });
</script>

<button type="button" bind:this={buttonEl} class="cp-trigger cp-trigger-swatch" dir={dir} aria-label={label} title={label} aria-haspopup="dialog">
  <span class="cp-dot">
    <span class="cp-dot-color" style:background={hex || '#000000'}></span>
  </span>
</button>
