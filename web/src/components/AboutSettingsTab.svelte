<script lang="ts">
  import ReferenceProjects from './ReferenceProjects.svelte';
  import Contributors from './Contributors.svelte';
  import { store } from '../lib/store.svelte';
  import avatarUrl from '../assets/ZMotu.png';
</script>

{#snippet extIcon()}
  <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8" /></svg>
{/snippet}

  <div class="card set-card">
    <h2>{store.t('setSecProject')}</h2>
    <div class="set-row">
      <span class="set-label">{store.t('appProjectName')}</span>
      <div class="set-control"><span class="set-sub">TopLapRGB</span></div>
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('appVersionLabel')}</span>
      <div class="set-control"><span class="set-sub">{store.appVersion || '—'}</span></div>
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('appLicense')}</span>
      <div class="set-control"><span class="set-sub">Apache-2.0</span></div>
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('appLinks')}</span>
      <div class="set-control">
        <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer"><span>GitHub</span>{@render extIcon()}</a>
        <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB/releases" target="_blank" rel="noreferrer"><span>{store.t('aboutViewReleases')}</span>{@render extIcon()}</a>
        <a class="set-btn" href="https://github.com/Motu-Z/TopLapRGB/blob/main/docs/COMPATIBILITY_MATRIX.md" target="_blank" rel="noreferrer"><span>{store.t('aboutCompatMatrix')}</span>{@render extIcon()}</a>
      </div>
    </div>
  </div>

  <div class="card set-card">
    <h2>{store.t('aboutDevSection')}</h2>
    <a class="wa-author" href="https://github.com/Motu-Z" target="_blank" rel="noreferrer" title="GitHub · Motu-Z">
      <div class="wa-avatar"><img src={avatarUrl} alt="ZMotu" /></div>
      <div class="wa-author-meta">
        <div class="wa-author-name">ZMotu</div>
        <div class="wa-author-sub">{store.t('setMaintainerRole')}</div>
      </div>
    </a>
    <Contributors />
  </div>

  <div class="card set-card">
    <h2>{store.t('aboutCreditsTitle')}</h2>
    <ReferenceProjects />
  </div>
