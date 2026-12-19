<script lang="ts">
  interface Props {
    variant?: 'full' | 'tray';
    size?: number | string;
    class?: string;
    decorative?: boolean;
  }

  let {
    variant = 'full',
    size = 26,
    class: className = '',
    decorative = true,
  }: Props = $props();
</script>

<svg
  class="tr-logo {variant === 'tray' ? 'is-tray' : 'is-full'} {className}"
  width={size}
  height={size}
  viewBox="0 60 1104 1030"
  fill="none"
  xmlns="http://www.w3.org/2000/svg"
  aria-hidden={decorative ? 'true' : undefined}
  role={decorative ? undefined : 'img'}
  aria-label={decorative ? undefined : 'TopLapRGB TR Logo'}
>
  <!-- R return bevel -->
  <polygon
    points="885,284 1080,284 810,554 713,457"
    fill="currentColor"
    fill-opacity={variant === 'tray' ? '0.58' : '0.48'}
  />
  <!-- R main leg -->
  <polygon
    points="535,456 712,456 1029,773 1029,1074 535,580"
    fill="currentColor"
    fill-opacity="0.72"
  />
  <!-- T main frame -->
  <polygon
    points="20,69 873,69 1084,284 535,284 535,1058 527,1058 320,851 320,284 228,284"
    fill="currentColor"
    fill-opacity="0.96"
  />
  {#if variant === 'full'}
    <!-- Uniform 8px inset frame: top triangle -->
    <polygon
      points="328,83 521,276 328,276"
      fill="currentColor"
      fill-opacity="0.58"
    />
    <!-- Uniform 8px inset frame: bottom beveled panel (never pure black) -->
    <polygon
      class="tr-inset-bottom"
      points="328,758 527,758 527,1046 328,847"
    />
  {/if}
</svg>

<style>
  .tr-logo {
    display: block;
    flex: none;
  }
  .tr-inset-bottom {
    fill: color-mix(in srgb, var(--accent-strong) 68%, var(--muted));
  }
</style>
