<script lang="ts">
  import { store } from '../lib/store.svelte';
  import { CONTRIBUTORS } from '../lib/contributors';
</script>

<div class="wa-contributors">
  {#each CONTRIBUTORS as c (c.url)}
    <a class="wa-contrib" href={c.url} target="_blank" rel="noreferrer" title={`GitHub · ${c.name}`}>
      <span class="wa-contrib-name">{c.name}</span>
      <span class="wa-contrib-role">{store.t('contributorRole')}</span>
    </a>
  {/each}
</div>
