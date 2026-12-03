// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Windows;

namespace D10MotionControl.Dialogs;

public partial class ConfirmationDialog : DialogWindowBase
{
    public ConfirmationDialog(string caption, string heading, string message, string confirmText = "确认")
    {
        InitializeComponent();
        Title = caption;
        CaptionText.Text = caption;
        HeadingText.Text = heading;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
    }

    public static bool ShowWarning(Window? owner, string heading, string message, string confirmText = "确认")
    {
        var dialog = new ConfirmationDialog("PadLab", heading, message, confirmText);
        if (owner is not null && owner.IsLoaded && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        return dialog.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelDialog();
}
