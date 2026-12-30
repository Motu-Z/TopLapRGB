<script lang="ts">
  import { store } from '../lib/store.svelte';

  interface RefItem {
    name: string;
    url: string;
  }

  interface RefGroup {
    zh: string;
    en: string;
    items: RefItem[];
  }

  const GROUPS: RefGroup[] = [
    {
      zh: '参考',
      en: 'References',
      items: [
        { name: 'MROToolkit', url: 'https://github.com/xmsjx/MROToolkit/' },
        { name: 'BetterRGB', url: 'https://github.com/EpicYamo/BetterRGB' },
        { name: 'BetterRGB (ITE8291 Adaptive)', url: 'https://github.com/ZavierChen/BetterRGB-ITE8291-Adaptive' },
        { name: 'FastLED (Fire2012)', url: 'https://github.com/FastLED/FastLED' },
      ],
    },
    {
      zh: '依赖',
      en: 'Dependencies',
      items: [
        { name: 'Vortice.Windows', url: 'https://github.com/amerkoleci/Vortice.Windows' },
        { name: 'Svelte', url: 'https://github.com/sveltejs/svelte' },
      ],
    },
  ];
</script>

<div class="wa-oss-list">
  {#each GROUPS as group (group.en)}
    <div class="ref-group">
      <p class="ref-group-label">{store.lang === 'en' ? group.en : group.zh}</p>
      <div class="ref-items">
        {#each group.items as item (item.url)}
          <a class="ref-item" href={item.url} target="_blank" rel="noreferrer">
            <span class="ref-name">{item.name}</span>
          </a>
        {/each}
      </div>
    </div>
  {/each}
</div>
