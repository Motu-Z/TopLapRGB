<script lang="ts">
  import { store } from '../lib/store.svelte';
</script>

{#if store.toastVal.show}
  <div class="toast" role="status">{store.toastVal.message}</div>
{/if}

<style>
  .toast {
    position: fixed;
    left: 50%;
    bottom: 28px;
    transform: translateX(-50%);
    z-index: 90;
    max-width: min(420px, calc(100vw - 32px));
    padding: 9px 16px;
    border-radius: var(--radius-pill);
    background: var(--surface);
    color: var(--ink);
    border: 1px solid var(--line);
    box-shadow: var(--shadow-panel);
    font-size: var(--text-body);
    line-height: 1.4;
  }
</style>
