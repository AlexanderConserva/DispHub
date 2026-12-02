// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Platform.Displays;

namespace DispHub.Tests.Platform;

public sealed class PanelBrightnessTests
{
    [Fact]
    public void InstancePrefix_TurnsTheMonitorPathIntoWmisInstanceName()
    {
        // Seen on a Lenovo laptop: WMI calls this screen DISPLAY\EDO4245\4&6cbc18c&1&UID8388688_0.
        string? prefix = PanelBrightness.InstancePrefix(@"\\?\display#edo4245#4&6cbc18c&1&uid8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}");

        Assert.Equal(@"display\edo4245\4&6cbc18c&1&uid8388688", prefix);
        Assert.StartsWith(prefix + "_", @"DISPLAY\EDO4245\4&6cbc18c&1&UID8388688_0", StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("simulated-monitor")]
    [InlineData(@"\\?\#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}")]
    public void InstancePrefix_NothingForOtherKeys(string key) => Assert.Null(PanelBrightness.InstancePrefix(key));

    [Fact]
    public void UnmatchedExternalMonitor_ReturnsNullAndFalse()
    {
        var external = new MonitorInfo(@"\\?\display#del1234#5&1&0&uid1#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"\\.\DISPLAY2", "Dell", false, false, false, "DEL1234");

        Assert.Null(new PanelBrightness().ReadLevel(external));
        Assert.False(new PanelBrightness().WriteLevel(external, 50));
    }

    [Fact]
    public void SelectInstance_PrefersExactPrefixOverEdidFallback()
    {
        string[] names =
        [
            @"DISPLAY\BOE0B33\4&1bee1015&0&UID8388688_0",
            @"DISPLAY\BOE0B33\5&1c975011&0&UID4355_0",
        ];
        string? prefix = PanelBrightness.InstancePrefix(@"\\?\display#boe0b33#5&1c975011&0&uid4355#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}");

        Assert.Equal(1, PanelBrightness.SelectInstance(names, prefix, "BOE0B33"));
    }

    [Fact]
    public void SelectInstance_FallsBackToEdidWhenExactPrefixDiffersAndEdidIsUnambiguous()
    {
        string[] names = [@"DISPLAY\BOE0B33\4&1bee1015&0&UID8388688_0"];
        string? prefix = PanelBrightness.InstancePrefix(@"\\?\display#boe0b33#5&1c975011&0&uid4355#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}");

        Assert.Equal(0, PanelBrightness.SelectInstance(names, prefix, "BOE0B33"));
    }

    [Fact]
    public void SelectInstance_RejectsAmbiguousOrEmptyEdidFallback()
    {
        string[] duplicate =
        [
            @"DISPLAY\BOE0B33\4&1bee1015&0&UID8388688_0",
            @"DISPLAY\BOE0B33\4&1bee1015&0&UID8388689_0",
        ];
        string? otherPrefix = PanelBrightness.InstancePrefix(@"\\?\display#boe0b33#5&1c975011&0&uid4355#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}");

        Assert.Equal(-1, PanelBrightness.SelectInstance(duplicate, otherPrefix, "BOE0B33"));
        Assert.Equal(-1, PanelBrightness.SelectInstance([@"DISPLAY\BOE0B33\4&1bee1015&0&UID8388688_0"], otherPrefix, ""));
        Assert.Equal(-1, PanelBrightness.SelectInstance([@"DISPLAY\BOE0B330\4&1bee1015&0&UID8388688_0"], otherPrefix, "BOE0B33"));
    }

    [Fact]
    public void HardwareBrightness_RemembersWmiFallbackAndSkipsDdcOnWrites()
    {
        var dgpuPanel = new MonitorInfo(@"\\?\display#boe0b33#5&1c975011&0&uid4355#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"\\.\DISPLAY5", "NE160WUM-NX2", true, false, false, "BOE0B33");
        var ddc = new CountingBackend(level: null, reportsChanges: false);
        var wmi = new CountingBackend(level: 74, reportsChanges: true);
        var hardware = new HardwareBrightness(ddc, wmi);

        Assert.Equal(new HardwareLevel(74, 100), hardware.ReadLevel(dgpuPanel));
        Assert.True(hardware.ReportsChanges(dgpuPanel));
        Assert.Equal(1, ddc.Reads);
        Assert.Equal(1, wmi.Reads);

        Assert.True(hardware.WriteLevel(dgpuPanel, 60));
        Assert.True(hardware.WriteLevel(dgpuPanel, 50));
        Assert.Equal(new HardwareLevel(50, 100), hardware.ReadLevel(dgpuPanel));

        Assert.Equal(1, ddc.Reads);
        Assert.Equal(0, ddc.Writes);
        Assert.Equal(2, wmi.Writes);
        Assert.Equal(2, wmi.Reads);
    }

    [Fact]
    public void HardwareBrightness_ExternalDdcMonitor_DoesNotCallWmiOrReportChanges()
    {
        var external = new MonitorInfo(@"\\?\display#del1234#5&1&0&uid1#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"\\.\DISPLAY2", "Dell", false, false, false, "DEL1234");
        var ddc = new CountingBackend(level: 65, reportsChanges: false);
        var wmi = new CountingBackend(level: 80, reportsChanges: true);
        var hardware = new HardwareBrightness(ddc, wmi);

        Assert.Equal(new HardwareLevel(65, 100), hardware.ReadLevel(external));
        Assert.False(hardware.ReportsChanges(external));
        Assert.True(hardware.WriteLevel(external, 40));

        Assert.Equal(1, ddc.Reads);
        Assert.Equal(1, ddc.Writes);
        Assert.Equal(0, wmi.Reads);
        Assert.Equal(0, wmi.Writes);
    }

    private sealed class CountingBackend(int? level, bool reportsChanges) : IHardwareBrightness
    {
        private int? _level = level;

        public int Reads { get; private set; }
        public int Writes { get; private set; }

        public HardwareLevel? ReadLevel(MonitorInfo monitor)
        {
            Reads++;
            return _level is { } value ? new HardwareLevel(value, 100) : null;
        }

        public bool WriteLevel(MonitorInfo monitor, int percent)
        {
            Writes++;
            if (_level is null)
                return false;
            _level = percent;
            return true;
        }

        public bool ReportsChanges(MonitorInfo monitor) => reportsChanges;
    }
}
