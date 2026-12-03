// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace PadLab.Presentation;

internal static class ThemePalette
{
    public static void Apply(bool dark)
    {
        string assembly = typeof(ThemePalette).Assembly.GetName().Name!;
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/{assembly};component/Themes/{(dark ? "Dark" : "Light")}.xaml")
        };
        // Slot zero is the palette declared by each App.xaml; the brush and language dictionaries stay in place.
        var dictionaries = System.Windows.Application.Current.Resources.MergedDictionaries;
        dictionaries[0] = palette;
        var brushes = dictionaries[1];
        // Cached plots and existing controls keep the same shared brush objects.
        // SetCurrentValue keeps the resource expression while applying the target color now.
        // BAML resources are realized lazily and cached in the dictionary on lookup.
        foreach (string key in brushes.Keys.Cast<string>().ToArray())
        {
            var brush = (SolidColorBrush)brushes[key]!;
            brush.SetCurrentValue(SolidColorBrush.ColorProperty, (System.Windows.Media.Color)palette[key + "Color"]!);
        }
    }

    public static SolidColorBrush Brush(string key)
        => (SolidColorBrush)System.Windows.Application.Current.FindResource(key);
}
