using TopLapRgb.Core;

namespace TopLapRgb.Tests;

public sealed class RenderHarness
{
    public LightingEngine Engine { get; }
    public KeyboardLayout Layout => Engine.Layout;

    private RenderHarness(LightingEngine engine) => Engine = engine;

    public static RenderHarness Create(LightingState state, KeyboardLayout? layout = null, bool stubs = true,
        IAudioSpectrumSource? audio = null, IScreenSampleSource? screen = null, ITelemetryProvider? telemetry = null)
    {
        if (stubs)
        {
            audio ??= new StubAudio();
            screen ??= new StubScreen();
            telemetry ??= new StubTelemetry();
        }
        var engine = new LightingEngine(layout ?? TestLayouts.Generic(), audio, screen, telemetry);
        engine.ApplyState(state);
        return new RenderHarness(engine);
    }

    public RgbColor[] FrameAt(double time)
    {
        var buffer = new RgbColor[Engine.LedCount];
        Engine.Render(time, buffer);
        return buffer;
    }

    // Renders frames at 0, 1/fps, ..., seconds (inclusive).
    public RgbColor[][] Timeline(double seconds, double fps)
    {
        int steps = (int)Math.Round(seconds * fps);
        var frames = new RgbColor[steps + 1][];
        for (int i = 0; i <= steps; i++)
            frames[i] = FrameAt(i / fps);
        return frames;
    }
}

public sealed class StubAudio : IAudioSpectrumSource
{
    public int BandCount { get; set; } = 16;
    public float Level { get; set; } = 0.6f;

    public void ReadSpectrum(Span<float> bands)
    {
        for (int i = 0; i < bands.Length; i++)
            bands[i] = Level * (0.35f + 0.65f * (i + 1) / bands.Length);
    }
}

public sealed class StubScreen : IScreenSampleSource
{
    public int Columns { get; set; } = 8;
    public int Rows { get; set; } = 5;
    public RgbColor Color { get; set; } = new(255, 90, 40);

    public void Sample(Span<RgbColor> grid) => grid.Fill(Color);
}

public sealed class StubTelemetry : ITelemetryProvider
{
    public TelemetrySnapshot? Current { get; set; } = new(PowerMode.Balanced, 65f, 80, PowerEnv.AC, false);
}

public static class TestLayouts
{
    private static KeyboardLayout? _generic;

    public static KeyboardLayout Generic() => _generic ??= KeyboardLayout.LoadFile(FindLayoutFile("generic-ansi-104.json"));

    public static KeyboardLayout Tiny()
    {
        const string json = """
        {
          "id": "tiny",
          "name": "Tiny",
          "unitsW": 4,
          "unitsH": 2,
          "rows": [
            { "y": 0, "keys": [ {"label":"A","x":0}, {"label":"B","x":1}, {"label":"C","x":2}, {"label":"D","x":3} ] },
            { "y": 1, "keys": [ {"label":"E","x":0}, {"label":"F","x":1}, {"label":"G","x":2}, {"label":"H","x":3} ] }
          ]
        }
        """;
        return KeyboardLayout.FromJson(json);
    }

    public static KeyboardLayout WithLeds(int count)
    {
        var keys = new System.Text.StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (i > 0) keys.Append(',');
            keys.Append("{\"label\":\"K").Append(i).Append("\",\"x\":").Append(i).Append('}');
        }
        string json = "{\"id\":\"zones-" + count + "\",\"name\":\"Zones " + count
            + "\",\"unitsW\":" + count + ",\"unitsH\":1,\"rows\":[{\"y\":0,\"keys\":[" + keys + "]}]}";
        return KeyboardLayout.FromJson(json);
    }

    public static string FindLayoutFile(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "layouts", name);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"layouts/{name} not found.");
    }
}
