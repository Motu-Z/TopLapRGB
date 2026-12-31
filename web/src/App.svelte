<script lang="ts">
  import { onMount } from 'svelte';
  import Header from './components/Header.svelte';
  import HomeView from './components/HomeView.svelte';
  import ConsoleView from './components/ConsoleView.svelte';
  import SettingsView from './components/SettingsView.svelte';
  import Toast from './components/Toast.svelte';
  import ContextMenu, { closeContextMenu } from './components/ContextMenu.svelte';
  import { store } from './lib/store.svelte';

  function onBlur() {
    store.releaseAllKeys();
  }

  function onContextMenu(e: MouseEvent) {
    if (e.defaultPrevented) return;
    const target = e.target;
    if (target instanceof Element && (target.closest('input, textarea, [contenteditable="true"], pre, code, .selectable') || target.closest('canvas'))) return;
    e.preventDefault();
    closeContextMenu();
  }

  onMount(() => {
    store.boot();
    window.addEventListener('blur', onBlur);
    window.addEventListener('contextmenu', onContextMenu);
    return () => {
      window.removeEventListener('blur', onBlur);
      window.removeEventListener('contextmenu', onContextMenu);
      store.releaseAllKeys();
    };
  });
</script>

{#if store.ready}
  <Header />
  <main class:embed={store.embed}>
    {#key store.embed ? 'console' : store.view}
      <div class="view-enter">
        {#if store.view === 'home' && !store.embed}
          <HomeView />
        {:else if store.view === 'console' || store.embed}
          <ConsoleView />
        {:else}
          <SettingsView />
        {/if}
      </div>
    {/key}
  </main>
  <Toast />
  <ContextMenu />
{:else}
  <div class="boot-screen">
    {#if store.error}
      <div class="card boot-card">
        <h1>{store.t('loadErr')}</h1>
        <p>GET /api/state：{store.error}</p>
        <button type="button" class="btn-accent" onclick={() => location.reload()}>{store.t('retry')}</button>
      </div>
    {:else}
      <div class="boot-card boot-loading">
        <span class="boot-dot" aria-hidden="true"></span>
        <span>{store.t('loading')}</span>
      </div>
    {/if}
  </div>
{/if}

<style>
  .boot-screen {
    min-height: 100dvh;
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 24px;
  }
  .boot-card {
    padding: 28px 32px;
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 12px;
    text-align: center;
  }
  .boot-card h1 { margin: 0; font-size: var(--text-section); font-weight: 650; }
  .boot-card p { margin: 0; font-size: var(--text-body); color: var(--muted); }
  .boot-loading {
    flex-direction: row;
    color: var(--muted);
    font-size: var(--text-body);
    border: 0;
    background: transparent;
    box-shadow: none;
  }
  .boot-dot {
    width: 10px;
    height: 10px;
    border-radius: 50%;
    background: var(--accent);
    animation: boot-pulse 1s ease-in-out infinite;
  }
  @keyframes boot-pulse {
    0%, 100% { opacity: 0.3; transform: scale(0.8); }
    50% { opacity: 1; transform: scale(1.1); }
  }
</style>
