// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;
using DispHub.Core.Hotkeys;
using DispHub.Core.Model;
using DispHub.Core.Schedule;

namespace DispHub.Core.Config;

/// <summary>Repairs anything in a loaded config that the rest of the app would trip over.</summary>
public static class ConfigNormalizer
{
    public const int MaxNameLength = 40;

    /// <summary>Fixes <paramref name="config"/> in place and returns a description of each fix.</summary>
    public static IReadOnlyList<string> Normalize(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var fixes = new List<string>();

        config.Profiles ??= [];
        config.Monitors ??= new(StringComparer.OrdinalIgnoreCase);
        config.AppRules ??= [];
        config.Schedule ??= new();
        config.Schedule.Slots ??= [];
        config.Hotkeys ??= new();
        config.Ui ??= new();

        config.Profiles.RemoveAll(p => p is null);
        if (config.Profiles.Count == 0)
        {
            config.Profiles.AddRange(DefaultConfig.Create().Profiles);
            fixes.Add("No profiles found; restored the default profiles.");
        }

        var seenIds = new HashSet<Guid>();
        foreach (Profile profile in config.Profiles)
        {
            if (profile.Id == Guid.Empty || !seenIds.Add(profile.Id))
            {
                profile.Id = Guid.NewGuid();
                seenIds.Add(profile.Id);
                fixes.Add($"Gave profile '{profile.Name}' a new ID.");
            }

            profile.Name = CleanName(profile.Name, "Profile");

            ColorSettings color = (profile.Color ?? ColorSettings.Neutral).Clamp();
            if (color != profile.Color)
                fixes.Add($"Adjusted out-of-range values in '{profile.Name}'.");
            profile.Color = color;
            if (profile.MonitorBrightness is { } level)
                profile.MonitorBrightness = Math.Clamp(level, 0, 100);
            if (!Enum.IsDefined(profile.RefreshRate))
                profile.RefreshRate = RefreshChoice.Unchanged;

            profile.MonitorOverrides = new Dictionary<string, ColorSettings>(
                (profile.MonitorOverrides ?? []).Where(o => o.Value is not null)
                    .Select(o => KeyValuePair.Create(o.Key, o.Value.Clamp())),
                StringComparer.OrdinalIgnoreCase);

            if (profile.Hotkey is not null && !HotkeyGesture.TryParse(profile.Hotkey, out _))
            {
                fixes.Add($"Removed invalid hotkey '{profile.Hotkey}' from '{profile.Name}'.");
                profile.Hotkey = null;
            }
        }

        if (config.ActiveProfileId is null || !seenIds.Contains(config.ActiveProfileId.Value))
            config.ActiveProfileId = config.Profiles[0].Id;

        foreach (AppRule? rule in config.AppRules)
        {
            if (rule is null)
                continue;
            if (rule.Path is not null && !IsLocalDrivePath(rule.Path))
            {
                rule.Path = null;
                fixes.Add($"Cleared non-local path on app rule '{rule.Executable}'.");
            }
            if (!string.IsNullOrWhiteSpace(rule.Executable))
            {
                string exec = rule.Executable.Replace("\0", "", StringComparison.Ordinal).Trim();
                if ((exec.Contains('\\', StringComparison.Ordinal) || exec.Contains('/', StringComparison.Ordinal)) && !IsLocalDrivePath(exec))
                {
                    exec = Path.GetFileName(exec);
                    fixes.Add($"Normalized non-local app rule executable to '{exec}'.");
                }
                rule.Executable = exec;
            }
        }
        int removedRules = config.AppRules.RemoveAll(r =>
            r is null || string.IsNullOrWhiteSpace(r.Executable) || !seenIds.Contains(r.ProfileId));
        if (removedRules > 0)
            fixes.Add($"Removed {removedRules} app rule(s) pointing at missing profiles.");

        int removedSlots = config.Schedule.Slots.RemoveAll(s => s is null || !seenIds.Contains(s.ProfileId));
        if (removedSlots > 0)
            fixes.Add($"Removed {removedSlots} schedule slot(s) pointing at missing profiles.");
        foreach (ScheduleSlot slot in config.Schedule.Slots)
        {
            slot.FadeMinutes = Math.Clamp(slot.FadeMinutes, 0, 180);
            slot.OffsetMinutes = Math.Clamp(slot.OffsetMinutes, -ScheduleTimeline.MaxSunOffsetMinutes, ScheduleTimeline.MaxSunOffsetMinutes);
            if ((slot.Days & ScheduleDays.Every) == ScheduleDays.None)
                slot.Days = ScheduleDays.Every;
        }
        ScheduleShapes.Normalize(config.Schedule, config.Profiles);
        if (config.Schedule.Location is { } location &&
            (!double.IsFinite(location.Latitude) || !double.IsFinite(location.Longitude) ||
             Math.Abs(location.Latitude) > 90 || Math.Abs(location.Longitude) > 180))
        {
            config.Schedule.Location = null;
            fixes.Add("Removed an invalid schedule location.");
        }

        config.Hotkeys.TogglePause = ValidHotkeyOrNull(config.Hotkeys.TogglePause);
        config.Hotkeys.NextProfile = ValidHotkeyOrNull(config.Hotkeys.NextProfile);
        config.Hotkeys.PreviousProfile = ValidHotkeyOrNull(config.Hotkeys.PreviousProfile);
        config.Hotkeys.QuickPanel = ValidHotkeyOrNull(config.Hotkeys.QuickPanel);
        config.Ui.OsdDurationMs = Math.Clamp(config.Ui.OsdDurationMs, 500, 10_000);
        if (!Enum.IsDefined(config.Ui.Backdrop))
            config.Ui.Backdrop = WindowBackdrop.Mica;
        config.Ui.TextScale = double.IsFinite(config.Ui.TextScale) ? Math.Clamp(config.Ui.TextScale, 0.9, 1.25) : 1.0;
        // A window position from a damaged file: open as the first time instead.
        if (config.Ui.Window is { } window && (window.Width is < 100 or > 32768 || window.Height is < 100 or > 32768))
            config.Ui.Window = null;
        config.Ui.PanelOpacity = double.IsFinite(config.Ui.PanelOpacity) ? Math.Clamp(config.Ui.PanelOpacity, 0, 1) : UiConfig.DefaultPanelOpacity;
        // Only the offered colours: an older or hand-edited code becomes the closest one.
        config.Ui.AccentColor = Accents.Nearest(config.Ui.AccentColor)?.Hex;

        return fixes;
    }

    /// <summary>True only for a local drive path such as <c>C:\...</c>, rejecting UNC (<c>\\</c>, <c>//</c>, <c>\\?\UNC\</c>) and device paths.</summary>
    public static bool IsLocalDrivePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0', StringComparison.Ordinal))
            return false;
        string trimmed = path.Trim();
        return trimmed.Length >= 3 &&
               char.IsAsciiLetter(trimmed[0]) &&
               trimmed[1] == ':' &&
               (trimmed[2] == '\\' || trimmed[2] == '/');
    }

    /// <summary>Trims a name, drops control characters and limits its length.</summary>
    public static string CleanName(string? name, string fallback)
    {
        string cleaned = new string((name ?? "").Where(ch => !char.IsControl(ch) && System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.Format).ToArray()).Trim();
        if (cleaned.Length == 0)
            return fallback;
        return cleaned.Length > MaxNameLength ? cleaned[..MaxNameLength] : cleaned;
    }

    private static string? ValidHotkeyOrNull(string? hotkey) =>
        HotkeyGesture.TryParse(hotkey, out HotkeyGesture gesture) ? gesture.ToString() : null;
}
