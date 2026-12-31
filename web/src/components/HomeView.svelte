<script lang="ts">
  import TrLogo from './TrLogo.svelte';
  import ReferenceProjects from './ReferenceProjects.svelte';
  import Contributors from './Contributors.svelte';
  import { store } from '../lib/store.svelte';
  import avatarUrl from '../assets/ZMotu.png';

  let aboutEl = $state<HTMLElement>();

  function scrollBehavior(): ScrollBehavior {
    return window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth';
  }

  function scrollToAbout() {
    aboutEl?.scrollIntoView({ behavior: scrollBehavior(), block: 'start' });
  }

  function backToTop() {
    window.scrollTo({ top: 0, behavior: scrollBehavior() });
  }
</script>

<section class="welcome-root">
  <div class="welcome-hero">
    <div class="welcome-grid-inner">
      <div class="welcome-mark-wrap" aria-hidden="true">
        <svg class="welcome-orbits" viewBox="0 0 320 320" fill="none">
          <circle class="orbit-ring r1" cx="160" cy="160" r="142" stroke="currentColor" stroke-width="1" stroke-dasharray="4 10" />
          <circle class="orbit-ring r2" cx="160" cy="160" r="118" stroke="currentColor" stroke-width="0.9" opacity="0.45" />
          <path class="orbit-arc" d="M 48 160 A 112 112 0 0 1 160 48" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" />
          <path class="orbit-arc" d="M 272 160 A 112 112 0 0 1 160 272" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" />
          <line x1="160" y1="8" x2="160" y2="20" stroke="currentColor" stroke-width="1.2" opacity="0.5" />
          <line x1="160" y1="300" x2="160" y2="312" stroke="currentColor" stroke-width="1.2" opacity="0.5" />
          <line x1="8" y1="160" x2="20" y2="160" stroke="currentColor" stroke-width="1.2" opacity="0.5" />
          <line x1="300" y1="160" x2="312" y2="160" stroke="currentColor" stroke-width="1.2" opacity="0.5" />
        </svg>
        <div class="welcome-logo-settle">
          <TrLogo variant="full" size={184} decorative={false} />
        </div>
      </div>

      <div class="welcome-copy">
        <p class="welcome-kicker">
          {store.appVersion ? `TLR · V${store.appVersion.replace(/^v/i, '')}` : 'TLR'}
        </p>
        <h1 class="welcome-title">TopLapRGB</h1>
        <p class="welcome-sub">{store.t('heroSub')}</p>
        <div class="welcome-actions">
          <a
            class="welcome-icon-link"
            href="https://github.com/Motu-Z/TopLapRGB"
            target="_blank"
            rel="noreferrer"
            aria-label="GitHub"
            title="GitHub · Motu-Z/TopLapRGB"
          >
            <svg width="23" height="23" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
              <path d="M12 2a10 10 0 0 0-3.16 19.49c.5.09.68-.22.68-.48v-1.7c-2.78.6-3.37-1.18-3.37-1.18-.45-1.15-1.1-1.46-1.1-1.46-.91-.62.07-.61.07-.61 1 .07 1.53 1.03 1.53 1.03.89 1.52 2.34 1.08 2.91.83.09-.65.35-1.08.63-1.33-2.22-.25-4.56-1.11-4.56-4.95 0-1.09.39-1.99 1.03-2.69-.1-.25-.45-1.27.1-2.65 0 0 .84-.27 2.75 1.02a9.6 9.6 0 0 1 5 0c1.91-1.29 2.75-1.02 2.75-1.02.55 1.38.2 2.4.1 2.65.64.7 1.03 1.6 1.03 2.69 0 3.85-2.34 4.7-4.57 4.94.36.31.68.92.68 1.85v2.75c0 .27.18.58.69.48A10 10 0 0 0 12 2Z" />
            </svg>
          </a>
          <button type="button" class="btn-accent welcome-enter" onclick={() => store.setView('console')}>
            <span>{store.t('enterConsole')}</span>
            <svg class="enter-arrow" width="22" height="12" viewBox="0 0 22 12" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
              <line class="enter-arrow-stem" x1="1" y1="5.5" x2="11" y2="5.5" />
              <path class="enter-arrow-tip" d="M9.25 1l4.5 4.5-4.5 4.5" />
            </svg>
          </button>
        </div>
      </div>
    </div>

    <button type="button" class="welcome-scroll-btn" aria-controls="welcome-about" onclick={scrollToAbout}>
      <span>{store.t('scrollLabel')}</span>
      <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
        <path d="m6 9 6 6 6-6" />
      </svg>
    </button>
  </div>

  <section id="welcome-about" class="welcome-about" bind:this={aboutEl} aria-label={store.t('aboutAria')}>
    <div class="wa-inner">
          <div class="wa-lead-block">
            <p class="wa-kicker">{store.t('aboutKicker')}</p>
            <h2 class="wa-title">{store.t('heroTitle')}</h2>
            <p class="wa-desc">{store.t('aboutLead')}</p>
            <div class="wa-links">
              <a class="wa-text-link" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer">
                <span>GitHub</span>
                <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8"/></svg>
              </a>
              <button type="button" class="wa-text-link" onclick={() => store.setView('settings', 'about')}>
                <span>{store.t('licensesDetails')}</span>
              </button>
            </div>
          </div>

          <div class="wa-cols">
            <div class="wa-col">
              <p class="wa-label">{store.t('maintainerLabel')}</p>
              <a class="wa-author" href="https://github.com/Motu-Z" target="_blank" rel="noreferrer" title="GitHub · Motu-Z">
                <div class="wa-avatar"><img src={avatarUrl} alt="ZMotu" /></div>
                <div class="wa-author-meta">
                  <div class="wa-author-name">ZMotu</div>
                  <div class="wa-author-sub">{store.t('setMaintainerRole')}</div>
                </div>
              </a>
              <Contributors />
            </div>

            <div class="wa-col">
              <p class="wa-label">{store.t('aboutCreditsTitle')}</p>
              <ReferenceProjects />
            </div>
          </div>

          <div class="wa-footer">
            <button type="button" class="wa-text-link wa-back-top" onclick={backToTop}>
            <span>{store.t('backToTop')}</span>
            <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m6 15 6-6 6 6"/></svg>
            </button>
          </div>
    </div>
  </section>
</section>
