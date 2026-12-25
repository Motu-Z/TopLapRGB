using Xunit;

namespace TopLapRgb.Tests;

public sealed class ArchitectureGuardTests
{
    private static readonly string[] GuardedProjects = ["TopLapRgb.Core", "TopLapRgb.Host", "TopLapRgb.Platform.Windows"];

    [Fact]
    public void GuardedProjects_DoNotReferenceDriverProjectOrVendorTokens()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!)!;
        foreach (string project in GuardedProjects)
        {
            string directory = Path.Combine(root, "src", project);
            foreach (string csproj in Directory.GetFiles(directory, "*.csproj"))
            {
                string text = File.ReadAllText(csproj);
                Assert.False(text.Contains("TopLapRgb.Drivers", StringComparison.OrdinalIgnoreCase),
                    $"{csproj} 不得引用 TopLapRgb.Drivers.*");
            }
            foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
                         .Where(path => !IsBuildOutput(path)))
            {
                string text = File.ReadAllText(file);
                Assert.False(text.Contains("TopLapRgb.Drivers", StringComparison.OrdinalIgnoreCase),
                    $"{file} 不得引用 TopLapRgb.Drivers.*");
                Assert.False(text.Contains("Tongfang", StringComparison.OrdinalIgnoreCase),
                    $"{file} 不得出现厂商名 Tongfang");
                Assert.False(text.Contains("048D", StringComparison.OrdinalIgnoreCase),
                    $"{file} 不得出现厂商 VID 048D");
            }
        }
    }

    private static bool IsBuildOutput(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment is "bin" or "obj");

    [Fact]
    public void RetiredEffectFilesAreDeletedAndSystemRuleArbiterHasNoHardcodedIndicatorKeys()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!)!;
        string effectsDir = Path.Combine(root, "src", "TopLapRgb.Core", "Effects");
        foreach (string file in new[] { "StrobeEffect.cs", "SysTelemetryEffect.cs", "StaticEffect.cs", "ReactiveEffect.cs", "AuroraEffect.cs", "ColorCycleEffect.cs" })
            Assert.False(File.Exists(Path.Combine(effectsDir, file)), $"retired effect file still exists: {file}");

        string arbiterPath = Path.Combine(root, "src", "TopLapRgb.Host", "SystemRuleArbiter.cs");
        Assert.True(File.Exists(arbiterPath));
        string src = File.ReadAllText(arbiterPath);
        Assert.DoesNotContain("\"Caps\"", src);
        Assert.DoesNotContain("\"CapsLock\"", src);
        Assert.DoesNotContain("\"Esc\"", src);
    }
}
