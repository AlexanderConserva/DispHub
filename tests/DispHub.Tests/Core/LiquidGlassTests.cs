// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using DispHub.Core.Color;

namespace DispHub.Tests.Core;

public sealed class LiquidGlassTests
{
    private const int Width = 200, Height = 120;
    private static readonly GlassLook Look = new(CornerRadius: 12, BevelDepth: 8);

    private static byte[] Grey(byte level)
    {
        var pixels = new byte[Width * Height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (level, level, level, 255);
        return pixels;
    }

    // A 100 by 40 panel in the middle of the picture.
    private static byte[] Draw(byte[] pixels) => LiquidGlass.Draw(pixels, Width, Height, 100, 60, 100, 40, Look);

    private static int At(byte[] pixels, int x, int y, int channel = 1) => pixels[(((y * Width) + x) * 4) + channel];

    [Fact]
    public void RoundedRect_IsNegativeInsideZeroOnTheEdgeAndPositiveOutside()
    {
        Assert.Equal(-20, LiquidGlass.RoundedRect(0, 0, 50, 20, 12), 6);
        Assert.Equal(0, LiquidGlass.RoundedRect(50, 0, 50, 20, 12), 6);
        Assert.Equal(5, LiquidGlass.RoundedRect(0, 25, 50, 20, 12), 6);
        // the corner is rounded: its tip is outside
        Assert.True(LiquidGlass.RoundedRect(49.5, 19.5, 50, 20, 12) > 0);
    }

    [Fact]
    public void Draw_LeavesThePictureAwayFromThePanelAsItWas()
    {
        byte[] source = Grey(120);
        byte[] result = Draw(source);

        Assert.Equal(120, At(result, 2, 2));
        Assert.Equal(120, At(result, Width - 3, Height - 3));
        Assert.Equal(255, At(result, 100, 60, 3));
        Assert.Equal(120, At(source, 100, 60));    // works on a copy
    }

    [Fact]
    public void Draw_KeepsAFlatColourInTheMiddleAndLightsTheTopRim()
    {
        byte[] result = Draw(Grey(120));

        // a touch lighter from the soft lights, nothing more
        Assert.InRange(At(result, 100, 60), 120, 135);
        Assert.True(At(result, 100, 41) > 135, $"top rim {At(result, 100, 41)}");
    }

    [Fact]
    public void Draw_CastsAShadowBelowThePanel()
    {
        byte[] result = Draw(Grey(200));

        Assert.True(At(result, 100, 82) < 190, $"below {At(result, 100, 82)}");
        Assert.True(At(result, 100, 82) < At(result, 100, 100));
    }

    [Fact]
    public void Draw_BendsThePictureNearTheEdge()
    {
        // A white line just inside the panel's left edge, on black: the glass moves it.
        byte[] source = Grey(0);
        for (int y = 0; y < Height; y++)
        {
            for (int c = 0; c < 3; c++)
                source[(((y * Width) + 53) * 4) + c] = 255;
        }

        byte[] result = Draw(source);

        Assert.True(At(result, 53, 60) < 128, $"at the line {At(result, 53, 60)}");
        Assert.Equal(255, At(result, 53, 5));      // above the panel, as it was
    }

    [Fact]
    public void Draw_RejectsABufferOfTheWrongSize() =>
        Assert.Throws<ArgumentException>(() => LiquidGlass.Draw(new byte[10], Width, Height, 100, 60, 100, 40, Look));

    [Fact]
    public void Draw_MatchesOriginalLightingFormula()
    {
        var source = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int i = ((y * Width) + x) * 4;
                source[i] = (byte)((x * 255) / Width);
                source[i + 1] = (byte)((y * 255) / Height);
                source[i + 2] = (byte)(((x + y) * 3) & 0xFF);
                source[i + 3] = 255;
            }
        }

        foreach (GlassLook look in new[] { Look, new GlassLook(CornerRadius: 18, BevelDepth: 12, Scale: 1.5) })
        {
            byte[] actual = LiquidGlass.Draw(source, Width, Height, 100, 60, 100, 40, look);
            byte[] expected = DrawOriginal(source, Width, Height, 100, 60, 100, 40, look);
            Assert.Equal(expected, actual);
        }
    }

    private static byte[] DrawOriginal(byte[] pixels, int pictureWidth, int pictureHeight, double centreX, double centreY, double width, double height, GlassLook look)
    {
        const double RefractiveIndex = 1.5;
        double s = look.Scale;
        double halfW = width / 2, halfH = height / 2;
        double radius = Math.Min(look.CornerRadius, Math.Min(halfW, halfH));
        double bevel = Math.Max(look.BevelDepth, s);
        double shadowSpread = 10 * s, shadowOffset = 1 * s;
        double step = 2 * s;
        double refractPower = 1 - (1 / RefractiveIndex);
        double maxInside = Math.Min(halfW, halfH);
        byte[] result = (byte[])pixels.Clone();

        double pad = 3 * shadowSpread;
        int x0 = Math.Max(0, (int)Math.Floor(centreX - halfW - pad)), x1 = Math.Min(pictureWidth, (int)Math.Ceiling(centreX + halfW + pad));
        int y0 = Math.Max(0, (int)Math.Floor(centreY - halfH - pad)), y1 = Math.Min(pictureHeight, (int)Math.Ceiling(centreY + halfH + pad));

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                double px = x + 0.5 - centreX, py = y + 0.5 - centreY;
                double sdf = LiquidGlass.RoundedRect(px, py, halfW, halfH, radius);
                int i = ((y * pictureWidth) + x) * 4;

                double d = Math.Max(LiquidGlass.RoundedRect(px, py - shadowOffset, halfW, halfH, radius) - 1, 0);
                double outer = Math.Exp(-d * d / (shadowSpread * shadowSpread)) * 0.65;
                double contact = Math.Exp(-d * 0.08 / Math.Max(shadowSpread * 0.04, 0.01)) * 0.35;
                double shade = 1 - Math.Clamp((outer + contact) * look.ShadowOpacity, 0, 1);
                double baseB = pixels[i] * shade, baseG = pixels[i + 1] * shade, baseR = pixels[i + 2] * shade;

                double mask = 1 - SmoothStep(-1.5 * s, 0.5 * s, sdf);
                if (mask <= 0)
                {
                    result[i] = ToByte(baseB);
                    result[i + 1] = ToByte(baseG);
                    result[i + 2] = ToByte(baseR);
                    continue;
                }

                double inside = -sdf;
                double edge = SmoothStep(maxInside * 0.35, 0, inside);
                double thickness = Bevel(inside, bevel);
                double slopeX = (Bevel(-LiquidGlass.RoundedRect(px + step, py, halfW, halfH, radius), bevel) - Bevel(-LiquidGlass.RoundedRect(px - step, py, halfW, halfH, radius), bevel)) / (2 * step);
                double slopeY = (Bevel(-LiquidGlass.RoundedRect(px, py + step, halfW, halfH, radius), bevel) - Bevel(-LiquidGlass.RoundedRect(px, py - step, halfW, halfH, radius), bevel)) / (2 * step);
                double nLength = Math.Sqrt((slopeX * slopeX) + (slopeY * slopeY) + 1);
                double nx = -slopeX / nLength, ny = -slopeY / nLength, nz = 1 / nLength;
                double depth = SmoothStep(0, bevel, inside);

                double bend = refractPower * (2 + (thickness / bevel * 0.5)) * look.Refraction * 30 * s;
                double sx = x + 0.5 + (slopeX * bend) - (px / Math.Max(halfW, 1) * look.Refraction * 4 * s * depth);
                double sy = y + 0.5 + (slopeY * bend) - (py / Math.Max(halfH, 1) * look.Refraction * 4 * s * depth);

                double split = look.ChromaticAberration * 18 * s * ((edge * 0.7) + 0.3) * 2;
                double dx = nx * split, dy = ny * split;
                double lift = (1 + look.Brightness) * (1 + (0.06 * depth));
                double r = Sample(pixels, pictureWidth, pictureHeight, sx + dx, sy + dy, 2) * lift;
                double g = Sample(pixels, pictureWidth, pictureHeight, sx, sy, 1) * lift;
                double b = Sample(pixels, pictureWidth, pictureHeight, sx - dx, sy - dy, 0) * lift;

                double fresnel = Math.Pow(1 - Math.Abs(nz), 4) * look.Fresnel;
                double specular = (OriginalLight(nx, ny, nz, 0.4, -0.7, 1.0, 90, 1.0) + OriginalLight(nx, ny, nz, -0.3, 0.5, 1.0, 50, 0.3)
                    + OriginalDiffuse(nx, ny, nz, 0.1, -0.3, 1.0, 6, 0.1) + OriginalLight(nx, ny, nz, 0.0, -0.9, 0.4, 120, 0.6)) * look.Specular;
                double strokeWidth = 1.5 * s;
                double stroke = SmoothStep(-strokeWidth - s, -strokeWidth, sdf) * (1 - SmoothStep(-s, 0, sdf));
                stroke *= 0.4 + (0.6 * (0.5 + (0.5 * (-py / halfH))));
                double rim = edge * look.EdgeHighlight * 0.22;
                double glow = SmoothStep(5 * s, 0, inside) * look.EdgeHighlight * 0.15;
                double environment = ((-ny * 0.5) + 0.5) * fresnel * 0.08;
                double add = (specular + rim + glow + (stroke * look.EdgeHighlight * 0.55) + environment) * 255;
                double toWhite = fresnel * 0.2;

                result[i] = ToByte(Lerp(baseB, Lerp(b + add, 255, toWhite), mask));
                result[i + 1] = ToByte(Lerp(baseG, Lerp(g + add, 255, toWhite), mask));
                result[i + 2] = ToByte(Lerp(baseR, Lerp(r + add, 255, toWhite), mask));
            }
        }
        return result;
    }

    private static double Bevel(double inside, double depth) =>
        inside <= 0 ? 0 : inside >= depth ? depth : Math.Sqrt(inside * ((2 * depth) - inside));

    private static double OriginalLight(double nx, double ny, double nz, double lx, double ly, double lz, double shininess, double strength)
    {
        Normalise(ref lx, ref ly, ref lz);
        double hx = lx, hy = ly, hz = lz + 1;
        Normalise(ref hx, ref hy, ref hz);
        return Math.Pow(Math.Max((nx * hx) + (-ny * hy) + (nz * hz), 0), shininess) * strength;
    }

    private static double OriginalDiffuse(double nx, double ny, double nz, double lx, double ly, double lz, double power, double strength)
    {
        Normalise(ref lx, ref ly, ref lz);
        return Math.Pow(Math.Max((nx * lx) + (-ny * ly) + (nz * lz), 0), power) * strength;
    }

    private static void Normalise(ref double x, ref double y, ref double z)
    {
        double length = Math.Sqrt((x * x) + (y * y) + (z * z));
        x /= length;
        y /= length;
        z /= length;
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - (2 * t));
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    private static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

    private static double Sample(byte[] pixels, int width, int height, double x, double y, int channel)
    {
        x = Math.Clamp(x - 0.5, 0, width - 1);
        y = Math.Clamp(y - 0.5, 0, height - 1);
        int ix = (int)x, iy = (int)y;
        int jx = Math.Min(ix + 1, width - 1), jy = Math.Min(iy + 1, height - 1);
        double fx = x - ix, fy = y - iy;
        double top = Lerp(pixels[(((iy * width) + ix) * 4) + channel], pixels[(((iy * width) + jx) * 4) + channel], fx);
        double bottom = Lerp(pixels[(((jy * width) + ix) * 4) + channel], pixels[(((jy * width) + jx) * 4) + channel], fx);
        return Lerp(top, bottom, fy);
    }
}
