// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Windows;

using PadLab.Presentation;

namespace D10MotionControl.Dialogs;

public enum NotificationKind
{
    Success,
    Warning,
    Error
}

public partial class NotificationDialog : DialogWindowBase
{
    public NotificationDialog(
        string caption,
        string heading,
        string message,
        NotificationKind kind)
    {
        InitializeComponent();
        Title = caption;
        CaptionText.Text = caption;
        HeadingText.Text = heading;
        MessageText.Text = message;

        if (kind == NotificationKind.Error)
        {
            KindBadge.Background = ThemePalette.Brush("DangerBannerBackgroundBrush");
            KindGlyph.Foreground = ThemePalette.Brush("DangerBrush");
            KindGlyph.Text = "×";
        }
        else if (kind == NotificationKind.Success)
        {
            KindBadge.Background = ThemePalette.Brush("SuccessBackgroundBrush");
            KindGlyph.Foreground = ThemePalette.Brush("SuccessBrush");
            KindGlyph.Text = "✓";
        }
        else
        {
            KindBadge.Background = ThemePalette.Brush("WarningBannerBackgroundBrush");
            KindGlyph.Foreground = ThemePalette.Brush("WarningBrush");
            KindGlyph.Text = "!";
        }
    }

    public static void ShowSuccess(Window? owner, string heading, string message)
    {
        Show(owner, "PadLab", heading, message, NotificationKind.Success);
    }

    public static void ShowWarning(Window? owner, string heading, string message)
    {
        Show(owner, "PadLab", heading, message, NotificationKind.Warning);
    }

    public static void ShowError(Window? owner, string heading, string message)
    {
        Show(owner, "PadLab", heading, message, NotificationKind.Error);
    }

    private static void Show(
        Window? owner,
        string caption,
        string heading,
        string message,
        NotificationKind kind)
    {
        var dialog = new NotificationDialog(caption, heading, message, kind);
        if (owner is not null && owner.IsLoaded && owner.IsVisible)
        {
            dialog.Owner = owner;
        }

        dialog.ShowDialog();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
