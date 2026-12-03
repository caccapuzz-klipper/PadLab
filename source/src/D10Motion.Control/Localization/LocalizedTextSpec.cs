// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10MotionControl.Localization;

/// <summary>
/// Presentation-only localization descriptor. It carries a stable resource key and
/// fallback format without owning any product/runtime semantic identity.
/// </summary>
public sealed class LocalizedMessage
{
    private readonly object?[] _arguments;

    public LocalizedMessage(string key, string fallbackFormat, params object?[] arguments)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Localization key must not be empty.", nameof(key));
        }

        Key = key;
        FallbackFormat = fallbackFormat ?? throw new ArgumentNullException(nameof(fallbackFormat));
        _arguments = arguments ?? Array.Empty<object?>();
    }

    public string Key { get; }
    public string FallbackFormat { get; }
    public IReadOnlyList<object?> Arguments => _arguments;

    public string Resolve() => LocalizationService.FormatText(Key, FallbackFormat, _arguments);

    public override string ToString() => Resolve();
}

/// <summary>
/// Preserves the exact raw detail for identity and evidence. Known product messages
/// may be translated for display; unknown detail remains in its source language.
/// </summary>
public sealed class UserFacingRawDetail
{
    public UserFacingRawDetail(string? rawDetail, string genericKey, string genericFallback)
    {
        RawDetail = rawDetail ?? string.Empty;
        GenericKey = genericKey;
        GenericFallback = genericFallback;
    }

    public string RawDetail { get; }
    public string GenericKey { get; }
    public string GenericFallback { get; }

    public override string ToString() =>
        LocalizationService.UserFacingDetail(RawDetail, GenericKey, GenericFallback);
}
