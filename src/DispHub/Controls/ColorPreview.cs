// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Media;
using System.Windows.Media.Imaging;
using DispHub.Core.Color;

namespace DispHub.Controls;

/// <summary>
/// Shows a photo strip through a profile's actual colour maths (vibrance, then the gamma ramp), the same way the
/// display will change it, so each profile shows what it does: warmer, brighter, punchier or dimmer.
/// </summary>
/// <remarks>The photos are public domain; see THIRD_PARTY_NOTICES.md.</remarks>
public static class ColorPreview
{
    public const string DefaultPicture = "reef";

    /// <summary>The pictures to choose from, as their file names in Assets/Previews.</summary>
    public static readonly IReadOnlyList<string> Pictures =
    [
        "reef", "flowers", "autumn", "spring", "canyon", "sunset", "redrock",
        "island", "pebbles", "mountain", "aurora", "milkyway", "dunes", "cactus",
    ];

    private const string Wide = "-wide";
    private const string Glass = "+glass";
    private const int MaxCached = 32;
    private const int HomeGlassDecodeWidth = 660;
    private const int WalkthroughDecodeWidth = 860;
    private const int ThumbnailDecodeWidth = 144;
    private static readonly Dictionary<(string, ColorSettings), BitmapSource> Cache = [];
    private static readonly Dictionary<string, (byte[] Pixels, int Width, int Height)> Sources = [];
    private static byte[]? _scratch;

    public static string Picture { get; private set; } = DefaultPicture;

    /// <summary>Picks the picture every preview uses; unknown names fall back to the default.</summary>
    public static void Use(string? picture)
    {
        string next = picture is not null && Pictures.Contains(picture) ? picture : DefaultPicture;
        if (string.Equals(next, Picture, StringComparison.Ordinal))
            return;
        Picture = next;
        Trim();
    }

    /// <summary>Releases cached raw pixel buffers and rendered previews when windows hide to the tray.</summary>
    internal static void Trim()
    {
        Sources.Clear();
        Cache.Clear();
        _scratch = null;
    }

    /// <summary>The picture as it is, at thumbnail size, for choosing one in Settings.</summary>
    public static BitmapSource Original(string picture)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri($"pack://application:,,,/Assets/Previews/{picture}.jpg");
        bitmap.DecodePixelWidth = ThumbnailDecodeWidth;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public static BitmapSource Render(ColorSettings settings) => Render(Picture, settings);

    /// <summary>
    /// The picture large under the clear glass panel that holds DispHub's wordmark, for the Home page.
    /// The glass is part of the picture before the profile's colours, as it would be on the screen.
    /// </summary>
    public static BitmapSource Large(ColorSettings settings) => Render(Picture + Wide + Glass, settings);

    /// <summary>A picture large as it is, without the glass, for the walkthrough.</summary>
    public static BitmapSource Photo(string picture, ColorSettings settings) => Render(picture + Wide, settings);

    private static BitmapSource Render(string picture, ColorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (Cache.TryGetValue((picture, settings), out BitmapSource? cached))
            return cached;

        (byte[] source, int width, int height) = Load(picture);
        byte[] pixels = _scratch is { Length: >= 0 } existing && existing.Length >= source.Length
            ? existing
            : _scratch = new byte[source.Length];
        GammaRamp ramp = RampBuilder.Build(settings);
        ReadOnlySpan<ushort> red = ramp.Red, green = ramp.Green, blue = ramp.Blue;
        double saturation = settings.Vibrance / (double)ColorSettings.NeutralVibrance;
        bool saturate = Math.Abs(saturation - 1) > 0.001;

        if (!saturate)
        {
            for (int i = 0; i < source.Length; i += 4)
            {
                pixels[i] = (byte)(blue[source[i]] >> 8);
                pixels[i + 1] = (byte)(green[source[i + 1]] >> 8);
                pixels[i + 2] = (byte)(red[source[i + 2]] >> 8);
                pixels[i + 3] = 255;
            }
        }
        else
        {
            for (int i = 0; i < source.Length; i += 4)
            {
                double b = source[i], g = source[i + 1], r = source[i + 2];
                double luma = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
                r = luma + ((r - luma) * saturation);
                g = luma + ((g - luma) * saturation);
                b = luma + ((b - luma) * saturation);
                pixels[i] = (byte)(blue[Clamp(b)] >> 8);
                pixels[i + 1] = (byte)(green[Clamp(g)] >> 8);
                pixels[i + 2] = (byte)(red[Clamp(r)] >> 8);
                pixels[i + 3] = 255;
            }
        }

        BitmapSource bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        if (Cache.Count >= MaxCached)
            Cache.Clear();
        Cache[(picture, settings)] = bitmap;
        return bitmap;
    }

    private static (byte[] Pixels, int Width, int Height) Load(string picture)
    {
        if (Sources.TryGetValue(picture, out var loaded))
            return loaded;
        bool glass = picture.EndsWith(Glass, StringComparison.Ordinal);
        string file = glass ? picture[..^Glass.Length] : picture;
        int decodeWidth = glass ? HomeGlassDecodeWidth : file.EndsWith(Wide, StringComparison.Ordinal) ? WalkthroughDecodeWidth : 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri($"pack://application:,,,/Assets/Previews/{file}.jpg");
        if (decodeWidth > 0)
            image.DecodePixelWidth = decodeWidth;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int width = converted.PixelWidth, height = converted.PixelHeight;
        byte[] pixels = new byte[width * height * 4];
        converted.CopyPixels(pixels, width * 4, 0);
        if (glass)
            pixels = WithGlass(pixels, width, height);
        return Sources[picture] = (pixels, width, height);
    }

    // Home shows the picture 264 by 165 points with the 224 by 72 panel in the middle, and the wordmark on top of it
    // (HomeView.xaml).
    private static byte[] WithGlass(byte[] pixels, int width, int height)
    {
        double scale = width / 264.0;
        var look = new GlassLook(CornerRadius: 24 * scale, BevelDepth: 12 * scale, Scale: scale);
        return LiquidGlass.Draw(pixels, width, height, width / 2.0, height / 2.0, 224 * scale, 72 * scale, look);
    }

    private static int Clamp(double value) => (int)Math.Clamp(Math.Round(value), 0, 255);
}
