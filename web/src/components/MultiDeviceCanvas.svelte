<script lang="ts">
  import DeviceIcon from './DeviceIcon.svelte';
  import { store } from '../lib/store.svelte';
  import type { CoordRect } from '../lib/types';

  type Device = (typeof store.devices)[number];
  interface Box { x: number; y: number; w: number; h: number; }
  interface DragState { key: string; pointerId: number; startX: number; startY: number; ox: number; oy: number; w: number; h: number; moved: boolean; }

  const GRID = 0.25;
  const SNAP = 0.22;

  let canvasEl = $state<HTMLDivElement>();
  let preview = $state<Record<string, Box>>({});
  let drag = $state<DragState | null>(null);
  let draggingKey = $state<string | null>(null);

  const keyboards = $derived(store.canvasKeyboards);
  const visible = $derived(keyboards.length >= 2);
  const primaryKey = $derived(store.primaryDeviceKey ?? keyboards[0]?.deviceKey ?? '');

  function aspectOf(d: Device): number {
    const w = d.layout?.width ?? 0;
    const h = d.layout?.height ?? 0;
    return w > 0 && h > 0 ? w / h : 3.4;
  }
  function isDefault(r: CoordRect): boolean {
    return r.x === 0 && r.y === 0 && r.w === 1 && r.h === 1;
  }
  function displayRectOf(d: Device): Box {
    const r = d.coordRect;
    if (isDefault(r)) return { x: r.x, y: r.y, w: aspectOf(d), h: 1 };
    return { x: r.x, y: r.y, w: r.w, h: r.h };
  }
  function boxOf(d: Device): Box {
    return preview[d.deviceKey] ?? displayRectOf(d);
  }
  const worldW = $derived.by(() => {
    let sum = 0;
    let right = 0;
    for (const d of keyboards) {
      const b = displayRectOf(d);
      sum += b.w;
      right = Math.max(right, b.x + b.w);
    }
    return Math.max(10, sum + 3, right + 1);
  });
  const worldH = $derived.by(() => {
    let sum = 0;
    let bottom = 0;
    for (const d of keyboards) {
      const b = displayRectOf(d);
      sum += b.h;
      bottom = Math.max(bottom, b.y + b.h);
    }
    return Math.max(5, sum + 2, bottom + 1);
  });

  function roleOf(d: Device): string {
    if (d.deviceKey === primaryKey) return store.t('canvasRolePrimary');
    return store.isLinked(d) ? store.t('canvasRoleFollow') : store.t('canvasRoleIndependent');
  }
  function round3(v: number): number {
    return Math.round(v * 1000) / 1000;
  }
  function commitBoxes(overrides: Record<string, Box>): void {
    const rects: Record<string, CoordRect> = {};
    for (const d of keyboards) {
      const b = overrides[d.deviceKey] ?? displayRectOf(d);
      rects[d.deviceKey] = { x: round3(b.x), y: round3(b.y), w: round3(b.w), h: round3(b.h) };
    }
    store.setDeviceCanvasRects(rects);
  }
  function snapValue(v: number, size: number, targets: number[], limit: number): number {
    let best = Math.round(v / GRID) * GRID;
    let bestDist = Infinity;
    for (const t of targets) {
      let d = Math.abs(v - t);
      if (d <= SNAP && d < bestDist) { best = t; bestDist = d; }
      d = Math.abs(v + size - t);
      if (d <= SNAP && d < bestDist) { best = t - size; bestDist = d; }
    }
    return Math.max(0, Math.min(Math.max(0, limit - size), best));
  }

  function onPointerDown(e: PointerEvent, d: Device) {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    const b = displayRectOf(d);
    preview = { [d.deviceKey]: b };
    draggingKey = d.deviceKey;
    drag = {
      key: d.deviceKey, pointerId: e.pointerId,
      startX: e.clientX, startY: e.clientY,
      ox: b.x, oy: b.y, w: b.w, h: b.h, moved: false,
    };
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    e.preventDefault();
  }
  function onPointerMove(e: PointerEvent) {
    const g = drag;
    const el = canvasEl;
    if (!g || e.pointerId !== g.pointerId || !el) return;
    const rect = el.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;
    const dx = (e.clientX - g.startX) * (worldW / rect.width);
    const dy = (e.clientY - g.startY) * (worldH / rect.height);
    if (Math.abs(dx) > 0.001 || Math.abs(dy) > 0.001) g.moved = true;
    const xs = [0, worldW];
    const ys = [0, worldH];
    for (const d of keyboards) {
      if (d.deviceKey === g.key) continue;
      const o = preview[d.deviceKey] ?? displayRectOf(d);
      xs.push(o.x, o.x + o.w);
      ys.push(o.y, o.y + o.h);
    }
    const nx = snapValue(g.ox + dx, g.w, xs, worldW);
    const ny = snapValue(g.oy + dy, g.h, ys, worldH);
    preview = { ...preview, [g.key]: { x: nx, y: ny, w: g.w, h: g.h } };
  }
  function onPointerUp(e: PointerEvent) {
    const g = drag;
    if (!g || e.pointerId !== g.pointerId) return;
    drag = null;
    draggingKey = null;
    if (!g.moved) { preview = {}; return; }
    const overrides = preview;
    preview = {};
    commitBoxes(overrides);
  }
  function onPointerCancel(e: PointerEvent) {
    if (!drag || e.pointerId !== drag.pointerId) return;
    drag = null;
    draggingKey = null;
    preview = {};
  }

  function arrangeSideBySide(): void {
    const boxes: Record<string, Box> = {};
    let x = 0;
    for (const d of keyboards) {
      const w = aspectOf(d);
      boxes[d.deviceKey] = { x, y: 0, w, h: 1 };
      x += w;
    }
    commitBoxes(boxes);
  }
  function arrangeStack(): void {
    const boxes: Record<string, Box> = {};
    let y = 0;
    for (const d of keyboards) {
      boxes[d.deviceKey] = { x: 0, y, w: aspectOf(d), h: 1 };
      y += 1;
    }
    commitBoxes(boxes);
  }
  function resetLayout(): void {
    const boxes: Record<string, Box> = {};
    for (const d of keyboards) boxes[d.deviceKey] = { x: 0, y: 0, w: 1, h: 1 };
    commitBoxes(boxes);
  }
</script>

{#if visible}
  <section class="card set-card mdc-card" aria-label={store.t('canvasTitle')}>
    <div class="mdc-head">
      <h2>{store.t('canvasTitle')}</h2>
      <div class="mdc-actions">
        <button type="button" class="mdc-action" onclick={arrangeSideBySide}>{store.t('canvasArrangeRow')}</button>
        <button type="button" class="mdc-action" onclick={arrangeStack}>{store.t('canvasArrangeStack')}</button>
        <button type="button" class="mdc-action" onclick={resetLayout}>{store.t('canvasReset')}</button>
      </div>
    </div>
    <div class="mdc-stage" bind:this={canvasEl} style={`aspect-ratio: ${worldW} / ${worldH}`}>
      {#each keyboards as d (d.deviceKey)}
        {@const b = boxOf(d)}
        <div
          class="mdc-dev"
          class:is-primary={d.deviceKey === primaryKey}
          class:is-follow={store.isLinked(d)}
          class:is-dragging={draggingKey === d.deviceKey}
          style={`left:${(b.x / worldW) * 100}%;top:${(b.y / worldH) * 100}%;width:${(b.w / worldW) * 100}%;height:${(b.h / worldH) * 100}%;z-index:${draggingKey === d.deviceKey ? 20 : d.zIndex + 1}`}
          role="group"
          aria-label={`${store.deviceLabel(d)} · ${roleOf(d)}`}
          onpointerdown={(e) => onPointerDown(e, d)}
          onpointermove={onPointerMove}
          onpointerup={onPointerUp}
          onpointercancel={onPointerCancel}
        >
          <span class="mdc-dev-icon"><DeviceIcon form={d.capabilities.formFactor} size={15} /></span>
          <span class="mdc-dev-name">{store.deviceLabel(d)}</span>
          <span class="mdc-dev-role">{roleOf(d)}</span>
        </div>
      {/each}
    </div>
  </section>
{/if}
