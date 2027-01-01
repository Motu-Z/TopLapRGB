using TopLapRgb.Core.Effects;

namespace TopLapRgb.Core;

public sealed class LightingEngine
{
    private sealed class CompiledLayer
    {
        public string Id = "";
        public LightEffect Effect = null!;
        public KeyMask? Mask;
        public BlendMode Blend;
        public float Opacity = 1f;
        public bool LumaKey;
        public bool Visible = true;
        public int AttachedLayoutKey;
        public bool LayoutAttached;
    }

    private readonly KeyboardLayout _layout;
    private readonly LedPoint[] _leds;
    private readonly LedPoint[] _mappedLeds;
    private int _layoutKey;
    private readonly int _count;
    private LedPoint[] _renderLeds;
    private float _renderAspect;
    private bool _canvasMapped;
    private CoordRect _mapRect = new();
    private float _mapMinX;
    private float _mapMinY;
    private float _mapSpanX = 1f;
    private float _mapSpanY = 1f;
    private readonly RgbColor[] _scratch;
    private readonly LinearRgba[] _accum;
    private readonly IAudioSpectrumSource? _audio;
    private readonly IScreenSampleSource? _screen;
    private readonly ITelemetryProvider? _telemetry;
    private readonly ISignalReader? _signals;
    private List<CompiledLayer> _layers = new();
    private KeyGroupSet _keyGroups = KeyGroupSet.Empty;

    private const int DcPowerSaveDefaultMaxFps = 8;
    private const float DcPowerSaveDefaultBrightnessCap = 0.3f;
    private const float DcPowerSaveDefaultSpeedScale = 0.8f;
    private const int DefaultEcoIdleMaxFps = 8;
    private const float DefaultEcoIdleBrightnessCap = 0.3f;
    private const float DefaultEcoIdleSpeedScale = 0.8f;

    private float _brightness = 1f;
    private int _targetFps = 15;
    private float _globalSpeed = 1f;
    private int _idleTimeout;
    private int _idleFadeSeconds;
    private int _wakeFadeSeconds;
    private string _idleAction = LightingOptions.IdleActionEco;
    private int _ecoMaxFps = DefaultEcoIdleMaxFps;
    private float _ecoBrightnessCap = DefaultEcoIdleBrightnessCap;
    private float _ecoSpeedScale = DefaultEcoIdleSpeedScale;
    private double _wakeStartTime = double.NaN;
    private double _wakeFrom;
    private double _ecoFadeStart = double.NaN;
    private float _ecoFrom = 1f;
    private double _lastIdleLevel = 1.0;
    private HwCapability _hwCap = HwCapability.PerKey;
    private RunMode _runMode = RunMode.ActiveSoftware;
    private PowerEnv _powerEnv = PowerEnv.AC;
    private DcPolicy _dcPolicy = DcPolicy.PowerSave;
    private int _dcMaxFps = DcPowerSaveDefaultMaxFps;
    private float _dcBrightnessCap = DcPowerSaveDefaultBrightnessCap;
    private float _dcSpeedScale = DcPowerSaveDefaultSpeedScale;

    private double _lastTime;
    private double _worldTime;
    private double _animTime;
    private double _lastActivity;

    public LightingEngine(KeyboardLayout layout, IAudioSpectrumSource? audio = null, IScreenSampleSource? screen = null, ITelemetryProvider? telemetry = null, ISignalReader? signals = null)
    {
        _layout = layout;
        _leds = layout.Leds;
        _mappedLeds = new LedPoint[_leds.Length];
        _renderLeds = _leds;
        _renderAspect = layout.AspectRatio;
        _layoutKey = layout.Id.GetHashCode(StringComparison.Ordinal);
        _count = _leds.Length;
        _scratch = new RgbColor[_count];
        _accum = new LinearRgba[_count];
        _audio = audio;
        _screen = screen;
        _telemetry = telemetry;
        _signals = signals;
    }

    public KeyboardLayout Layout => _layout;
    public int LedCount => _count;

    /// <summary>按 CoordRect 将设备 LED 映射到共享画布归一化坐标；只在配置变化时调用，渲染零分配。</summary>
    public void SetCanvasMapping(CoordRect rect, float minX, float minY, float spanX, float spanY, float aspect)
    {
        if (!(rect.W > 0f) || !(rect.H > 0f) || !(spanX > 0f) || !(spanY > 0f)
            || !float.IsFinite(minX) || !float.IsFinite(minY) || !float.IsFinite(aspect) || !(aspect > 0f))
        {
            ClearCanvasMapping();
            return;
        }
        if (_canvasMapped && _mapRect == rect && _mapMinX == minX && _mapMinY == minY
            && _mapSpanX == spanX && _mapSpanY == spanY && _renderAspect == aspect)
            return;
        float invSpanX = 1f / spanX;
        float invSpanY = 1f / spanY;
        for (int i = 0; i < _count; i++)
        {
            var led = _leds[i];
            _mappedLeds[i] = led with
            {
                X = (rect.X + led.X * rect.W - minX) * invSpanX,
                Y = (rect.Y + led.Y * rect.H - minY) * invSpanY,
                Width = led.Width * rect.W * invSpanX,
                Height = led.Height * rect.H * invSpanY,
            };
        }
        _canvasMapped = true;
        _renderLeds = _mappedLeds;
        _renderAspect = aspect;
        _mapRect = rect;
        _mapMinX = minX;
        _mapMinY = minY;
        _mapSpanX = spanX;
        _mapSpanY = spanY;
        BumpLayoutKey();
    }

    public void ClearCanvasMapping()
    {
        if (!_canvasMapped) return;
        _canvasMapped = false;
        _renderLeds = _leds;
        _renderAspect = _layout.AspectRatio;
        BumpLayoutKey();
    }

    private void BumpLayoutKey() => _layoutKey = unchecked(_layoutKey + 1);
    public KeyGroupSet KeyGroups => _keyGroups;
    public double WorldTime => _worldTime;
    /// <summary>平滑动画时钟（限幅累计），与效果收到的 ctx.Time 同轴。</summary>
    public double AnimTime => _animTime;
    public bool AudioConsumersActive { get; private set; }
    public bool ScreenConsumersActive { get; private set; }
    public bool SignalConsumersActive { get; private set; }
    /// <summary>实时联动灯效（音频律动 / 屏幕同步）生效时不受省电压低帧率、亮度与速度。</summary>
    public bool RealtimeConsumersActive { get; private set; }

    public int EffectiveFps => EffectiveFpsAt(_lastTime);

    /// <summary>含空闲省电帧率上限的当前有效帧率。</summary>
    public int EffectiveFpsAt(double time)
    {
        bool save = _powerEnv == PowerEnv.DC && _dcPolicy == DcPolicy.PowerSave;
        int fps = save ? Math.Min(_targetFps, _dcMaxFps) : _targetFps;
        if (IsEcoIdleAt(time)) fps = Math.Min(fps, _ecoMaxFps);
        return Math.Max(1, fps);
    }

    public float EffectiveBrightness
    {
        get
        {
            bool save = _powerEnv == PowerEnv.DC && _dcPolicy == DcPolicy.PowerSave;
            return save ? MathF.Min(_brightness, _dcBrightnessCap) : _brightness;
        }
    }

    public float EffectiveSpeedScale
    {
        get
        {
            bool save = _powerEnv == PowerEnv.DC && _dcPolicy == DcPolicy.PowerSave;
            return save ? MathF.Min(_globalSpeed, _dcSpeedScale) : _globalSpeed;
        }
    }

    public void ApplyState(LightingState state)
    {
        _brightness = (float)Math.Clamp(state.Brightness, 0, 1);
        _targetFps = Math.Clamp(state.TargetFps <= 0 ? 15 : state.TargetFps, 1, 60);
        _globalSpeed = (float)Math.Clamp(state.GlobalSpeedScale, Fx.SpeedMin, Fx.SpeedMax);
        _idleTimeout = Math.Max(0, state.IdleTimeoutSeconds);
        _idleFadeSeconds = Math.Clamp(state.IdleFadeSeconds, 0, 60);
        _wakeFadeSeconds = Math.Clamp(state.WakeFadeSeconds, 0, 60);
        _idleAction = LightingOptions.NormalizeIdleAction(state.IdleAction);
        _ecoMaxFps = Math.Clamp(state.IdleEcoMaxFps <= 0 ? DefaultEcoIdleMaxFps : state.IdleEcoMaxFps, 1, 30);
        _ecoBrightnessCap = (float)Math.Clamp(double.IsFinite(state.IdleEcoBrightnessCap) ? state.IdleEcoBrightnessCap : DefaultEcoIdleBrightnessCap, 0.05, 1.0);
        _ecoSpeedScale = (float)Math.Clamp(double.IsFinite(state.IdleEcoSpeedScale) ? state.IdleEcoSpeedScale : DefaultEcoIdleSpeedScale, 0.2, 1.5);
        if (_wakeFadeSeconds <= 0) _wakeStartTime = double.NaN;
        _hwCap = state.HwCap;
        _runMode = state.RunMode;
        _powerEnv = state.PowerEnv;
        _dcPolicy = state.DcPolicy;
        _dcMaxFps = Math.Clamp(state.DcMaxFps <= 0 ? DcPowerSaveDefaultMaxFps : state.DcMaxFps, 1, 30);
        _dcBrightnessCap = (float)Math.Clamp(double.IsFinite(state.DcBrightnessCap) ? state.DcBrightnessCap : DcPowerSaveDefaultBrightnessCap, 0, 1);
        _dcSpeedScale = (float)Math.Clamp(double.IsFinite(state.DcSpeedScale) ? state.DcSpeedScale : DcPowerSaveDefaultSpeedScale, Fx.SpeedMin, Fx.SpeedMax);
        MarkUserActivity(_lastTime);

        var existing = new Dictionary<string, CompiledLayer>(_layers.Count);
        foreach (var layer in _layers) existing[layer.Id] = layer;
        _keyGroups = KeyGroupSet.Resolve(_layout, state.KeyGroups);

        var next = new List<CompiledLayer>(state.Layers.Count);
        foreach (var ls in state.Layers)
        {
            string id = ls.Id ?? "";
            existing.TryGetValue(id, out var cl);
            if (cl == null || cl.Effect.Id != ls.Effect)
            {
                cl = new CompiledLayer { Id = id, Effect = EffectCatalog.Create(ls.Effect) };
            }
            cl.Visible = ls.Visible;
            cl.Blend = Enum.TryParse<BlendMode>(ls.Blend, true, out var blend) ? blend : BlendMode.Normal;
            cl.Opacity = (float)Math.Clamp(ls.Opacity, 0, 1);
            cl.LumaKey = ls.LumaKey;
            cl.Mask = ls.Mask == null ? null : KeyMask.FromIndices(_count, ls.Mask);
            cl.Effect.Configure(new ParamReader(cl.Effect.Schema, ls.Params));
            if (!cl.LayoutAttached || cl.AttachedLayoutKey != _layoutKey)
            {
                cl.Effect.AttachLayout(_renderLeds, _layoutKey);
                cl.AttachedLayoutKey = _layoutKey;
                cl.LayoutAttached = true;
            }
            if (cl.Effect.SupportsKeyColors) cl.Effect.SetKeyColors(ls.KeyColors);
            cl.Effect.AttachKeyGroups(_keyGroups);
            next.Add(cl);
        }
        _layers = next;
        bool audioConsumers = false;
        bool screenConsumers = false;
        bool signalConsumers = false;
        foreach (var layer in next)
        {
            if (!layer.Visible || layer.Opacity <= 0f) continue;
            if (layer.Effect.RequiresAudio) audioConsumers = true;
            if (layer.Effect.RequiresScreen) screenConsumers = true;
            if (layer.Effect.RequiresSignals) signalConsumers = true;
        }
        AudioConsumersActive = audioConsumers;
        ScreenConsumersActive = screenConsumers;
        SignalConsumersActive = signalConsumers;
        RealtimeConsumersActive = audioConsumers || screenConsumers;
    }

    public void NotifyUserActivity(double time) => MarkUserActivity(time);

    private void MarkUserActivity(double time)
    {
        if (IsEcoIdleAt(time))
        {
            _ecoFrom = EcoDimLevelAt(time);
            _ecoFadeStart = _wakeFadeSeconds <= 0 || _ecoFrom >= 1f ? double.NaN : time;
        }
        _lastActivity = time;
    }

    private float EcoDimRatio()
    {
        float baseBrightness = EffectiveBrightness;
        return baseBrightness > 0f ? MathF.Min(1f, _ecoBrightnessCap / baseBrightness) : 1f;
    }

    private float EcoDimLevelAt(double time)
    {
        float target = EcoDimRatio();
        if (_idleFadeSeconds <= 0) return target;
        double elapsed = time - _lastActivity - _idleTimeout;
        if (elapsed <= 0) return 1f;
        if (elapsed >= _idleFadeSeconds) return target;
        return 1f + (target - 1f) * (float)(elapsed / _idleFadeSeconds);
    }

    private float EcoFadeLevelAt(double time)
    {
        if (_wakeFadeSeconds <= 0) return 1f;
        double elapsed = time - _ecoFadeStart;
        if (elapsed <= 0) return _ecoFrom;
        if (elapsed >= _wakeFadeSeconds) return 1f;
        return _ecoFrom + (1f - _ecoFrom) * (float)(elapsed / _wakeFadeSeconds);
    }

    public bool IsIdleAt(double time) => _idleTimeout > 0 && (time - _lastActivity) > _idleTimeout;

    /// <summary>当前是否仍有随时间变化的画面（动态图层或进行中的渐变）；静态场景可按低频心跳渲染，帧仅随状态变化。</summary>
    public bool NeedsContinuousFramesAt(double time)
    {
        if (_runMode != RunMode.ActiveSoftware) return false;
        if (!double.IsNaN(_wakeStartTime) || !double.IsNaN(_ecoFadeStart)) return true;
        if (IsEcoIdleAt(time))
        {
            if (_idleFadeSeconds > 0 && time - _lastActivity - _idleTimeout < _idleFadeSeconds) return true;
        }
        else if (IsIdleAt(time))
        {
            double fade = IdleFadeLevelAt(time);
            if (fade > 0.0 && fade < 1.0) return true;
        }
        foreach (var layer in _layers)
        {
            if (!layer.Visible || layer.Opacity <= 0f) continue;
            if (layer.Effect.NeedsContinuousFrameUpdate(_audio, _screen)) return true;
        }
        return false;
    }

    private bool IsEcoIdleAt(double time) =>
        !RealtimeConsumersActive && string.Equals(_idleAction, LightingOptions.IdleActionEco, StringComparison.Ordinal) && IsIdleAt(time);

    private float SpeedScaleAt(double time)
    {
        float scale = EffectiveSpeedScale;
        return IsEcoIdleAt(time) ? scale * _ecoSpeedScale : scale;
    }

    /// <summary>空闲熄灯渐暗系数：1 表示正常亮度，0 表示已完全熄灭；省电模式不归零，由省电渐暗系数单独处理。</summary>
    public double IdleFadeLevelAt(double time)
    {
        if (!IsIdleAt(time)) return 1.0;
        if (string.Equals(_idleAction, LightingOptions.IdleActionEco, StringComparison.Ordinal)) return 1.0;
        if (_idleFadeSeconds <= 0) return 0.0;
        double elapsed = time - _lastActivity - _idleTimeout;
        if (elapsed >= _idleFadeSeconds) return 0.0;
        return Math.Clamp(1.0 - elapsed / _idleFadeSeconds, 0.0, 1.0);
    }

    /// <summary>最近一次软件帧提交时的熄灯渐暗系数，用于唤醒时从当前亮度继续渐亮。</summary>
    public double LastIdleLevel => _lastIdleLevel;

    /// <summary>开始由 fromLevel 线性渐亮至正常亮度；时长为 0 时立即恢复。</summary>
    public void BeginWakeFade(double time, double fromLevel = 0.0)
    {
        _wakeFrom = Math.Clamp(fromLevel, 0.0, 1.0);
        _wakeStartTime = _wakeFadeSeconds <= 0 || _wakeFrom >= 1.0 ? double.NaN : time;
    }

    /// <summary>开灯渐亮系数：从起始亮度按固定斜率线性升到 1。</summary>
    public double WakeFadeLevelAt(double time)
    {
        if (double.IsNaN(_wakeStartTime) || _wakeFadeSeconds <= 0) return 1.0;
        double span = _wakeFadeSeconds * (1.0 - _wakeFrom);
        if (span <= 0) return 1.0;
        double elapsed = time - _wakeStartTime;
        if (elapsed <= 0) return _wakeFrom;
        if (elapsed >= span) return 1.0;
        return Math.Clamp(_wakeFrom + elapsed / _wakeFadeSeconds, _wakeFrom, 1.0);
    }

    public void Trigger(int ledIndex, double time)
    {
        MarkUserActivity(time);
        if ((uint)ledIndex >= (uint)_count) return;
        double w = AnimTimeAt(time);
        var point = _renderLeds[ledIndex];
        foreach (var layer in _layers)
            if (layer.Visible)
                layer.Effect.Trigger(ledIndex, point.Zone, point.X, point.Y, w);
    }

    public void Release(int ledIndex, double time)
    {
        MarkUserActivity(time);
        if ((uint)ledIndex >= (uint)_count) return;
        double w = AnimTimeAt(time);
        foreach (var layer in _layers)
            if (layer.Visible)
                layer.Effect.Release(ledIndex, w);
    }

    public void ReleaseAll()
    {
        MarkUserActivity(_lastTime);
        foreach (var layer in _layers) layer.Effect.ReleaseAll();
    }

    public void Render(double time, Span<RgbColor> destination) =>
        RenderCore(time, destination, default, forceOutput: false);

    /// <summary>一次渲染同时输出 sRGB 预览帧与预乘线性帧（硬件出口）。</summary>
    public void Render(double time, Span<RgbColor> destination, Span<LinearRgba> linearDestination) =>
        RenderCore(time, destination, linearDestination, forceOutput: false);

    /// <summary>忽略 RunMode 与空闲门控渲染当前软件配置画面，用于写入固件。</summary>
    public void RenderSnapshot(double time, Span<RgbColor> destination) =>
        RenderCore(time, destination, default, forceOutput: true);

    public void RenderSnapshotLinear(double time, Span<LinearRgba> linearDestination) =>
        RenderCore(time, default, linearDestination, forceOutput: true);

    private void RenderCore(double time, Span<RgbColor> destination, Span<LinearRgba> linearDestination, bool forceOutput)
    {
        bool wantSrgb = !destination.IsEmpty;
        bool wantLinear = !linearDestination.IsEmpty;
        if (wantSrgb && destination.Length < _count) throw new ArgumentException("Destination buffer is smaller than the LED count.", nameof(destination));
        if (wantLinear && linearDestination.Length < _count) throw new ArgumentException("Linear destination buffer is smaller than the LED count.", nameof(linearDestination));
        var output = wantSrgb ? destination[.._count] : default;
        var linearOut = wantLinear ? linearDestination[.._count] : default;
        if (!double.IsFinite(time)) time = _lastTime;
        double dt = time - _lastTime;
        if (!(dt > 0) || double.IsInfinity(dt)) dt = 0;
        double realDt = dt;
        // 恢复帧（唤醒 / 原生模式切回 / 长时间无渲染）的累计间隔不许一次性灌给积分型动画，动画时钟限幅到少量帧区间；收敛型效果用 Elapsed 取真实间隔。
        double maxStep = 2.5 / EffectiveFpsAt(time);
        if (dt > maxStep) dt = maxStep;
        _lastTime = time;

        bool ecoIdle = !forceOutput && IsEcoIdleAt(time);
        bool idle = !forceOutput && !ecoIdle && IsIdleAt(time);
        float idleLevel = 1f;
        if (idle)
        {
            idleLevel = (float)IdleFadeLevelAt(time);
            if (!forceOutput) _lastIdleLevel = idleLevel;
            if (idleLevel <= 0f)
            {
                FillBlack(output, linearOut, wantSrgb, wantLinear);
                return;
            }
        }
        else if (!forceOutput)
        {
            _lastIdleLevel = 1.0;
        }
        float wakeLevel = 1f;
        if (!forceOutput)
        {
            wakeLevel = (float)WakeFadeLevelAt(time);
            if (!double.IsNaN(_wakeStartTime) && wakeLevel >= 1f) _wakeStartTime = double.NaN;
        }
        if (!forceOutput && _runMode != RunMode.ActiveSoftware)
        {
            FillBlack(output, linearOut, wantSrgb, wantLinear);
            return;
        }

        float scale = SpeedScaleAt(time);
        _worldTime += realDt * scale;
        _animTime += dt * scale;
        float scaledDt = (float)(dt * scale);
        var ctx = new EffectContext(_animTime, scaledDt, _renderLeds, _audio, _screen, _telemetry, _renderAspect, _signals, (float)(realDt * scale));
        bool dcOff = _powerEnv == PowerEnv.DC && _dcPolicy == DcPolicy.Off;

        _accum.AsSpan().Clear();
        var frame = _scratch.AsSpan();
        foreach (var layer in _layers)
        {
            if (!layer.Visible || layer.Opacity <= 0f) continue;
            if (dcOff && !layer.Effect.IsStatic) continue;
            frame.Clear();
            layer.Effect.Render(frame, ctx);
            var mask = layer.Mask;
            if (mask == null)
            {
                for (int i = 0; i < _count; i++)
                    Rgba.Blend(ref _accum[i], frame[i], layer.Blend, layer.Opacity, layer.LumaKey);
            }
            else
            {
                for (int i = 0; i < _count; i++)
                    if (mask.Contains(i))
                        Rgba.Blend(ref _accum[i], frame[i], layer.Blend, layer.Opacity, layer.LumaKey);
            }
        }

        float ecoLevel = 1f;
        if (ecoIdle)
        {
            ecoLevel = EcoDimLevelAt(time);
            _ecoFadeStart = double.NaN;
        }
        else if (!double.IsNaN(_ecoFadeStart))
        {
            ecoLevel = EcoFadeLevelAt(time);
            if (ecoLevel >= 1f) _ecoFadeStart = double.NaN;
        }
        float brightness = EffectiveBrightness * idleLevel * wakeLevel * ecoLevel;
        for (int i = 0; i < _count; i++)
        {
            var c = _accum[i];
            // 图层透明处无光；输出至物理键盘时统一按不透明纯黑（熄灯）输出。
            var lin = new LinearRgba(
                Math.Clamp(c.R * brightness, 0f, 1f),
                Math.Clamp(c.G * brightness, 0f, 1f),
                Math.Clamp(c.B * brightness, 0f, 1f), 1f);
            if (wantLinear) linearOut[i] = lin;
            if (wantSrgb) output[i] = lin.ToOpaqueSrgb();
        }
    }

    /// <summary>预测 time 时刻的动画时钟，与 Render 传给效果的 ctx.Time 同轴，供 Trigger/Release 记录交互时间戳。</summary>
    private double AnimTimeAt(double time) => _animTime + Math.Max(0, time - _lastTime) * SpeedScaleAt(time);

    private static void FillBlack(Span<RgbColor> output, Span<LinearRgba> linearOut, bool wantSrgb, bool wantLinear)
    {
        if (wantSrgb)
        {
            var black = new RgbColor(0, 0, 0, 255);
            for (int i = 0; i < output.Length; i++) output[i] = black;
        }
        if (wantLinear)
        {
            var black = new LinearRgba(0f, 0f, 0f, 1f);
            for (int i = 0; i < linearOut.Length; i++) linearOut[i] = black;
        }
    }
}
