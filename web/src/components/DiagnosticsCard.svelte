<script lang="ts">
  import { openLogDirectory } from '../lib/api';
  import { store } from '../lib/store.svelte';

  let diagOpen = $state(false);
  let logDirBusy = $state(false);
  const diagJson = $derived(store.diagSnapshot());

  async function copyDiag() {
    try {
      await navigator.clipboard.writeText(diagJson);
      store.showToast(store.t('setDiagCopied'));
    } catch {
      store.showToast(store.t('setDiagCopyFailed'));
    }
  }

  async function openLogs() {
    if (logDirBusy) return;
    logDirBusy = true;
    try {
      await openLogDirectory();
      store.showToast(store.t('setOpenLogDirDone'));
    } catch (e) {
      const detail = e instanceof Error ? e.message.trim() : '';
      store.showToast(detail || store.t('setOpenLogDirFailed'));
    } finally {
      logDirBusy = false;
    }
  }
</script>

{#snippet extIcon()}
  <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7 17 17 7M9 7h8v8" /></svg>
{/snippet}

  <div class="card set-card">
    <h2>{store.t('secDiagFeedback')}</h2>
    <div class="set-row">
      <span class="set-label">{store.t('gLogLevel')}</span>
      <div class="set-control">
        <div class="segmented" data-cols="4">
          {#each (['debug', 'info', 'warn', 'error'] as const) as level}
            <button type="button" class="seg-pill" class:is-current={store.logLevel === level} onclick={() => (store.logLevel = level)}>{level}</button>
          {/each}
        </div>
      </div>
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('setLogDirectory')}</span>
      <div class="set-control">
        <button type="button" class="set-btn" disabled={logDirBusy} onclick={openLogs}>{store.t('setOpenLogDir')}</button>
      </div>
    </div>
    <div class="set-row">
      <span class="set-label">{store.t('gDiagSnapshot')}</span>
      <div class="set-control">
        <button type="button" class="set-btn" aria-expanded={diagOpen} onclick={() => (diagOpen = !diagOpen)}>{diagOpen ? store.t('diagHide') : store.t('diagView')}</button>
        <button type="button" class="set-btn" onclick={copyDiag}>{store.t('setDiagCopy')}</button>
        <a
          class="set-btn"
          href="https://github.com/Motu-Z/TopLapRGB/issues/new?template=app_report.yml"
          target="_blank"
          rel="noreferrer"
          onclick={() => void copyDiag()}
        >
          <span>{store.t('setDiagReport')}</span>
          {@render extIcon()}
        </a>
      </div>
    </div>
    {#if diagOpen}
      <pre class="diag-pre">{diagJson}</pre>
    {/if}
  </div>
