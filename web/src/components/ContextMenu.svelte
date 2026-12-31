<script module lang="ts">
  import type { ContextMenuItem } from '../lib/types';

  interface MenuState {
    open: boolean;
    x: number;
    y: number;
    items: ContextMenuItem[];
  }

  const menu = $state<MenuState>({ open: false, x: 0, y: 0, items: [] });

  export function openContextMenu(x: number, y: number, items: ContextMenuItem[]): void {
    menu.items = items;
    menu.x = x;
    menu.y = y;
    menu.open = true;
  }

  export function closeContextMenu(): void {
    if (!menu.open) return;
    menu.open = false;
    menu.items = [];
  }
</script>

<script lang="ts">
  let menuEl = $state<HTMLDivElement>();

  function placeMenu(node: HTMLElement, at: { x: number; y: number }) {
    const apply = (p: { x: number; y: number }) => {
      const margin = 8;
      const w = node.offsetWidth;
      const h = node.offsetHeight;
      const maxLeft = Math.max(margin, window.innerWidth - margin - w);
      const maxTop = Math.max(margin, window.innerHeight - margin - h);
      let left = Math.min(p.x, maxLeft);
      let top = p.y + h > window.innerHeight - margin ? p.y - h : p.y;
      left = Math.max(margin, left);
      top = Math.max(margin, Math.min(top, maxTop));
      node.style.left = `${left}px`;
      node.style.top = `${top}px`;
    };
    apply(at);
    return {
      update(next: { x: number; y: number }) {
        apply(next);
      },
    };
  }

  function onPointerDown(e: PointerEvent) {
    if (menuEl && e.target instanceof Node && menuEl.contains(e.target)) return;
    closeContextMenu();
  }

  function onKeyDown(e: KeyboardEvent) {
    if (e.key !== 'Escape') return;
    e.preventDefault();
    closeContextMenu();
  }

  function select(item: ContextMenuItem) {
    if (item.disabled) return;
    closeContextMenu();
    item.action();
  }

  $effect(() => {
    if (!menu.open) return;
    window.addEventListener('pointerdown', onPointerDown, true);
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('resize', closeContextMenu);
    window.addEventListener('scroll', closeContextMenu, true);
    return () => {
      window.removeEventListener('pointerdown', onPointerDown, true);
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('resize', closeContextMenu);
      window.removeEventListener('scroll', closeContextMenu, true);
    };
  });
</script>

{#if menu.open}
  <div class="ctx-menu" role="menu" bind:this={menuEl} use:placeMenu={{ x: menu.x, y: menu.y }}>
    {#each menu.items as item, i (i)}
      {#if item.divider}<div class="ctx-sep" role="separator"></div>{/if}
      <button
        type="button"
        class="ctx-item"
        class:is-danger={item.danger}
        role="menuitem"
        disabled={item.disabled}
        onclick={() => select(item)}
      >{item.label}</button>
    {/each}
  </div>
{/if}
