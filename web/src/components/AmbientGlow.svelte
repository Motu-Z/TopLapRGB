<script lang="ts">
  import { onMount } from 'svelte';
  import { app } from '../lib/store.svelte';
  import { getFrame, onFrame } from '../lib/frame';

  let canvas: HTMLCanvasElement;

  onMount(() => {
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    canvas.width = 128;
    canvas.height = 44;
    let dirty = true;
    let last = 0;
    let raf = 0;

    const draw = () => {
      const W = canvas.width;
      const H = canvas.height;
      const leds = app.layout?.leds || [];
      const frame = getFrame();
      ctx.clearRect(0, 0, W, H);
      ctx.globalCompositeOperation = 'lighter';
      if (!leds.length || !frame) {
        ctx.globalCompositeOperation = 'source-over';
        ctx.fillStyle = 'rgba(110, 130, 255, 0.35)';
        ctx.fillRect(W * 0.15, H * 0.3, W * 0.7, H * 0.4);
        return;
      }
      for (const l of leds) {
        const i = l.index * 3;
        if (frame.length < i + 3) continue;
        const r = frame[i];
        const g = frame[i + 1];
        const b = frame[i + 2];
        if (Math.max(r, g, b) < 6) continue;
        const cx = l.x * W;
        const cy = l.y * H;
        const rad = Math.max(W, H) * 0.16;
        const grd = ctx.createRadialGradient(cx, cy, 0, cx, cy, rad);
        const a = 0.25 + 0.75 * (Math.max(r, g, b) / 255);
        grd.addColorStop(0, `rgba(${r},${g},${b},${a.toFixed(2)})`);
        grd.addColorStop(1, `rgba(${r},${g},${b},0)`);
        ctx.fillStyle = grd;
        ctx.beginPath();
        ctx.arc(cx, cy, rad, 0, Math.PI * 2);
        ctx.fill();
      }
      ctx.globalCompositeOperation = 'source-over';
    };

    const off = onFrame(() => {
      dirty = true;
    });

    const loop = (now: number) => {
      if (dirty && now - last > 90) {
        dirty = false;
        last = now;
        draw();
      }
      raf = requestAnimationFrame(loop);
    };
    raf = requestAnimationFrame(loop);
    draw();

    return () => {
      cancelAnimationFrame(raf);
      off();
    };
  });
</script>

<canvas bind:this={canvas} class="ambient-glow" aria-hidden="true"></canvas>

<style>
  .ambient-glow {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    object-fit: cover;
    filter: blur(26px) saturate(1.35);
    opacity: 0.55;
    transform: scale(1.12);
    pointer-events: none;
  }
</style>
