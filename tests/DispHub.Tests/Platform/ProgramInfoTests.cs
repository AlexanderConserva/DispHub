// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;
using DispHub.Platform.Gamma;
using DispHub.Platform.Shell;

namespace DispHub.Tests.Platform;

public sealed class ProgramInfoTests
{
    [Fact]
    public void Find_ARunningProgramByItsName()
    {
        // This test runs inside a program that is certainly running.
        string self = Path.GetFileName(Environment.ProcessPath!);

        Assert.Equal(Environment.ProcessPath, ProgramInfo.Find(self), StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-real-program-4f1c2a.exe")]
    public void Find_NothingForUnknownNames(string name) => Assert.Null(ProgramInfo.Find(name));

    [Fact]
    public void GenericIcon_IsWindowsOwnProgramIcon()
    {
        nint icon = ProgramInfo.GenericIcon(64);
        try
        {
            Assert.NotEqual(0, icon);
        }
        finally
        {
            ProgramInfo.DestroyIcon(icon);
        }
    }

    [Theory]
    [InlineData(@"\\192.0.2.1\share\evil.exe", "evil")]
    [InlineData(@"//192.0.2.1/share/evil.exe", "evil")]
    [InlineData(@"\\?\UNC\192.0.2.1\share\evil.exe", "evil")]
    public void UncPaths_NeverExtractIconsAndFallbackToFileName(string path, string expectedName)
    {
        Assert.Equal(0, ProgramInfo.ExtractIcon(path, 64));
        Assert.Equal(expectedName, ProgramInfo.DisplayName(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"C:\Windows\System32\evil.dll")]
    [InlineData(@"\\192.0.2.1\share\drv")]
    public void GdiGamma_RejectsNonDisplayDeviceNames(string deviceName)
    {
        Assert.Null(GdiGamma.TryGet(deviceName));
        Assert.Equal(GammaResult.Failed, GdiGamma.Set(deviceName, GammaRamp.Identity()));
    }
}
