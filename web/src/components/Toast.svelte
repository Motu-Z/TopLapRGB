<script lang="ts">
  import { app } from '../lib/store.svelte';
</script>

<div class="toast" class:show={app.toast.show} role="status" aria-live="polite">{app.toast.message}</div>

<style>
  .toast {
    position: fixed;
    left: 50%;
    bottom: 24px;
    transform: translate(-50%, 10px);
    opacity: 0;
    pointer-events: none;
    background: var(--toast-bg);
    color: var(--toast-fg);
    padding: 9px 18px;
    border-radius: 999px;
    font-size: 13px;
    font-weight: 500;
    box-shadow: var(--shadow-float);
    transition: opacity 0.2s ease, transform 0.2s cubic-bezier(0.22, 1, 0.36, 1);
    z-index: 200;
    max-width: calc(100vw - 32px);
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .toast.show {
    opacity: 1;
    transform: translate(-50%, 0);
  }
</style>
