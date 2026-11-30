// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DispHub.Localization;
using DispHub.Platform;
using DispHub.Platform.Store;
using DispHub.Services;

namespace DispHub.ViewModels;

public sealed partial class AboutViewModel : PageViewModel
{
    public const string RepositoryUrl = "https://github.com/qlintenFX/DispHub";

    private readonly AppController _app;
    private readonly ILicenseService _license;
    private readonly IUpgradeService _upgrade;

    public AboutViewModel(AppController app, ILicenseService license, IUpgradeService upgrade)
        : base(Loc.Get("Nav_About"), Wpf.Ui.Controls.SymbolRegular.Info24)
    {
        _app = app;
        _license = license;
        _upgrade = upgrade;
        _app.LicenceChanged += (_, _) => RefreshLicense();
        RefreshLicense();
    }

    public static string Version { get; } =
        typeof(AboutViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0";

    [ObservableProperty]
    public partial string Edition { get; set; } = "";

    [ObservableProperty]
    public partial bool CanUpgrade { get; set; }

    /// <summary>The tips the Store offers, with their local prices; empty outside the Store build.</summary>
    public ObservableCollection<TipOption> Tips { get; } = [];

    [ObservableProperty]
    public partial bool HasTips { get; set; }

    /// <summary>A tip just went through.</summary>
    [ObservableProperty]
    public partial bool Thanked { get; set; }

    public override void OnShown()
    {
        if (Tips.Count == 0)
            _ = LoadTipsAsync();
    }

    private async Task LoadTipsAsync()
    {
        IReadOnlyList<TipOption> tips = await _license.GetTipsAsync();
        Tips.Clear();
        foreach (TipOption tip in tips)
            Tips.Add(tip);
        HasTips = Tips.Count > 0;
    }

    [RelayCommand]
    private async Task Tip(TipOption tip)
    {
        if (await _upgrade.TipAsync(tip.OfferToken))
            Thanked = true;
    }

    /// <summary>Diagnostics were just copied: the button says so for a moment.</summary>
    [ObservableProperty]
    public partial bool Copied { get; set; }

    [RelayCommand]
    private Task Upgrade() => _upgrade.PurchaseAsync();

    [RelayCommand]
    private static void OpenUrl(string url) => OpenExternalUrl(url);

    internal static void OpenExternalUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
        }
    }

    [RelayCommand]
    private static void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var start = new ProcessStartInfo(explorer) { UseShellExecute = false };
            start.ArgumentList.Add(AppPaths.LogDirectory);
            Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
        }
    }

    [RelayCommand]
    private void CopyDiagnostics()
    {
        Clipboard.SetText(Diagnostics.Describe(_app.Monitors, Version));
        _ = FlashCopiedAsync();
    }

    private async Task FlashCopiedAsync()
    {
        Copied = true;
        await Task.Delay(TimeSpan.FromSeconds(2));
        Copied = false;
    }

    private void RefreshLicense()
    {
        Edition = _license.IsPro
            ? Loc.Get(_license.CanPurchase ? "About_EditionPro" : "About_EditionAll")
            : Loc.Get(_app.InTrial ? "About_EditionTrial" : "About_EditionFree");
        CanUpgrade = _license.CanPurchase && !_license.IsPro;
    }
}
