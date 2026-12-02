// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace DispHub.Platform.Displays;

/// <summary>A monitor's own brightness setting: the current value and the highest it takes.</summary>
public readonly record struct HardwareLevel(int Current, int Maximum)
{
    public int Percent => Maximum <= 0 ? 0 : (int)Math.Round(Current * 100.0 / Maximum);
}

/// <summary>
/// A screen's own brightness (what its buttons or brightness keys change). Exists so the logic around it can be
/// tested.
/// </summary>
public interface IHardwareBrightness
{
    /// <summary>Null when the screen doesn't answer: DDC/CI off in its menu, some docks and adapters, older laptops.</summary>
    HardwareLevel? ReadLevel(MonitorInfo monitor);

    bool WriteLevel(MonitorInfo monitor, int percent);

    /// <summary>
    /// Calls <paramref name="changed"/> whenever a screen's level changes, also outside DispHub (brightness keys,
    /// Windows' slider), until the result is disposed. Null when the screens can't tell, as DDC/CI monitors can't.
    /// </summary>
    IDisposable? WatchChanges(Action changed) => null;

    /// <summary>True when <paramref name="monitor"/> reports outside brightness changes (a laptop screen over WMI).</summary>
    bool ReportsChanges(MonitorInfo monitor) => monitor.IsInternal;
}

/// <summary>A laptop's own screen through Windows (WMI), other monitors over DDC/CI with a WMI fallback for dGPU-routed panels.</summary>
public sealed class HardwareBrightness : IHardwareBrightness
{
    private readonly IHardwareBrightness _monitors;
    private readonly IHardwareBrightness _panel;
    private readonly ConcurrentDictionary<string, IHardwareBrightness> _backends = new(StringComparer.OrdinalIgnoreCase);

    public HardwareBrightness()
        : this(new DdcBrightness(), new PanelBrightness())
    {
    }

    internal HardwareBrightness(IHardwareBrightness monitors, IHardwareBrightness panel)
    {
        _monitors = monitors;
        _panel = panel;
    }

    public HardwareLevel? ReadLevel(MonitorInfo monitor)
    {
        if (_backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached))
        {
            if (cached.ReadLevel(monitor) is { } level)
                return level;
            _backends.TryRemove(monitor.Key, out _);
            if (!monitor.IsInternal)
            {
                IHardwareBrightness other = ReferenceEquals(cached, _monitors) ? _panel : _monitors;
                return TryRead(other, monitor);
            }
            return null;
        }

        if (monitor.IsInternal)
            return TryRead(_panel, monitor);
        return TryRead(_monitors, monitor) ?? TryRead(_panel, monitor);
    }

    public bool WriteLevel(MonitorInfo monitor, int percent)
    {
        if (_backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached))
            return cached.WriteLevel(monitor, percent);
        if (monitor.IsInternal)
            return TryWrite(_panel, monitor, percent);
        return TryWrite(_monitors, monitor, percent) || TryWrite(_panel, monitor, percent);
    }

    public IDisposable? WatchChanges(Action changed) => _panel.WatchChanges(changed);

    public bool ReportsChanges(MonitorInfo monitor) =>
        _backends.TryGetValue(monitor.Key, out IHardwareBrightness? cached)
            ? cached.ReportsChanges(monitor)
            : monitor.IsInternal;

    private HardwareLevel? TryRead(IHardwareBrightness backend, MonitorInfo monitor)
    {
        if (backend.ReadLevel(monitor) is not { } level)
            return null;
        _backends[monitor.Key] = backend;
        return level;
    }

    private bool TryWrite(IHardwareBrightness backend, MonitorInfo monitor, int percent)
    {
        if (!backend.WriteLevel(monitor, percent))
            return false;
        _backends[monitor.Key] = backend;
        return true;
    }
}

/// <summary>
/// Monitor brightness over DDC/CI (VCP code 0x10, luminance), as Twinkle Tray and Monitorian do it. Each call can
/// take 50 to 200 ms, so it runs on its own thread, never on the UI or colour thread.
/// </summary>
public sealed class DdcBrightness : IHardwareBrightness
{
    private const byte Luminance = 0x10;

    public bool ReportsChanges(MonitorInfo monitor) => false;

    public HardwareLevel? ReadLevel(MonitorInfo monitor) => WithMonitor<HardwareLevel?>(monitor.DeviceName, null, Read);

    public bool WriteLevel(MonitorInfo monitor, int percent) => WithMonitor(monitor.DeviceName, false, handle =>
    {
        if (Read(handle) is not { } level)
            return false;
        uint value = (uint)Math.Round(Math.Clamp(percent, 0, 100) * level.Maximum / 100.0);
        return PInvoke.SetVCPFeature(handle, Luminance, value) != 0;
    });

    private static unsafe HardwareLevel? Read(HANDLE handle)
    {
        uint current = 0, maximum = 0;
        if (PInvoke.GetVCPFeatureAndVCPFeatureReply(handle, Luminance, null, &current, &maximum) == 0 || maximum == 0)
            return null;
        return new HardwareLevel((int)current, (int)maximum);
    }

    /// <summary>Runs <paramref name="action"/> on the first physical monitor behind a GDI device such as \.\DISPLAY2.</summary>
    private static T WithMonitor<T>(string deviceName, T fallback, Func<HANDLE, T> action)
    {
        if (FindMonitor(deviceName) is not { } monitor ||
            !PInvoke.GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) || count == 0)
        {
            return fallback;
        }
        var physical = new PHYSICAL_MONITOR[count];
        if (!PInvoke.GetPhysicalMonitorsFromHMONITOR(monitor, physical))
            return fallback;
        try
        {
            return action(physical[0].hPhysicalMonitor);
        }
        finally
        {
            PInvoke.DestroyPhysicalMonitors(physical);
        }
    }

    private static unsafe HMONITOR? FindMonitor(string deviceName)
    {
        var monitors = new List<HMONITOR>();
        GCHandle list = GCHandle.Alloc(monitors);
        try
        {
            PInvoke.EnumDisplayMonitors(HDC.Null, null, &Collect, (LPARAM)GCHandle.ToIntPtr(list));
        }
        finally
        {
            list.Free();
        }

        foreach (HMONITOR monitor in monitors)
        {
            var info = new MONITORINFOEXW();
            info.monitorInfo.cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>();
            if (PInvoke.GetMonitorInfo(monitor, (MONITORINFO*)&info) &&
                string.Equals(info.szDevice.ToString(), deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return monitor;
            }
        }
        return null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe BOOL Collect(HMONITOR monitor, HDC dc, RECT* clip, LPARAM data)
    {
        try
        {
            ((List<HMONITOR>)GCHandle.FromIntPtr(data).Target!).Add(monitor);
        }
        catch
        {
            // Never let a managed exception unwind across the native EnumDisplayMonitors callback boundary.
        }
        return true;
    }
}
