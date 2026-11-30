// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;
using DispHub.Localization;

namespace DispHub.Tests;

/// <summary>
/// Tests compare against the English text, so they show it whatever language Windows uses. Numbers and dates still
/// follow the machine's culture, and CI runs the tests a second time in Turkish to catch code that only works in
/// English.
/// </summary>
internal static class EnglishText
{
    [ModuleInitializer]
    internal static void Use() => Loc.Apply("en");
}
