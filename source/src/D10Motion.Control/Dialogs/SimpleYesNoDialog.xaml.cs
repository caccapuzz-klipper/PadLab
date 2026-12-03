// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Windows;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace D10MotionControl.Dialogs;

public partial class SimpleYesNoDialog : DialogWindowBase
{
    public SimpleYesNoDialog(string prompt)
    {
        InitializeComponent();
        PromptText.Text = prompt;
    }

    public static bool Show(Window? owner, string prompt)
    {
        var dialog = new SimpleYesNoDialog(prompt);
        if (owner is not null && owner.IsLoaded && owner.IsVisible)
        {
            dialog.Owner = owner;
        }

        return dialog.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelDialog();

    private void Dialog_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        CancelDialog();
    }
}
