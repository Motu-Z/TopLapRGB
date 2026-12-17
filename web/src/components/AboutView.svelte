<script lang="ts">
  import { store } from '../lib/store.svelte';
</script>

<section>
  <div class="about-wrap">
    <div class="card about-hero">
      <h1>TopLapRGB</h1>
      <p>{store.t('aboutLead')}</p>
      <div class="about-links">
        <a class="btn-accent" href="https://github.com/Motu-Z/TopLapRGB" target="_blank" rel="noreferrer">
          <span>GitHub</span>
          <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M7 17 17 7M9 7h8v8"/></svg>
        </a>
        <button type="button" class="btn-tonal" onclick={() => store.setView('console')}>{store.t('enterConsole')}</button>
      </div>
    </div>

    <div class="about-grid">
      <div class="card about-card">
        <h2>{store.t('aboutCapTitle')}</h2>
        <ul>
          <li>{store.t('aboutCap1')}</li>
          <li>{store.t('aboutCap2')}</li>
          <li>{store.t('aboutCap3')}</li>
        </ul>
      </div>
      <div class="card about-card">
        <h2>{store.t('aboutEngineTitle')}</h2>
        <ul>
          <li>{store.t('aboutEng1')}</li>
          <li>{store.t('aboutEng2')}</li>
          <li>{store.t('aboutEng3')}</li>
        </ul>
      </div>
    </div>

    <div class="card about-card">
      <h2>{store.t('aboutArchTitle')}</h2>
      <table class="about-table">
        <thead><tr><th>{store.t('colLayer')}</th><th>{store.t('colResp')}</th></tr></thead>
        <tbody>
          <tr><td>Core · LightEffect</td><td>{store.t('archCore')}</td></tr>
          <tr><td>Host · Power &amp; Idle</td><td>{store.t('archHost')}</td></tr>
          <tr><td>Compositor · RGBA</td><td>{store.t('archComp')}</td></tr>
          <tr><td>Firmware · Handback</td><td>{store.t('archFw')}</td></tr>
        </tbody>
      </table>
    </div>

    <div class="card about-card">
      <h2>{store.t('aboutCreditsTitle')}</h2>
      <p>{store.t('aboutCredits')}</p>
    </div>
  </div>
</section>
