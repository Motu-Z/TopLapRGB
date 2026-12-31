<script lang="ts">
  import { onMount } from 'svelte';
  import { CANVAS_W } from '../lib/keyboard';
  import { isSimplifiedCaps } from '../lib/meta';
  import { getFrame, getSeq } from '../lib/frame';
  import { store } from '../lib/store.svelte';
  import type { KeyGeom } from '../lib/types';

  let { mode = 'board' }: { mode?: 'board' | 'avatar' } = $props();

  let canvasEl = $state<HTMLCanvasElement>();
  type DragState =
    | { kind: 'paint'; pointerId: number; erase: boolean }
    | { kind: 'mask-click'; pointerId: number; add: boolean; keyIdx: number; startClientX: number; startClientY: number; startX: number; startY: number }
    | { kind: 'mask-marquee'; pointerId: number; add: boolean; startX: number; startY: number; curX: number; curY: number; base: Set<number> };
  let dragging: DragState | null = null;
  let lastIdx = -1;
  let held = -1;

  const DRAG_THRESHOLD = 5;

  function hexRgb(hex: string): [number, number, number] | null {
    const m = /^#?([0-9a-f]{6})/i.exec((hex || '').trim());
    if (!m) return null;
    return [parseInt(m[1].slice(0, 2), 16), parseInt(m[1].slice(2, 4), 16), parseInt(m[1].slice(4, 6), 16)];
  }

  function geomRect(k: KeyGeom) {
    return {
      x: k.x,
      y: k.y,
      w: Math.max(4, k.w),
      h: Math.max(4, k.h),
    };
  }

  function hitKey(e: PointerEvent): KeyGeom | undefined {
    if (!canvasEl || !store.keys.length) return undefined;
    const r = canvasEl.getBoundingClientRect();
    if (!r.width || !r.height) return undefined;
    const px = ((e.clientX - r.left) / r.width) * canvasEl.width;
    const py = ((e.clientY - r.top) / r.height) * canvasEl.height;
    for (const k of store.keys) {
      if (px >= k.x && px <= k.x + k.w && py >= k.y && py <= k.y + k.h) return k;
    }
    return undefined;
  }

  function releaseHeld() {
    if (held >= 0) {
      const idx = held;
      held = -1;
      store.triggerKey(idx, false);
    }
  }

  function canvasPoint(e: PointerEvent) {
    const r = canvasEl!.getBoundingClientRect();
    return {
      x: ((e.clientX - r.left) / r.width) * canvasEl!.width,
      y: ((e.clientY - r.top) / r.height) * canvasEl!.height,
    };
  }

  function marqueeBounds() {
    if (dragging?.kind !== 'mask-marquee') return null;
    const d = dragging;
    const x1 = Math.max(0, Math.min(canvasEl?.width ?? 0, Math.min(d.startX, d.curX)));
    const y1 = Math.max(0, Math.min(canvasEl?.height ?? 0, Math.min(d.startY, d.curY)));
    const x2 = Math.max(0, Math.min(canvasEl?.width ?? 0, Math.max(d.startX, d.curX)));
    const y2 = Math.max(0, Math.min(canvasEl?.height ?? 0, Math.max(d.startY, d.curY)));
    return { x: x1, y: y1, w: x2 - x1, h: y2 - y1 };
  }

  function applyMarquee() {
    if (dragging?.kind !== 'mask-marquee') return;
    const d = dragging;
    const b = marqueeBounds();
    if (!b) return;
    const next = new Set(d.base);
    for (const k of store.keys) {
      const r = geomRect(k);
      const hit = r.x < b.x + b.w && r.x + r.w > b.x && r.y < b.y + b.h && r.y + r.h > b.y;
      if (!hit) continue;
      if (d.add) next.add(k.idx);
      else next.delete(k.idx);
    }
    store.setMaskIndices(next);
  }

  function finishPointer(commitClick: boolean) {
    const d = dragging;
    if (commitClick && d?.kind === 'mask-click' && d.keyIdx >= 0) store.toggleMaskKey(d.keyIdx);
    dragging = null;
    lastIdx = -1;
    releaseHeld();
    if (d && canvasEl) {
      try {
        if (canvasEl.hasPointerCapture(d.pointerId)) canvasEl.releasePointerCapture(d.pointerId);
      } catch {
        /* ignore */
      }
    }
  }

  function onPointerDown(e: PointerEvent) {
    if (dragging) return;
    if (!canvasEl) return;
    if (mode === 'avatar') return;
    if (!store.fwPaintActive && isSimplifiedCaps(store.active?.capabilities)) return;
    // Mouse: only primary / secondary buttons.
    if (e.pointerType === 'mouse' && e.button !== 0 && e.button !== 2) return;
    const k = hitKey(e);
    try {
      canvasEl.setPointerCapture(e.pointerId);
    } catch {
      /* ignore */
    }
    lastIdx = k ? k.idx : -1;
    if (store.fwPaintActive) {
      if (!k) return;
      const erase = e.button === 2 || e.altKey || store.erase;
      store.paintKey(k.idx, erase);
      dragging = { kind: 'paint', pointerId: e.pointerId, erase };
      return;
    }
    const m = store.boardMode;
    if (m === 'trigger') {
      if (!k || e.button === 2) return;
      releaseHeld();
      held = k.idx;
      store.triggerKey(k.idx, true);
      return;
    }
    if (m === 'mask') {
      const layer = store.selectedLayer;
      if (!layer || !store.canMask()) return;
      const pt = canvasPoint(e);
      dragging = {
        kind: 'mask-click',
        pointerId: e.pointerId,
        add: !(e.button === 2 || e.altKey),
        keyIdx: k ? k.idx : -1,
        startClientX: e.clientX,
        startClientY: e.clientY,
        startX: pt.x,
        startY: pt.y,
      };
      return;
    }
    if (!k) return;
    const erase = e.button === 2 || e.altKey || store.erase;
    store.paintKey(k.idx, erase);
    dragging = { kind: 'paint', pointerId: e.pointerId, erase };
  }

  function onPointerMove(e: PointerEvent) {
    const d = dragging;
    if (!d || e.pointerId !== d.pointerId) return;
    if (d.kind === 'mask-click') {
      if (Math.hypot(e.clientX - d.startClientX, e.clientY - d.startClientY) < DRAG_THRESHOLD) return;
      const layer = store.selectedLayer;
      if (!layer || !store.canMask()) {
        finishPointer(false);
        return;
      }
      const base = new Set(layer.mask ?? store.keys.map((k) => k.idx));
      const pt = canvasPoint(e);
      dragging = {
        kind: 'mask-marquee',
        pointerId: d.pointerId,
        add: d.add,
        startX: d.startX,
        startY: d.startY,
        curX: pt.x,
        curY: pt.y,
        base,
      };
      applyMarquee();
      return;
    }
    if (d.kind === 'mask-marquee') {
      const pt = canvasPoint(e);
      d.curX = pt.x;
      d.curY = pt.y;
      applyMarquee();
      return;
    }
    const k = hitKey(e);
    if (!k || k.idx === lastIdx) return;
    lastIdx = k.idx;
    store.paintKey(k.idx, d.erase);
  }

  function onPointerUp(e: PointerEvent) {
    if (dragging && e.pointerId !== dragging.pointerId) return;
    finishPointer(true);
  }

  function onPointerCancel(e: PointerEvent) {
    if (dragging && e.pointerId !== dragging.pointerId) return;
    finishPointer(false);
  }

  function onPointerLeave(e: PointerEvent) {
    if (dragging) {
      if (canvasEl?.hasPointerCapture(e.pointerId)) return;
      finishPointer(false);
      return;
    }
    releaseHeld();
  }

  function onLostPointerCapture(e: PointerEvent) {
    if (dragging && e.pointerId === dragging.pointerId) finishPointer(false);
  }

  function onContextMenu(e: MouseEvent) {
    if (mode !== 'avatar') e.preventDefault();
  }

  onMount(() => {
    const cv = canvasEl;
    const ctx = cv?.getContext('2d');
    if (!cv || !ctx) return;
    let raf = 0;
    let lastAt = 0;
    let lastKey = '';

    const drawAvatar = (colors: [number, number, number][], dark: boolean) => {
      ctx.clearRect(0, 0, 440, 440);
      const keys = store.keys;
      if (!keys.length) return;
      const kbW = CANVAS_W;
      const kbH = store.canvasH;
      const scale = Math.min(336 / kbW, 220 / kbH);
      const ox = (440 - kbW * scale) / 2;
      const oy = (440 - kbH * scale) / 2;
      for (let i = 0; i < keys.length; i++) {
        const k = keys[i];
        const [r, g, b] = colors[k.idx] || [0, 0, 0];
        const rect = geomRect(k);
        const lit = 0.18 + 0.82 * (Math.max(r, g, b) / 255);
        ctx.fillStyle = `rgba(${Math.round(r)}, ${Math.round(g)}, ${Math.round(b)}, ${lit.toFixed(3)})`;
        const radius = Math.max(1.5, Math.min(rect.w, rect.h) * scale * 0.22);
        ctx.beginPath();
        ctx.roundRect(ox + rect.x * scale, oy + rect.y * scale, rect.w * scale, rect.h * scale, radius);
        ctx.fill();
      }
    };

    const drawBoard = (dark: boolean, frame: Uint8Array | null) => {
      const W = cv.width;
      const H = cv.height;
      ctx.clearRect(0, 0, W, H);
      const keys = store.keys;
      if (!keys.length) return;
      const modeNow = store.boardMode;
      const layer = store.selectedLayer;
      const mask = modeNow === 'mask' && layer && layer.mask !== null ? layer.mask : null;
      const offBase: [number, number, number] = dark ? [30, 38, 52] : [224, 232, 237];
      const fwPaint = store.fwPaintActive ? store.paintMap : null;
      // 四区 / 单区硬件只按分区出光，预览按分区平均色整片同步着色。
      const cap = store.active?.capabilities.primary ?? 'None';
      const zoneCount = cap === 'FourZone' ? 4 : cap === 'OneZone' ? 1 : 0;
      let zoneCols: [number, number, number][] | null = null;
      if (zoneCount > 0 && frame) {
        const sums = Array.from({ length: zoneCount }, () => [0, 0, 0, 0]);
        for (const k of keys) {
          const o = k.idx * 3;
          if (frame.length < o + 3) continue;
          const z = zoneCount === 1 ? 0 : Math.max(0, Math.min(3, k.zone | 0));
          sums[z][0] += frame[o];
          sums[z][1] += frame[o + 1];
          sums[z][2] += frame[o + 2];
          sums[z][3]++;
        }
        zoneCols = sums.map(([r, g, b, n]) => (n ? [r / n, g / n, b / n] : [0, 0, 0]) as [number, number, number]);
      }

      for (let i = 0; i < keys.length; i++) {
        const k = keys[i];
        const rect = geomRect(k);
        let r = 0;
        let g = 0;
        let b = 0;
        let lit = 1;
        if (fwPaint) {
          const [pr, pg, pb] = hexRgb(fwPaint.get(k.idx) || '') || offBase;
          r = pr;
          g = pg;
          b = pb;
          lit = fwPaint.has(k.idx) ? 0.14 + 0.86 * (Math.max(r, g, b) / 255) : 0.35;
        } else if (zoneCols) {
          const z = zoneCount === 1 ? 0 : Math.max(0, Math.min(3, k.zone | 0));
          [r, g, b] = zoneCols[z];
          lit = 0.14 + 0.86 * (Math.max(r, g, b) / 255);
        } else if (frame && frame.length >= (k.idx + 1) * 3) {
          const o = k.idx * 3;
          r = frame[o];
          g = frame[o + 1];
          b = frame[o + 2];
          lit = 0.14 + 0.86 * (Math.max(r, g, b) / 255);
        } else {
          [r, g, b] = offBase;
          lit = 0.35;
        }

        if (mask && !mask.has(k.idx)) {
          const dim = store.isDark() ? 0.82 : 0.78;
          r = r * (1 - dim) + offBase[0] * dim;
          g = g * (1 - dim) + offBase[1] * dim;
          b = b * (1 - dim) + offBase[2] * dim;
          lit = 0.55;
        }

        const radius = Math.min(rect.w, rect.h) * 0.2;
        ctx.beginPath();
        ctx.roundRect(rect.x, rect.y, rect.w, rect.h, radius);
        ctx.fillStyle = `rgba(${Math.round(r)}, ${Math.round(g)}, ${Math.round(b)}, ${lit.toFixed(3)})`;
        ctx.fill();
        ctx.lineWidth = Math.max(1, rect.w * 0.012);
        ctx.strokeStyle = dark ? 'rgba(255,255,255,0.08)' : 'rgba(32,39,56,0.08)';
        ctx.stroke();

        if (modeNow === 'mask' && layer && (layer.mask === null || layer.mask.has(k.idx))) {
          ctx.lineWidth = Math.max(2, rect.w * 0.02);
          ctx.strokeStyle = dark ? 'rgba(220,242,248,0.85)' : 'rgba(36,64,74,0.65)';
          ctx.beginPath();
          ctx.roundRect(rect.x + 1.5, rect.y + 1.5, rect.w - 3, rect.h - 3, Math.max(2, radius - 1));
          ctx.stroke();
        }

        if (k.label && rect.h > 13) {
          const luma = 0.299 * r + 0.587 * g + 0.114 * b;
          const fs = Math.min(rect.h * 0.46, 22);
          ctx.font = `600 ${fs}px "Segoe UI", system-ui, sans-serif`;
          ctx.textAlign = 'center';
          ctx.textBaseline = 'middle';
          ctx.fillStyle = lit > 0.55 && luma > 152 ? 'rgba(28, 36, 48, 0.74)' : 'rgba(244, 248, 252, 0.86)';
          ctx.fillText(k.label, k.cx, k.cy + 0.5, rect.w * 0.9);
        }
      }

      const marquee = marqueeBounds();
      if (marquee && dragging?.kind === 'mask-marquee') {
        const remove = !dragging.add;
        ctx.save();
        ctx.fillStyle = remove
          ? (dark ? 'rgba(226,128,133,0.16)' : 'rgba(184,74,79,0.12)')
          : (dark ? 'rgba(155,192,201,0.18)' : 'rgba(88,138,151,0.14)');
        ctx.strokeStyle = remove
          ? (dark ? 'rgba(226,128,133,0.9)' : 'rgba(184,74,79,0.78)')
          : (dark ? 'rgba(216,236,240,0.86)' : 'rgba(36,64,74,0.72)');
        ctx.lineWidth = 2;
        ctx.setLineDash([6, 4]);
        ctx.fillRect(marquee.x, marquee.y, marquee.w, marquee.h);
        ctx.strokeRect(marquee.x + 1, marquee.y + 1, Math.max(0, marquee.w - 2), Math.max(0, marquee.h - 2));
        ctx.restore();
      }
    };

    const loop = (now: number) => {
      raf = requestAnimationFrame(loop);
      if (now - lastAt < 30) return;
      lastAt = now;
      const dark = store.isDark();
      const devIdx = store.devIdx;
      const frame = getFrame(devIdx);
      const marquee = marqueeBounds();
      const marqueeKey = marquee ? `${marquee.x.toFixed(1)},${marquee.y.toFixed(1)},${marquee.w.toFixed(1)},${marquee.h.toFixed(1)},${dragging?.kind === 'mask-marquee' && dragging.add ? 1 : 0}` : '';
      const key = `${devIdx}|${getSeq(devIdx)}|${store.active?.deviceKey ?? ''}|${store.active?.capabilities.primary ?? ''}|${store.boardMode}|${store.selectedId}|${store.paintVersion}|${store.canvasH}|${store.layout?.id ?? ''}|${store.keys.length}|${dark ? 1 : 0}|${dragging?.kind ?? ''}|${marqueeKey}|${store.lifecycle}|${store.active?.controlSource ?? ''}|${store.fwPaintActive ? 1 : 0}`;
      if (key === lastKey) return;
      lastKey = key;
      if (mode === 'avatar') {
        const colors: [number, number, number][] = [];
        for (const k of store.keys) {
          if (frame && frame.length >= (k.idx + 1) * 3) {
            const o = k.idx * 3;
            colors[k.idx] = [frame[o], frame[o + 1], frame[o + 2]];
          } else {
            colors[k.idx] = [0, 0, 0];
          }
        }
        drawAvatar(colors, dark);
      } else {
        drawBoard(dark, frame);
      }
    };
    raf = requestAnimationFrame(loop);
    return () => {
      cancelAnimationFrame(raf);
      releaseHeld();
    };
  });
</script>

{#if mode === 'avatar'}
  <canvas bind:this={canvasEl} width="440" height="440" aria-hidden="true"></canvas>
{:else}
  <canvas
    bind:this={canvasEl}
    width={CANVAS_W}
    height={store.canvasH}
    data-mode={store.fwPaintActive ? 'fw-paint' : store.boardMode}
    data-cap={store.active?.capabilities.primary ?? 'None'}
    aria-label={store.t('canvasAria')}
    oncontextmenu={onContextMenu}
    onpointerdown={onPointerDown}
    onpointermove={onPointerMove}
    onpointerup={onPointerUp}
    onpointercancel={onPointerCancel}
    onpointerleave={onPointerLeave}
    onlostpointercapture={onLostPointerCapture}
  ></canvas>
{/if}
