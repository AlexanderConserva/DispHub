// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

namespace DispHub.Core.Color;

/// <summary>Builds gamma ramps from <see cref="ColorSettings"/>. Pure and deterministic.</summary>
public static class RampBuilder
{
    /// <summary>
    /// Order: gamma, shadow boost, contrast around mid-grey, brightness, clamp, then colour temperature last so the
    /// white point is exactly the temperature multipliers. Every channel is non-decreasing.
    /// </summary>
    public static GammaRamp Build(ColorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ColorSettings s = settings.Clamp();
        if (s.HasNeutralRamp)
            return GammaRamp.Identity();

        bool neutralGamma = Math.Abs(s.Gamma - 1.0) < 0.0005;
        double inverseGamma = 1.0 / s.Gamma;
        double contrast = 1.0 + (s.Contrast / 100.0);
        double brightness = s.Brightness / 100.0;
        double shadows = s.ShadowBoost / (double)ColorSettings.ShadowBoostMax;
        (double r, double g, double b) = Blackbody.Multipliers(s.TemperatureK);

        var ramp = new GammaRamp();
        Span<ushort> red = ramp.Red, green = ramp.Green, blue = ramp.Blue;
        for (int i = 0; i < GammaRamp.Size; i++)
        {
            double x = i / 255.0;
            double y = neutralGamma ? x : Math.Pow(x, inverseGamma);
            y = LiftShadows(y, shadows);
            y = 0.5 + ((y - 0.5) * contrast);
            // Positive brightness lifts shadows by up to 25 %; negative dims everything by up to 50 %.
            y = brightness >= 0 ? y + (brightness * 0.5 * (1 - y)) : y * (1 + brightness);
            y = Math.Clamp(y, 0, 1);

            red[i] = ToUShort(y * r);
            green[i] = ToUShort(y * g);
            blue[i] = ToUShort(y * b);
        }

        MakeMonotonic(ramp);
        return ramp;
    }

    /// <summary>
    /// Brightens only the darkest tones, as monitors' black equalisers do: black stays black, the lift peaks 8 % of
    /// the way up (by 8 % of full scale at <paramref name="amount"/> 1) and is gone by 40 %, so mid-tones and
    /// highlights keep their contrast. Near black the gain stays under 4 times, so noise and banding stay small.
    /// </summary>
    public static double LiftShadows(double y, double amount)
    {
        if (amount <= 0)
            return y;
        double u = 1 - y;
        double u2 = u * u;
        double u4 = u2 * u2;
        return y + (amount * 2.8 * y * u4 * u4 * u4);
    }

    /// <summary>
    /// Returns <paramref name="target"/> if it is within <paramref name="limits"/>, otherwise the closest
    /// blend between identity and target (<c>identity + t * (target - identity)</c>) that is.
    /// </summary>
    public static GammaRamp FitToLimits(GammaRamp target, RampLimits limits)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(limits);
        if (limits.Accepts(target))
            return target;

        GammaRamp identity = GammaRamp.Identity();
        GammaRamp best = identity;
        GammaRamp candidate = new();
        double low = 0;
        double high = 1;
        for (int step = 0; step < 12; step++)
        {
            double t = (low + high) / 2;
            BlendInto(identity, target, t, candidate);
            if (limits.Accepts(candidate))
            {
                if (ReferenceEquals(best, identity))
                    best = new GammaRamp();
                (best, candidate) = (candidate, best);
                low = t;
            }
            else
            {
                high = t;
            }
        }
        return best;
    }

    public static GammaRamp Blend(GammaRamp from, GammaRamp to, double t)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var result = new GammaRamp();
        BlendInto(from, to, t, result);
        return result;
    }

    private static void BlendInto(GammaRamp from, GammaRamp to, double t, GammaRamp destination)
    {
        for (int c = 0; c < 3; c++)
        {
            ReadOnlySpan<ushort> a = from.Channel(c);
            ReadOnlySpan<ushort> b = to.Channel(c);
            Span<ushort> output = destination.Channel(c);
            for (int i = 0; i < GammaRamp.Size; i++)
                output[i] = (ushort)Math.Round(a[i] + (t * (b[i] - a[i])));
        }
    }

    private static void MakeMonotonic(GammaRamp ramp)
    {
        for (int c = 0; c < 3; c++)
        {
            Span<ushort> channel = ramp.Channel(c);
            for (int i = 1; i < channel.Length; i++)
            {
                if (channel[i] < channel[i - 1])
                    channel[i] = channel[i - 1];
            }
        }
    }

    private static ushort ToUShort(double value) => (ushort)Math.Round(Math.Clamp(value, 0, 1) * ushort.MaxValue);
}
