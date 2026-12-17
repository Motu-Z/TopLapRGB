import '../vendor/coloris/coloris.min.js';

declare global {
  interface Window {
    Coloris?: (opts: Record<string, unknown>) => void;
  }
}

export function syncColoris(isDark: boolean) {
  window.Coloris?.({
    el: '[data-coloris]',
    themeMode: isDark ? 'dark' : 'light',
    format: 'hex',
    alpha: false,
    margin: 10,
    focusInput: false,
    selectInput: false,
    swatches: ['#9bc0c9', '#6f8fd8', '#c9a0dc', '#a8c7a0', '#c9b48f', '#c98fa8', '#ffffff', '#1b2230'],
  });
}
