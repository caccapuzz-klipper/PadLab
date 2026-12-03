// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;

namespace D10MotionControl.Dialogs;

public partial class CalibrationProgressDialog : DialogWindowBase
{
    private bool _allowClose;

    public CalibrationProgressDialog()
    {
        InitializeComponent();
    }

    public void SetCaption(string caption)
    {
        Title = caption;
        CaptionText.Text = caption;
    }

    public void UpdateStage(string title, string body, string status)
    {
        StageTitleText.Text = title;
        StageBodyText.Text = body;
        StageStatusText.Text = status;
    }

    public void UpdateProgress(double progress)
    {
        var clamped = Math.Clamp(progress, 0.0, 1.0);
        var percent = (int)Math.Round(clamped * 100.0, MidpointRounding.AwayFromZero);
        CalibrationProgressBar.Value = clamped * 100.0;
        ProgressText.Text = $"{percent}%";
    }

    public void Complete(bool succeeded)
    {
        if (succeeded)
        {
            UpdateProgress(1.0);
        }

        _allowClose = true;
        Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
        }
    }
}
