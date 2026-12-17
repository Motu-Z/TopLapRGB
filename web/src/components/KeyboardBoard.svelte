<script lang="ts">
  import { onMount } from 'svelte';
  import {
    app,
    applyMaskDrag,
    applyPaint,
    beginMask,
    maskSetOf,
    releaseAllKeys,
    selectedLayer,
    toast,
    triggerKey,
    zoneName,
  } from '../lib/store.svelte';
  import { getFrame, getRedrawSeq, getSeq, requestRedraw } from '../lib/frame';
  import { hexToRgb } from '../lib/meta';
  import { theme } from '../lib/theme.svelte';

  let frameEl: HTMLDivElement;
  let cStatic: HTMLCanvasElement;
  let cGlow: HTMLCanvasElement;
  let cDyn: HTMLCanvasElement;

  let tip = $state({ show: false, x: 0, y: 0, text: '' });

  let sx: CanvasRenderingContext2D | null = null;
  let gx: CanvasRenderingContext2D | null = null;
  let dx: CanvasRenderingContext2D | null = null;
  let W = 0;
  let H = 0;
  let dpr = 1;
  let lastCssW = 0;
  let lastCssH = 0;

  let hover = -1;
  let held = -1;
  let lastIdx = -1;
  let active = false;
  let drag: { erase?: boolean; add?: boolean } | null = null;

  const ar = $derived.by(() => {
    const lw = app.layout?.width || 0;
    const lh = app.layout?.height || 0;
    return Math.min(6, Math.max(0.6, lw > 0 && lh > 0 ? lw / lh : 2.6));
  });

  const pal = {
    well: 'rgba(255,255,255,0.06)',
    border: 'rgba(255,255,255,0.1)',
    label: 'rgba(255,255,255,0.55)',
    maskDim: 'rgba(8,10,16,0.78)',
    accent: '#6ea8ff',
    hover: 'rgba(255,255,255,0.85)',
  };

  function readPalette(): void {
    const cs = getComputedStyle(document.documentElement);
    const get = (name: string, fb: string) => cs.getPropertyValue(name).trim() || fb;
    pal.well = get('--key-well', pal.well);
    pal.border = get('--key-border', pal.border);
    pal.label = get('--board-label', pal.label);
    pal.maskDim = get('--mask-dim', pal.maskDim);
    pal.accent = get('--primary', pal.accent);
    pal.hover = get('--hover-ring', pal.hover);
  }

  function geom() {
    const pad = Math.min(W, H) * 0.022;
    return { x: pad, y: pad, w: W - pad * 2, h: H - pad * 2 };
  }

  function drawStatic(): void {
    if (!sx || !W || !H) return;
    const leds = app.layout?.leds || [];
    const g = geom();
    const ctx = sx;
    ctx.clearRect(0, 0, W, H);
    const lw = Math.max(1, dpr * 0.75);
    for (const l of leds) {
      const x = g.x + (l.x - l.width / 2) * g.w;
      const y = g.y + (l.y - l.height / 2) * g.h;
      const w = l.width * g.w;
      const h = l.height * g.h;
      if (w <= 0 || h <= 0) continue;
      const r = Math.min(w, h) * 0.2;
      ctx.beginPath();
      ctx.roundRect(x, y, w, h, r);
      ctx.fillStyle = pal.well;
      ctx.fill();
      ctx.lineWidth = lw;
      ctx.strokeStyle = pal.border;
      ctx.stroke();
    }
  }

  function draw(): void {
    if (!dx || !W || !H) return;
    const leds = app.layout?.leds || [];
    const ctx = dx;
    ctx.clearRect(0, 0, W, H);
    if (!leds.length) return;

    const g = geom();
    const gap = Math.max(1, Math.min(W, H) * 0.005);
    const mode = app.ui.boardMode;
    const layer = selectedLayer();
    const frame = getFrame();
    const mask = mode === 'mask' && layer ? maskSetOf(layer, leds) : null;
    const showMask = mode === 'mask' && !!layer;

    for (const l of leds) {
      const x = g.x + (l.x - l.width / 2) * g.w + gap;
      const y = g.y + (l.y - l.height / 2) * g.h + gap;
      const w = l.width * g.w - gap * 2;
      const h = l.height * g.h - gap * 2;
      if (w <= 0 || h <= 0) continue;
      const r = Math.min(w, h) * 0.2;

      let R = 0;
      let G = 0;
      let B = 0;
      if (mode === 'paint') {
        const hex = layer ? layer.keyColors?.[String(l.index)] || layer.params?.color || '#ffffff' : '#ffffff';
        [R, G, B] = hexToRgb(hex);
      } else {
        const i = l.index * 3;
        if (frame && frame.length >= i + 3) {
          R = frame[i];
          G = frame[i + 1];
          B = frame[i + 2];
        }
      }

      const mx = Math.max(R, G, B);
      const lit = mode === 'paint' ? 1 : 0.14 + 0.86 * (mx / 255);
      ctx.beginPath();
      ctx.roundRect(x, y, w, h, r);
      ctx.fillStyle = `rgba(${R},${G},${B},${lit.toFixed(3)})`;
      ctx.fill();

      if (showMask && mask) {
        if (!mask.has(l.index)) {
          ctx.fillStyle = pal.maskDim;
          ctx.fill();
        } else if (layer?.mask) {
          ctx.lineWidth = Math.max(1.5, dpr * 1.6);
          ctx.strokeStyle = pal.accent;
          ctx.stroke();
        }
      }

      if (l.index === hover) {
        ctx.lineWidth = Math.max(1.5, dpr * 1.6);
        ctx.strokeStyle = pal.hover;
        ctx.stroke();
      }

      if (h > 13 * dpr && l.label) {
        const lum = 0.3 * R + 0.6 * G + 0.1 * B;
        const fs = Math.min(h * 0.34, 13 * dpr);
        ctx.font = `600 ${fs}px "Segoe UI", system-ui, sans-serif`;
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        if (mode === 'paint') ctx.fillStyle = lum > 145 ? 'rgba(0,0,0,0.72)' : 'rgba(255,255,255,0.9)';
        else ctx.fillStyle = lit > 0.55 && lum > 120 ? 'rgba(0,0,0,0.72)' : pal.label;
        ctx.fillText(l.label, x + w / 2, y + h / 2 + fs * 0.04, w * 0.9);
      }
    }

    if (gx && cGlow) {
      gx.clearRect(0, 0, cGlow.width, cGlow.height);
      gx.drawImage(cDyn, 0, 0, cGlow.width, cGlow.height);
    }
  }

  function onResize(): void {
    if (!frameEl) return;
    const rect = frameEl.getBoundingClientRect();
    const cw = Math.round(rect.width);
    const ch = Math.round(rect.height);
    if (!cw || !ch) return;
    const nd = Math.min(window.devicePixelRatio || 1, 2);
    if (cw === lastCssW && ch === lastCssH && nd === dpr) return;
    lastCssW = cw;
    lastCssH = ch;
    dpr = nd;
    W = Math.round(cw * dpr);
    H = Math.round(ch * dpr);
    cStatic.width = W;
    cStatic.height = H;
    cDyn.width = W;
    cDyn.height = H;
    cGlow.width = Math.max(8, W >> 2);
    cGlow.height = Math.max(8, H >> 2);
    sx = cStatic.getContext('2d');
    dx = cDyn.getContext('2d');
    gx = cGlow.getContext('2d');
    readPalette();
    drawStatic();
    draw();
  }

  function hit(ev: PointerEvent): number {
    const leds = app.layout?.leds || [];
    const rect = cDyn.getBoundingClientRect();
    if (!rect.width || !rect.height) return -1;
    const px = ((ev.clientX - rect.left) / rect.width) * W;
    const py = ((ev.clientY - rect.top) / rect.height) * H;
    const g = geom();
    const nx = (px - g.x) / g.w;
    const ny = (py - g.y) / g.h;
    for (const l of leds) {
      if (Math.abs(nx - l.x) <= l.width / 2 && Math.abs(ny - l.y) <= l.height / 2) return l.index;
    }
    return -1;
  }

  function releaseHeld(): void {
    if (held >= 0) {
      const i = held;
      held = -1;
      triggerKey(i, false);
    }
  }

  function updateHover(i: number, ev: PointerEvent): void {
    const leds = app.layout?.leds || [];
    if (i !== hover) {
      hover = i;
      requestRedraw();
    }
    if (i >= 0 && leds[i]) {
      const l = leds[i];
      const rect = frameEl.getBoundingClientRect();
      const text = app.state?.hwCap === 'OneZone'
        ? `${l.label || l.id} · 单区`
        : `${l.label || l.id} · ${zoneName(l.zone)} · #${l.index}`;
      tip = { show: true, x: ev.clientX - rect.left, y: ev.clientY - rect.top, text };
    } else if (tip.show) {
      tip = { ...tip, show: false };
    }
  }

  function onDown(ev: PointerEvent): void {
    if (ev.pointerType === 'mouse' && ev.button !== 0 && ev.button !== 2) return;
    const mode = app.ui.boardMode;
    const i = hit(ev);
    try {
      cDyn.setPointerCapture(ev.pointerId);
    } catch {
      /* ignore */
    }
    active = true;
    lastIdx = i;

    if (mode === 'trigger') {
      if (i < 0 || ev.button === 2) return;
      releaseHeld();
      held = i;
      triggerKey(i, true);
      return;
    }

    if (i < 0) return;
    const layer = selectedLayer();
    if (!layer) {
      toast('请先选择一个灯效');
      active = false;
      return;
    }
    if (mode === 'mask') {
      if (layer.mask === null) {
        beginMask(layer, i);
        drag = { add: true };
      } else {
        const s = maskSetOf(layer, app.layout?.leds || []);
        const add = !s.has(i);
        drag = { add };
        applyMaskDrag(layer, i, add);
      }
    } else if (mode === 'paint') {
      const erase = ev.button === 2 || ev.altKey || app.ui.erase;
      drag = { erase };
      applyPaint(layer, i, erase);
    }
  }

  function onMove(ev: PointerEvent): void {
    const i = hit(ev);
    updateHover(i, ev);
    if (!active) return;
    if (app.ui.boardMode === 'trigger') {
      if (i === lastIdx) return;
      lastIdx = i;
      if (held >= 0 && held !== i) releaseHeld();
      if (i >= 0) {
        held = i;
        triggerKey(i, true);
      }
      return;
    }
    if (!drag || i < 0 || i === lastIdx) return;
    lastIdx = i;
    const layer = selectedLayer();
    if (!layer) return;
    if (app.ui.boardMode === 'mask') applyMaskDrag(layer, i, !!drag.add);
    else applyPaint(layer, i, !!drag.erase);
  }

  function finish(): void {
    if (!active && !drag) return;
    active = false;
    drag = null;
    lastIdx = -1;
    releaseHeld();
    requestRedraw();
  }

  function onLeave(): void {
    if (tip.show) tip = { ...tip, show: false };
    if (hover !== -1) {
      hover = -1;
      requestRedraw();
    }
  }

  function onWindowBlur(): void {
    held = -1;
    active = false;
    drag = null;
    lastIdx = -1;
    releaseAllKeys();
  }

  $effect(() => {
    // re-read palette on theme changes and repaint base layer
    void theme.mode;
    void theme.hue;
    readPalette();
    drawStatic();
    requestRedraw();
  });

  onMount(() => {
    sx = cStatic.getContext('2d');
    dx = cDyn.getContext('2d');
    gx = cGlow.getContext('2d');
    readPalette();
    const ro = new ResizeObserver(() => onResize());
    ro.observe(frameEl);
    onResize();

    let raf = 0;
    let seenSeq = getSeq();
    let seenRedraw = getRedrawSeq();
    const loop = () => {
      const s = getSeq();
      const r = getRedrawSeq();
      if (s !== seenSeq || r !== seenRedraw) {
        seenSeq = s;
        seenRedraw = r;
        draw();
      }
      raf = requestAnimationFrame(loop);
    };
    raf = requestAnimationFrame(loop);

    return () => {
      cancelAnimationFrame(raf);
      ro.disconnect();
      if (held >= 0) {
        const i = held;
        held = -1;
        triggerKey(i, false);
      }
    };
  });
</script>

<svelte:window onblur={onWindowBlur} />

<div class="stage-board-shell" style="--ar: {ar};">
  <div
    bind:this={frameEl}
    class="board-shell"
    data-mode={app.ui.boardMode}
    style="aspect-ratio: {ar};"
  >
    <canvas bind:this={cStatic} class="board-canvas board-base" aria-hidden="true"></canvas>
    <canvas bind:this={cGlow} class="board-canvas board-glow" aria-hidden="true"></canvas>
    <canvas
      bind:this={cDyn}
      class="board-canvas board-dyn"
      aria-label="键盘灯效画布"
      onpointerdown={onDown}
      onpointermove={onMove}
      onpointerup={finish}
      onpointercancel={finish}
      onpointerleave={onLeave}
      oncontextmenu={(e) => e.preventDefault()}
    ></canvas>
    {#if tip.show}
      <div class="board-tip" style="left: {tip.x}px; top: {tip.y}px;">{tip.text}</div>
    {/if}
  </div>
</div>

<style>
  .stage-board-shell {
    width: 100%;
    margin: 0 auto;
  }
  .board-shell {
    position: relative;
    width: 100%;
    border-radius: 1.05rem;
    background: var(--board-bg);
    overflow: hidden;
    transition: background-color 0.25s;
  }
  .board-canvas {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    display: block;
    border-radius: inherit;
  }
  .board-base {
    z-index: 0;
  }
  .board-glow {
    z-index: 1;
    filter: blur(14px) saturate(1.35);
    opacity: var(--glow-opacity);
    transform: scale(1.02);
    pointer-events: none;
  }
  .board-dyn {
    z-index: 2;
    touch-action: none;
    cursor: pointer;
  }
  .board-shell[data-mode='paint'] .board-dyn {
    cursor: crosshair;
  }
  .board-shell[data-mode='mask'] .board-dyn {
    cursor: cell;
  }
  .board-tip {
    position: absolute;
    z-index: 5;
    pointer-events: none;
    transform: translate(12px, -135%);
    white-space: nowrap;
    padding: 3px 8px;
    border-radius: 0.45rem;
    font-size: 11.5px;
    background: var(--toast-bg);
    color: var(--toast-fg);
    box-shadow: 0 4px 12px rgba(0, 0, 0, 0.18);
    opacity: 0.95;
  }
</style>
