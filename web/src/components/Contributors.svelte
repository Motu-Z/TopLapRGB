<script lang="ts">
  import { store } from '../lib/store.svelte';
  import { CONTRIBUTORS } from '../lib/contributors';
</script>

<div class="wa-oss-list wa-contrib-list">
  <div class="ref-group">
    <p class="ref-group-label">{store.t('aboutContributorsLabel')}</p>
    <div class="ref-items">
      {#each CONTRIBUTORS as c (c.url)}
        <a class="ref-item" href={c.url} target="_blank" rel="noreferrer" title={`GitHub · ${c.name}`}>
          <span class="ref-name">{c.name}</span>
        </a>
      {/each}
    </div>
  </div>
</div>
