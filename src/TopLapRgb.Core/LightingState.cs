namespace TopLapRgb.Core;

public sealed class LightingState
{
    public HwCapability HwCap { get; set; } = HwCapability.PerKey;
    public RunMode RunMode { get; set; } = RunMode.ActiveSoftware;
    public PowerEnv PowerEnv { get; set; } = PowerEnv.AC;
    public double Brightness { get; set; } = 1;
    public int TargetFps { get; set; } = 15;
    public double GlobalSpeedScale { get; set; } = 1;
    public bool UseGlobalInput { get; set; } = true;
    public int IdleTimeoutSeconds { get; set; }
    public DcPolicy DcPolicy { get; set; } = DcPolicy.Normal;
    public int DcMaxFps { get; set; } = 15;
    public double DcBrightnessCap { get; set; } = 0.5;
    public double DcSpeedScale { get; set; } = 0.7;
    public bool OpenInAppWindow { get; set; } = true;
    public bool RememberWindowBounds { get; set; } = true;
    public int PreferredPort { get; set; }
    public int LastUsedPort { get; set; }
    public List<LayerState> Layers { get; set; } = new();
}

public sealed class LayerState
{
    public string Id { get; set; } = "";
    public string Effect { get; set; } = "static";
    public bool Visible { get; set; } = true;
    public string Blend { get; set; } = "Normal";
    public double Opacity { get; set; } = 1;
    public bool LumaKey { get; set; }
    public Dictionary<string, string>? Params { get; set; }
    public int[]? Mask { get; set; }
    public Dictionary<int, string>? KeyColors { get; set; }
}

public static class DefaultState
{
    public static LightingState Create() => new()
    {
        Brightness = 1,
        Layers =
        [
            new LayerState
            {
                Id = "l1",
                Effect = "wave",
                Blend = "Normal",
                Opacity = 1,
                Params = new Dictionary<string, string>
                {
                    ["style"] = "单向",
                    ["colorMode"] = "multi",
                    ["color"] = "#9bc0c9",
                    ["color2"] = "#6f8fd8",
                    ["palette"] = "#e06c75,#76c493,#6ea8d6",
                    ["paletteLoop"] = "bounce",
                    ["direction"] = "0",
                    ["wavelength"] = "1.2",
                    ["speed"] = "0.45",
                },
            },
        ],
    };
}
