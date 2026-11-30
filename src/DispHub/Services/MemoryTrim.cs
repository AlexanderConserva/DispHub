// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime;
using System.Windows.Threading;

namespace DispHub.Services;

/// <summary>
/// DispHub mostly sits in the tray. After startup and after the window closes, give unused memory back to Windows
/// so the background footprint stays small.
/// </summary>
public static class MemoryTrim
{
    private static DispatcherTimer? _timer;

    public static void Schedule(TimeSpan? delay = null)
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle);
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                TrimNow();
            };
        }
        _timer.Stop();
        _timer.Interval = delay ?? TimeSpan.FromSeconds(5);
        _timer.Start();
    }

    public static void TrimNow()
    {
        Controls.ColorPreview.Trim();
        AppIcons.Trim();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Platform.Shell.WindowHelpers.TrimWorkingSet();
    }
}
