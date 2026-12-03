// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Windows;
using D10MotionControl.Infrastructure;

namespace D10MotionControl.Dialogs;

public partial class CloseBehaviorDialog : DialogWindowBase
{
    public CloseBehaviorDialog()
    {
        InitializeComponent();
    }

    public MainWindowCloseBehavior? SelectedBehavior { get; private set; }
    public bool SuppressFuturePrompt => SuppressPromptCheckBox.IsChecked == true;

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        SelectedBehavior = MainWindowCloseBehavior.ExitApplication;
        DialogResult = true;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        SelectedBehavior = MainWindowCloseBehavior.MinimizeToTray;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelDialog();
    }
}
