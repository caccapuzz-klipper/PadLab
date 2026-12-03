// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Windows;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace D10MotionControl.Dialogs;

public enum SaveChangesChoice
{
    Cancel,
    Discard,
    Save
}

public partial class SaveChangesDialog : DialogWindowBase
{
    public SaveChangesChoice Choice { get; private set; } = SaveChangesChoice.Cancel;

    public SaveChangesDialog()
    {
        InitializeComponent();
    }

    public static SaveChangesChoice ShowForMacro(Window? owner)
    {
        var dialog = new SaveChangesDialog();
        if (owner is not null && owner.IsLoaded && owner.IsVisible)
        {
            dialog.Owner = owner;
        }

        dialog.ShowDialog();
        return dialog.Choice;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Choice = SaveChangesChoice.Save;
        DialogResult = true;
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        Choice = SaveChangesChoice.Discard;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = SaveChangesChoice.Cancel;
        CancelDialog();
    }

    private void Dialog_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        Choice = SaveChangesChoice.Cancel;
        e.Handled = true;
        CancelDialog();
    }
}
