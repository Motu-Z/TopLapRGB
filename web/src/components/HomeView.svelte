<script lang="ts">
  import KeyboardCanvas from './KeyboardCanvas.svelte';
  import { BUILTIN_PRESETS, store } from '../lib/store.svelte';
  import { effectGradient } from '../lib/meta';

  let presetName = $state('');
  let saving = $state(false);

  const builtinPresets = $derived(BUILTIN_PRESETS.filter((p) => store.isEffectSupported(store.effectOf(p.effect))));

  function loadBuiltin(p: (typeof BUILTIN_PRESETS)[number]) {
    store.applyBuiltinPreset(p);
    store.setView('console');
  }

  function loadCustom(id: string) {
    const p = store.customPresets.find((x) => x.id === id);
    if (!p) return;
    store.applyCustomPreset(p);
    store.setView('console');
  }

  function submitSave() {
    store.saveCustomPreset(presetName);
    presetName = '';
    saving = false;
  }
</script>

<section>
  <div class="home-hero">
    <div class="hero-avatar">
      <KeyboardCanvas mode="avatar" />
    </div>
    <h1 class="hero-title">TopLapRGB</h1>
    <p class="hero-sub">{store.t('heroSub')}</p>
    <div class="hero-actions">
      <button type="button" class="btn-accent" onclick={() => store.setView('console')}>{store.t('enterConsole')} →</button>
      <button type="button" class="btn-tonal" onclick={() => store.setView('about')}>{store.t('navAbout')}</button>
    </div>
    <div class="home-skip">
      <span>{store.t('skipHome')}</span>
      <button type="button" class="md-switch" role="switch" aria-checked={store.skipHome} aria-label={store.t('skipHome')} onclick={() => store.setSkipHome(!store.skipHome)}></button>
    </div>
  </div>

  <div class="home-section">
    <div class="home-section-head">
      <h2 class="sec-heading">{store.t('presetHeading')}</h2>
    </div>
    <div class="preset-grid">
      {#each builtinPresets as p (p.id)}
        {@const fx = store.effectOf(p.effect)}
        <button type="button" class="card preset-card" onclick={() => loadBuiltin(p)}>
          <span class="preset-swatch" style="background-image:{effectGradient(fx)}"></span>
          <div>
            <h3 class="preset-title">{store.t(p.nameKey)}</h3>
            <p class="preset-meta">{store.t(p.metaKey)}</p>
          </div>
        </button>
      {/each}
    </div>
  </div>

  <div class="home-section">
    <div class="home-section-head">
      <h2 class="sec-heading">{store.t('customPresets')}</h2>
      <button type="button" class="btn-tonal home-save-btn" onclick={() => (saving = !saving)}>{store.t('savePreset')}</button>
    </div>
    {#if saving}
      <div class="home-save-form">
        <input type="text" class="preset-input" placeholder={store.t('presetName')} aria-label={store.t('presetName')} bind:value={presetName} onkeydown={(e) => { if (e.key === 'Enter') submitSave(); }} />
        <button type="button" class="btn-accent" onclick={submitSave}>{store.t('save')}</button>
      </div>
    {/if}
    {#if store.customPresets.length}
      <div class="preset-grid">
        {#each store.customPresets as p (p.id)}
          {@const first = store.effectOf(p.layers[0]?.fxId)}
          <div class="card preset-card preset-custom" role="button" tabindex="0" onclick={() => loadCustom(p.id)} onkeydown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); loadCustom(p.id); } }}>
            <span class="preset-swatch" style="background-image:{effectGradient(first)}"></span>
            <div>
              <h3 class="preset-title">{p.name}</h3>
              <p class="preset-meta">{p.layers.length} {store.t('layersTitle')}</p>
            </div>
            <button type="button" class="icon-btn preset-del" title={store.t('del')} aria-label={store.t('del')} onclick={(e) => { e.stopPropagation(); store.deleteCustomPreset(p.id); }}>×</button>
          </div>
        {/each}
      </div>
    {:else}
      <p class="home-empty">{store.t('noCustomPresets')}</p>
    {/if}
  </div>
</section>

<style>
  .home-skip {
    display: inline-flex;
    align-items: center;
    gap: 8px;
    margin-top: 2px;
    font-size: 12.5px;
    color: var(--muted);
    cursor: pointer;
  }
  .home-section-head {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
  }
  .home-save-btn { height: 32px; font-size: 12.5px; }
  .home-save-form {
    display: flex;
    gap: 8px;
    margin-bottom: 12px;
  }
  .preset-input {
    flex: 1;
    max-width: 280px;
    height: 36px;
    padding: 0 12px;
    border-radius: 10px;
    border: 1px solid var(--line);
    background: var(--surface);
    color: var(--text);
    font: inherit;
    font-size: 13.5px;
  }
  .preset-custom {
    position: relative;
    text-align: left;
    cursor: pointer;
  }
  .preset-custom > div { min-width: 0; flex: 1; }
  .preset-del {
    position: absolute;
    top: 8px;
    right: 8px;
    width: 26px;
    height: 26px;
    font-size: 14px;
  }
  .home-empty {
    margin: 0;
    font-size: 13px;
    color: var(--muted);
  }
</style>
