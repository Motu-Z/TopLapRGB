import type { BlendMode, EffectDef, LayerState, ParamDef } from './types';
import { gradCss } from './effects';

export const BLEND_MODES: { id: BlendMode; zh: string; en: string }[] = [
  { id: 'normal', zh: '正常', en: 'Normal' },
  { id: 'add', zh: '叠加', en: 'Add' },
  { id: 'screen', zh: '滤色', en: 'Screen' },
  { id: 'multiply', zh: '正片叠底', en: 'Multiply' },
];

export const BLEND_MAP = Object.fromEntries(BLEND_MODES.map((b) => [b.id, b])) as Record<
  BlendMode,
  { id: BlendMode; zh: string; en: string }
>;

export const CAP_RANK: Record<string, number> = {
  OneZone: 1,
  FourZone: 2,
  PerKey: 3,
};

export const GROUPS = [
  { id: 'all', zh: '全部', en: 'All' },
  { id: 'static', zh: '静态', en: 'Static' },
  { id: 'breath', zh: '渐变', en: 'Gradient' },
  { id: 'wave', zh: '波纹', en: 'Wave' },
  { id: 'particle', zh: '粒子', en: 'Particle' },
  { id: 'interactive', zh: '按键', en: 'Keys' },
  { id: 'realtime', zh: '实时', en: 'Realtime' },
];

export const EFFECT_GROUP: Record<string, string> = {
  static: 'static',
  breathing: 'breath',
  strobe: 'breath',
  'color-cycle': 'breath',
  aurora: 'breath',
  wave: 'wave',
  vortex: 'wave',
  marquee: 'wave',
  scan: 'wave',
  meteor: 'wave',
  rain: 'particle',
  sparkle: 'particle',
  fire: 'particle',
  lightning: 'particle',
  ripple: 'interactive',
  reactive: 'interactive',
  heatmap: 'interactive',
  'screen-ambient': 'realtime',
  'audio-viz': 'realtime',
  'sys-telemetry': 'realtime',
};

export const groupOf = (fx: EffectDef | null | undefined): string =>
  fx ? EFFECT_GROUP[fx.id] || 'other' : 'other';

export const PALETTE_MAX = 7;
export const PALETTE_MIN = 1;
export const PALETTE_FALLBACK = [
  '#FF0000', '#FFA500', '#FFFF00', '#00FF00', '#00FFFF', '#0000FF', '#8800FF',
];

const COLOR_MODES = ['single', 'dual', 'multi'];
const WAVEFORM_EFFECTS = new Set(['breathing', 'strobe', 'wave', 'color-cycle', 'scan']);
const SHAPE_FALLOFF_EFFECTS = new Set(['reactive', 'ripple']);

// 后端原始 schema 声明的参数键（注入展示参数之前），发送状态时据此裁剪 params。
const DECLARED_PARAM_KEYS = new Map<string, ReadonlySet<string>>();

export function declaredParamKeys(fxId: string): ReadonlySet<string> | undefined {
  return DECLARED_PARAM_KEYS.get(fxId);
}

/** Canonical built-in zone labels matching UI spec wording verbatim. */
export function canonicalZoneLabel(name: string, id?: number, lang: 'zh' | 'en' = 'zh'): string {
  const n = (name || '').trim();
  const key =
    id === 0 || n === 'main' || n === '主键区' || n === '主键盘' || n === 'Alpha' ? 'main'
      : id === 1 || n === 'function' || n === '功能区' || n === '功能键' || n === 'Func' ? 'function'
      : id === 2 || n === 'arrows' || n === '方向键' || n === 'Arrows' ? 'arrows'
      : id === 3 || n === 'numpad' || n === '小键盘' || n === '数字键盘' || n === 'Numpad' ? 'numpad'
      : '';
  return localizeTerm(key || n, lang);
}

/**
 * Presentation layer over the backend schema:
 * - Color mode always offers 单色/双色/多彩 (backend ColorSet handles 单色 as single color).
 * - 主色 / 辅色 / 调色盘 / 调色循环 only appear for the color modes they actually affect.
 * - 调色循环 keeps the reference order (折返平滑 first, matching backend default).
 * - Ensures color-cycle.spread has visibleWhen, and keeps waveform/shape/falloff
 *   aligned without breaking backend contracts when the backend already supplies them.
 */
export function normalizeEffects(list: EffectDef[]): EffectDef[] {
  return (list || []).map((fx) => {
    DECLARED_PARAM_KEYS.set(fx.id, new Set(fx.schema.map((p) => p.key)));
    const rawMode = fx.schema.find((p) => p.key === 'colorMode');
    const hasMode = !!rawMode;
    const baseOpts = rawMode?.options && rawMode.options.length ? rawMode.options : [];
    const modes = hasMode
      ? (baseOpts.includes('single') ? baseOpts : ['single', ...baseOpts.filter((o) => COLOR_MODES.includes(o))])
      : [];
    const schema: ParamDef[] = fx.schema.map((p) => {
      const np: ParamDef = { ...p, options: p.options ? [...p.options] : p.options };
      if (np.key === 'colorMode' && modes.length) np.options = modes;
      if (np.key === 'color') {
        if (hasMode) np.visibleWhen = { key: 'colorMode', values: modes.filter((m) => m !== 'multi') };
        if (fx.id === 'static') {
          const styleOpts = fx.schema.find((x) => x.key === 'style')?.options || [];
          const solid = styleOpts[0] || 'single';
          np.visibleWhen = { key: 'style', values: [solid] };
        }
      }
      if (np.key === 'color2') {
        np.label = '辅色';
        if (hasMode) np.visibleWhen = { key: 'colorMode', values: ['dual'] };
      }
      if (np.key === 'palette') {
        if (hasMode && !np.visibleWhen) np.visibleWhen = { key: 'colorMode', values: ['multi'] };
      }
      if (np.key === 'paletteLoop') {
        np.label = '调色循环';
        np.options = ['loop', 'bounce'];
        if (hasMode) np.visibleWhen = { key: 'colorMode', values: ['multi'] };
      }
      if (fx.id === 'color-cycle' && np.key === 'spread' && !np.visibleWhen) {
        np.visibleWhen = { key: 'style', values: ['linear', 'radial', 'expand'] };
      }
      return np;
    });

    // Inject presentation params only if backend schema doesn't already declare them.
    if (WAVEFORM_EFFECTS.has(fx.id) && !schema.some((p) => p.key === 'waveform')) {
      schema.push({
        key: 'waveform',
        label: '波形曲线',
        kind: 'enum',
        group: '动态',
        default: 'sine',
        options: ['sine', 'triangle', 'square', 'saw', 'heartbeat'],
      });
    }
    if (SHAPE_FALLOFF_EFFECTS.has(fx.id)) {
      if (!schema.some((p) => p.key === 'shape')) {
        schema.push({
          key: 'shape',
          label: '扩散形状',
          kind: 'enum',
          group: '动态',
          default: 'circle',
          options: ['circle', 'cross', 'row', 'column', 'diamond', 'square'],
        });
      }
      if (!schema.some((p) => p.key === 'falloff')) {
        schema.push({
          key: 'falloff',
          label: '衰减曲线',
          kind: 'enum',
          group: '动态',
          default: 'smooth',
          options: ['smooth', 'linear', 'exp', 'hold'],
        });
      }
    }

    return { ...fx, schema };
  });
}

export const defaultParams = (fx: EffectDef | null | undefined): Record<string, string> => {
  const params: Record<string, string> = {};
  for (const p of fx?.schema || []) params[p.key] = String(p.default ?? '');
  return params;
};

export const fmtNum = (v: number, step: number): string => {
  if (!Number.isFinite(v)) return '0';
  const dec = step < 0.001 ? 4 : step < 0.01 ? 3 : step < 0.1 ? 2 : step < 1 ? 1 : 0;
  const s = v.toFixed(dec);
  return dec > 0 ? s.replace(/\.?0+$/, '') || '0' : s;
};

export function paramVisible(p: ParamDef, params: Record<string, string> | undefined, schema: ParamDef[] | undefined): boolean {
  if (!p.visibleWhen) return true;
  const dep = (schema || []).find((x) => x.key === p.visibleWhen!.key);
  const cur = String(params?.[p.visibleWhen.key] ?? dep?.default ?? '');
  return p.visibleWhen.values.map(String).includes(cur);
}

export function effectStyleOptions(fx: EffectDef | null | undefined): string[] {
  const st = fx?.schema.find((p) => p.key === 'style');
  return st?.options || [];
}

/**
 * Curated swatch palettes per effect so the gallery keeps one calm, consistent colour language.
 */
export const EFFECT_PALETTE: Record<string, string[]> = {
  static: ['#9bc0c9', '#6f8fd8'],
  breathing: ['#7fa8c9', '#c4d7e8'],
  strobe: ['#9bc0c9', '#d8ecf0'],
  'color-cycle': ['#7aa6c2', '#9bc0c9', '#b8a9d6', '#d6b4a9'],
  aurora: ['#4db39e', '#6f97c9', '#9b82c7'],
  wave: ['#9bc0c9', '#6f8fd8', '#c9a0dc'],
  vortex: ['#6f8fd8', '#9bc0c9', '#b8d4c8'],
  marquee: ['#9bc0c9', '#5f7fa8'],
  scan: ['#9bc0c9', '#6f8fd8', '#c9a0dc'],
  meteor: ['#d8ecf0', '#6f8fd8'],
  rain: ['#88b6c7', '#4e6f8c'],
  sparkle: ['#d9eef2', '#9bc0c9', '#8a9fc4'],
  fire: ['#c96f4a', '#d8a566', '#efe0b4'],
  lightning: ['#a8c9de', '#edf5f8'],
  ripple: ['#c9b48f', '#9bc0c9'],
  reactive: ['#9bc0c9', '#edf5f8'],
  heatmap: ['#4f6f8e', '#9bc0c9', '#d4a373'],
  'screen-ambient': ['#6ea8a1', '#6f8fd8', '#a88ec9'],
  'audio-viz': ['#c98fa8', '#9bc0c9'],
  'sys-telemetry': ['#73b09c', '#c9b473', '#c97b7b'],
};

export interface PalettePreset {
  id: string;
  nameKey: string;
  zh: string;
  en: string;
  colors: string[];
}

export const PALETTE_PRESETS: PalettePreset[] = [
  { id: 'rainbow', nameKey: 'paletteRainbow', zh: '七色彩虹', en: 'Rainbow', colors: ['#FF0000', '#FFA500', '#FFFF00', '#00FF00', '#00FFFF', '#0000FF', '#8800FF'] },
  { id: 'sunset-pop', nameKey: 'paletteSunsetPop', zh: '落日撞色', en: 'Sunset Pop', colors: ['#FF2200', '#FFAA00', '#FF00CC', '#4400FF'] },
  { id: 'aurora-vivid', nameKey: 'paletteAuroraVivid', zh: '鲜彩极光', en: 'Vivid Aurora', colors: ['#00FF66', '#00FFFF', '#0055FF', '#AA00FF'] },
  { id: 'emerald-gold', nameKey: 'paletteEmeraldGold', zh: '翠绿金橙', en: 'Emerald Gold', colors: ['#00FF00', '#00FFFF', '#FFFF00', '#FF6600'] },
  { id: 'fire-ice', nameKey: 'paletteFireIce', zh: '冰火对比', en: 'Fire & Ice', colors: ['#00FFFF', '#0033FF', '#FF6600', '#FF0000'] },
];

/** One-line description of what each effect actually does (shown on gallery cards). */
export const EFFECT_DESC: Record<string, { zh: string; en: string }> = {
  static: { zh: '整盘单色、渐变或分区涂色', en: 'Solid, gradient or zone fill' },
  breathing: { zh: '亮度平缓起伏，像呼吸一样', en: 'Brightness swells gently' },
  strobe: { zh: '快速明暗频闪，打出节奏', en: 'Sharp rhythmic flashes' },
  'color-cycle': { zh: '全盘色彩循环流动', en: 'Colors flow around the deck' },
  aurora: { zh: '缓慢流动的极光色带', en: 'Slow drifting aurora bands' },
  wave: { zh: '波浪色带按方向推进', en: 'Wave bands sweep across keys' },
  vortex: { zh: '绕中心旋转的螺旋光带', en: 'Spiral arms spin around center' },
  marquee: { zh: '按行或环形依次点亮', en: 'Keys light up in sequence' },
  scan: { zh: '扫描线逐行掠过键盘', en: 'Scan line sweeps the keyboard' },
  meteor: { zh: '随机划过的流星拖尾', en: 'Shooting stars with trails' },
  rain: { zh: '自上而下的雨滴光点', en: 'Droplets falling from the top' },
  sparkle: { zh: '随机闪烁的星点', en: 'Random twinkling sparks' },
  fire: { zh: '自下而上的火焰渐变', en: 'Flames rise from the bottom' },
  lightning: { zh: '随机劈落的电弧', en: 'Random electric arcs' },
  ripple: { zh: '由中心向外扩散的波纹', en: 'Ripples spread outward' },
  reactive: { zh: '按下按键时亮起的光效', en: 'Lights up when keys are pressed' },
  heatmap: { zh: '按按键热度分布着色', en: 'Heat distribution across keys' },
  'screen-ambient': { zh: '映射屏幕边缘色彩的环境光', en: 'Ambient light from screen edges' },
  'audio-viz': { zh: '随音频节拍跳动的频谱', en: 'Spectrum bars driven by audio' },
  'sys-telemetry': { zh: '常驻显示系统状态指示', en: 'Always-on system status zones' },
};

export function effectDesc(fx: EffectDef | null | undefined, lang: 'zh' | 'en'): string {
  if (!fx) return '';
  const d = EFFECT_DESC[fx.id];
  if (d) return lang === 'en' ? d.en : d.zh;
  return effectStyleOptions(fx).slice(0, 3).map((s) => localizeTerm(s, lang, fx?.id, 'style')).join(' / ');
}

export function effectGradient(fx: EffectDef | null | undefined): string {
  if (!fx) return 'linear-gradient(135deg, #9bc0c9, #6f8fd8)';
  const curated = EFFECT_PALETTE[fx.id];
  if (curated?.length) return gradCss(curated);
  const colors: string[] = [];
  for (const p of fx.schema || []) {
    if (p.kind === 'palette' || (p.kind === 'color' && p.key === 'color')) {
      for (const c of String(p.default || '').split(',')) {
        if (/^#[0-9a-f]{6}$/i.test(c.trim())) colors.push(c.trim());
      }
    }
    if (colors.length >= 3) break;
  }
  if (!colors.length) return 'linear-gradient(135deg, #9bc0c9, #6f8fd8)';
  if (colors.length === 1) return `linear-gradient(135deg, ${colors[0]}, ${colors[0]})`;
  return `linear-gradient(135deg, ${colors.slice(0, 3).join(', ')})`;
}

const TERM_EN: Record<string, string> = {
  样式: 'Style', 主色: 'Color', 次色: 'Color 2', 辅色: 'Color 2', 基色: 'Base Color', 调色盘: 'Palette', 调色盘循环: 'Palette Loop',
  调色循环: 'Palette Loop', 波形曲线: 'Waveform', 扩散形状: 'Shape', 衰减曲线: 'Falloff', 浪高: 'Wave Height', 亮区宽度: 'Lit Width',
  正弦: 'Sine', 三角波: 'Triangle', 方波: 'Square', 锯齿波: 'Sawtooth', 缓入缓出: 'Ease',
  线性: 'Linear', 指数: 'Exponential', 急促: 'Sharp',
  方向: 'Direction', 反向: 'Reverse', 速度: 'Speed', 色彩模式: 'Color Mode', 启用底色: 'Background', 底色: 'Background Color',
  亮度: 'Brightness', 饱和度: 'Saturation', 明度: 'Brightness', 扩散范围: 'Spread', '中心 X': 'Center X', '中心 Y': 'Center Y',
  纹理密度: 'Scale', 拖尾长度: 'Tail', 谷底亮度: 'Min Bright', 暗部亮度: 'Min Bright', 占空比: 'Duty Cycle', 冷却时间: 'Decay Time',
  升温灵敏度: 'Sensitivity', 烈度: 'Intensity', 衰减: 'Decay', 并发上限: 'Bolts', 电弧宽度: 'Width', 苍穹闪光: 'Sky Flash', 重触发: 'Retrigger',
  按住保持常亮: 'Hold Pressed', 扩散半径: 'Radius', 环宽: 'Width', 扩散速度: 'Speed', 扫光宽度: 'Width', 光带数: 'Bands',
  轨道密度: 'Density', 密度: 'Density', 尾迹长度: 'Trail', 冷却时长: 'Cooldown', 平滑: 'Smoothing',
  最低亮度: 'Min Bright', 忽略黑边: 'Ignore Black Bars', 增益: 'Gain', 噪声门限: 'Noise Floor', 系统负载色: 'Load Color', 亮度呼吸: 'Pulse',
  温度色: 'Temp Color', 状态高亮色: 'Highlight', 高温阈值: 'Temp Max', 低温阈值: 'Temp Min', 低电量阈值: 'Low Battery',
  低频主色: 'Low Color', 高频辅色: 'High Color', 电光色: 'Arc Color', 电弧辅色: 'Arc Color 2',
  触发色: 'Trigger Color', 消退速度: 'Fade Speed', 涟漪色: 'Ripple Color', 扫光色: 'Scan Color',
  星点密度: 'Density', 余晖时长: 'Fade Time', 低温色: 'Cool Color', 高温色: 'Hot Color',
  温度下限: 'Temp Min', 温度上限: 'Temp Max', 扇叶数: 'Arms', 扭曲度: 'Twist', 波长: 'Wavelength',
  单色: 'Single', 双色: 'Dual', 多彩: 'Multi', 首尾循环: 'Loop', 折返平滑: 'Ping-Pong', 叠加: 'Overlay', 重置: 'Reset',
  单向: 'Linear', 双向对冲: 'Mirror', 柱状波浪: 'Bars', 海浪拍崖: 'Cliff', 同步: 'Sync', 交替: 'Alt', 同步频闪: 'Sync', 交替闪烁: 'Alt',
  随机脉冲: 'Random', 全盘同步: 'Sync', 线性流动: 'Linear', 中心辐射: 'Radial', 定点扩散: 'Expand',
  平滑流动: 'Smooth', 云雾渐变: 'Cloud', 单行扩散: 'Row', 流沙纹理: 'Sand', 顺时针螺旋: 'CW', 逆时针螺旋: 'CCW',
  雷达扫描: 'Radar', 行序推进: 'Row', 蛇形折返: 'Snake', 并行交错: 'Interleave', 外框环绕: 'Border',
  单向扫掠: 'One-Way', 往返折返: 'Bounce', 对撞聚散: 'Collide', 多轨随机: 'Random', 齐射划过: 'Volley',
  竖直雨滴: 'Vertical', 数字雨: 'Digital', 斜向骤雨: 'Slant', 随机闪烁: 'Twinkle', 萤火漫步: 'Firefly',
  星尘爆发: 'Burst', 底部升腾: 'Rising', 中心余烬: 'Ember', 随机电弧: 'Arc', 多道并发: 'Multi',
  圆形: 'Circle', 十字: 'Cross', 单行: 'Row', 单列: 'Col', 单键消退: 'Key', 邻近扩散: 'Neighbor', 所属区域: 'Zone',
  边缘映射: 'Edge', 全屏主色: 'Average', 中心聚焦: 'Focus', 柱状频谱: 'Bars', 中心对称: 'Mirror',
  节拍闪烁: 'Beat', 能量波浪: 'Wave', 常驻指示区: 'Zones', 切换全盘提示: 'Flash', 分区涂色: 'Zones', 逐键涂色: 'Per-Key',
  线性渐变: 'Linear', 主键区: 'Alpha', 功能区: 'Function', 功能键: 'Function', 方向键: 'Arrows', 小键盘: 'Numpad',
  焰色阶: 'Flame Palette', '冷→暖色阶': 'Cool → Warm Palette',
};

export const EFFECT_NAME_EN: Record<string, string> = {
  static: 'Static', breathing: 'Breathing', strobe: 'Strobe', 'color-cycle': 'Color Cycle', aurora: 'Aurora',
  wave: 'Wave', vortex: 'Vortex', marquee: 'Marquee', scan: 'Scan', meteor: 'Meteor', rain: 'Rain',
  sparkle: 'Sparkle', fire: 'Fire', lightning: 'Lightning', ripple: 'Ripple', reactive: 'Reactive',
  heatmap: 'Heatmap', 'screen-ambient': 'Screen Sync', 'audio-viz': 'Audio Viz', 'sys-telemetry': 'Telemetry',
};

// 英文 canonical 枚举 ID 的集中展示映射；同 ID 在不同灯效下语义不同的用 TERM_CONTEXT 覆盖。
const TERM_STABLE: Record<string, { zh: string; en: string }> = {
  single: { zh: '单色', en: 'Single' },
  dual: { zh: '双色', en: 'Dual' },
  multi: { zh: '多彩', en: 'Multi' },
  linear: { zh: '线性', en: 'Linear' },
  zones: { zh: '分区涂色', en: 'Zones' },
  perKey: { zh: '逐键涂色', en: 'Per-Key' },
  sync: { zh: '同步', en: 'Sync' },
  alternate: { zh: '交替', en: 'Alt' },
  random: { zh: '随机', en: 'Random' },
  smooth: { zh: '平滑', en: 'Smooth' },
  cloud: { zh: '云雾渐变', en: 'Cloud' },
  row: { zh: '单行', en: 'Row' },
  column: { zh: '单列', en: 'Col' },
  sand: { zh: '流沙纹理', en: 'Sand' },
  cw: { zh: '顺时针螺旋', en: 'CW' },
  ccw: { zh: '逆时针螺旋', en: 'CCW' },
  radar: { zh: '雷达扫描', en: 'Radar' },
  snake: { zh: '蛇形折返', en: 'Snake' },
  interleave: { zh: '并行交错', en: 'Interleave' },
  border: { zh: '外框环绕', en: 'Border' },
  oneway: { zh: '单向扫掠', en: 'One-Way' },
  bounce: { zh: '折返平滑', en: 'Ping-Pong' },
  collide: { zh: '对撞聚散', en: 'Collide' },
  volley: { zh: '齐射划过', en: 'Volley' },
  vertical: { zh: '竖直雨滴', en: 'Vertical' },
  digital: { zh: '数字雨', en: 'Digital' },
  slant: { zh: '斜向骤雨', en: 'Slant' },
  twinkle: { zh: '随机闪烁', en: 'Twinkle' },
  firefly: { zh: '萤火漫步', en: 'Firefly' },
  burst: { zh: '星尘爆发', en: 'Burst' },
  rising: { zh: '底部升腾', en: 'Rising' },
  ember: { zh: '中心余烬', en: 'Ember' },
  arc: { zh: '随机电弧', en: 'Arc' },
  key: { zh: '单键消退', en: 'Key' },
  neighbor: { zh: '邻近扩散', en: 'Neighbor' },
  zone: { zh: '所属区域', en: 'Zone' },
  edge: { zh: '边缘映射', en: 'Edge' },
  average: { zh: '全屏主色', en: 'Average' },
  focus: { zh: '中心聚焦', en: 'Focus' },
  bars: { zh: '柱状', en: 'Bars' },
  mirror: { zh: '镜像', en: 'Mirror' },
  beat: { zh: '节拍闪烁', en: 'Beat' },
  wave: { zh: '波浪', en: 'Wave' },
  flash: { zh: '切换全盘提示', en: 'Flash' },
  circle: { zh: '圆形', en: 'Circle' },
  cross: { zh: '十字', en: 'Cross' },
  diamond: { zh: '菱形', en: 'Diamond' },
  square: { zh: '方波', en: 'Square' },
  sine: { zh: '正弦', en: 'Sine' },
  triangle: { zh: '三角波', en: 'Triangle' },
  saw: { zh: '锯齿波', en: 'Sawtooth' },
  heartbeat: { zh: '心跳', en: 'Heartbeat' },
  drift: { zh: '飘移', en: 'Drift' },
  exp: { zh: '指数', en: 'Exponential' },
  hold: { zh: '急促', en: 'Sharp' },
  loop: { zh: '首尾循环', en: 'Loop' },
  stack: { zh: '叠加', en: 'Stack' },
  reset: { zh: '重置', en: 'Reset' },
  main: { zh: '主键区', en: 'Alpha' },
  function: { zh: '功能区', en: 'Function' },
  arrows: { zh: '方向键', en: 'Arrows' },
  numpad: { zh: '小键盘', en: 'Numpad' },
};

const TERM_CONTEXT: Record<string, { zh: string; en: string }> = {
  'static.style.linear': { zh: '线性渐变', en: 'Linear' },
  'wave.style.linear': { zh: '单向', en: 'Linear' },
  'color-cycle.style.sync': { zh: '全局同步', en: 'Sync' },
  'color-cycle.style.linear': { zh: '线性流动', en: 'Linear' },
  'color-cycle.style.radial': { zh: '径向旋转', en: 'Radial' },
  'color-cycle.style.expand': { zh: '中心扩散', en: 'Expand' },
  'lightning.style.storm': { zh: '自然雷暴', en: 'Storm' },
  'lightning.style.arc': { zh: '纯净电弧', en: 'Arc' },
  'lightning.style.sheet': { zh: '云闪', en: 'Sheet' },
  'vortex.style.spiral': { zh: '螺旋', en: 'Spiral' },
  'vortex.style.radar': { zh: '雷达', en: 'Radar' },
  'vortex.style.ripple': { zh: '同心环', en: 'Ripple' },
  'vortex.style.pinwheel': { zh: '风车', en: 'Pinwheel' },
  'wave.style.mirror': { zh: '双向对冲', en: 'Mirror' },
  'audio-viz.style.mirror': { zh: '中心对称', en: 'Mirror' },
  'wave.style.bars': { zh: '柱状波浪', en: 'Bars' },
  'audio-viz.style.bars': { zh: '柱状频谱', en: 'Bars' },
  'wave.style.cliff': { zh: '海浪拍崖', en: 'Cliff' },
  'strobe.style.sync': { zh: '同步频闪', en: 'Sync' },
  'strobe.style.alternate': { zh: '交替闪烁', en: 'Alt' },
  'strobe.style.random': { zh: '随机脉冲', en: 'Random' },
  'breathing.style.alternate': { zh: '奇偶交替', en: 'Alt' },
  'aurora.style.smooth': { zh: '平滑流动', en: 'Smooth' },
  'aurora.style.row': { zh: '单行扩散', en: 'Row' },
  'marquee.style.row': { zh: '行序推进', en: 'Row' },
  'scan.style.bounce': { zh: '往返折返', en: 'Bounce' },
  'meteor.style.random': { zh: '多轨随机', en: 'Random' },
  'audio-viz.style.wave': { zh: '能量波浪', en: 'Wave' },
  'sys-telemetry.style.zones': { zh: '常驻指示区', en: 'Zones' },
  'reactive.shape.square': { zh: '方形', en: 'Square' },
  'ripple.shape.square': { zh: '方形', en: 'Square' },
};

export const PER_KEY_STYLE_ID = 'perKey';

export function localizeTerm(text: string, lang: 'zh' | 'en', fxId?: string | null, key?: string | null): string {
  const ctx = fxId && key ? TERM_CONTEXT[`${fxId}.${key}.${text}`] : undefined;
  const stable = ctx || TERM_STABLE[text];
  if (stable) return lang === 'en' ? stable.en : stable.zh;
  if (lang === 'zh') return text;
  return TERM_EN[text] || text;
}

/** 未知枚举值回落到该参数默认值。 */
export function normalizeParamValue(fx: EffectDef | null | undefined, key: string, value: string): string {
  const def = fx?.schema.find((p) => p.key === key);
  if (def?.kind === 'enum' && def.options?.length && !def.options.includes(value)) return String(def.default ?? '');
  return value;
}

export function layerStyle(layer: LayerState, fx: EffectDef | null | undefined): string {
  return String(layer.params?.style ?? fx?.schema.find((p) => p.key === 'style')?.default ?? '');
}

export function isPerKeyStyle(layer: LayerState | null | undefined): boolean {
  return !!layer && layer.fxId === 'static' && layerStyle(layer, null) === PER_KEY_STYLE_ID;
}
