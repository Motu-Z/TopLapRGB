<script lang="ts">
  import { onDestroy, onMount } from 'svelte';
  import { exportCalibration, startCalibration, stepCalibration, stopCalibration } from '../lib/api';
  import { store } from '../lib/store.svelte';
  import type { CalibrationExportResponse } from '../lib/types';

  interface Props {
    open: boolean;
    onclose: () => void;
  }

  let { open, onclose }: Props = $props();

  let busy = $state(false);
  let errorMsg = $state('');
  let manualOpen = $state(false);
  let manualLabel = $state('');
  let note = $state('');
  let lastExport = $state<CalibrationExportResponse | null>(null);
  let copied = $state(false);
  let inputFocused = $state(false);
  let verifyInput = $state('');
  let wrongOpen = $state(false);
  let wrongActual = $state('');

  const cal = $derived(store.calibration);
  const verifyResults = $derived(cal.verifyResults ?? []);
  const progressPct = $derived(
    cal.total > 0 ? Math.min(100, Math.round((cal.index / cal.total) * 100)) : 0,
  );
  const isActive = $derived(cal.phase !== 'Idle');

  function preventFocus(e: MouseEvent): void {
    e.preventDefault();
  }

  function isEditableElement(target: EventTarget | null): boolean {
    if (!(target instanceof HTMLElement)) return false;
    const tag = target.tagName;
    return tag === 'INPUT' || tag === 'TEXTAREA' || target.isContentEditable;
  }

  function onCaptureKeyDown(e: KeyboardEvent): void {
    if (!open) return;
    if (isEditableElement(document.activeElement) || isEditableElement(e.target)) return;
    // 防止 Space / Enter 同时激活聚焦按钮和 RawInput 抓键造成双跳
    e.preventDefault();
    e.stopPropagation();
  }

  function onBeforeUnload(): void {
    if (isActive) {
      void stopCalibration();
    }
  }

  async function safePauseCapture(): Promise<void> {
    if (inputFocused) return;
    inputFocused = true;
    try {
      const ev = await stepCalibration({ action: 'pause_capture' });
      store.applyCalibrationEvent(ev);
    } catch {
      /* ignore transient errors */
    }
  }

  async function safeResumeCapture(): Promise<void> {
    if (!inputFocused) return;
    inputFocused = false;
    try {
      const ev = await stepCalibration({ action: 'resume_capture' });
      store.applyCalibrationEvent(ev);
    } catch {
      /* ignore transient errors */
    }
  }

  async function boot(): Promise<void> {
    busy = true;
    errorMsg = '';
    lastExport = null;
    manualOpen = false;
    manualLabel = '';
    note = '';
    copied = false;
    verifyInput = '';
    wrongOpen = false;
    wrongActual = '';
    try {
      const ev = await startCalibration('check');
      store.applyCalibrationEvent(ev);
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorStart');
    } finally {
      busy = false;
    }
  }

  async function runStep(payload: Parameters<typeof stepCalibration>[0]): Promise<void> {
    if (busy) return;
    busy = true;
    errorMsg = '';
    try {
      const ev = await stepCalibration(payload);
      store.applyCalibrationEvent(ev);
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorStep');
    } finally {
      busy = false;
    }
  }

  async function submitManualLabel(): Promise<void> {
    const trimmed = manualLabel.trim();
    if (!trimmed) {
      manualOpen = false;
      await safeResumeCapture();
      return;
    }
    manualLabel = '';
    manualOpen = false;
    await runStep({ action: 'label', label: trimmed });
    await safeResumeCapture();
  }

  async function verifyLight(): Promise<void> {
    const target = verifyInput.trim();
    if (!target) return;
    wrongOpen = false;
    wrongActual = '';
    await runStep({ action: 'verify_light', label: target });
  }

  async function verifyClear(): Promise<void> {
    await runStep({ action: 'clear_verify' });
  }

  async function verifyOk(): Promise<void> {
    await runStep({ action: 'verify_ok' });
  }

  async function verifySkip(): Promise<void> {
    await runStep({ action: 'verify_skip' });
  }

  async function submitWrong(): Promise<void> {
    const actual = wrongActual.trim();
    if (!actual) return;
    wrongOpen = false;
    wrongActual = '';
    await runStep({ action: 'verify_wrong', label: actual });
  }

  async function ensureExport(): Promise<CalibrationExportResponse | null> {
    try {
      const res = await exportCalibration(note.trim() || undefined);
      lastExport = res;
      return res;
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorExport');
      return null;
    }
  }

  async function handleCopyMarkdown(): Promise<void> {
    busy = true;
    errorMsg = '';
    try {
      const res = await ensureExport();
      if (!res) return;
      await navigator.clipboard.writeText(res.markdown);
      copied = true;
      store.toast(store.t('calCopied'));
    } catch {
      errorMsg = store.t('calCopyFailed');
    } finally {
      busy = false;
    }
  }

  async function handleDownloadMarkdown(): Promise<void> {
    busy = true;
    errorMsg = '';
    try {
      const res = await ensureExport();
      if (!res) return;
      const blob = new Blob([res.markdown], { type: 'text/markdown;charset=utf-8' });
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = res.fileName;
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
      store.toast(store.t('calDownloaded'));
    } finally {
      busy = false;
    }
  }

  async function closeAndStop(): Promise<void> {
    if (inputFocused) {
      inputFocused = false;
    }
    if (isActive) {
      try {
        const ev = await stopCalibration();
        store.applyCalibrationEvent(ev);
      } catch {
        store.resetCalibrationLocal();
      }
    }
    onclose();
  }

  onMount(() => {
    window.addEventListener('keydown', onCaptureKeyDown, { capture: true });
    window.addEventListener('beforeunload', onBeforeUnload);
    void boot();
  });

  onDestroy(() => {
    window.removeEventListener('keydown', onCaptureKeyDown, { capture: true });
    window.removeEventListener('beforeunload', onBeforeUnload);
    if (isActive) {
      void stopCalibration();
      store.resetCalibrationLocal();
    }
  });
</script>

{#if open}
  <div class="cal-backdrop" role="presentation">
    <div class="cal-dialog card" role="dialog" aria-modal="true" aria-label={store.t('calTitle')}>
      <div class="cal-head">
        <div>
          <h2>{store.t('calTitle')}</h2>
          <p class="set-note">{store.t('calSubtitle')}</p>
        </div>
        <button
          type="button"
          class="set-btn"
          onmousedown={preventFocus}
          onclick={() => void closeAndStop()}
        >{store.t('calClose')}</button>
      </div>

      {#if errorMsg}
        <div class="cal-error">{errorMsg}</div>
      {/if}

      {#if cal.phase === 'ColorCheck' || cal.phase === 'Idle'}
        <div class="cal-body">
          <div class="cal-hero">
            <div class="cal-badge">{store.t('calStep1Badge')}</div>
            <p class="cal-prompt">{store.t('calColorCheckDesc')}</p>
          </div>
          <div class="cal-actions">
            <button type="button" class="set-btn" onmousedown={preventFocus} onclick={() => void closeAndStop()}>
              {store.t('calAllGoodExit')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_verify' })}>
              {store.t('calVerifyBtn')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_sweep', mode: 'unknown' })}>
              {store.t('calSweepUnknown')}
            </button>
            <button type="button" class="set-btn cal-btn-primary" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_sweep', mode: 'all' })}>
              {store.t('calSweepAll')}
            </button>
          </div>
        </div>
      {:else if cal.phase === 'Verify'}
        <div class="cal-body">
          <div class="cal-hero">
            <div class="cal-badge">{store.t('calVerifyBadge')}</div>
            <p class="cal-prompt">{store.t('calVerifyDesc')}</p>
            <p class="set-note">{store.t('calVerifyPrompt')}</p>
          </div>

          <form
            class="cal-manual-row"
            onsubmit={(e) => {
              e.preventDefault();
              void verifyLight();
            }}
          >
            <input
              type="text"
              class="cal-input"
              bind:value={verifyInput}
              placeholder={store.t('calVerifyPlaceholder')}
              onfocus={() => void safePauseCapture()}
              onblur={() => void safeResumeCapture()}
            />
            <button type="submit" class="set-btn cal-btn-primary" disabled={busy} onmousedown={preventFocus}>
              {store.t('calVerifyLight')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void verifyClear()}>
              {store.t('calVerifyClear')}
            </button>
          </form>

          {#if cal.verifyError}
            <div class="cal-error">{cal.verifyError}</div>
          {:else if cal.verifyOffset !== null}
            <div class="cal-verify-lit">
              <span>offset = {cal.verifyOffset}</span>
              {#if cal.verifyExpectedKeyId}
                <span class="cal-offset">{store.t('calVerifyExpected').replace('{key}', cal.verifyExpectedKeyId)}</span>
              {/if}
            </div>
          {/if}

          {#if wrongOpen}
            <form
              class="cal-manual-row"
              onsubmit={(e) => {
                e.preventDefault();
                void submitWrong();
              }}
            >
              <input
                type="text"
                class="cal-input"
                bind:value={wrongActual}
                placeholder={store.t('calVerifyActualPlaceholder')}
                onfocus={() => void safePauseCapture()}
                onblur={() => void safeResumeCapture()}
              />
              <button type="submit" class="set-btn cal-btn-primary" disabled={busy} onmousedown={preventFocus}>
                {store.t('calVerifyWrongConfirm')}
              </button>
              <button
                type="button"
                class="set-btn"
                onmousedown={preventFocus}
                onclick={() => {
                  wrongOpen = false;
                  wrongActual = '';
                  void safeResumeCapture();
                }}
              >{store.t('calVerifyWrongCancel')}</button>
            </form>
          {/if}

          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy || cal.verifyOffset === null} onmousedown={preventFocus} onclick={() => void verifyOk()}>
              {store.t('calVerifyOk')}
            </button>
            <button
              type="button"
              class="set-btn"
              disabled={busy || cal.verifyOffset === null}
              onmousedown={preventFocus}
              onclick={() => {
                wrongOpen = true;
              }}
            >{store.t('calVerifyWrong')}</button>
            <button type="button" class="set-btn" disabled={busy || cal.verifyOffset === null} onmousedown={preventFocus} onclick={() => void verifySkip()}>
              {store.t('calVerifySkip')}
            </button>
          </div>

          <div class="cal-recent">
            <div class="cal-recent-title">{store.t('calVerifyResultsTitle')}</div>
            {#if verifyResults.length === 0}
              <span class="set-note">{store.t('calVerifyEmpty')}</span>
            {:else}
              <div class="cal-verify-table">
                <div class="cal-verify-row cal-verify-head">
                  <span>{store.t('calVerifyTableInput')}</span>
                  <span>{store.t('calVerifyTableOffset')}</span>
                  <span>{store.t('calVerifyTableExpected')}</span>
                  <span>{store.t('calVerifyTableVerdict')}</span>
                  <span>{store.t('calVerifyTableActual')}</span>
                </div>
                {#each verifyResults as item, i (`${item.offset}-${i}`)}
                  <div class="cal-verify-row">
                    <span>{item.input}</span>
                    <span>{item.offset}</span>
                    <span>{item.expectedKeyId ?? '-'}</span>
                    <span>{item.verdict === 'ok' ? store.t('calVerifyVerdictOk') : item.verdict === 'wrong' ? store.t('calVerifyVerdictWrong') : store.t('calVerifyVerdictSkip')}</span>
                    <span>{item.actualLabel ?? '-'}</span>
                  </div>
                {/each}
              </div>
            {/if}
          </div>

          {#if lastExport}
            <div class="set-note">{store.t('calExportReady').replace('{file}', lastExport.fileName)}</div>
          {/if}

          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleCopyMarkdown()}>
              {copied ? store.t('calCopied') : store.t('calCopyMd')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleDownloadMarkdown()}>
              {store.t('calDownloadMd')}
            </button>
          </div>

          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_sweep', mode: 'unknown' })}>
              {store.t('calVerifyToSweep')}
            </button>
            <button type="button" class="set-btn cal-btn-primary" onmousedown={preventFocus} onclick={() => void closeAndStop()}>
              {store.t('calFinishRestore')}
            </button>
          </div>
        </div>
      {:else if cal.phase === 'Sweep'}
        <div class="cal-body">
          <div class="cal-progress-row">
            <span class="cal-badge">{store.t('calStep2Badge')}</span>
            <span class="cal-progress-text">{cal.index} / {cal.total}</span>
            <span class="cal-offset">offset = {cal.currentOffset ?? '-'}</span>
          </div>
          <div class="cal-progress-track">
            <div class="cal-progress-fill" style:width="{progressPct}%"></div>
          </div>

          <div class="cal-hero">
            <p class="cal-prompt-lg">{store.t('calSweepPrompt')}</p>
            {#if cal.capturePaused}
              <p class="set-note">{store.t('calCapturePaused')}</p>
            {/if}
          </div>

          {#if cal.recent.length > 0}
            <div class="cal-recent">
              <div class="cal-recent-title">{store.t('calRecentTitle')}</div>
              <div class="cal-chip-row">
                {#each cal.recent as entry (`${entry.offset}-${entry.label}`)}
                  <span class="cal-chip">#{entry.offset} → {entry.label}</span>
                {/each}
              </div>
            </div>
          {/if}

          {#if manualOpen}
            <form
              class="cal-manual-row"
              onsubmit={(e) => {
                e.preventDefault();
                void submitManualLabel();
              }}
            >
              <input
                type="text"
                class="cal-input"
                bind:value={manualLabel}
                placeholder={store.t('calManualPlaceholder')}
                onfocus={() => void safePauseCapture()}
                onblur={() => void safeResumeCapture()}
              />
              <button type="submit" class="set-btn cal-btn-primary" onmousedown={preventFocus}>
                {store.t('calManualSubmit')}
              </button>
              <button
                type="button"
                class="set-btn"
                onmousedown={preventFocus}
                onclick={() => {
                  manualOpen = false;
                  manualLabel = '';
                  void safeResumeCapture();
                }}
              >{store.t('calCancel')}</button>
            </form>
          {/if}

          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'skip' })}>
              {store.t('calSkip')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'flash' })}>
              {store.t('calFlash')}
            </button>
            <button type="button" class="set-btn" disabled={busy || cal.index <= 0} onmousedown={preventFocus} onclick={() => void runStep({ action: 'back' })}>
              {store.t('calBack')}
            </button>
            <button
              type="button"
              class="set-btn"
              disabled={busy}
              onmousedown={preventFocus}
              onclick={() => {
                manualOpen = !manualOpen;
                if (!manualOpen) void safeResumeCapture();
              }}
            >{store.t('calManualBtn')}</button>
            <button type="button" class="set-btn cal-btn-primary" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_unlit' })}>
              {store.t('calToUnlit')}
            </button>
          </div>
        </div>
      {:else if cal.phase === 'UnlitCapture'}
        <div class="cal-body">
          <div class="cal-progress-row">
            <span class="cal-badge">{store.t('calStep3Badge')}</span>
            <span class="cal-progress-text">{store.t('calCapturedCount').replace('{n}', String(cal.capturedCount))}</span>
          </div>
          <p class="cal-prompt">{store.t('calUnlitPrompt')}</p>

          <div class="cal-chip-row">
            {#if cal.unlitKeys.length === 0}
              <span class="set-note">{store.t('calUnlitEmpty')}</span>
            {:else}
              {#each cal.unlitKeys as item, i (`${item.vk}-${item.extended}-${item.makeCode}`)}
                <span class="cal-chip">
                  <span>{item.label}</span>
                  <button
                    type="button"
                    class="cal-chip-x"
                    aria-label={store.t('calRemoveUnlit')}
                    onmousedown={preventFocus}
                    onclick={() => void runStep({ action: 'remove_unlit', index: i })}
                  >×</button>
                </span>
              {/each}
            {/if}
          </div>

          <textarea
            class="cal-textarea"
            rows="2"
            bind:value={note}
            placeholder={store.t('calNotePlaceholder')}
            onfocus={() => void safePauseCapture()}
            onblur={() => void safeResumeCapture()}
          ></textarea>

          {#if lastExport}
            <div class="set-note">{store.t('calExportReady').replace('{file}', lastExport.fileName)}</div>
          {/if}

          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleCopyMarkdown()}>
              {copied ? store.t('calCopied') : store.t('calCopyMd')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleDownloadMarkdown()}>
              {store.t('calDownloadMd')}
            </button>
            <button type="button" class="set-btn cal-btn-primary" onmousedown={preventFocus} onclick={() => void closeAndStop()}>
              {store.t('calFinishRestore')}
            </button>
          </div>
        </div>
      {/if}
    </div>
  </div>
{/if}

<style>
  .cal-backdrop {
    position: fixed;
    inset: 0;
    z-index: 1200;
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 20px;
    background: rgba(0, 0, 0, 0.56);
    backdrop-filter: blur(6px);
  }
  .cal-dialog {
    width: min(640px, 100%);
    padding: 22px 24px;
    display: flex;
    flex-direction: column;
    gap: 16px;
  }
  .cal-head {
    display: flex;
    align-items: flex-start;
    justify-content: space-between;
    gap: 16px;
  }
  .cal-head h2 {
    margin: 0 0 4px;
    font-size: 1.15rem;
  }
  .cal-body {
    display: flex;
    flex-direction: column;
    gap: 14px;
  }
  .cal-hero {
    padding: 16px;
    border-radius: 12px;
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .cal-badge {
    display: inline-flex;
    align-self: flex-start;
    padding: 3px 10px;
    border-radius: 999px;
    font-size: 0.78rem;
    font-weight: 600;
    background: var(--surface-3, rgba(255, 255, 255, 0.08));
  }
  .cal-prompt {
    margin: 0;
    line-height: 1.5;
  }
  .cal-prompt-lg {
    margin: 0;
    font-size: 1.08rem;
    font-weight: 600;
  }
  .cal-progress-row {
    display: flex;
    align-items: center;
    gap: 12px;
    flex-wrap: wrap;
  }
  .cal-progress-text,
  .cal-offset {
    font-variant-numeric: tabular-nums;
    font-size: 0.9rem;
    opacity: 0.85;
  }
  .cal-progress-track {
    width: 100%;
    height: 6px;
    border-radius: 999px;
    overflow: hidden;
    background: var(--surface-3, rgba(255, 255, 255, 0.1));
  }
  .cal-progress-fill {
    height: 100%;
    background: currentColor;
    opacity: 0.85;
    transition: width 160ms ease;
  }
  .cal-recent-title {
    font-size: 0.82rem;
    opacity: 0.72;
    margin-bottom: 6px;
  }
  .cal-chip-row {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .cal-chip {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 4px 10px;
    border-radius: 999px;
    font-size: 0.84rem;
    background: var(--surface-3, rgba(255, 255, 255, 0.08));
  }
  .cal-chip-x {
    border: 0;
    background: transparent;
    color: inherit;
    cursor: pointer;
    padding: 0 2px;
    font-size: 1rem;
    line-height: 1;
    opacity: 0.75;
  }
  .cal-manual-row {
    display: flex;
    gap: 8px;
    flex-wrap: wrap;
  }
  .cal-input,
  .cal-textarea {
    flex: 1;
    min-width: 200px;
    padding: 8px 12px;
    border-radius: 10px;
    border: 1px solid var(--border, rgba(255, 255, 255, 0.16));
    background: var(--surface-1, transparent);
    color: inherit;
    font: inherit;
  }
  .cal-actions {
    display: flex;
    justify-content: flex-end;
    gap: 8px;
    flex-wrap: wrap;
  }
  .cal-btn-primary {
    font-weight: 600;
  }
  .cal-error {
    padding: 10px 12px;
    border-radius: 10px;
    background: rgba(220, 68, 55, 0.16);
    color: inherit;
    font-size: 0.9rem;
  }
  .cal-verify-lit {
    display: flex;
    gap: 12px;
    flex-wrap: wrap;
    padding: 10px 12px;
    border-radius: 10px;
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
    font-variant-numeric: tabular-nums;
  }
  .cal-verify-table {
    display: flex;
    flex-direction: column;
    gap: 2px;
    font-size: 0.84rem;
  }
  .cal-verify-row {
    display: grid;
    grid-template-columns: 1.2fr 0.8fr 1fr 0.8fr 1.2fr;
    gap: 8px;
    padding: 5px 8px;
    border-radius: 6px;
  }
  .cal-verify-row:nth-child(even) {
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
  }
  .cal-verify-head {
    font-weight: 600;
    opacity: 0.72;
  }
</style>
