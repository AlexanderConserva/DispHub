// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Windows.Services.Store;

namespace DispHub.Platform.Store;

public enum PurchaseResult
{
    Purchased,
    AlreadyOwned,
    Cancelled,
    Failed,
}

/// <summary>A tip that can be left: its Store offer token and its price as the Store shows it.</summary>
public sealed record TipOption(string OfferToken, string Price);

public interface ILicenseService
{
    bool IsPro { get; }

    /// <summary>True when Pro can be bought here (the Microsoft Store build). Other builds are already Pro.</summary>
    bool CanPurchase { get; }

    /// <summary>Raised on a background thread when <see cref="IsPro"/> may have changed.</summary>
    event EventHandler? Changed;

    Task InitializeAsync();

    /// <summary>Shows the Store purchase dialog, owned by <paramref name="windowHandle"/> (must be a visible window).</summary>
    Task<PurchaseResult> PurchaseProAsync(nint windowHandle);

    /// <summary>Shows the Store rating dialog. Returns true if the user submitted a rating.</summary>
    Task<bool> RequestReviewAsync(nint windowHandle);

    /// <summary>The tips that can be left, cheapest first. None outside the Microsoft Store build.</summary>
    Task<IReadOnlyList<TipOption>> GetTipsAsync();

    /// <summary>Shows the Store purchase dialog for a tip, owned by <paramref name="windowHandle"/>.</summary>
    Task<PurchaseResult> TipAsync(string offerToken, nint windowHandle);
}

/// <summary>Builds from source, sideloaded packages and development builds: everything unlocked.</summary>
public sealed class UnlockedLicenseService : ILicenseService
{
    public bool IsPro => true;
    public bool CanPurchase => false;

    public event EventHandler? Changed
    {
        add { }
        remove { }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task<PurchaseResult> PurchaseProAsync(nint windowHandle) => Task.FromResult(PurchaseResult.AlreadyOwned);

    public Task<bool> RequestReviewAsync(nint windowHandle) => Task.FromResult(false);

    public Task<IReadOnlyList<TipOption>> GetTipsAsync() => Task.FromResult<IReadOnlyList<TipOption>>([]);

    public Task<PurchaseResult> TipAsync(string offerToken, nint windowHandle) => Task.FromResult(PurchaseResult.Failed);
}

/// <summary>Developer switch (--fake-store=free|pro) to try the free tier and the upgrade flow without the Store.</summary>
public sealed class FakeLicenseService(bool startAsPro) : ILicenseService
{
    public bool IsPro { get; private set; } = startAsPro;
    public bool CanPurchase => true;

    public event EventHandler? Changed;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task<PurchaseResult> PurchaseProAsync(nint windowHandle)
    {
        if (IsPro)
            return Task.FromResult(PurchaseResult.AlreadyOwned);
        IsPro = true;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(PurchaseResult.Purchased);
    }

    public Task<bool> RequestReviewAsync(nint windowHandle) => Task.FromResult(false);

    public Task<IReadOnlyList<TipOption>> GetTipsAsync() =>
        Task.FromResult<IReadOnlyList<TipOption>>([new("tip-small", "€1.99"), new("tip-medium", "€4.99"), new("tip-large", "€9.99")]);

    public Task<PurchaseResult> TipAsync(string offerToken, nint windowHandle) => Task.FromResult(PurchaseResult.Purchased);
}

/// <summary>
/// The Microsoft Store build. Pro is a durable add-on whose product ID ("in-app offer token") in Partner Center is
/// <see cref="ProOfferToken"/>, so no Store IDs need to be compiled in. Tips are developer-managed consumables named
/// in <see cref="TipOfferTokens"/>.
/// </summary>
public sealed class StoreLicenseService(ILogger<StoreLicenseService> logger) : ILicenseService
{
    public const string ProOfferToken = "pro";

    /// <summary>The tips' product IDs in Partner Center, cheapest first.</summary>
    public static readonly ImmutableArray<string> TipOfferTokens = ["tip-small", "tip-medium", "tip-large"];

    private StoreContext? _context;
    private volatile bool _isPro;
    private int _retrying;

    public bool IsPro => _isPro;
    public bool CanPurchase => true;

    public event EventHandler? Changed;

    public async Task InitializeAsync()
    {
        try
        {
            _context = StoreContext.GetDefault();
            _context.OfflineLicensesChanged += async (_, _) =>
            {
                if (!await RefreshAsync())
                    StartRetryRefresh();
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Store licence check failed");
            return;
        }
        if (!await RefreshAsync())
            StartRetryRefresh();
    }

    private void StartRetryRefresh()
    {
        if (Interlocked.CompareExchange(ref _retrying, 1, 0) == 0)
            _ = RetryRefreshAsync();
    }

    // The Store's licence service can be busy right after sign-in; a Pro buyer mustn't be treated as free all day.
    private async Task RetryRefreshAsync()
    {
        try
        {
            TimeSpan delay = TimeSpan.FromSeconds(30);
            do
            {
                await Task.Delay(delay);
                if (delay < TimeSpan.FromMinutes(15))
                    delay *= 2;
            }
            while (!await RefreshAsync());
        }
        finally
        {
            Interlocked.Exchange(ref _retrying, 0);
        }
    }

    public async Task<PurchaseResult> PurchaseProAsync(nint windowHandle)
    {
        if (_context is null)
            return PurchaseResult.Failed;
        try
        {
            WinRT.Interop.InitializeWithWindow.Initialize(_context, windowHandle);
            StoreProductQueryResult products = await _context.GetAssociatedStoreProductsAsync(["Durable"]);
            StoreProduct? pro = products.Products.Values.FirstOrDefault(p => p.InAppOfferToken == ProOfferToken);
            if (pro is null)
            {
                logger.LogError("Pro add-on not found in the Store ({Error})", products.ExtendedError?.Message);
                return PurchaseResult.Failed;
            }

            StorePurchaseResult result = await pro.RequestPurchaseAsync();
            await RefreshAsync();
            return result.Status switch
            {
                StorePurchaseStatus.Succeeded => PurchaseResult.Purchased,
                StorePurchaseStatus.AlreadyPurchased => PurchaseResult.AlreadyOwned,
                StorePurchaseStatus.NotPurchased => PurchaseResult.Cancelled,
                _ => PurchaseResult.Failed,
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Pro purchase failed");
            return PurchaseResult.Failed;
        }
    }

    public async Task<bool> RequestReviewAsync(nint windowHandle)
    {
        if (_context is null)
            return false;
        try
        {
            WinRT.Interop.InitializeWithWindow.Initialize(_context, windowHandle);
            StoreRateAndReviewResult result = await _context.RequestRateAndReviewAppAsync();
            return result.Status == StoreRateAndReviewStatus.Succeeded;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Rate and review request failed");
            return false;
        }
    }

    public async Task<IReadOnlyList<TipOption>> GetTipsAsync()
    {
        if (_context is null)
            return [];
        try
        {
            return [.. (await TipProductsAsync())
                .OrderBy(p => TipOfferTokens.IndexOf(p.InAppOfferToken))
                .Select(p => new TipOption(p.InAppOfferToken, p.Price.FormattedPrice))];
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not list the tips");
            return [];
        }
    }

    public async Task<PurchaseResult> TipAsync(string offerToken, nint windowHandle)
    {
        if (_context is null)
            return PurchaseResult.Failed;
        try
        {
            WinRT.Interop.InitializeWithWindow.Initialize(_context, windowHandle);
            StoreProduct? tip = (await TipProductsAsync()).FirstOrDefault(p => p.InAppOfferToken == offerToken);
            if (tip is null)
            {
                logger.LogError("Tip {Tip} not found in the Store", offerToken);
                return PurchaseResult.Failed;
            }

            StorePurchaseResult result = await tip.RequestPurchaseAsync();
            if (result.Status is StorePurchaseStatus.Succeeded or StorePurchaseStatus.AlreadyPurchased)
            {
                // A tip is used up straight away, so it can be left again. AlreadyPurchased is an earlier tip that
                // wasn't (DispHub closed in between): this settles it.
                await _context.ReportConsumableFulfillmentAsync(tip.StoreId, 1, Guid.NewGuid());
                return PurchaseResult.Purchased;
            }
            return result.Status == StorePurchaseStatus.NotPurchased ? PurchaseResult.Cancelled : PurchaseResult.Failed;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Tip purchase failed");
            return PurchaseResult.Failed;
        }
    }

    private async Task<IEnumerable<StoreProduct>> TipProductsAsync()
    {
        // The Store calls developer-managed consumables "UnmanagedConsumable"; "Consumable" means Store-managed.
        StoreProductQueryResult products = await _context!.GetAssociatedStoreProductsAsync(["UnmanagedConsumable", "Consumable"]);
        if (products.ExtendedError is { } error)
            logger.LogWarning("Store add-on list: {Error}", error.Message);
        return products.Products.Values.Where(p => TipOfferTokens.Contains(p.InAppOfferToken));
    }

    /// <summary>Reads the licences again; false when the Store couldn't say (Pro stays as it was).</summary>
    private async Task<bool> RefreshAsync()
    {
        if (_context is null)
            return false;
        try
        {
            StoreAppLicense license = await _context.GetAppLicenseAsync();
            if (!license.IsActive)
                return false; // every Store install of a free app has an active licence: the check didn't work
            bool isPro = license.AddOnLicenses.Values.Any(l => l.IsActive && l.InAppOfferToken == ProOfferToken);
            if (isPro != _isPro)
            {
                _isPro = isPro;
                Changed?.Invoke(this, EventArgs.Empty);
            }
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Store licence check failed");
            return false;
        }
    }
}
