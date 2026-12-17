<script lang="ts">
  import { onMount } from 'svelte';
  import { boot, app, releaseAllKeys } from './lib/store.svelte';
  import { onFrame } from './lib/frame';
  import { applyHue, applyTheme, hueFromRgb, setHue, theme, watchScheme } from './lib/theme.svelte';
  import ConsoleView from './components/ConsoleView.svelte';
  import HomeView from './components/HomeView.svelte';
  import Navbar from './components/Navbar.svelte';
  import Toast from './components/Toast.svelte';

  onMount(() => {
    applyTheme();
    applyHue();
    const stopScheme = watchScheme();
    boot();

    const onBlur = () => releaseAllKeys();
    window.addEventListener('blur', onBlur);

    let lastAuto = 0;
    const offFrame = onFrame((f) => {
      if (!theme.autoHue) return;
      const now = performance.now();
      if (now - lastAuto < 350) return;
      let r = 0;
      let g = 0;
      let b = 0;
      let n = 0;
      for (let i = 0; i + 2 < f.length; i += 3) {
        r += f[i];
        g += f[i + 1];
        b += f[i + 2];
        n++;
      }
      if (!n) return;
      const h = hueFromRgb(r / n, g / n, b / n);
      if (h == null) return;
      lastAuto = now;
      setHue(Math.round(h / 5) * 5, false);
    });

    return () => {
      stopScheme();
      window.removeEventListener('blur', onBlur);
      offFrame();
    };
  });
</script>

<div class="app-shell" class:embed={app.embed}>
  {#if app.ready}
    <Navbar />
    <main class="app-main" class:home={app.view === 'home' && !app.embed} class:embed={app.embed}>
      {#if app.view === 'home' && !app.embed}
        <HomeView />
      {:else}
        <ConsoleView />
      {/if}
    </main>
  {:else if app.error}
    <div class="flex min-h-dvh items-center justify-center p-6">
      <div class="card-base flex max-w-[420px] flex-col items-center gap-4 p-8 text-center">
        <span class="flex h-12 w-12 items-center justify-center rounded-lg bg-[var(--btn-regular-bg)] text-[var(--btn-content)]">
          <svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 8v5M12 17h.01M10.3 3.9 2.6 17.3A2 2 0 0 0 4.3 20h15.4a2 2 0 0 0 1.7-2.7L13.7 3.9a2 2 0 0 0-3.4 0Z" /></svg>
        </span>
        <div class="sec-title ml-3">无法连接控制服务</div>
        <div class="text-[13px] text-[var(--text-50)]">GET /api/state 返回：{app.error}</div>
        <button class="btn-regular h-9 rounded-lg px-5 text-[13px]" onclick={() => location.reload()}>重新加载</button>
      </div>
    </div>
  {:else}
    <div class="flex min-h-dvh items-center justify-center">
      <div class="flex items-center gap-3 text-[13px] text-[var(--text-50)]">
        <span class="loader"></span>
        <span>正在连接 TopLapRGB…</span>
      </div>
    </div>
  {/if}
</div>

<Toast />

<style>
  .app-shell {
    position: relative;
    display: flex;
    flex-direction: column;
    min-height: 100dvh;
    background: var(--page-bg);
    color: var(--text-90);
    transition: background-color 0.3s, color 0.3s;
  }
  .app-shell::before {
    content: "";
    position: fixed;
    inset: 0;
    z-index: 0;
    pointer-events: none;
    background-image:
      linear-gradient(to right, color-mix(in oklch, var(--text-90) 5%, transparent) 1px, transparent 1px),
      linear-gradient(to bottom, color-mix(in oklch, var(--text-90) 5%, transparent) 1px, transparent 1px);
    background-size: 72px 72px;
    -webkit-mask-image: radial-gradient(ellipse 100% 65% at 50% 0%, #000 0%, transparent 80%);
    mask-image: radial-gradient(ellipse 100% 65% at 50% 0%, #000 0%, transparent 80%);
  }
  .app-main {
    position: relative;
    z-index: 1;
    flex: 1;
    width: 100%;
    max-width: var(--page-width);
    margin: 0 auto;
    padding: 1.25rem 0 3.5rem;
  }
  @media (min-width: 768px) {
    .app-main {
      padding: 1.25rem 1rem 3.5rem;
    }
  }
  .app-main.home {
    padding-top: 0;
  }
  .app-main.embed {
    max-width: none;
    padding: 0.5rem 0.75rem 1.25rem;
  }
  .loader {
    width: 16px;
    height: 16px;
    border-radius: 50%;
    border: 2px solid var(--line-color);
    border-top-color: var(--primary);
    animation: spin 0.8s linear infinite;
  }
  @keyframes spin {
    to {
      transform: rotate(360deg);
    }
  }
</style>
