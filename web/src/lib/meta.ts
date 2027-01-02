import type { BlendMode, DeviceCapabilities, EffectDef, LayerState, ParamDef, Zone } from './types';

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
  None: 0,
  OneZone: 1,
  FourZone: 2,
  PerKey: 3,
};

// 规范 §2：5 大类
export const GROUPS = [
  { id: 'all', zh: '全部', en: 'All' },
  { id: 'static', zh: '静态', en: 'Static' },
  { id: 'dynamic', zh: '动态', en: 'Dynamic' },
  { id: 'interactive', zh: '交互', en: 'Interactive' },
  { id: 'linked', zh: '联动', en: 'Linked' },
  { id: 'custom', zh: '自定义', en: 'Custom' },
];

export const EFFECT_GROUP: Record<string, string> = {
  'static-solid': 'static',
  'static-gradient': 'static',
  'static-zone': 'static',
  breathing: 'dynamic',
  rainbow: 'dynamic',
  flow: 'dynamic',
  wave: 'dynamic',
  vortex: 'dynamic',
  scan: 'dynamic',
  marquee: 'dynamic',
  rain: 'dynamic',
  sparkle: 'dynamic',
  fire: 'dynamic',
  lightning: 'dynamic',
  'reactive-key': 'interactive',
  'reactive-zone': 'interactive',
  ripple: 'interactive',
  beam: 'interactive',
  heatmap: 'interactive',
  'audio-viz': 'linked',
  'screen-ambient': 'linked',
  'system-status': 'linked',
  'custom-paint': 'custom',
};

export const groupOf = (fx: EffectDef | null | undefined): string =>
  fx ? EFFECT_GROUP[fx.id] || 'other' : 'other';

export const CUSTOM_PAINT_ID = 'custom-paint';
export const RK_FIRMWARE_DRIVER_ID = 'rk-r98-ansi';
// 固件只有 4 个速度档位，对应回读值 2/5/8/10。
export const FW_SPEED_LEVELS = [2, 5, 8, 10] as const;
export const PALETTE_MAX = 7;
export const PALETTE_MIN = 3;
export const KEY_GROUP_MAX = 32;
export const FPS_PRESETS = [15, 24, 30];
export const PALETTE_FALLBACK = [
  '#FF0000', '#FFA500', '#FFFF00', '#00FF00', '#00FFFF', '#0000FF', '#8800FF',
];

// 与后端 EffectSupport.NonPerKeyAllowedEffects 保持一致（契约 §1.1）
export const NON_PER_KEY_ALLOWED_EFFECTS = [
  'static-solid',
  'static-gradient',
  'breathing',
  'rainbow',
  'flow',
  'wave',
  'screen-ambient',
  'audio-viz',
];

// 与后端 EffectSupport 保持一致的单/四区隐藏子样式与坐标参数
const NON_PER_KEY_HIDDEN_STYLES: Record<string, string[]> = {
  flow: ['matrix'],
  wave: ['bars'],
  rainbow: ['rotate', 'expand'],
};
const NON_PER_KEY_HIDDEN_PARAMS = new Set([
  'radius', 'arms', 'twist', 'centerX', 'centerY', 'interference', 'width', 'trail', 'angle',
]);

export function isNonPerKeyCap(cap: string | null | undefined): boolean {
  return cap === 'OneZone' || cap === 'FourZone';
}

// 单/四区键盘、Logo、灯带走精简 UI（不混入图层栈、选区与逐键涂色）
export function isSimplifiedCaps(caps: { primary?: string | null; formFactor?: string | null } | null | undefined): boolean {
  if (!caps) return false;
  return isNonPerKeyCap(caps.primary) || caps.formFactor === 'Logo' || caps.formFactor === 'LightBar';
}

// 后端原始 schema 声明的参数键，发送状态时据此裁剪 params。
const DECLARED_PARAM_KEYS = new Map<string, ReadonlySet<string>>();
const SCHEMA_CAP_CACHE = new Map<string, ParamDef[]>();

export function declaredParamKeys(fxId: string): ReadonlySet<string> | undefined {
  return DECLARED_PARAM_KEYS.get(fxId);
}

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

/** 无对应按键的小键盘分区不展示，避免分区快捷操作出现空按钮。 */
export function visibleZonesOf(zones: Zone[] | undefined, keys: { zone: number }[]): Zone[] {
  return (zones || []).filter((z) => {
    const isNumpad = z.id === 3 || z.name === 'numpad' || z.name === '小键盘' || z.name === '数字键盘' || z.name === 'Numpad';
    return !isNumpad || keys.some((k) => k.zone === z.id);
  });
}

// 透传后端 schema（visibleWhen / 标签 / 默认值 / 枚举项均以后端为准）。
export function normalizeEffects(list: EffectDef[]): EffectDef[] {
  DECLARED_PARAM_KEYS.clear();
  SCHEMA_CAP_CACHE.clear();
  return (list || []).map((fx) => {
    DECLARED_PARAM_KEYS.set(fx.id, new Set(fx.schema.map((p) => p.key)));
    const schema: ParamDef[] = fx.schema.map((p) => ({
      ...p,
      options: p.options ? [...p.options] : p.options,
      visibleWhen: p.visibleWhen ? { key: p.visibleWhen.key, values: [...p.visibleWhen.values] } : p.visibleWhen,
    }));
    return { ...fx, schema };
  });
}

export function filterSchemaForCap(fx: EffectDef | null | undefined, cap: string | null | undefined): ParamDef[] {
  if (!fx) return [];
  if (!isNonPerKeyCap(cap)) return fx.schema;
  const cacheKey = `${fx.id}|${cap}`;
  const hit = SCHEMA_CAP_CACHE.get(cacheKey);
  if (hit) return hit;
  const filtered: ParamDef[] = [];
  for (const p of fx.schema) {
    if (NON_PER_KEY_HIDDEN_PARAMS.has(p.key)) continue;
    if (p.key === 'style' && p.options) {
      const hidden = NON_PER_KEY_HIDDEN_STYLES[fx.id] || [];
      const opts = p.options.filter((o) => !hidden.includes(o));
      const def = opts.includes(String(p.default)) ? String(p.default) : (opts[0] ?? String(p.default));
      filtered.push({ ...p, options: opts, default: def });
      continue;
    }
    filtered.push(p);
  }
  SCHEMA_CAP_CACHE.set(cacheKey, filtered);
  return filtered;
}

export const defaultParams = (fx: EffectDef | null | undefined): Record<string, string> =>
  defaultParamsFromSchema(fx?.schema || []);

export const defaultParamsForCap = (fx: EffectDef | null | undefined, cap?: string | null): Record<string, string> =>
  defaultParamsFromSchema(filterSchemaForCap(fx, cap));

function defaultParamsFromSchema(schema: ParamDef[]): Record<string, string> {
  const params: Record<string, string> = {};
  for (const p of schema) params[p.key] = String(p.default ?? '');
  return params;
}

export const fmtNum = (v: number, step: number): string => {
  if (!Number.isFinite(v)) return '0';
  const dec = step < 0.001 ? 4 : step < 0.01 ? 3 : step < 0.1 ? 2 : step < 1 ? 1 : 0;
  const s = v.toFixed(dec);
  return dec > 0 ? s.replace(/\.?0+$/, '') || '0' : s;
};

const PERCENT_PARAMS = new Set([
  'brightness', 'minBright', 'density', 'saturation', 'spread', 'noiseFloor', 'skyFlash', 'sparks',
  'intensity', 'duty', 'smoothing', 'sensitivity', 'centerX', 'centerY', 'spreadBright', 'bend',
]);

// 参数存储仍为后端值域，此处仅负责前端显示量纲（规范 §1.6）
export function formatSliderValue(fxId: string | null | undefined, def: ParamDef, v: number, lang: 'zh' | 'en'): string {
  const key = def.key;
  const step = def.step ?? 1;
  if (key === 'speed' || key === 'decaySpeed' || key === 'gain') return `${(Number.isFinite(v) ? v : 1).toFixed(1)}x`;
  if (key === 'direction' || key === 'angle') return `${Math.round(v)}°`;
  if (PERCENT_PARAMS.has(key)) return `${Math.round(v * 100)}%`;
  if (key === 'trail' && fxId === 'marquee') return lang === 'zh' ? `${Math.round(v)} 格` : `${Math.round(v)}`;
  if (key === 'width' || key === 'radius' || key === 'trail') return lang === 'zh' ? `${fmtNum(v, step)} 键距` : `${fmtNum(v, step)} keyU`;
  if (key === 'fade' || key === 'holdTime' || key === 'attack' || key === 'release' || key === 'coolRate') return `${fmtNum(v, step)}s`;
  if (key === 'bands' || key === 'arms' || key === 'bolts' || key === 'beams') return String(Math.round(v));
  return fmtNum(v, step);
}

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

export const EFFECT_DESC: Record<string, { zh: string; en: string }> = {
  'static-solid': { zh: '整盘单色常亮', en: 'Solid single color' },
  'static-gradient': { zh: '多色静态渐变', en: 'Static gradient' },
  'static-zone': { zh: '按分区或键组着色', en: 'Color by zone' },
  breathing: { zh: '亮度柔和起伏', en: 'Brightness pulse' },
  rainbow: { zh: '彩虹光谱流动', en: 'Flowing spectrum' },
  flow: { zh: '柔和色带流动', en: 'Smooth color drift' },
  wave: { zh: '光带按方向推进', en: 'Directional waves' },
  vortex: { zh: '绕中心螺旋旋转', en: 'Spiral around center' },
  scan: { zh: '光束扫过键盘', en: 'Sweeping light beam' },
  marquee: { zh: '按顺序逐格点亮', en: 'Sequential chase' },
  rain: { zh: '光点自上而下落', en: 'Falling rain trails' },
  sparkle: { zh: '按键随机闪烁', en: 'Random key twinkle' },
  fire: { zh: '自下而上火焰渐变', en: 'Rising flames' },
  lightning: { zh: '随机闪现电弧', en: 'Random flash arcs' },
  'reactive-key': { zh: '按下单键后渐灭', en: 'Key fades on press' },
  'reactive-zone': { zh: '按键点亮所在分区', en: 'Lights key zone' },
  ripple: { zh: '从按键向外扩散', en: 'Ripples from keys' },
  beam: { zh: '从按键向两侧射出', en: 'Linear beam from key' },
  heatmap: { zh: '按使用频率着色', en: 'Colors by key usage' },
  'audio-viz': { zh: '随系统音频跳动', en: 'Reacts to audio' },
  'screen-ambient': { zh: '同步屏幕画面色彩', en: 'Syncs with screen' },
  'system-status': { zh: '实时系统状态', en: 'Live system status' },
  'custom-paint': { zh: '手动逐键涂色', en: 'Paint keys by hand' },
};

export function effectDesc(fx: EffectDef | null | undefined, lang: 'zh' | 'en'): string {
  if (!fx) return '';
  const d = EFFECT_DESC[fx.id];
  if (d) return lang === 'en' ? d.en : d.zh;
  return effectStyleOptions(fx).slice(0, 3).map((s) => localizeTerm(s, lang, fx?.id, 'style')).join(' / ');
}

const TERM_EN: Record<string, string> = {
  样式: 'Style', 模式: 'Mode', 主色: 'Color', 次色: 'Color 2', 辅色: 'Color 2', 基色: 'Base Color',
  调色盘: 'Palette', 分区调色盘: 'Zone Palette', 键组配色: 'Group Colors', 色彩模式: 'Color Mode',
  方向: 'Direction', 反向: 'Reverse', 速度: 'Speed', 速率: 'Speed', 扩散速度: 'Spread Speed', 消退速度: 'Fade Speed',
  启用底色: 'Background', 底色: 'Background Color', 亮度: 'Brightness', 饱和度: 'Saturation', 扩散范围: 'Spread', 渐变跨度: 'Span',
  '中心 X': 'Center X', '中心 Y': 'Center Y', 水波干涉: 'Wave Interference', 纹理密度: 'Scale', 扭曲度: 'Twist',
  拖尾长度: 'Tail', 尾迹长度: 'Trail', 谷底亮度: 'Min Bright', 暗部亮度: 'Min Bright', 占空比: 'Duty Cycle',
  升温灵敏度: 'Sensitivity', 烈度: 'Intensity', 火星密度: 'Spark Density', 冷却时长: 'Cooldown', 保持时长: 'Hold Time',
  并发上限: 'Max Bolts', 电弧宽度: 'Arc Width', 苍穹闪光: 'Sky Flash', 扇叶数: 'Arms', 光带数: 'Bands',
  密度: 'Density', 轨道密度: 'Lane Density', 星点密度: 'Sparkle Density', 余晖时长: 'Fade Duration',
  弯曲度: 'Bend', 扩散亮度: 'Spread Bright', 扇叶宽度: 'Blade Width', 粒子密度: 'Particle Density', 矩阵样式: 'Matrix Style',
  扩散半径: 'Radius', 扩散形状: 'Shape', 爆发半径: 'Burst Radius', 环宽: 'Ring Width', 光束宽度: 'Beam Width', 扫光宽度: 'Scan Width', 光束数: 'Beams',
  平滑: 'Smoothing', 忽略黑边: 'Ignore Black Bars', 增益: 'Gain', 噪声门限: 'Noise Floor',
  低频主色: 'Low Color', 高频辅色: 'High Color', 电光色: 'Arc Color', 电弧辅色: 'Arc Color 2',
  光束色: 'Beam Color', 扫光色: 'Scan Color', 涟漪色: 'Ripple Color', 触发色: 'Trigger Color',
  按住常亮: 'Hold Pressed', 倾角: 'Tilt', 焰色阶: 'Flame Palette', '冷→暖色阶': 'Cool → Warm Palette',
  上升响应: 'Attack', 回落衰减: 'Release',
  主键区: 'Alpha', 功能区: 'Function', 功能键: 'Function', 方向键: 'Arrows', 小键盘: 'Numpad',
  色相跨度: 'Hue Spread', 指标: 'Metric', 压暗: 'Dim',
  常规: 'Normal', 警告: 'Warning', 高危: 'Critical', 插电: 'Plugged in',
  显示位置: 'Position', 第一行: 'Row 1', 第二行: 'Row 2', 第三行: 'Row 3', 第四行: 'Row 4',
  量程下限: 'Range min', 量程上限: 'Range max', 警告阈值: 'Warn at', 高危阈值: 'Critical at',
  末格平滑: 'Smooth end', 反向填充: 'Reverse fill', 充电末格呼吸: 'Charge pulse',
  背景压暗: 'Backdrop dim', 淡入淡出: 'Fade', 采样间隔: 'Poll interval', 进阶: 'Advanced',
  电池电量: 'Battery', 'CPU 占用': 'CPU usage', 内存占用: 'Memory usage', 电源: 'Power', 性能: 'Performance', 电源切换: 'Power source',
};

export const EFFECT_NAME_EN: Record<string, string> = {
  'static-solid': 'Solid', 'static-gradient': 'Gradient', 'static-zone': 'Zone Static',
  breathing: 'Breathing', rainbow: 'Rainbow', flow: 'Flow', wave: 'Wave', vortex: 'Vortex',
  scan: 'Scan', marquee: 'Marquee', rain: 'Rain', sparkle: 'Sparkle',
  fire: 'Fire', lightning: 'Lightning',
  'reactive-key': 'Single Key', 'reactive-zone': 'Zone Reactive', ripple: 'Ripple', beam: 'Beam', heatmap: 'Heatmap',
  'audio-viz': 'Audio Sync', 'screen-ambient': 'Screen Sync', 'system-status': 'System Status', 'custom-paint': 'Custom Paint',
};

// 英文 canonical 枚举 ID 的集中展示映射；同 ID 在不同参数下语义不同的用 TERM_CONTEXT 覆盖。
const TERM_STABLE: Record<string, { zh: string; en: string }> = {
  single: { zh: '单色', en: 'Single' },
  'metric-bar': { zh: '单指标条', en: 'Metric bar' },
  'metric-dashboard': { zh: '四行总览', en: 'Dashboard' },
  bar: { zh: '单条', en: 'Bar' },
  dashboard: { zh: '多行总览', en: 'Dashboard' },
  progress: { zh: '进度条', en: 'Progress' },
  solid: { zh: '整段同色', en: 'Solid' },
  breath: { zh: '呼吸', en: 'Breath' },
  digits: { zh: '1–0', en: '1–0' },
  top: { zh: 'Q–P', en: 'Q–P' },
  home: { zh: 'A–;', en: 'A–;' },
  bottom: { zh: 'Z–/', en: 'Z–/' },
  battery: { zh: '电池', en: 'Battery' },
  cpu: { zh: 'CPU', en: 'CPU' },
  memory: { zh: '内存', en: 'Memory' },
  gpu: { zh: 'GPU', en: 'GPU' },
  dual: { zh: '双色', en: 'Dual' },
  multi: { zh: '多彩', en: 'Multi' },
  linear: { zh: '线性', en: 'Linear' },
  hsv: { zh: '经典光谱', en: 'HSV' },
  palette: { zh: '自定义色盘', en: 'Palette' },
  sync: { zh: '同步', en: 'Sync' },
  stagger: { zh: '交错', en: 'Stagger' },
  rotate: { zh: '旋转', en: 'Rotate' },
  expand: { zh: '扩散', en: 'Expand' },
  random: { zh: '随机', en: 'Random' },
  smooth: { zh: '平滑', en: 'Smooth' },
  cloud: { zh: '云雾', en: 'Cloud' },
  drift: { zh: '游走', en: 'Drift' },
  matrix: { zh: '矩阵', en: 'Matrix' },
  row: { zh: '单行', en: 'Row' },
  column: { zh: '单列', en: 'Col' },
  col: { zh: '单列', en: 'Column' },
  cw: { zh: '顺时针螺旋', en: 'CW' },
  ccw: { zh: '逆时针螺旋', en: 'CCW' },
  rings: { zh: '圆环', en: 'Rings' },
  spiral: { zh: '螺旋', en: 'Spiral' },
  snake: { zh: '蛇形', en: 'Snake' },
  interleave: { zh: '交错', en: 'Interleave' },
  border: { zh: '外框', en: 'Border' },
  oneway: { zh: '单向', en: 'One-Way' },
  bounce: { zh: '折返平滑', en: 'Ping-Pong' },
  collide: { zh: '对撞', en: 'Collide' },
  volley: { zh: '齐射', en: 'Volley' },
  drop: { zh: '细雨', en: 'Drop' },
  splash: { zh: '溅落', en: 'Splash' },
  twinkle: { zh: '闪烁', en: 'Twinkle' },
  firefly: { zh: '萤火', en: 'Firefly' },
  burst: { zh: '爆发', en: 'Burst' },
  rising: { zh: '升腾', en: 'Rising' },
  ember: { zh: '余烬', en: 'Ember' },
  storm: { zh: '雷暴', en: 'Storm' },
  sheet: { zh: '云闪', en: 'Sheet' },
  neighbor: { zh: '邻近扩散', en: 'Neighbor' },
  zone: { zh: '所属分区', en: 'Zone' },
  edge: { zh: '屏幕边缘', en: 'Edge' },
  average: { zh: '全屏主色', en: 'Average' },
  focus: { zh: '区域聚焦', en: 'Focus' },
  bars: { zh: '柱状', en: 'Bars' },
  mirror: { zh: '镜像', en: 'Mirror' },
  beat: { zh: '节拍闪烁', en: 'Beat' },
  circle: { zh: '圆形', en: 'Circle' },
  cross: { zh: '十字', en: 'Cross' },
  diamond: { zh: '菱形', en: 'Diamond' },
  square: { zh: '方形', en: 'Square' },
  loop: { zh: '首尾循环', en: 'Loop' },
  main: { zh: '主键区', en: 'Alpha' },
  function: { zh: '功能区', en: 'Function' },
  arrows: { zh: '方向键', en: 'Arrows' },
  numpad: { zh: '小键盘', en: 'Numpad' },
};

const TERM_CONTEXT: Record<string, { zh: string; en: string }> = {
  'rainbow.style.linear': { zh: '流动', en: 'Flowing' },
  'flow.style.cloud': { zh: '云雾', en: 'Cloud' },
  'flow.matrixStyle.diagonal': { zh: '斜线', en: 'Diagonal' },
  'flow.matrixStyle.column': { zh: '列雨', en: 'Column' },
  'flow.matrixStyle.laser': { zh: '激光', en: 'Laser' },
  'flow.matrixStyle.diffuse': { zh: '扩散', en: 'Diffuse' },
  'wave.style.mirror': { zh: '镜像', en: 'Mirror' },
  'audio-viz.style.mirror': { zh: '对称', en: 'Mirror' },
  'audio-viz.style.beat': { zh: '闪烁', en: 'Beat' },
  'wave.style.bars': { zh: '柱状', en: 'Bars' },
  'audio-viz.style.bars': { zh: '柱状', en: 'Bars' },
  'scan.style.oneway': { zh: '单向', en: 'One-Way' },
  'scan.style.bounce': { zh: '往返', en: 'Bounce' },
  'scan.style.collide': { zh: '对撞', en: 'Collide' },
  'scan.style.volley': { zh: '齐射', en: 'Volley' },
  'marquee.style.row': { zh: '行序', en: 'Row' },
  'marquee.style.snake': { zh: '蛇行', en: 'Snake' },
  'marquee.style.interleave': { zh: '交错', en: 'Interleave' },
  'marquee.style.border': { zh: '外框', en: 'Border' },
  'ripple.shape.square': { zh: '方形', en: 'Square' },
  'reactive-zone.shape.square': { zh: '方形', en: 'Square' },
};

export function localizeTerm(text: string, lang: 'zh' | 'en', fxId?: string | null, key?: string | null): string {
  const ctx = fxId && key ? TERM_CONTEXT[`${fxId}.${key}.${text}`] : undefined;
  const stable = ctx || TERM_STABLE[text];
  if (stable) return lang === 'en' ? stable.en : stable.zh;
  if (lang === 'zh') return text;
  return TERM_EN[text] || text;
}

// system-status 多行总览的行位支持显式留空（空串），不属于未知枚举值。
const SYS_STATUS_EMPTY_KEYS = new Set(['row1', 'row2', 'row3', 'row4']);

/** 未知枚举值回落到该参数默认值（非 per-key 下同时校验过滤后的 style 选项）。 */
export function normalizeParamValue(fx: EffectDef | null | undefined, key: string, value: string, cap?: string | null): string {
  if (value === '' && fx?.id === 'system-status' && SYS_STATUS_EMPTY_KEYS.has(key)) return value;
  const def = filterSchemaForCap(fx, cap).find((p) => p.key === key);
  if (def?.kind === 'enum' && def.options?.length && !def.options.includes(value)) {
    const d = String(def.default ?? '');
    return def.options.includes(d) ? d : def.options[0];
  }
  return value;
}

export function layerStyle(layer: LayerState, fx: EffectDef | null | undefined): string {
  return String(layer.params?.style ?? fx?.schema.find((p) => p.key === 'style')?.default ?? '');
}

export function isCustomPaintLayer(layer: LayerState | null | undefined): boolean {
  return layer?.fxId === CUSTOM_PAINT_ID;
}

// 固件预设显示名由后端下发（含英文名），前端不再按协议数字码做映射。
export function fwPresetLabel(fp: { name: string; nameEn?: string | null }, lang: string): string {
  return lang === 'en' && fp.nameEn ? fp.nameEn : fp.name;
}

export const NATIVE_EFFECT_NAME_EN: Record<string, string> = {
  单色: 'Single',
  呼吸: 'Breathing',
  混色: 'Mix',
  波浪: 'Wave',
  涟漪: 'Ripple',
  七彩跑马: 'Color Marquee',
};

// 与后端 MapDirectNativeEffect 保持一致：只有这些效果可原样直通原生直控设备。
export const NATIVE_DIRECT_MAP: Record<string, string> = {
  'static': 'static',
  'static-solid': 'static',
  breathing: 'breathing',
  wave: 'wave',
  rain: 'rain',
  'color-cycle': 'color-cycle',
};

/** 原生直控效果 id 映射到设备硬件能力里的简化效果 id；无法直通返回 null。 */
export function nativeDirectEffect(fxId: string): string | null {
  return NATIVE_DIRECT_MAP[fxId] ?? null;
}

/** 按 RGB 粗略命名颜色，用于其他灯光状态文案（如「呼吸 · 冰蓝」）。 */
export function colorName(hex: string | null | undefined, lang: 'zh' | 'en'): string {
  const m = /^#?([0-9a-f]{6})/i.exec((hex || '').trim());
  if (!m) return lang === 'en' ? 'White' : '白色';
  const r = parseInt(m[1].slice(0, 2), 16) / 255;
  const g = parseInt(m[1].slice(2, 4), 16) / 255;
  const b = parseInt(m[1].slice(4, 6), 16) / 255;
  const max = Math.max(r, g, b);
  const min = Math.min(r, g, b);
  const l = (max + min) / 2;
  const d = max - min;
  const s = d === 0 ? 0 : d / (1 - Math.abs(2 * l - 1));
  if (l < 0.12) return lang === 'en' ? 'Black' : '黑色';
  if (s < 0.12) return lang === 'en' ? (l > 0.82 ? 'White' : 'Gray') : (l > 0.82 ? '白色' : '灰色');
  let h = 0;
  if (max === r) h = ((g - b) / d) % 6;
  else if (max === g) h = (b - r) / d + 2;
  else h = (r - g) / d + 4;
  h = (h * 60 + 360) % 360;
  const bands: [number, string, string][] = [
    [12, '红色', 'Red'],
    [38, '橙色', 'Orange'],
    [65, '黄色', 'Yellow'],
    [150, '绿色', 'Green'],
    [185, '青色', 'Cyan'],
    [205, '冰蓝', 'Ice Blue'],
    [255, '蓝色', 'Blue'],
    [290, '紫色', 'Purple'],
    [335, '粉色', 'Pink'],
    [360, '红色', 'Red'],
  ];
  for (const [end, zh, en] of bands) {
    if (h < end) return lang === 'en' ? en : zh;
  }
  return lang === 'en' ? 'Red' : '红色';
}

export function pctFill(val: number, min: number, max: number): string {
  return `--p:${max === min ? 0 : ((val - min) / (max - min)) * 100}%`;
}

export function nativeEffectName(label: string, lang: string): string {
  return lang === 'en' ? NATIVE_EFFECT_NAME_EN[label] || label : label;
}

export function hasNativeEffects(caps: { nativeEffects?: Record<string, string> | null } | null | undefined): boolean {
  return !!caps?.nativeEffects && Object.keys(caps.nativeEffects).length > 0;
}
