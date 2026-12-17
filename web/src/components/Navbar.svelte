<script lang="ts">
  import Icon from '@iconify/svelte';
  import { app, setView } from '../lib/store.svelte';
  import LightDarkSwitch from './LightDarkSwitch.svelte';
  import DisplaySettings from './DisplaySettings.svelte';
  import GlobalPanel from './GlobalPanel.svelte';
</script>

<header class="top-row">
  <div class="nav-sticky">
    <nav class="card-base nav-bar" aria-label="主导航">
      {#if !app.embed}
        <button class="btn-plain scale-animation brand" title="首页" aria-label="首页" onclick={() => setView('home')}>
          <Icon icon="material-symbols:keyboard-outline-rounded" />
          <span>TopLapRGB</span>
        </button>
        <div class="hidden items-center md:flex">
          <button
            class="nav-link btn-plain scale-animation"
            aria-current={app.view === 'home' ? 'page' : undefined}
            onclick={() => setView('home')}
          >
            <Icon icon="material-symbols:home-outline-rounded" />
            <span>首页</span>
          </button>
          <button
            class="nav-link btn-plain scale-animation"
            aria-current={app.view === 'console' ? 'page' : undefined}
            onclick={() => setView('console')}
          >
            <Icon icon="material-symbols:dashboard-outline-rounded" />
            <span>控制台</span>
          </button>
        </div>
      {/if}

      <div class="ml-auto flex items-center">
        <GlobalPanel />
        <DisplaySettings />
        <LightDarkSwitch />
      </div>
    </nav>
  </div>
</header>

<style>
  .top-row {
    position: sticky;
    top: 0;
    z-index: 40;
    width: 100%;
    max-width: var(--page-width);
    margin: 0 auto;
  }
  @media (min-width: 768px) {
    .top-row {
      padding: 0 1rem;
    }
  }
  .nav-bar {
    display: flex;
    align-items: center;
    justify-content: space-between;
    height: 4.5rem;
    padding: 0 1rem;
    overflow: visible;
    border-top-left-radius: 0;
    border-top-right-radius: 0;
  }
  .brand {
    display: inline-flex;
    align-items: center;
    height: 3.25rem;
    padding: 0 1.25rem;
    border-radius: 0.5rem;
    color: var(--primary);
    font-size: 1rem;
    font-weight: 700;
    white-space: nowrap;
  }
  .brand :global(svg) {
    width: 1.75rem;
    height: 1.75rem;
    margin-right: 0.5rem;
    margin-bottom: 0.15rem;
    flex: none;
  }
  .nav-link {
    display: inline-flex;
    align-items: center;
    height: 2.75rem;
    padding: 0 1.25rem;
    border-radius: 0.5rem;
    color: var(--text-75);
    font-size: 0.95rem;
    font-weight: 700;
    white-space: nowrap;
  }
  .nav-link :global(svg) {
    width: 1.15rem;
    height: 1.15rem;
    margin-right: 0.5rem;
    color: var(--primary);
  }
  .nav-link[aria-current='page'] {
    color: var(--primary);
  }
  @media (max-width: 767px) {
    .nav-bar {
      padding: 0 0.5rem;
    }
    .brand {
      padding: 0 0.75rem;
    }
  }
</style>
