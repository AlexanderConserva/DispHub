// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace DispHub.Platform.Shell;

public enum AutostartState
{
    Disabled,
    Enabled,
    /// <summary>The user turned it off in Task Manager or Settings; only they can turn it back on there.</summary>
    DisabledByUser,
    DisabledByPolicy,
}

public interface IAutostart
{
    Task<AutostartState> GetStateAsync();

    Task<AutostartState> SetEnabledAsync(bool enabled);
}

/// <summary>Remembers the choice without telling Windows, so a --fresh trial run never changes what starts at sign-in.</summary>
public sealed class TrialAutostart : IAutostart
{
    private bool _enabled;

    public Task<AutostartState> GetStateAsync() => Task.FromResult(_enabled ? AutostartState.Enabled : AutostartState.Disabled);

    public Task<AutostartState> SetEnabledAsync(bool enabled)
    {
        _enabled = enabled;
        return GetStateAsync();
    }
}

/// <summary>Packaged builds use the manifest's StartupTask; unpackaged builds use the HKCU Run key.</summary>
public sealed class Autostart : IAutostart
{
    public const string StartupArgument = "--startup";
    private const string TaskId = "DispHubStartup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DispHub";

    public Task<AutostartState> GetStateAsync() =>
        PackageInfo.IsPackaged ? GetPackagedStateAsync() : Task.FromResult(ReadRunKey() is null ? AutostartState.Disabled : AutostartState.Enabled);

    public Task<AutostartState> SetEnabledAsync(bool enabled)
    {
        if (!PackageInfo.IsPackaged)
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
                key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {StartupArgument}");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            return Task.FromResult(ReadRunKey() is null ? AutostartState.Disabled : AutostartState.Enabled);
        }
        return SetPackagedEnabledAsync(enabled);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<AutostartState> GetPackagedStateAsync()
    {
        StartupTask task = await StartupTask.GetAsync(TaskId);
        return Map(task.State);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<AutostartState> SetPackagedEnabledAsync(bool enabled)
    {
        StartupTask task = await StartupTask.GetAsync(TaskId);
        if (enabled)
            return Map(await task.RequestEnableAsync());
        task.Disable();
        return Map(task.State);
    }

    private static string? ReadRunKey()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) as string;
    }

    private static AutostartState Map(StartupTaskState state) => state switch
    {
        StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy => AutostartState.Enabled,
        StartupTaskState.DisabledByUser => AutostartState.DisabledByUser,
        StartupTaskState.DisabledByPolicy => AutostartState.DisabledByPolicy,
        _ => AutostartState.Disabled,
    };
}
