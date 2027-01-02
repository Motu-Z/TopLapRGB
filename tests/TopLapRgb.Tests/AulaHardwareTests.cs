using TopLapRgb.Core;
using TopLapRgb.Drivers.Aula;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class AulaHardwareTests
{
    /// <summary>
    /// 真机硬件用例：仅在设置 TOPLAPRGB_HW_TEST=1 并接入 AULA WIN 60 SE 时运行。
    /// 会进入软件推流（切换静态基础层并清灯）再恢复握手记录的原始 GLOBAL/BASE_LAYER；
    /// 请先确认当前灯效设置无需保留。
    /// </summary>
    [SkippableFact]
    [Trait("Category", "Hardware")]
    public void RealDevice_HandshakeStreamAndHandBack()
    {
        Skip.If(Environment.GetEnvironmentVariable("TOPLAPRGB_HW_TEST") != "1",
            "硬件用例需设置 TOPLAPRGB_HW_TEST=1 并接入 AULA WIN 60 SE");

        KeyboardLayout layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("aula-win60se-split.json"));
        var entry = new AulaDriverEntry();
        var devices = new List<ILightingDevice>();
        Assert.True(entry.TryOpen(layout, devices, out string detail), detail);
        ILightingDevice device = Assert.Single(devices);
        Assert.Equal(AulaLightingDevice.Id, device.DriverId);
        Assert.False(device.Faulted);
        Assert.False(device.SoftwareStreaming);

        var frame = new LinearRgba[layout.Leds.Length];
        for (int i = 0; i < frame.Length; i++) frame[i] = new LinearRgba(0.02f, 0.02f, 0.02f, 1f);
        frame[Array.FindIndex(layout.Leds, l => l.Id == "Esc")] = new LinearRgba(1f, 0f, 0f, 1f);
        frame[Array.FindIndex(layout.Leds, l => l.Id == "Fn")] = new LinearRgba(0f, 0f, 1f, 1f);
        // 空格五段独立灯位：自左向右依次红 / 黄 / 绿 / 青 / 蓝。
        (string Id, LinearRgba Color)[] spaceSegments =
        [
            ("SpaceL2", new LinearRgba(1f, 0f, 0f, 1f)),
            ("SpaceL1", new LinearRgba(1f, 1f, 0f, 1f)),
            ("Space", new LinearRgba(0f, 1f, 0f, 1f)),
            ("SpaceR1", new LinearRgba(0f, 1f, 1f, 1f)),
            ("SpaceR2", new LinearRgba(0f, 0f, 1f, 1f)),
        ];
        foreach (var (id, color) in spaceSegments)
            frame[Array.FindIndex(layout.Leds, l => l.Id == id)] = color;

        bool restored = false;
        try
        {
            Assert.True(device.BeginSoftwareStreaming());
            Assert.True(device.SoftwareStreaming);
            Assert.True(device.SubmitFrame(frame));
            Assert.False(device.Faulted);
            // 留出可见时间，便于人工确认：Esc 红、Fn 蓝、空格五段自左向右红/黄/绿/青/蓝、其余微亮。
            Thread.Sleep(800);
            Assert.True(device.SubmitFrame(new LinearRgba[layout.Leds.Length]));
            Assert.False(device.Faulted);
        }
        finally
        {
            restored = device.HandBackToFirmware();
            device.Dispose();
        }

        Assert.True(restored, "交还原始灯效失败（设备可能已故障闭锁，请检查连接后重试）");
        Assert.False(device.SoftwareStreaming);
        Assert.False(device.Faulted);
    }
}
