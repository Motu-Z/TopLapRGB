<script lang="ts">
  import { EFFECT_NAME_EN, effectGradient } from '../lib/meta';
  import { gradCss, layerSwatchPalette } from '../lib/effects';
  import { store } from '../lib/store.svelte';

  const caps = $derived(store.active?.capabilities);
  const layer = $derived(store.selectedLayer ?? store.layers[0]);
  const fx = $derived(store.effectOf(layer?.fxId));
  const palette = $derived(layer && fx ? layerSwatchPalette(layer, fx) : []);
  const strip = $derived(palette.length ? gradCss(palette) : effectGradient(fx));
  const fxName = $derived(fx ? (store.lang === 'en' ? EFFECT_NAME_EN[fx.id] || fx.name : fx.name) : '');
  const deviceName = $derived(store.active ? store.deviceLabel(store.active) : '');
  const ffKey = $derived(
    caps?.formFactor === 'Logo' ? 'ffLogo'
      : caps?.formFactor === 'LightBar' ? 'ffLightBar'
      : caps?.formFactor === 'LampArray' ? 'ffLampArray'
      : 'ffOther'
  );
</script>

<div class="aux-preview">
  <div class="aux-preview-strip" style="background-image:{strip}" aria-hidden="true"></div>
  <div class="aux-preview-meta">
    <span class="aux-preview-name">{deviceName}</span>
    <span class="aux-preview-tags">
      <span class="aux-tag">{store.t(ffKey)}</span>
      {#if fxName}<span class="aux-tag">{fxName}</span>{/if}
    </span>
  </div>
</div>
