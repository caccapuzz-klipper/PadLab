// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

namespace D10MotionControl.Localization;

public sealed class LocalizationService
{
    private readonly LanguagePreferenceStore _preferenceStore;
    private System.Windows.ResourceDictionary? _ownedDictionary;
    private bool _switchInProgress;

    public LocalizationService(LanguagePreferenceStore preferenceStore)
    {
        _preferenceStore = preferenceStore ?? throw new System.ArgumentNullException(nameof(preferenceStore));
    }

    public string CurrentLanguageCode { get; private set; } = LanguagePreferenceStore.DefaultLanguageCode;

    public static string GetText(string key, string fallback)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new System.ArgumentException("Localization key must not be empty.", nameof(key));
        }

        System.Windows.Application? application = System.Windows.Application.Current;
        if (application is null)
        {
            return fallback;
        }

        return application.TryFindResource(key) is string localized ? localized : fallback;
    }

    public static string FormatText(string key, System.FormattableString fallback)
    {
        if (fallback is null)
        {
            throw new System.ArgumentNullException(nameof(fallback));
        }

        return FormatText(key, fallback.Format, fallback.GetArguments());
    }

    public static string FormatText(string key, string fallbackFormat, params object?[] arguments)
    {
        if (fallbackFormat is null)
        {
            throw new System.ArgumentNullException(nameof(fallbackFormat));
        }

        string format = GetText(key, fallbackFormat);
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, format, arguments ?? System.Array.Empty<object?>());
    }

    public static string UserFacingDetail(string? rawDetail, string key, string fallback)
    {
        // Translate only these known product messages for display. Runtime evidence and
        // error identity retain the exact raw detail; unknown detail is not interpreted.
        return rawDetail switch
        {
            "请先启用至少一个倾斜方向，再启用六轴。" => GetText("Loc.R8.Tilt.NoAxis", "请先启用至少一个倾斜方向，再启用六轴。"),
            "No current motion sample for grip center." => GetText("Loc.R5.Grip.NoSample", "尚未收到当前六轴样本，请自然握住手柄后重新启用。"),
            "Hold the controller naturally and enable motion again." => GetText("Loc.R5.Grip.InvalidSample", "请自然握住手柄后重新启用六轴。"),
            "Saved calibration is unavailable. Place the controller on a desk and run stationary calibration." => GetText("Loc.R5.Grip.NoCalibration", "已保存的校准不可用，请将手柄平放桌面并执行静止校准。"),
            "Motion is not running." => GetText("Loc.R5.Grip.NotRunning", "六轴尚未运行，请先启用六轴。"),
            "体感按键目标或角度无效。" => GetText("Loc.R9.Angle.InvalidTarget", "体感按键目标或角度无效。"),
            "体感按键激活参数无效。" => GetText("Loc.R9.Angle.InvalidActivation", "体感按键激活参数无效。"),
            "体感按键配置缺失。" => GetText("Loc.R9.Angle.MissingSettings", "体感按键配置缺失。"),
            "Motion is not running or has no valid grip pose." => GetText("Loc.R9.Angle.NoGrip", "六轴尚未运行或当前持握姿态不可用。"),
            _ => string.IsNullOrWhiteSpace(rawDetail) ? GetText(key, fallback) : rawDetail
        };
    }

    public void Initialize()
    {
        if (_ownedDictionary is not null)
        {
            return;
        }

        LanguagePreference preference = _preferenceStore.Load();
        System.Windows.ResourceDictionary dictionary = CreateOwnedDictionary(preference.LanguageCode);
        System.Windows.Application application = System.Windows.Application.Current
            ?? throw new System.InvalidOperationException("WPF Application 尚未建立，无法加载本地化资源。");

        application.Resources.MergedDictionaries.Add(dictionary);
        _ownedDictionary = dictionary;
        CurrentLanguageCode = preference.LanguageCode;
    }

    public LanguageSwitchResult SwitchLanguage(string targetLanguageCode, System.Action refreshPresentation)
    {
        if (refreshPresentation is null)
        {
            throw new System.ArgumentNullException(nameof(refreshPresentation));
        }
        if (!LanguagePreferenceStore.IsSupportedLanguageCode(targetLanguageCode))
        {
            throw new System.ArgumentOutOfRangeException(nameof(targetLanguageCode), targetLanguageCode, "不支持的本地化语言代码。");
        }
        if (_ownedDictionary is null)
        {
            throw new System.InvalidOperationException("LocalizationService 必须先完成 Initialize，才能执行实时语言切换。");
        }
        if (_switchInProgress)
        {
            return LanguageSwitchResult.Failed(
                new System.InvalidOperationException("已有语言切换事务正在执行。"),
                rollbackFailed: false);
        }
        if (string.Equals(CurrentLanguageCode, targetLanguageCode, System.StringComparison.Ordinal))
        {
            return LanguageSwitchResult.NoChange();
        }

        System.Windows.Application application = System.Windows.Application.Current
            ?? throw new System.InvalidOperationException("WPF Application 尚未建立，无法执行实时语言切换。");
        if (!application.Dispatcher.CheckAccess())
        {
            throw new System.InvalidOperationException("实时语言切换必须在 WPF UI 线程同步执行。");
        }
        System.Windows.ResourceDictionary previousDictionary = _ownedDictionary;
        string previousLanguageCode = CurrentLanguageCode;
        System.Windows.ResourceDictionary targetDictionary = CreateOwnedDictionary(targetLanguageCode);
        var merged = application.Resources.MergedDictionaries;
        int ownedIndex = merged.IndexOf(previousDictionary);
        if (ownedIndex < 0)
        {
            throw new System.InvalidOperationException("LocalizationService 拥有的语言资源字典已脱离 Application.Resources，拒绝继续切换。");
        }

        _switchInProgress = true;
        bool targetInstalled = false;
        try
        {
            merged[ownedIndex] = targetDictionary;
            _ownedDictionary = targetDictionary;
            CurrentLanguageCode = targetLanguageCode;
            targetInstalled = true;

            refreshPresentation();

            // Pre-create the success result before the persistence commit. Once Save returns,
            // the successful transaction performs no further language/presentation work that can fail.
            LanguageSwitchResult success = LanguageSwitchResult.Success();
            _preferenceStore.Save(new LanguagePreference
            {
                LanguageCode = targetLanguageCode
            });

            return success;
        }
        catch (System.Exception failure)
        {
            if (!targetInstalled)
            {
                return LanguageSwitchResult.Failed(failure, rollbackFailed: false);
            }

            System.Exception? rollbackFailure = null;
            try
            {
                merged[ownedIndex] = previousDictionary;
                _ownedDictionary = previousDictionary;
                CurrentLanguageCode = previousLanguageCode;
                refreshPresentation();
            }
            catch (System.Exception ex)
            {
                rollbackFailure = ex;
            }

            return rollbackFailure is null
                ? LanguageSwitchResult.Failed(failure, rollbackFailed: false)
                : LanguageSwitchResult.Failed(
                    new System.AggregateException("语言切换失败，且 presentation rollback 未完整结束。", failure, rollbackFailure),
                    rollbackFailed: true);
        }
        finally
        {
            _switchInProgress = false;
        }
    }

    private static System.Windows.ResourceDictionary CreateOwnedDictionary(string languageCode)
    {
        string resourcePath = languageCode switch
        {
            LanguagePreferenceStore.DefaultLanguageCode => "/D10MotionControl;component/Localization/Strings.zh-CN.xaml",
            LanguagePreferenceStore.EnglishLanguageCode => "/D10MotionControl;component/Localization/Strings.en.xaml",
            _ => throw new System.ArgumentOutOfRangeException(nameof(languageCode), languageCode, "不支持的本地化语言代码。")
        };

        return new System.Windows.ResourceDictionary
        {
            Source = new System.Uri(resourcePath, System.UriKind.Relative)
        };
    }
}

public sealed class LanguageSwitchResult
{
    private LanguageSwitchResult(bool succeeded, bool changed, bool rollbackFailed, System.Exception? failure)
    {
        Succeeded = succeeded;
        Changed = changed;
        RollbackFailed = rollbackFailed;
        Failure = failure;
    }

    public bool Succeeded { get; }
    public bool Changed { get; }
    public bool RollbackFailed { get; }
    public System.Exception? Failure { get; }

    internal static LanguageSwitchResult Success() => new(true, true, false, null);
    internal static LanguageSwitchResult NoChange() => new(true, false, false, null);
    internal static LanguageSwitchResult Failed(System.Exception failure, bool rollbackFailed) =>
        new(false, false, rollbackFailed, failure ?? throw new System.ArgumentNullException(nameof(failure)));
}
