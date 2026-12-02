// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;
using DispHub.Core.Sharing;

namespace DispHub.Tests.Core;

public sealed class SharedPresetTests
{
    [Fact]
    public void ToLink_ThenParse_RoundTrips()
    {
        var preset = new SharedPreset("CS2 Vivid & bright", new ColorSettings(5, -3, 1.15, 5800, 80));

        Assert.True(SharedPreset.TryParse(preset.ToLink(), out SharedPreset? parsed));

        Assert.Equal(preset, parsed);
    }

    [Fact]
    public void ShadowBoost_TravelsInTheLink()
    {
        string link = new SharedPreset("Night raid", new ColorSettings(Gamma: 1.1, ShadowBoost: 45)).ToLink();

        Assert.Contains("&s=45", link, StringComparison.Ordinal);
        Assert.True(SharedPreset.TryParse(link, out SharedPreset? parsed));
        Assert.Equal(45, parsed.Color.ShadowBoost);
    }

    [Fact]
    public void ToLink_OmitsNeutralValues()
    {
        string link = new SharedPreset("Vivid", new ColorSettings(Vibrance: 70)).ToLink();

        Assert.Equal("https://getdisphub.com/p/?name=Vivid&v=70", link);
    }

    [Fact]
    public void OldAppLinks_StillImport()
    {
        Assert.True(SharedPreset.TryParse("disphub://preset?name=Vivid&v=70", out SharedPreset? preset));

        Assert.Equal(new SharedPreset("Vivid", new ColorSettings(Vibrance: 70)), preset);
    }

    [Theory]
    [InlineData("https://getdisphub.com/p/?name=Night&t=3400")]
    [InlineData("  http://www.getdisphub.com/p?name=Night&t=3400 ")]
    [InlineData("getdisphub.com/p/?name=Night&t=3400")]
    [InlineData("HTTPS://GetDispHub.com/P/?name=Night&t=3400")]
    public void TryParse_AcceptsTheWebPage(string text)
    {
        Assert.True(SharedPreset.TryParse(text, out SharedPreset? preset));
        Assert.Equal("Night", preset.Name);
        Assert.Equal(3400, preset.Color.TemperatureK);
    }

    [Theory]
    [InlineData("  disphub://preset?name=Night&t=3400  ")]
    [InlineData("preset?name=Night&t=3400")]
    [InlineData("DISPHUB://PRESET?name=Night&t=3400")]
    public void TryParse_AcceptsCommonPastes(string text)
    {
        Assert.True(SharedPreset.TryParse(text, out SharedPreset? preset));
        Assert.Equal("Night", preset.Name);
        Assert.Equal(3400, preset.Color.TemperatureK);
    }

    [Fact]
    public void TryParse_ClampsAndIgnoresJunk()
    {
        Assert.True(SharedPreset.TryParse("disphub://preset?name=%00%01Hack&b=999&g=abc&x=1&t=-5", out SharedPreset? preset));

        Assert.Equal("Hack", preset.Name);
        Assert.Equal(ColorSettings.BrightnessMax, preset.Color.Brightness);
        Assert.Equal(1.0, preset.Color.Gamma);
        Assert.Equal(ColorSettings.TemperatureMinK, preset.Color.TemperatureK);
    }

    [Fact]
    public void TryParse_LongName_IsTruncated()
    {
        Assert.True(SharedPreset.TryParse("disphub://preset?name=" + new string('a', 200), out SharedPreset? preset));

        Assert.Equal(40, preset.Name.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com/?name=x")]
    [InlineData("https://example.com/p/?name=x")]
    [InlineData("https://getdisphub.com/?name=x")]
    [InlineData("https://getdisphub.com.evil.example/p/?name=x")]
    [InlineData("ftp://getdisphub.com/p/?name=x")]
    [InlineData("disphub://settings?name=x")]
    public void TryParse_RejectsOtherLinks(string? text) => Assert.False(SharedPreset.TryParse(text, out _));

    [Fact]
    public void TryParse_RepeatedParameters_KeepFirstValue()
    {
        Assert.True(SharedPreset.TryParse("disphub://preset?name=First&name=Second&v=70&v=10&b=5&b=-5", out SharedPreset? preset));

        Assert.Equal("First", preset.Name);
        Assert.Equal(70, preset.Color.Vibrance);
        Assert.Equal(5, preset.Color.Brightness);
    }

    [Fact]
    public void TryParse_OverlongLink_IsRejected()
    {
        const string Prefix = "disphub://preset?name=";
        string atLimit = Prefix + new string('a', 2048 - Prefix.Length);
        string tooLong = Prefix + new string('a', 2049 - Prefix.Length);

        Assert.True(SharedPreset.TryParse(atLimit, out _));
        Assert.False(SharedPreset.TryParse(tooLong, out _));
    }
}
