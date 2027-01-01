<script lang="ts">
  import { onDestroy, onMount } from 'svelte';
  import CustomSelect from './CustomSelect.svelte';
  import {
    exportCalibration,
    fetchCalibrationLayouts,
    importCalibration,
    selectCalibrationLayout,
    startCalibration,
    stepCalibration,
    stopCalibration,
  } from '../lib/api';
  import { CANVAS_W, buildKeys } from '../lib/keyboard';
  import { store } from '../lib/store.svelte';
  import type { CalibrationExportResponse, CalibrationLayoutSummary, Led, Layout } from '../lib/types';

  interface Props {
    open: boolean;
    onclose: () => void;
  }

  let { open, onclose }: Props = $props();

  let busy = $state(false);
  let errorMsg = $state('');
  let statusMsg = $state('');
  let note = $state('');
  let lastExport = $state<CalibrationExportResponse | null>(null);
  let copied = $state(false);
  let inputFocused = $state(false);
  let verifyInput = $state('');
  let candidateInput = $state('');
  let wrongOpen = $state(false);
  let wrongActual = $state('');
  let wrongPick = $state(false);
  let layout = $state<Layout | null>(null);
  let layoutList = $state<CalibrationLayoutSummary[]>([]);
  let layoutImportInput = $state<HTMLInputElement>();
  let calibrationImportInput = $state<HTMLInputElement>();
  let calDeviceKey = $state('');

  const cal = $derived(store.calibration);
  const verifyResults = $derived(cal.verifyResults ?? []);
  const conflicts = $derived(cal.conflicts ?? []);
  const unlitLayoutKeys = $derived(cal.unlitLayoutKeys ?? []);
  const keyOverrides = $derived(cal.keyOverrides ?? {});
  const localOverrides = $derived(cal.localOverrides ?? {});
  const overrideEntries = $derived(Object.entries(keyOverrides));
  const localCount = $derived(Object.keys(localOverrides).length);
  const geo = $derived(buildKeys(layout));
  const ledByIndex = $derived(new Map((layout?.leds ?? []).map((l) => [l.index, l])));
  const isActive = $derived(cal.phase !== 'Idle');
  const isLayoutSweep = $derived(cal.phase === 'Sweep' && cal.mode === 'layout');
  const layoutLocked = $derived(busy || cal.phase === 'Verify' || cal.phase === 'Sweep');
  const boardClickable = $derived(
    cal.phase === 'ColorCheck' || cal.phase === 'Idle' || cal.phase === 'Verify' || cal.phase === 'Result' || wrongPick || wrongOpen,
  );
  const progressPct = $derived(
    cal.total > 0 ? Math.min(100, Math.round((cal.index / cal.total) * 100)) : 0,
  );
  const currentLayoutId = $derived(cal.layoutId ?? layout?.id ?? '');
  const layoutOptions = $derived.by(() => {
    const list = layoutList.map((l) => ({
      value: l.id,
      label: l.name && l.name !== l.id ? `${l.name} (${l.id})` : l.id,
    }));
    if (currentLayoutId && !list.some((o) => o.value === currentLayoutId)) {
      const name = layout?.name && layout.name !== currentLayoutId ? `${layout.name} (${currentLayoutId})` : currentLayoutId;
      list.unshift({ value: currentLayoutId, label: name });
    }
    return list;
  });
  const unlitSet = $derived(new Set(unlitLayoutKeys.map((u) => u.keyId)));
  const conflictKeySet = $derived.by(() => {
    const set = new Set<string>();
    for (const c of conflicts) {
      if (c.expectedKeyId) set.add(c.expectedKeyId);
      if (c.actualKeyId) set.add(c.actualKeyId);
    }
    return set;
  });
  const confirmedSet = $derived(new Set(Object.keys(keyOverrides)));

  function preventFocus(e: MouseEvent): void {
    e.preventDefault();
  }

  // 挂到 body，避免被设置页 view-enter 的层叠上下文困在顶栏下方
  function portal(node: HTMLElement) {
    document.body.appendChild(node);
    return {
      destroy() {
        node.remove();
      },
    };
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
      void stopCalibration(calDeviceKey || undefined);
    }
  }

  async function safePauseCapture(): Promise<void> {
    if (inputFocused) return;
    inputFocused = true;
    try {
      const ev = await stepCalibration({ action: 'pause_capture' }, calDeviceKey || undefined);
      store.applyCalibrationEvent(ev);
    } catch {
      /* ignore transient errors */
    }
  }

  async function safeResumeCapture(): Promise<void> {
    if (!inputFocused) return;
    inputFocused = false;
    try {
      const ev = await stepCalibration({ action: 'resume_capture' }, calDeviceKey || undefined);
      store.applyCalibrationEvent(ev);
    } catch {
      /* ignore transient errors */
    }
  }

  function resetInteraction(): void {
    verifyInput = '';
    candidateInput = '';
    wrongOpen = false;
    wrongActual = '';
    wrongPick = false;
    statusMsg = '';
    lastExport = null;
    copied = false;
  }

  async function boot(): Promise<void> {
    busy = true;
    errorMsg = '';
    resetInteraction();
    note = '';
    layout = store.layout;
    calDeviceKey = store.activeDeviceKey;
    try {
      const [ev, list] = await Promise.all([
        startCalibration('check', calDeviceKey || undefined),
        fetchCalibrationLayouts().catch(() => [] as CalibrationLayoutSummary[]),
      ]);
      store.applyCalibrationEvent(ev);
      layoutList = list;
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorStart');
    } finally {
      busy = false;
    }
  }

  async function runStep(payload: Parameters<typeof stepCalibration>[0]): Promise<boolean> {
    if (busy) return false;
    busy = true;
    errorMsg = '';
    statusMsg = '';
    try {
      const ev = await stepCalibration(payload, calDeviceKey || undefined);
      store.applyCalibrationEvent(ev);
      return true;
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorStep');
      return false;
    } finally {
      busy = false;
    }
  }

  async function switchLayout(layoutId: string): Promise<void> {
    if (!layoutId || layoutLocked) return;
    if (layoutId === currentLayoutId) return;
    busy = true;
    errorMsg = '';
    try {
      const res = await selectCalibrationLayout({ layoutId, deviceKey: calDeviceKey || undefined });
      layout = res.layout;
      store.applyCalibrationEvent(res.event);
      resetInteraction();
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorLayout');
    } finally {
      busy = false;
    }
  }

  async function importLayoutFile(e: Event): Promise<void> {
    const inp = e.currentTarget as HTMLInputElement;
    const file = inp.files?.[0];
    if (!file) return;
    const text = await file.text();
    inp.value = '';
    if (busy) return;
    busy = true;
    errorMsg = '';
    try {
      const res = await selectCalibrationLayout({ layoutJson: text, deviceKey: calDeviceKey || undefined });
      layout = res.layout;
      store.applyCalibrationEvent(res.event);
      if (!layoutList.some((l) => l.id === res.layout.id)) {
        layoutList = [...layoutList, { id: res.layout.id, name: res.layout.name }];
      }
      resetInteraction();
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorLayout');
    } finally {
      busy = false;
    }
  }

  async function importCalibrationFile(e: Event): Promise<void> {
    const inp = e.currentTarget as HTMLInputElement;
    const file = inp.files?.[0];
    if (!file) return;
    const text = await file.text();
    inp.value = '';
    if (busy) return;
    busy = true;
    errorMsg = '';
    try {
      const res = await importCalibration(text, calDeviceKey || undefined);
      store.applyCalibrationEvent(res.event);
      store.toast(store.t('calImportDone').replace('{count}', String(res.importedCount)));
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorImport');
    } finally {
      busy = false;
    }
  }

  async function verifyById(keyId: string): Promise<void> {
    if (busy) return;
    errorMsg = '';
    wrongOpen = false;
    wrongActual = '';
    if (store.calibration.phase !== 'Verify') {
      const ok = await runStep({ action: 'to_verify' });
      if (!ok || (store.calibration.phase as string) !== 'Verify') return;
    }
    await runStep({ action: 'verify_light', label: keyId });
  }

  async function onKeyClick(led: Led): Promise<void> {
    if (busy) return;
    if (wrongPick) {
      wrongPick = false;
      wrongActual = '';
      await runStep({ action: 'layout_wrong', label: led.id });
      return;
    }
    if (wrongOpen) {
      wrongActual = led.id;
      await submitWrong();
      return;
    }
    if (cal.phase === 'ColorCheck' || cal.phase === 'Idle' || cal.phase === 'Verify' || cal.phase === 'Result') {
      await verifyById(led.id);
    }
  }

  async function verifyLight(): Promise<void> {
    const target = verifyInput.trim();
    if (!target) return;
    wrongOpen = false;
    wrongActual = '';
    await runStep({ action: 'verify_light', label: target });
  }

  async function verifyCandidate(): Promise<void> {
    const slot = candidateInput.trim();
    if (!slot) return;
    wrongOpen = false;
    wrongActual = '';
    await runStep({ action: 'verify_candidate', label: slot });
  }

  async function verifyStep(delta: number): Promise<void> {
    await runStep({ action: 'verify_step', label: String(delta) });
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
    await safeResumeCapture();
    await runStep({ action: 'verify_wrong', label: actual });
  }

  async function layoutOk(): Promise<void> {
    wrongPick = false;
    wrongActual = '';
    await runStep({ action: 'layout_ok' });
  }

  async function layoutUnlit(): Promise<void> {
    wrongPick = false;
    wrongActual = '';
    await runStep({ action: 'layout_unlit' });
  }

  async function submitLayoutWrong(): Promise<void> {
    const actual = wrongActual.trim();
    if (!actual) return;
    wrongPick = false;
    wrongActual = '';
    await safeResumeCapture();
    await runStep({ action: 'layout_wrong', label: actual });
  }

  async function applyLocal(): Promise<void> {
    if (busy) return;
    busy = true;
    errorMsg = '';
    statusMsg = '';
    try {
      const ev = await stepCalibration({ action: 'apply_overrides' }, calDeviceKey || undefined);
      store.applyCalibrationEvent(ev);
      statusMsg = store.t('calApplyDone');
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorApply');
    } finally {
      busy = false;
    }
  }

  async function restoreDefaults(): Promise<void> {
    if (busy) return;
    busy = true;
    errorMsg = '';
    statusMsg = '';
    try {
      const ev = await stepCalibration({ action: 'restore_defaults' }, calDeviceKey || undefined);
      store.applyCalibrationEvent(ev);
      statusMsg = store.t('calRestoreDone');
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : store.t('calErrorRestore');
    } finally {
      busy = false;
    }
  }

  async function ensureExport(): Promise<CalibrationExportResponse | null> {
    try {
      const res = await exportCalibration(note.trim() || undefined, calDeviceKey || undefined);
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
      downloadFile(res.markdown, 'text/markdown;charset=utf-8', res.fileName);
      store.toast(store.t('calDownloaded'));
    } finally {
      busy = false;
    }
  }

  async function handleDownloadPatch(): Promise<void> {
    busy = true;
    errorMsg = '';
    try {
      const res = await ensureExport();
      if (!res) return;
      const name = res.fileName.replace(/\.md$/i, '.json');
      downloadFile(res.calibrationJson, 'application/json;charset=utf-8', name);
      store.toast(store.t('calJsonDownloaded'));
    } finally {
      busy = false;
    }
  }

  function downloadFile(content: string, type: string, fileName: string): void {
    const blob = new Blob([content], { type });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = fileName;
    document.body.appendChild(a);
    a.click();
    a.remove();
    URL.revokeObjectURL(url);
  }

  async function closeAndStop(): Promise<void> {
    if (inputFocused) {
      inputFocused = false;
    }
    if (isActive) {
      try {
        const ev = await stopCalibration(calDeviceKey || undefined);
        store.applyCalibrationEvent(ev);
      } catch {
        store.resetCalibrationLocal();
      }
    }
    onclose();
  }

  function keyClass(led: Led): string {
    const cls: string[] = [];
    if (cal.phase === 'Sweep' && cal.currentKeyId === led.id) cls.push('is-current');
    if (cal.phase === 'Verify' && (cal.verifyExpectedKeyId === led.id || cal.verifyInput === led.id)) cls.push('is-selected');
    if (conflictKeySet.has(led.id)) cls.push('is-conflict');
    else if (unlitSet.has(led.id)) cls.push('is-unlit');
    else if (confirmedSet.has(led.id)) cls.push('is-confirmed');
    return cls.join(' ');
  }

  function conflictKindLabel(kind: string): string {
    return kind === 'duplicate_binding' ? store.t('calConflictDuplicate') : store.t('calConflictSlot');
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
      void stopCalibration(calDeviceKey || undefined);
      store.resetCalibrationLocal();
    }
  });
</script>

{#snippet board()}
  {#if layout}
    <div class="cal-board-wrap">
      <svg
        class="cal-board"
        class:is-pickable={boardClickable}
        viewBox={`0 0 ${CANVAS_W} ${geo.height}`}
        role="img"
        aria-label={store.t('calBoardAria')}
      >
        {#each geo.keys as k (k.idx)}
          {@const led = ledByIndex.get(k.idx)}
          {#if led}
            <g
              class="cal-key {keyClass(led)}"
              role="button"
              tabindex={boardClickable ? 0 : -1}
              onclick={() => void onKeyClick(led)}
              onkeydown={(e) => {
                if (e.key === 'Enter' || e.key === ' ') {
                  e.preventDefault();
                  void onKeyClick(led);
                }
              }}
            >
              <rect x={k.x} y={k.y} width={k.w} height={k.h} rx={Math.max(2, Math.min(k.w, k.h) * 0.22)} />
              {#if k.w >= 40}
                <text x={k.cx} y={k.cy} dominant-baseline="central" text-anchor="middle">{k.label}</text>
              {/if}
              <title>{led.label || led.id} · {led.id}</title>
            </g>
          {/if}
        {/each}
      </svg>
    </div>
  {/if}
{/snippet}

{#if open}
  <div class="cal-backdrop" role="presentation" use:portal>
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

      <div class="cal-layout-bar">
        <span class="cal-layout-label">{store.t('calLayoutLabel')}</span>
        <div class="cal-layout-select">
          <CustomSelect
            compact
            value={currentLayoutId}
            disabled={layoutLocked}
            ariaLabel={store.t('calLayoutLabel')}
            options={layoutOptions}
            onchange={(v) => void switchLayout(v)}
          />
        </div>
        <button
          type="button"
          class="set-btn"
          disabled={layoutLocked}
          onmousedown={preventFocus}
          onclick={() => layoutImportInput?.click()}
        >{store.t('calLayoutImport')}</button>
        <input type="file" bind:this={layoutImportInput} accept="application/json,.json" hidden onchange={importLayoutFile} />
        <button
          type="button"
          class="set-btn"
          disabled={busy || !calDeviceKey}
          onmousedown={preventFocus}
          onclick={() => calibrationImportInput?.click()}
        >{store.t('calImportJson')}</button>
        <input type="file" bind:this={calibrationImportInput} accept="application/json,.json" hidden onchange={importCalibrationFile} />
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
          {@render board()}
        </div>
        <div class="cal-foot">
          <div class="cal-actions">
            <button type="button" class="set-btn" onmousedown={preventFocus} onclick={() => void closeAndStop()}>
              {store.t('calAllGoodExit')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_verify' })}>
              {store.t('calVerifyBtn')}
            </button>
            <button type="button" class="set-btn primary" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_sweep', mode: 'layout' })}>
              {store.t('calSweepLayout')}
            </button>
          </div>
        </div>
      {:else if cal.phase === 'Verify'}
        <div class="cal-body">
          <div class="cal-hero">
            <div class="cal-badge">{store.t('calVerifyBadge')}</div>
            <p class="cal-prompt">{store.t('calVerifyDesc')}</p>
          </div>

          {@render board()}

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
            <button type="submit" class="set-btn primary" disabled={busy} onmousedown={preventFocus}>
              {store.t('calVerifyLight')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void verifyClear()}>
              {store.t('calVerifyClear')}
            </button>
          </form>

          <form
            class="cal-manual-row"
            onsubmit={(e) => {
              e.preventDefault();
              void verifyCandidate();
            }}
          >
            <input
              type="text"
              class="cal-input"
              bind:value={candidateInput}
              placeholder={store.t('calVerifyCandidatePlaceholder')}
              onfocus={() => void safePauseCapture()}
              onblur={() => void safeResumeCapture()}
            />
            <button type="submit" class="set-btn" disabled={busy} onmousedown={preventFocus}>
              {store.t('calVerifyCandidateApply')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void verifyStep(-1)}>
              {store.t('calVerifyStepPrev')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void verifyStep(1)}>
              {store.t('calVerifyStepNext')}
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
            <div class="cal-pick-hint">{store.t('calVerifyWrongPickHint')}</div>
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
              <button type="submit" class="set-btn primary" disabled={busy} onmousedown={preventFocus}>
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

        </div>
        <div class="cal-foot">
          <div class="cal-actions">
            <button type="button" class="set-btn primary" disabled={busy || cal.verifyOffset === null} onmousedown={preventFocus} onclick={() => void verifyOk()}>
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
          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleCopyMarkdown()}>
              {copied ? store.t('calCopied') : store.t('calCopyMd')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleDownloadMarkdown()}>
              {store.t('calDownloadMd')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'to_sweep', mode: 'layout' })}>
              {store.t('calSweepLayout')}
            </button>
          </div>
        </div>
      {:else if cal.phase === 'Sweep'}
        <div class="cal-body">
          <div class="cal-progress-row">
            <span class="cal-badge">{store.t('calStep2Badge')}</span>
            <span class="cal-progress-text">{cal.index} / {cal.total}</span>
            {#if isLayoutSweep && (cal.currentKeyLabel || cal.currentKeyId)}
              <span class="cal-offset">{store.t('calCurrentKey')}：{cal.currentKeyLabel || cal.currentKeyId}</span>
            {/if}
            <span class="cal-offset">offset = {cal.currentOffset ?? '-'}</span>
          </div>
          <div class="cal-progress-track">
            <div class="cal-progress-fill" style:width="{progressPct}%"></div>
          </div>

          {@render board()}

          <div class="cal-hero">
            <p class="cal-prompt-lg">{store.t('calSweepLayoutPrompt')}</p>
            <p class="set-note">{store.t('calSweepLayoutNote')}</p>
            {#if isLayoutSweep && (cal.currentKeyId === 'Fn' || cal.currentKeyLabel === 'Fn')}
              <p class="set-note">{store.t('calFnNote')}</p>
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

          {#if wrongPick}
            <div class="cal-pick-hint">{store.t('calLayoutWrongPrompt')}</div>
            <form
              class="cal-manual-row"
              onsubmit={(e) => {
                e.preventDefault();
                void submitLayoutWrong();
              }}
            >
              <input
                type="text"
                class="cal-input"
                bind:value={wrongActual}
                placeholder={store.t('calLayoutWrongInput')}
                onfocus={() => void safePauseCapture()}
                onblur={() => void safeResumeCapture()}
              />
              <button type="submit" class="set-btn primary" disabled={busy} onmousedown={preventFocus}>
                {store.t('calLayoutWrongConfirm')}
              </button>
              <button
                type="button"
                class="set-btn"
                onmousedown={preventFocus}
                onclick={() => {
                  wrongPick = false;
                  wrongActual = '';
                  void safeResumeCapture();
                }}
              >{store.t('calCancel')}</button>
            </form>
          {/if}

        </div>
        <div class="cal-foot">
          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy || cal.index <= 0} onmousedown={preventFocus} onclick={() => void runStep({ action: 'back' })}>
              {store.t('calBack')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'flash' })}>
              {store.t('calFlash')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void layoutUnlit()}>
              {store.t('calLayoutUnlit')}
            </button>
            <button
              type="button"
              class="set-btn"
              disabled={busy}
              onmousedown={preventFocus}
              onclick={() => {
                wrongPick = !wrongPick;
                wrongActual = '';
              }}
            >{store.t('calLayoutWrong')}</button>
            <button type="button" class="set-btn primary" disabled={busy} onmousedown={preventFocus} onclick={() => void layoutOk()}>
              {store.t('calLayoutOk')}
            </button>
          </div>
        </div>
      {:else if cal.phase === 'Result'}
        <div class="cal-body">
          <div class="cal-hero">
            <div class="cal-badge">{store.t('calResultBadge')}</div>
            <p class="cal-prompt-lg">{store.t('calResultDone')}</p>
          </div>

          {@render board()}

          <div class="cal-stats">
            <div class="cal-stat">
              <span class="cal-stat-val">{overrideEntries.length}</span>
              <span class="cal-stat-label">{store.t('calResultConfirmed')}</span>
            </div>
            <div class="cal-stat">
              <span class="cal-stat-val">{conflicts.length}</span>
              <span class="cal-stat-label">{store.t('calResultConflicts')}</span>
            </div>
            <div class="cal-stat">
              <span class="cal-stat-val">{unlitLayoutKeys.length}</span>
              <span class="cal-stat-label">{store.t('calResultUnlit')}</span>
            </div>
            <div class="cal-stat">
              <span class="cal-stat-val">{localCount}</span>
              <span class="cal-stat-label">{store.t('calResultLocal')}</span>
            </div>
          </div>

          <div class="cal-recent">
            <div class="cal-recent-title">{store.t('calResultOverridesTitle')}</div>
            {#if overrideEntries.length === 0}
              <span class="set-note">—</span>
            {:else}
              <div class="cal-chip-row">
                {#each overrideEntries as [keyId, offset] (`${keyId}-${offset}`)}
                  <span class="cal-chip">{keyId} → {offset}</span>
                {/each}
              </div>
            {/if}
          </div>

          <div class="cal-recent">
            <div class="cal-recent-title">{store.t('calResultConflicts')}</div>
            {#if conflicts.length === 0}
              <span class="set-note">{store.t('calResultNoConflicts')}</span>
            {:else}
              <div class="cal-chip-row">
                {#each conflicts as item, i (`${item.kind}-${item.offset}-${i}`)}
                  <span class="cal-chip is-danger">{conflictKindLabel(item.kind)} · {item.detail}</span>
                {/each}
              </div>
            {/if}
          </div>

          <div class="cal-recent">
            <div class="cal-recent-title">{store.t('calResultUnlit')}</div>
            {#if unlitLayoutKeys.length === 0}
              <span class="set-note">{store.t('calResultNoUnlit')}</span>
            {:else}
              <div class="cal-chip-row">
                {#each unlitLayoutKeys as item (`${item.keyId}-${item.offset}`)}
                  <span class="cal-chip is-danger">{item.label || item.keyId} ({item.keyId})</span>
                {/each}
              </div>
              {#if unlitLayoutKeys.some((item) => item.keyId === 'Fn')}
                <p class="set-note">{store.t('calFnNote')}</p>
              {/if}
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

          {#if statusMsg}<p class="set-note">{statusMsg}</p>{/if}
          {#if lastExport}
            <div class="set-note">{store.t('calExportReady').replace('{file}', lastExport.fileName)}</div>
          {/if}

        </div>
        <div class="cal-foot">
          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void runStep({ action: 'back' })}>
              {store.t('calBackToCalibrate')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void restoreDefaults()}>
              {store.t('calRestoreDefault')}
            </button>
            <button type="button" class="set-btn primary" disabled={busy} onmousedown={preventFocus} onclick={() => void applyLocal()}>
              {store.t('calApplyLocal')}
            </button>
          </div>
          <div class="cal-actions">
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleDownloadPatch()}>
              {store.t('calExportJson')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleCopyMarkdown()}>
              {copied ? store.t('calCopied') : store.t('calCopyMd')}
            </button>
            <button type="button" class="set-btn" disabled={busy} onmousedown={preventFocus} onclick={() => void handleDownloadMarkdown()}>
              {store.t('calDownloadMd')}
            </button>
            <button type="button" class="set-btn" onmousedown={preventFocus} onclick={() => void closeAndStop()}>
              {store.t('calFinish')}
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
    z-index: 2000;
    height: 100dvh;
    display: flex;
    align-items: center;
    justify-content: center;
    padding: 24px;
    overflow: hidden;
    background: rgba(0, 0, 0, 0.56);
    backdrop-filter: blur(6px);
  }
  .cal-dialog {
    width: min(820px, 100%);
    max-height: calc(100dvh - 48px);
    padding: 22px 24px;
    display: flex;
    flex-direction: column;
    gap: 16px;
    overflow: visible;
  }
  .cal-head {
    flex-shrink: 0;
    display: flex;
    align-items: flex-start;
    justify-content: space-between;
    gap: 16px;
  }
  .cal-head h2 {
    margin: 0 0 4px;
    font-size: var(--text-section);
  }
  .cal-layout-bar {
    flex-shrink: 0;
    display: flex;
    align-items: center;
    gap: 10px;
    flex-wrap: wrap;
  }
  .cal-layout-label {
    font-size: var(--text-body);
    color: var(--muted);
  }
  .cal-layout-select {
    width: 240px;
    max-width: 100%;
  }
  .cal-body {
    flex: 1 1 auto;
    min-height: 0;
    overflow-y: auto;
    overscroll-behavior: contain;
    display: flex;
    flex-direction: column;
    gap: 14px;
    padding-right: 4px;
  }
  .cal-foot {
    flex-shrink: 0;
    display: flex;
    flex-direction: column;
    gap: 8px;
    padding-top: 2px;
  }
  .cal-board-wrap {
    border-radius: var(--radius-card-sm);
    border: 1px solid var(--line);
    background: var(--surface-subtle);
    padding: 10px;
  }
  .cal-board {
    display: block;
    width: 100%;
    height: auto;
    user-select: none;
  }
  .cal-key rect {
    fill: var(--surface);
    stroke: var(--line);
    stroke-width: 1.5;
    transition: fill 140ms var(--ease-out), stroke 140ms var(--ease-out);
  }
  .cal-key text {
    font-size: var(--text-section);
    font-family: inherit;
    fill: var(--muted);
    pointer-events: none;
    user-select: none;
  }
  .cal-board.is-pickable .cal-key {
    cursor: pointer;
  }
  .cal-board.is-pickable .cal-key:hover rect {
    stroke: var(--accent-strong);
  }
  .cal-key.is-confirmed rect {
    fill: color-mix(in srgb, var(--accent) 20%, var(--surface));
    stroke: color-mix(in srgb, var(--accent-strong) 45%, var(--line));
  }
  .cal-key.is-selected rect,
  .cal-key.is-current rect {
    fill: var(--accent-container);
    stroke: var(--accent-strong);
  }
  .cal-key.is-selected text,
  .cal-key.is-current text {
    fill: var(--on-accent-container);
  }
  .cal-key.is-unlit rect {
    fill: transparent;
    stroke: var(--muted);
    stroke-dasharray: 5 4;
    opacity: 0.7;
  }
  .cal-key.is-conflict rect {
    fill: var(--danger-bg);
    stroke: var(--danger);
  }
  .cal-key.is-conflict text {
    fill: var(--danger);
  }
  .cal-hero {
    padding: 16px;
    border-radius: var(--radius-control);
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .cal-badge {
    display: inline-flex;
    align-self: flex-start;
    padding: 3px 10px;
    border-radius: var(--radius-pill);
    font-size: var(--text-caption);
    font-weight: 600;
    background: var(--surface-3, rgba(255, 255, 255, 0.08));
  }
  .cal-prompt {
    margin: 0;
    line-height: 1.5;
  }
  .cal-prompt-lg {
    margin: 0;
    font-size: var(--text-section);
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
    font-size: var(--text-body);
    opacity: 0.85;
  }
  .cal-progress-track {
    width: 100%;
    height: 6px;
    border-radius: var(--radius-pill);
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
    font-size: var(--text-meta);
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
    border-radius: var(--radius-pill);
    font-size: var(--text-meta);
    background: var(--surface-3, rgba(255, 255, 255, 0.08));
  }
  .cal-chip.is-danger {
    background: var(--danger-bg);
    color: var(--danger);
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
    border-radius: var(--radius-control);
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
  .cal-error {
    flex-shrink: 0;
    padding: 10px 12px;
    border-radius: var(--radius-control);
    background: rgba(220, 68, 55, 0.16);
    color: inherit;
    font-size: var(--text-body);
  }
  .cal-pick-hint {
    padding: 10px 12px;
    border-radius: var(--radius-control);
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
    font-size: var(--text-body);
  }
  .cal-verify-lit {
    display: flex;
    gap: 12px;
    flex-wrap: wrap;
    padding: 10px 12px;
    border-radius: var(--radius-control);
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
    font-variant-numeric: tabular-nums;
  }
  .cal-verify-table {
    display: flex;
    flex-direction: column;
    gap: 2px;
    font-size: var(--text-meta);
  }
  .cal-verify-row {
    display: grid;
    grid-template-columns: 1.2fr 0.8fr 1fr 0.8fr 1.2fr;
    gap: 8px;
    padding: 5px 8px;
    border-radius: var(--radius-chip);
  }
  .cal-verify-row:nth-child(even) {
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
  }
  .cal-verify-head {
    font-weight: 600;
    opacity: 0.72;
  }
  .cal-stats {
    display: grid;
    grid-template-columns: repeat(4, minmax(0, 1fr));
    gap: 10px;
  }
  .cal-stat {
    display: flex;
    flex-direction: column;
    gap: 4px;
    padding: 12px;
    border-radius: var(--radius-control);
    background: var(--surface-2, rgba(255, 255, 255, 0.04));
  }
  .cal-stat-val {
    font-size: var(--text-section);
    font-weight: 600;
    font-variant-numeric: tabular-nums;
  }
  .cal-stat-label {
    font-size: var(--text-caption);
    color: var(--muted);
  }
  @media (max-width: 749px) {
    .cal-stats {
      grid-template-columns: repeat(2, minmax(0, 1fr));
    }
  }
</style>
