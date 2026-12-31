using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class IteAuxDriverTests
{
    private static readonly byte[] OffLightbar = [0, 8, 34, 255, 1, 50, 0, 0, 0];
    private static readonly byte[] OffLogo = [0, 8, 35, 255, 1, 50, 0, 0, 0];
    private static readonly byte[] OffHinge = [0, 8, 33, 255, 1, 50, 0, 0, 0];
    private static readonly byte[] HingeWake = [0, 8, 1, 0, 0, 0, 0, 0, 0];

    [Fact]
    public void Protocol_LightbarColorEffects()
    {
        var staticReports = IteAuxProtocol.BuildApply(IteAuxKind.Lightbar, false, "static", "#FF8000", 1f, 0.5f);
        Assert.Equal(2, staticReports.Count);
        Assert.Equal(new byte[] { 0, 20, 2, 1, 255, 128, 0, 0, 0 }, staticReports[0]);
        Assert.Equal(new byte[] { 0, 8, 34, 1, 5, 100, 1, 0, 0 }, staticReports[1]);

        var breathing = IteAuxProtocol.BuildApply(IteAuxKind.Lightbar, false, "breathing", "#00FF00", 0.5f, 1f);
        Assert.Equal(2, breathing.Count);
        Assert.Equal(new byte[] { 0, 20, 2, 1, 0, 255, 0, 0, 0 }, breathing[0]);
        Assert.Equal(new byte[] { 0, 8, 34, 2, 1, 50, 1, 0, 0 }, breathing[1]);

        var rain = IteAuxProtocol.BuildApply(IteAuxKind.Lightbar, false, "rain", "#0000FF", 1f, 0f);
        Assert.Equal(2, rain.Count);
        Assert.Equal(6, rain[1][3]);
        Assert.Equal(10, rain[1][4]); // speedIndex 0 -> 10
        Assert.Equal(1, rain[1][6]);
        Assert.Equal(0, rain[1][7]);
        Assert.Equal(0, rain[1][8]); // 保存位 save=0
    }

    [Fact]
    public void Protocol_LightbarWaveAndSevenColor()
    {
        var wave = IteAuxProtocol.BuildApply(IteAuxKind.Lightbar, false, "wave", "#112233", 0.5f, 1f);
        Assert.Single(wave);
        Assert.Equal(new byte[] { 0, 8, 34, 3, 1, 50, 8, 1, 0 }, wave[0]);

        var cycle = IteAuxProtocol.BuildApply(IteAuxKind.Lightbar, false, "color-cycle", "#112233", 1f, 0.5f);
        Assert.Equal(8, cycle.Count);
        Assert.Equal(new byte[] { 0, 20, 2, 7, 139, 0, 255, 0, 0 }, cycle[0]);
        Assert.Equal(new byte[] { 0, 20, 2, 1, 255, 0, 0, 0, 0 }, cycle[6]);
        Assert.Equal(new byte[] { 0, 8, 34, 2, 5, 100, 8, 0, 0 }, cycle[7]);
    }

    [Fact]
    public void Protocol_LogoEffectMapping()
    {
        var letteringColorCycle = IteAuxProtocol.BuildApply(IteAuxKind.Logo, true, "color-cycle", "#112233", 1f, 0.5f);
        Assert.Single(letteringColorCycle);
        Assert.Equal(new byte[] { 0, 8, 35, 9, 5, 100, 8, 1, 0 }, letteringColorCycle[0]);

        var letteringStatic = IteAuxProtocol.BuildApply(IteAuxKind.Logo, true, "static", "#FF8000", 1f, 0.5f);
        Assert.Equal(2, letteringStatic.Count);
        Assert.Equal(new byte[] { 0, 20, 3, 1, 255, 128, 0, 0, 0 }, letteringStatic[0]);
        Assert.Equal(new byte[] { 0, 8, 35, 1, 5, 100, 1, 1, 0 }, letteringStatic[1]);

        var iconBreathing = IteAuxProtocol.BuildApply(IteAuxKind.Logo, false, "breathing", "#FF0000", 1f, 0.5f);
        Assert.Equal(new byte[] { 0, 20, 3, 1, 255, 0, 0, 0, 0 }, iconBreathing[0]);
        Assert.Equal(new byte[] { 0, 8, 35, 2, 5, 100, 1, 0, 0 }, iconBreathing[1]);

        var iconWave = IteAuxProtocol.BuildApply(IteAuxKind.Logo, false, "wave", "#FF0000", 1f, 0.5f);
        Assert.Equal(2, iconWave.Count); // 图标形仅支持单色/呼吸，其它效果回退单色
        Assert.Equal(1, iconWave[1][3]);
    }

    [Fact]
    public void Device_LetteringLogo_SwitchesNativeEffectCodes()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteUsbLogoDevice(channel, new DeviceKey("hid:048D:7001:FF02:0:logo"), lettering: true);
        channel.Dispose();
        Assert.True(device.BeginSoftwareStreaming());

        foreach ((string effect, byte code) in new[] { ("static", (byte)1), ("breathing", (byte)2), ("wave", (byte)3), ("rain", (byte)6), ("color-cycle", (byte)9) })
        {
            hid.SetReports.Clear();
            Assert.True(device.ApplyNativeEffect(new NativeEffectRequest(effect, "#FF8000", 0.5f, 1f, true)));
            byte[][] effectReports = hid.SetReports.Where(r => r.Length == 9 && r[1] == 8).ToArray();
            Assert.NotEmpty(effectReports);
            Assert.All(effectReports, r =>
            {
                Assert.Equal((byte)35, r[2]);
                Assert.Equal(code, r[3]);
                Assert.Equal((byte)1, r[7]);
            });
            Assert.Equal(effect == "static" ? 2 : 1, effectReports.Length);
        }
    }

    [Fact]
    public void Protocol_HingeUsesControl33Blank1AndNonLetterMapping()
    {
        Assert.Equal((byte)33, IteAuxProtocol.Control(IteAuxKind.Hinge));
        Assert.Equal((byte)1, IteAuxProtocol.Blank(IteAuxKind.Hinge));

        var staticReports = IteAuxProtocol.BuildApply(IteAuxKind.Hinge, false, "static", "#FF8000", 1f, 0.5f);
        Assert.Equal(2, staticReports.Count);
        Assert.Equal(new byte[] { 0, 20, 1, 1, 255, 128, 0, 0, 0 }, staticReports[0]);
        Assert.Equal(new byte[] { 0, 8, 33, 1, 5, 100, 1, 0, 0 }, staticReports[1]);

        var colorCycle = IteAuxProtocol.BuildApply(IteAuxKind.Hinge, false, "color-cycle", "#112233", 1f, 0.5f);
        Assert.Equal(8, colorCycle.Count);
        Assert.Equal(new byte[] { 0, 20, 1, 7, 139, 0, 255, 0, 0 }, colorCycle[0]);
        Assert.Equal(new byte[] { 0, 8, 33, 2, 5, 100, 8, 0, 0 }, colorCycle[7]);
        Assert.Equal(OffHinge, IteAuxProtocol.BuildOff(IteAuxKind.Hinge));
    }

    [Fact]
    public void Protocol_BuildOffReports()
    {
        Assert.Equal(OffLightbar, IteAuxProtocol.BuildOff(IteAuxKind.Lightbar));
        Assert.Equal(OffLogo, IteAuxProtocol.BuildOff(IteAuxKind.Logo));
    }

    [Fact]
    public void Device_Capabilities()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        using var lightbar = new IteLightbarDevice(channel, new DeviceKey("hid:048D:7001:FF02:0:lightbar"));
        channel.Dispose();

        Assert.Equal("tongfang-ite-lightbar", lightbar.DriverId);
        var caps = lightbar.Capabilities;
        Assert.Equal("ITE Lightbar", caps.DefaultName);
        Assert.Equal(HwCapability.None, caps.Primary);
        Assert.Equal(1, caps.ZoneCount);
        Assert.Equal(DeviceFormFactor.LightBar, caps.FormFactor);
        Assert.True(caps.IsBuiltIn);
        Assert.False(caps.SupportsMask);
        Assert.Equal(["static", "breathing", "wave", "rain", "color-cycle"], caps.SupportedEffects!);
        Assert.Equal(4, caps.BrightnessSteps);
        Assert.NotNull(caps.EffectParams);
        Assert.Equal(new EffectParamSupport("rgb", false, true, false), caps.EffectParams!["static"]);
        Assert.Equal(new EffectParamSupport("rgb", true, true, false), caps.EffectParams["breathing"]);
        Assert.Equal(new EffectParamSupport("none", true, true, false), caps.EffectParams["wave"]);
        Assert.Equal(new EffectParamSupport("none", true, true, false), caps.EffectParams["color-cycle"]);

        using var lettering = new IteUsbLogoDevice(channel, new DeviceKey("k:lettering"), lettering: true);
        Assert.Equal(DeviceFormFactor.Logo, lettering.Capabilities.FormFactor);
        Assert.Equal(["static", "breathing", "wave", "rain", "color-cycle"], lettering.Capabilities.SupportedEffects!);
        Assert.Equal(new EffectParamSupport("rgb", true, true, false), lettering.Capabilities.EffectParams!["rain"]);

        using var icon = new IteUsbLogoDevice(new IteAuxChannel(() => new FakeHidChannel(Descriptor(0x7000))), new DeviceKey("k:icon"), lettering: false);
        Assert.Equal(["static", "breathing"], icon.Capabilities.SupportedEffects!);
        Assert.Equal(new EffectParamSupport("rgb", false, true, false), icon.Capabilities.EffectParams!["breathing"]);
        Assert.Equal("ITE Logo", icon.Capabilities.DefaultName);
        Assert.Equal(new Dictionary<string, string> { ["static"] = "单色", ["breathing"] = "呼吸" }, icon.Capabilities.NativeEffects);
        Assert.Equal("七彩跑马", lettering.Capabilities.NativeEffects!["color-cycle"]);
        using var named = new IteLightbarDevice(new IteAuxChannel(() => new FakeHidChannel(Descriptor(0x7001))), new DeviceKey("k:named"), "ITE Lamp");
        Assert.Equal("ITE Lamp", named.Capabilities.DefaultName);
        using var hinge = new IteHingeDevice(new IteAuxChannel(() => new FakeHidChannel(Descriptor(0x7000))), new DeviceKey("k:hinge"));
        Assert.Equal("tongfang-ite-hinge", hinge.DriverId);
        Assert.Equal(DeviceFormFactor.LightBar, hinge.Capabilities.FormFactor);
        Assert.Equal(["static", "breathing", "wave", "rain", "color-cycle"], hinge.Capabilities.SupportedEffects!);
        Assert.Equal(new EffectParamSupport("none", true, true, false), hinge.Capabilities.EffectParams!["color-cycle"]);
        Assert.Equal("ITE Hinge Light", hinge.Capabilities.DefaultName);
    }

    [Fact]
    public void UnsupportedNativeEffect_FallsBackToStaticAndLogsOncePerEffect()
    {
        var warnings = new List<string>();
        var hid = new FakeHidChannel(Descriptor(0x7000));
        var channel = new IteAuxChannel(() => hid);
        using var icon = new IteUsbLogoDevice(channel, new DeviceKey("k:icon-warn"), lettering: false, log: warnings.Add);
        channel.Dispose();
        Assert.True(icon.BeginSoftwareStreaming());

        Assert.False(IteAuxProtocol.TryResolve(IteAuxKind.Logo, false, "wave", out var fallback));
        Assert.Equal((byte)1, fallback.Code);

        Assert.True(icon.ApplyNativeEffect(new NativeEffectRequest("wave", "#FF0000", 0.5f, 1f, true)));
        Assert.True(icon.ApplyNativeEffect(new NativeEffectRequest("wave", "#FF0000", 0.5f, 1f, true)));
        Assert.Single(warnings);
        Assert.All(hid.SetReports.Where(r => r.Length == 9 && r[1] == 8), r => Assert.Equal((byte)1, r[3]));
    }

    [Fact]
    public void Device_StaticSendsColorThenRepeatsSingleEffectWithSaveZero()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteLightbarDevice(channel, new DeviceKey("hid:048D:7001:FF02:0:lightbar"));
        channel.Dispose();

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("static", "#FF8000", 0.5f, 1f, true)));

        Assert.Equal(3, hid.SetReports.Count);
        Assert.Equal(new byte[] { 0, 20, 2, 1, 255, 128, 0, 0, 0 }, hid.SetReports[0]);
        Assert.Equal(new byte[] { 0, 8, 34, 1, 5, 100, 1, 0, 0 }, hid.SetReports[1]);
        Assert.Equal(hid.SetReports[1], hid.SetReports[2]); // Single 100ms 后重发一次
        Assert.All(hid.SetReports, r => Assert.Equal(0, r[8]));
    }

    [Fact]
    public void Device_ColorCycleWritesSevenColorPackets()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteLightbarDevice(channel, new DeviceKey("hid:048D:7001:FF02:0:lightbar"));
        channel.Dispose();

        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("color-cycle", "#FFFFFF", 0.5f, 1f, true)));

        Assert.Equal(8, hid.SetReports.Count);
        Assert.Equal(new byte[] { 0, 20, 2, 7, 139, 0, 255, 0, 0 }, hid.SetReports[0]);
        Assert.Equal(new byte[] { 0, 20, 2, 1, 255, 0, 0, 0, 0 }, hid.SetReports[6]);
        Assert.Equal(new byte[] { 0, 8, 34, 2, 5, 100, 8, 0, 0 }, hid.SetReports[7]);
    }

    [Fact]
    public void Device_OffAndDisabledSendOffReport()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteLightbarDevice(channel, new DeviceKey("hid:048D:7001:FF02:0:lightbar"));
        channel.Dispose();
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(NativeEffectRequest.Off));
        Assert.Single(hid.SetReports);
        Assert.Equal(OffLightbar, hid.SetReports[0]);

        hid.SetReports.Clear();
        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("static", "#FFFFFF", 0.5f, 1f, false)));
        Assert.Single(hid.SetReports);
        Assert.Equal(OffLightbar, hid.SetReports[0]);

        hid.SetReports.Clear();
        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("static", "#FFFFFF", 0.5f, 0f, true)));
        Assert.Single(hid.SetReports);
        Assert.Equal(OffLightbar, hid.SetReports[0]);
    }

    [Fact]
    public void Device_LogoOffUsesLogoControl()
    {
        var hid = new FakeHidChannel(Descriptor(0x7000));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteUsbLogoDevice(channel, new DeviceKey("hid:048D:7000:FF02:0:logo"), lettering: false);
        channel.Dispose();
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(NativeEffectRequest.Off));
        Assert.Equal(OffLogo, Assert.Single(hid.SetReports));
    }

    [Fact]
    public void Device_HingeSendsWakeBeforeColorAndEffectReports()
    {
        var hid = new FakeHidChannel(Descriptor(0x7000, usage: 0));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteHingeDevice(channel, new DeviceKey("hid:048D:7000:FF02:0:hinge"));
        channel.Dispose();
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("static", "#FF8000", 0.5f, 1f, true)));
        Assert.Equal(4, hid.SetReports.Count);
        Assert.Equal(HingeWake, hid.SetReports[0]);
        Assert.Equal(new byte[] { 0, 20, 1, 1, 255, 128, 0, 0, 0 }, hid.SetReports[1]);
        Assert.Equal(new byte[] { 0, 8, 33, 1, 5, 100, 1, 0, 0 }, hid.SetReports[2]);
        Assert.Equal(hid.SetReports[2], hid.SetReports[3]);
        Assert.All(hid.SetReports, r => Assert.Equal(0, r[8]));

        hid.SetReports.Clear();
        Assert.True(device.ApplyNativeEffect(NativeEffectRequest.Off));
        Assert.Equal(OffHinge, Assert.Single(hid.SetReports));
    }

    [Fact]
    public void Device_LogoOnHingeSendsWakeBeforeEffectReports()
    {
        var hid = new FakeHidChannel(Descriptor(0x7000));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteUsbLogoDevice(channel, new DeviceKey("hid:048D:7000:FF02:0:logo"), lettering: false, wakeBeforeApply: true);
        channel.Dispose();
        Assert.True(device.BeginSoftwareStreaming());

        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("breathing", "#FF0000", 0.5f, 1f, true)));
        Assert.Equal(3, hid.SetReports.Count);
        Assert.Equal(HingeWake, hid.SetReports[0]);
        Assert.Equal(new byte[] { 0, 20, 3, 1, 255, 0, 0, 0, 0 }, hid.SetReports[1]);
        Assert.Equal(new byte[] { 0, 8, 35, 2, 5, 100, 1, 0, 0 }, hid.SetReports[2]);
    }

    [Fact]
    public void Device_HandBackLeavesLastNativeEffectWithoutWrites()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteLightbarDevice(channel, new DeviceKey("hid:048D:7001:FF02:0:lightbar"));
        channel.Dispose();
        Assert.True(device.BeginSoftwareStreaming());
        Assert.True(device.ApplyNativeEffect(new NativeEffectRequest("wave", "#FFFFFF", 0.5f, 1f, true)));
        int count = hid.SetReports.Count;

        Assert.True(device.HandBackToFirmware());
        Assert.False(device.SoftwareStreaming);
        Assert.True(device.HandBackBestEffort());
        Assert.Equal(count, hid.SetReports.Count);
    }

    [Fact]
    public void Device_WriteFailureFaultsAndHandBackDoesNotWrite()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        using var device = new IteLightbarDevice(channel, new DeviceKey("hid:048D:7001:FF02:0:lightbar"));
        channel.Dispose();
        Assert.True(device.BeginSoftwareStreaming());
        hid.FailSet = true;

        Assert.False(device.ApplyNativeEffect(new NativeEffectRequest("static", "#FFFFFF", 0.5f, 1f, true)));
        Assert.True(device.Faulted);
        int count = hid.SetReports.Count;
        Assert.True(device.HandBackToFirmware());
        Assert.Equal(count, hid.SetReports.Count);
    }

    [Fact]
    public void Channel_ReadsCapabilityReport()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001)) { CapabilityByte = 0x0B };
        using var channel = new IteAuxChannel(() => hid);
        Assert.True(channel.EnsureOpen());
        Assert.True(channel.TryReadCapability(out byte value));
        Assert.Equal(0x0B, value);
        Assert.Equal(new byte[] { 0, 0xA2, 0, 0, 0, 0, 0, 0, 0 }, hid.SetReports[0]);
    }

    [Fact]
    public void Channel_InvalidatesAndReopensAfterWriteFailure()
    {
        var created = new List<FakeHidChannel>();
        using var channel = new IteAuxChannel(() =>
        {
            var fake = new FakeHidChannel(Descriptor(0x7001));
            created.Add(fake);
            return fake;
        });
        Assert.True(channel.EnsureOpen());
        Assert.True(channel.Write(OffLightbar));
        created[0].FailSet = true;
        Assert.False(channel.Write(OffLightbar));
        Assert.True(created[0].Disposed);
        Assert.False(channel.Write(OffLightbar));
        Assert.True(channel.EnsureOpen());
        Assert.Equal(2, created.Count);
        Assert.True(channel.Write(OffLightbar));
        Assert.False(created[1].Disposed);
    }

    [Fact]
    public void Channel_ReferenceCountKeepsSharedChannelOpen()
    {
        var hid = new FakeHidChannel(Descriptor(0x7001));
        var channel = new IteAuxChannel(() => hid);
        var lightbar = new IteLightbarDevice(channel, new DeviceKey("k:lightbar"));
        var logo = new IteUsbLogoDevice(channel, new DeviceKey("k:logo"), lettering: true);
        channel.Dispose(); // 入口释放自身引用

        lightbar.Dispose();
        Assert.False(hid.Disposed);
        Assert.True(channel.EnsureOpen());
        logo.Dispose();
        Assert.True(hid.Disposed);
        Assert.False(channel.EnsureOpen());
    }

    [Fact]
    public void DriverEntry_NoAuxDescriptorsReturnsFalse()
    {
        using var entry = new IteAuxDriverEntry(() => [], _ => throw new InvalidOperationException(), new FakeEc(), TestLeaseProvider());
        var devices = new List<ILightingDevice>();
        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Empty(devices);
        Assert.Equal("", detail);
    }

    [Fact]
    public void DriverEntry_MountsLightbarAndIconLogoOn7001()
    {
        var ec = new FakeEc();
        ec.Registers[IteBiosProject.Address] = 1; // IDX 表
        var descriptor = Descriptor(0x7001);
        var fake = new FakeHidChannel(descriptor) { CapabilityByte = 4 }; // IDX 表：灯带 + 图标形 Logo
        using var entry = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake), ec, TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Equal(2, devices.Count);
        Assert.Equal("hid:048D:7001:FF02:0:lightbar", devices[0].Key.Value);
        Assert.Equal(IteLightbarDevice.Id, devices[0].DriverId);
        Assert.Equal("hid:048D:7001:FF02:0:logo", devices[1].Key.Value);
        Assert.Equal(IteUsbLogoDevice.Id, devices[1].DriverId);
        Assert.Equal(["static", "breathing"], devices[1].Capabilities.SupportedEffects!);
        Assert.Contains("灯带", detail);
        Assert.Contains("图标形", detail);
        Assert.Contains("0xA2=0x04", detail);
        foreach (var device in devices) device.Dispose();
    }

    [Fact]
    public void DriverEntry_7000Without7001MountsIconLogoAndHinge()
    {
        var descriptor = Descriptor(0x7000, usage: 1);
        var fake = new FakeHidChannel(descriptor);
        using var entry = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake), new FakeEc(), TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Equal(2, devices.Count);
        Assert.Equal("hid:048D:7000:FF02:0:logo", devices[0].Key.Value);
        Assert.Equal(IteUsbLogoDevice.Id, devices[0].DriverId);
        Assert.Equal(["static", "breathing"], devices[0].Capabilities.SupportedEffects!);
        Assert.Equal("hid:048D:7000:FF02:0:hinge", devices[1].Key.Value);
        Assert.Equal(IteHingeDevice.Id, devices[1].DriverId);
        Assert.Equal(["static", "breathing", "wave", "rain", "color-cycle"], devices[1].Capabilities.SupportedEffects!);
        Assert.Contains("图标形", detail);
        Assert.Contains("铰链灯", detail);
        Assert.Contains("experimental", detail);
        foreach (var device in devices) device.Dispose();
    }

    [Fact]
    public void DriverEntry_7000LogoAndHingeShareChannelAndSendWake()
    {
        var descriptor = Descriptor(0x7000, usage: 1);
        var fake = new FakeHidChannel(descriptor);
        int factoryCalls = 0;
        using var entry = new IteAuxDriverEntry(() => [descriptor], d =>
        {
            factoryCalls++;
            return new IteAuxChannel(() => fake);
        }, new FakeEc(), TestLeaseProvider());
        var devices = new List<ILightingDevice>();
        Assert.True(entry.TryOpen(Layout(), devices, out _));
        Assert.Equal(1, factoryCalls);
        Assert.Equal(2, devices.Count);

        Assert.True(devices[0].BeginSoftwareStreaming());
        Assert.True(((INativeEffectDevice)devices[0]).ApplyNativeEffect(new NativeEffectRequest("breathing", "#FF0000", 0.5f, 1f, true)));
        Assert.Equal(HingeWake, fake.SetReports[0]);
        Assert.Equal((byte)35, fake.SetReports[^1][2]);

        fake.SetReports.Clear();
        Assert.True(devices[1].BeginSoftwareStreaming());
        Assert.True(((INativeEffectDevice)devices[1]).ApplyNativeEffect(new NativeEffectRequest("wave", "#112233", 0.5f, 1f, true)));
        Assert.Equal(HingeWake, fake.SetReports[0]);
        Assert.Equal((byte)33, fake.SetReports[^1][2]);
        Assert.All(fake.SetReports, r => Assert.Equal(0, r[8]));

        devices[0].Dispose();
        Assert.False(fake.Disposed);
        devices[1].Dispose();
        Assert.True(fake.Disposed);
    }

    [Fact]
    public void DriverEntry_7001With7000MountsHingeOnSeparateChannel()
    {
        var ec = new FakeEc();
        ec.Registers[IteBiosProject.Address] = 1; // IDX 表
        var lightbar = Descriptor(0x7001);
        var hinge = Descriptor(0x7000, usage: 1);
        var barFake = new FakeHidChannel(lightbar) { CapabilityByte = 4 }; // IDX：灯带 + 图标形 Logo + 铰链
        var hingeFake = new FakeHidChannel(hinge);
        using var entry = new IteAuxDriverEntry(() => [lightbar, hinge],
            d => new IteAuxChannel(() => d.ProductId == 0x7001 ? barFake : hingeFake),
            ec, TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Equal(3, devices.Count);
        Assert.Equal("hid:048D:7001:FF02:0:lightbar", devices[0].Key.Value);
        Assert.Equal("hid:048D:7001:FF02:0:logo", devices[1].Key.Value);
        Assert.Equal("hid:048D:7000:FF02:0:hinge", devices[2].Key.Value);
        Assert.Contains("experimental", detail);

        Assert.True(devices[2].BeginSoftwareStreaming());
        Assert.True(((INativeEffectDevice)devices[2]).ApplyNativeEffect(new NativeEffectRequest("breathing", "#FF0000", 0.5f, 1f, true)));
        Assert.Equal(HingeWake, hingeFake.SetReports[0]);
        Assert.Equal((byte)33, hingeFake.SetReports[^1][2]);
        Assert.All(barFake.SetReports, r => Assert.NotEqual((byte)33, r[2]));
        foreach (var device in devices) device.Dispose();
    }

    [Fact]
    public void DriverEntry_CapabilityHingeFalseSkipsHinge()
    {
        var ec = new FakeEc();
        ec.Registers[IteBiosProject.Address] = 1; // IDX 表
        var lightbar = Descriptor(0x7001);
        var hinge = Descriptor(0x7000, usage: 1);
        var barFake = new FakeHidChannel(lightbar) { CapabilityByte = 2 }; // IDX：无灯带 / 无铰链 / 无 Logo
        var hingeFake = new FakeHidChannel(hinge);
        using var entry = new IteAuxDriverEntry(() => [lightbar, hinge],
            d => new IteAuxChannel(() => d.ProductId == 0x7001 ? barFake : hingeFake),
            ec, TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.DoesNotContain(devices, d => d.DriverId == IteHingeDevice.Id);
        Assert.DoesNotContain("铰链灯", detail);
        foreach (var device in devices) device.Dispose();
    }

    [Fact]
    public void DriverEntry_7001WithoutBiosProjectOverlappingCapabilityDoesNotGuessLogo()
    {
        var ec = new FakeEc { FailReads = true };
        var descriptor = Descriptor(0x7001);
        var fake = new FakeHidChannel(descriptor) { CapabilityByte = 4 }; // 两表重叠值：无项目码不乱猜
        using var entry = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake), ec, TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        var device = Assert.Single(devices);
        Assert.Equal(IteLightbarDevice.Id, device.DriverId);
        Assert.DoesNotContain("0xA2=", detail);
        Assert.DoesNotContain("推断", detail);
        device.Dispose();
    }

    [Fact]
    public void DriverEntry_7001WithoutBiosProjectUniqueCapabilityInfersLetteringLogo()
    {
        var ec = new FakeEc { FailReads = true };
        var descriptor = Descriptor(0x7001);
        var fake = new FakeHidChannel(descriptor) { CapabilityByte = 0x09 }; // 仅 IDA/IDB 表：灯带 + 字母形 Logo
        using var entry = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake), ec, TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.True(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Equal(2, devices.Count);
        Assert.Equal(IteLightbarDevice.Id, devices[0].DriverId);
        Assert.Equal(IteUsbLogoDevice.Id, devices[1].DriverId);
        Assert.Equal(
            ["static", "breathing", "wave", "rain", "color-cycle"],
            devices[1].Capabilities.SupportedEffects!);
        Assert.Contains("无项目码按唯一能力位推断", detail);
        Assert.Contains("0xA2=0x09", detail);
        Assert.Contains("字母形", detail);
        foreach (var device in devices) device.Dispose();
    }

    [Fact]
    public void DriverEntry_CapabilityWithoutFunctionsFailsAndDisposesChannel()
    {
        var ec = new FakeEc();
        ec.Registers[IteBiosProject.Address] = 1; // IDX 表
        var descriptor = Descriptor(0x7001);
        var fake = new FakeHidChannel(descriptor) { CapabilityByte = 8 }; // IDX 表：无灯带 / 无 Logo
        using var entry = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake), ec, TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Empty(devices);
        Assert.Contains("未检测到", detail);
        Assert.True(fake.Disposed);
    }

    [Fact]
    public void DriverEntry_OpenFailureReturnsFalse()
    {
        var descriptor = Descriptor(0x7001);
        var fake = new FakeHidChannel(descriptor) { OpenFail = true };
        using var entry = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake), new FakeEc(), TestLeaseProvider());
        var devices = new List<ILightingDevice>();

        Assert.False(entry.TryOpen(Layout(), devices, out string detail));
        Assert.Empty(devices);
        Assert.Contains("打开失败", detail);
    }

    [Fact]
    public void DriverEntry_LeaseContentionBlocksSecondEntry()
    {
        var ec = new FakeEc();
        ec.Registers[IteBiosProject.Address] = 1;
        var descriptor = Descriptor(0x7001);
        var fake1 = new FakeHidChannel(descriptor) { CapabilityByte = 4 };
        var fake2 = new FakeHidChannel(descriptor) { CapabilityByte = 4 };
        var provider = TestLeaseProvider();
        using var first = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake1), ec, provider);
        using var second = new IteAuxDriverEntry(() => [descriptor], d => new IteAuxChannel(() => fake2), ec, provider);
        var firstDevices = new List<ILightingDevice>();
        var secondDevices = new List<ILightingDevice>();

        Assert.True(first.TryOpen(Layout(), firstDevices, out _));
        Assert.False(second.TryOpen(Layout(), secondDevices, out _));
        Assert.Equal(2, firstDevices.Count);
        Assert.Empty(secondDevices);
        Assert.NotEmpty(second.LeaseWarning ?? "");
        Assert.True(fake2.Disposed);
        foreach (var device in firstDevices) device.Dispose();
    }

    [Fact]
    public void DriverEntry_FiltersOnlyIteAuxiliaryPaths()
    {
        using var entry = new IteAuxDriverEntry(() => [], _ => throw new InvalidOperationException(), new FakeEc(), TestLeaseProvider());
        Assert.True(entry.InterfacePathFilter(@"\\?\hid#vid_048d&pid_7001&mi_00#7"));
        Assert.True(entry.InterfacePathFilter(@"\\?\hid#vid_048d&pid_7000&mi_00#7"));
        Assert.False(entry.InterfacePathFilter(@"\\?\hid#vid_048d&pid_7002&mi_00#7"));
        Assert.False(entry.InterfacePathFilter(@"\\?\hid#vid_048d&pid_600b&mi_01#7"));
        Assert.False(entry.InterfacePathFilter(@""));
    }

    [Fact]
    public void LeaseProvider_SupportsAuxiliaryKeys()
    {
        var provider = TestLeaseProvider();
        foreach (string value in new[]
        {
            "hid:048D:7001:FF02:0",
            "hid:048D:7001:FF02:0:lightbar",
            "hid:048D:7001:FF02:0:logo",
            "hid:048D:7000:FF02:1:logo",
            "hid:048D:7000:FF02:1:hinge",
        })
        {
            var key = new DeviceKey(value);
            var result = provider.TryAcquire(key, TimeSpan.FromMilliseconds(300));
            Assert.True(result.Succeeded, value);
            Assert.Equal(key, result.Lease!.Key);
            result.Lease.Dispose();
        }
    }

    private static KeyboardLayout Layout() => KeyboardLayout.CreateLinearZones("ec-lightbar-1", "LightBar (1)", 1);

    private static TongfangDeviceLeaseProvider TestLeaseProvider() =>
        new("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));

    private static HidDeviceDescriptor Descriptor(ushort productId, ushort usage = 2, ushort usagePage = 0xFF02) =>
        new(0x048D, productId, usagePage, usage, 0, 65, 9, $"\\\\?\\hid#vid_048d&pid_{productId:X4}&mi_00#test");

    private sealed class FakeEc : IEcByteReader
    {
        public Dictionary<int, byte> Registers { get; } = new();
        public bool FailReads { get; set; }

        public bool TryReadByte(int address, out byte value)
        {
            if (FailReads)
            {
                value = 0;
                return false;
            }
            value = Registers.TryGetValue(address, out byte current) ? current : (byte)0;
            return true;
        }
    }

    private sealed class FakeHidChannel : IHidChannel
    {
        public FakeHidChannel(HidDeviceDescriptor descriptor) => Descriptor = descriptor;

        public HidDeviceDescriptor Descriptor { get; }
        public bool IsOpen { get; private set; }
        public int LastError => 0;
        public bool OpenFail { get; set; }
        public bool FailSet { get; set; }
        public byte CapabilityByte { get; set; }
        public bool Disposed { get; private set; }
        public List<byte[]> SetReports { get; } = [];

        public bool Open()
        {
            if (OpenFail) return false;
            IsOpen = true;
            return true;
        }

        public bool SetFeature(byte[] report)
        {
            SetReports.Add((byte[])report.Clone());
            return !FailSet;
        }

        public bool GetFeature(byte[] report)
        {
            report[2] = CapabilityByte;
            return true;
        }

        public bool Write(byte[] report) => true;

        public bool Read(byte[] report) => false;

        public void Dispose()
        {
            IsOpen = false;
            Disposed = true;
        }
    }
}
