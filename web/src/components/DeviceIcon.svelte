<script lang="ts">
  import type { DeviceFormFactor } from '../lib/types';

  let { form = 'Other', size = 16 }: { form?: DeviceFormFactor; size?: number } = $props();

  const PATHS: Record<DeviceFormFactor, string> = {
    Keyboard: 'M3.5 6.5h17v11h-17zM7 10h1M11 10h1M15 10h2M7 14h10',
    LightBar: 'M3 10h18v4H3zM6.5 12h1M10.5 12h1M14.5 12h1M18 12h.5',
    Logo: 'M12 4.5a7.5 7.5 0 1 0 0 15 7.5 7.5 0 0 0 0-15ZM12 8.5a3.5 3.5 0 1 1 0 7 3.5 3.5 0 0 1 0-7Z',
    LampArray: 'M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z',
    Other: 'M12 4v3M12 17v3M4 12h3M17 12h3M6.5 6.5l2 2M15.5 15.5l2 2M6.5 17.5l2-2M15.5 8.5l2-2M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6Z',
  };
</script>

<svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
  <path d={PATHS[form] || PATHS.Other} />
</svg>
