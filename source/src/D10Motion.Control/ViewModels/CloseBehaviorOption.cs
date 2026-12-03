// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10MotionControl.Infrastructure;
using D10MotionControl.Localization;

namespace D10MotionControl.ViewModels;

public sealed class CloseBehaviorOption : ObservableObject
{
    private readonly string _displayKey;
    private readonly string _displayFallback;
    private readonly string _descriptionKey;
    private readonly string _descriptionFallback;
    private string _displayName;
    private string _description;

    public CloseBehaviorOption(
        MainWindowCloseBehavior value,
        string displayKey,
        string displayFallback,
        string descriptionKey,
        string descriptionFallback)
    {
        Value = value;
        _displayKey = displayKey;
        _displayFallback = displayFallback;
        _descriptionKey = descriptionKey;
        _descriptionFallback = descriptionFallback;
        _displayName = LocalizationService.GetText(_displayKey, _displayFallback);
        _description = LocalizationService.GetText(_descriptionKey, _descriptionFallback);
    }

    public MainWindowCloseBehavior Value { get; }
    public string DisplayName => _displayName;
    public string Description => _description;

    public void RefreshLocalizedPresentation()
    {
        SetProperty(ref _displayName, LocalizationService.GetText(_displayKey, _displayFallback), nameof(DisplayName));
        SetProperty(ref _description, LocalizationService.GetText(_descriptionKey, _descriptionFallback), nameof(Description));
    }
}
