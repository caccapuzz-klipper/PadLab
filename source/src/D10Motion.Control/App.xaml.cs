// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using D10Motion.Protocol.Ipc;
using D10MotionControl.Dialogs;
using D10MotionControl.Infrastructure;
using D10MotionControl.ViewModels;

using PadLab.Presentation;

namespace D10MotionControl;

public partial class App : System.Windows.Application
{
    private const string ProfileAuthorityMutexName = "Local\\D10MotionControl.ProfileAuthority.v1";
    private const string GuiStartupMutexName = "Global\\D10MotionControl.ProductStartup.GUI.v1";
    private D10PipeClient? _client;
    private D10MotionControl.Localization.LocalizationService? _localizationService;
    private MainViewModel? _viewModel;
    private Mutex? _profileAuthorityMutex;
    private Mutex? _guiStartupMutex;
    private Task? _sessionEndingTask;
    private bool _sessionEndingStarted;
    private EventWaitHandle? _activateEvent;
    private IReadOnlyList<string> _startupArgs = Array.Empty<string>();
    private RegisteredWaitHandle? _activateRegistration;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        D10DeviceScope.Initialize(e.Args);
        _startupArgs = e.Args;
        _guiStartupMutex = new Mutex(false, GuiStartupMutexName);
        bool ownsGuiStartup;
        try { ownsGuiStartup = _guiStartupMutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsGuiStartup = true; }
        if (!ownsGuiStartup)
        {
            _guiStartupMutex.Dispose();
            _guiStartupMutex = null;
            ShowLocalizedStartupBlockMessage(
                "Loc.B5.Startup.LifecycleBusy",
                "PadLab 产品启动当前由另一个启动或发布交接占用，本次启动已停止。请等待当前操作完成后重试。",
                MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        if (V5DeviceSetupRoute.IsDeviceSetupActive)
        {
            ShowLocalizedStartupBlockMessage(
                "Loc.V5.DeviceSetup.Active",
                "PadLab Device Setup 正在运行。请先完成或关闭设备设置，再启动主程序。",
                MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        if (V5DeviceSetupRoute.HasPendingOperation)
        {
            var route = new V5DeviceSetupRoute();
            string deviceSetupLanguage = LoadDeviceSetupLanguagePreference();
            DeviceSetupLaunchResult launch = route.LaunchIntegrated(languageCode: deviceSetupLanguage, darkMode: new UiSettingsStore().Load().DarkModeEnabled);
            if (!launch.Success)
            {
                ShowLocalizedStartupBlockMessage(
                    "Loc.V5.DeviceSetup.LaunchFailed",
                    "检测到未完成的设备设置，但 PadLab Device Setup 无法启动：" + launch.Error,
                    MessageBoxImage.Error);
            }
            Shutdown();
            return;
        }
        if (!WaitForPreviousGuiInstance(e.Args))
        {
            ShowLocalizedStartupBlockMessage(
                "Loc.B5.Startup.PreviousGuiTimeout",
                "旧的 PadLab 进程在 30 秒内仍未退出。为避免两个 GUI 争用状态，本次自动重启已停止；请关闭旧进程后手动启动。",
                MessageBoxImage.Error);
            Shutdown();
            return;
        }
        if (!D10DeviceScope.IsScoped && !TryGetBatch13SmokeArguments(e.Args, out _, out _))
        {
            StartDevicePicker();
            return;
        }

        _profileAuthorityMutex = new Mutex(true, D10DeviceScope.Scope(ProfileAuthorityMutexName), out bool ownsProfileAuthority);
        if (!ownsProfileAuthority)
        {
            _profileAuthorityMutex.Dispose();
            _profileAuthorityMutex = null;
            SignalActivation(D10DeviceScope.Scope(DeviceCatalog.ActivateEventName));
            ReleaseGuiStartupBarrier();
            Shutdown();
            return;
        }
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _localizationService = new D10MotionControl.Localization.LocalizationService(
            new D10MotionControl.Localization.LanguagePreferenceStore());
        _localizationService.Initialize();

        _client = new D10PipeClient();
        _viewModel = new MainViewModel(
            _client,
            new ServiceProcessLauncher(),
            new UiSettingsStore(),
            new V5DeviceSetupRoute());
        ApplyTheme(_viewModel.DarkModeEnabled);
        var window = new MainWindow(_viewModel, _localizationService);
        MainWindow = window;
        window.Show();
        if (D10DeviceScope.IsScoped)
        {
            ListenForActivation(D10DeviceScope.Scope(DeviceCatalog.ActivateEventName), window.ActivateFromDevicePicker);
        }
        ReleaseGuiStartupBarrier();
        if (TryGetBatch13SmokeArguments(e.Args, out string? smokeResultPath, out int smokeHoldMilliseconds))
        {
            _ = RunBatch13LifecycleSmokeAsync(window, smokeResultPath!, smokeHoldMilliseconds);
        }
    }

    private void StartDevicePicker()
    {
        string activateName = DeviceCatalog.ActivateEventName;
        if (SignalActivation(activateName))
        {
            // A picker is already open: it was brought to front.
            ReleaseGuiStartupBarrier();
            Shutdown();
            return;
        }

        bool dark = false;
        try { dark = new UiSettingsStore().Load().DarkModeEnabled; } catch { }
        bool english = string.Equals(
            LoadDeviceSetupLanguagePreference(),
            D10MotionControl.Localization.LanguagePreferenceStore.EnglishLanguageCode,
            StringComparison.Ordinal);
        ApplyTheme(dark);
        var picker = new DevicePickerWindow(english, dark);
        if (TryGetPickerBounds(_startupArgs, out Rect bounds))
        {
            picker.PlaceAt(bounds);
        }
        MainWindow = picker;
        picker.Closed += (_, _) => Shutdown();
        picker.Show();
        ListenForActivation(activateName, picker.BringToFront);
        ReleaseGuiStartupBarrier();
    }

    private static bool TryGetPickerBounds(IReadOnlyList<string> args, out Rect bounds)
    {
        bounds = Rect.Empty;
        for (int index = 0; index < args.Count - 1; index++)
        {
            if (!args[index].Equals(DeviceCatalog.PickerBoundsArgument, StringComparison.OrdinalIgnoreCase))
                continue;
            string[] parts = args[index + 1].Split(',');
            if (parts.Length == 4 &&
                parts.All(x => double.TryParse(x, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _)))
            {
                double[] v = parts.Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                if (v[2] > 100 && v[3] > 100)
                {
                    bounds = new Rect(v[0], v[1], v[2], v[3]);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool SignalActivation(string name)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out EventWaitHandle? existing))
            {
                using (existing)
                {
                    existing.Set();
                }

                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private void ListenForActivation(string name, Action activate)
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name);
            _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                (_, _) => Dispatcher.BeginInvoke(activate),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch
        {
            // Activation from the picker is a convenience only.
        }
    }

    internal void ApplyTheme(bool dark)
    {
        ThemePalette.Apply(dark);
        Resources["PadLabLogo"] = Resources[dark ? "PadLabLogoDark" : "PadLabLogoLight"];
    }

    private static string LoadDeviceSetupLanguagePreference()
    {
        try
        {
            var preference = new D10MotionControl.Localization.LanguagePreferenceStore().Load();
            return D10MotionControl.Localization.LanguagePreferenceStore.IsSupportedLanguageCode(preference.LanguageCode)
                ? preference.LanguageCode
                : D10MotionControl.Localization.LanguagePreferenceStore.DefaultLanguageCode;
        }
        catch
        {
            return D10MotionControl.Localization.LanguagePreferenceStore.DefaultLanguageCode;
        }
    }

    private static void ShowLocalizedStartupBlockMessage(
        string resourceKey,
        string fallback,
        MessageBoxImage image)
    {
        string message = fallback;
        try
        {
            var startupLocalization = new D10MotionControl.Localization.LocalizationService(
                new D10MotionControl.Localization.LanguagePreferenceStore());
            startupLocalization.Initialize();
            message = D10MotionControl.Localization.LocalizationService.GetText(resourceKey, fallback);
        }
        catch
        {
            // B5 presentation must never weaken an already-decided startup safety block.
            // If language recovery fails, preserve the existing Chinese safety fallback.
            message = fallback;
        }

        System.Windows.MessageBox.Show(
            message,
            "PadLab",
            MessageBoxButton.OK,
            image);
    }

    private static bool TryGetBatch13SmokeArguments(
        IReadOnlyList<string> args,
        out string? resultPath,
        out int holdMilliseconds)
    {
        resultPath = null;
        holdMilliseconds = 0;
        int marker = -1;
        for (int index = 0; index < args.Count; index++)
        {
            if (args[index].Equals("--batch13-lifecycle-smoke", StringComparison.Ordinal))
            {
                marker = index;
                break;
            }
        }
        if (marker < 0)
            return false;
        if (marker + 2 >= args.Count ||
            !int.TryParse(args[marker + 2], out holdMilliseconds) ||
            holdMilliseconds is < 0 or > 15000)
            throw new InvalidOperationException("Batch13 lifecycle-smoke arguments are invalid.");

        resultPath = Path.GetFullPath(args[marker + 1]);
        string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string expectedPrefix = tempRoot + Path.DirectorySeparatorChar + "D10Motion_GuiSmokeArtifacts_";
        string resultName = Path.GetFileName(resultPath);
        if (!resultPath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) ||
            (resultName != "GUI_SMOKE_RESULT.json" && resultName != "GUI_SMOKE_RESULT.json.ready"))
            throw new InvalidOperationException("Batch13 lifecycle-smoke result path is outside its owned TEMP namespace.");
        return true;
    }

    private async Task RunBatch13LifecycleSmokeAsync(
        MainWindow window,
        string resultPath,
        int holdMilliseconds)
    {
        string readyPath = resultPath + ".ready";
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!window.IsLifecycleSmokeInitializationCompleted)
            {
                await Task.Delay(50, deadline.Token);
            }
            await EnsureBatch13SmokeServiceHandshakeAsync(deadline.Token);
            WriteSmokeJson(readyPath, "READY", string.Empty);
            if (holdMilliseconds > 0)
                await Task.Delay(holdMilliseconds, deadline.Token);
            await window.ExitForLifecycleSmokeAsync();
            WriteSmokeJson(resultPath, "PASSED", string.Empty);
        }
        catch (Exception exception)
        {
            try { WriteSmokeJson(resultPath, "FAILED", exception.Message); } catch { }
            Shutdown(19);
        }
    }

    private async Task EnsureBatch13SmokeServiceHandshakeAsync(CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        PingResult? existing = null;
        try
        {
            existing = await _client!.PingAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (D10ServiceException exception)
        {
            throw new InvalidOperationException("GUI lifecycle smoke Service handshake 被后台拒绝：" + exception.Message, exception);
        }
        catch (Exception exception)
        {
            lastError = exception;
        }

        if (existing is not null)
        {
            VerifyBatch13SmokeServiceHandshake(existing);
            return;
        }

        var launcher = new ServiceProcessLauncher();
        if (!launcher.TryStartAdjacentService(out string? launchError) &&
            (launchError is null ||
             !launchError.StartsWith("D10 P0U 机器级硬件 owner 已被占用", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(launchError ?? "GUI lifecycle smoke 无法启动相邻 D10MotionService。");
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PingResult? ping = null;
            try
            {
                ping = await _client!.PingAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("GUI lifecycle smoke 在时限内未完成 Service handshake。", lastError);
            }
            catch (D10ServiceException exception)
            {
                throw new InvalidOperationException("GUI lifecycle smoke Service handshake 被后台拒绝：" + exception.Message, exception);
            }
            catch (Exception exception)
            {
                lastError = exception;
            }

            if (ping is not null)
            {
                VerifyBatch13SmokeServiceHandshake(ping);
                return;
            }

            await Task.Delay(150, cancellationToken);
        }
    }

    private static void VerifyBatch13SmokeServiceHandshake(PingResult ping)
    {
        if (string.IsNullOrWhiteSpace(ping.ServiceVersion))
            throw new InvalidOperationException("GUI lifecycle smoke 收到空 Service compatibility identity。");
        if (!string.Equals(ping.ReleaseBuildId, D10BuildIdentity.EntryAssemblyReleaseBuildId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"GUI lifecycle smoke Service/GUI ReleaseBuildId 不一致：Service={ping.ReleaseBuildId}，GUI={D10BuildIdentity.EntryAssemblyReleaseBuildId}。");
        }
    }

    private static void WriteSmokeJson(string path, string status, string error)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException("GUI smoke result directory is missing.");
        string marker = Path.Combine(directory, ".d10-test-owner");
        if (!File.Exists(marker) || !File.ReadAllText(marker).Equals(Path.GetFileName(directory), StringComparison.Ordinal))
            throw new InvalidOperationException("GUI smoke ownership marker is missing or invalid.");
        string temporary = path + "." + Environment.ProcessId + ".tmp";
        string json = JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            Status = status,
            ReleaseBuildId = D10BuildIdentity.EntryAssemblyReleaseBuildId,
            Error = error,
            Timestamp = DateTimeOffset.UtcNow
        });
        File.WriteAllText(temporary, json);
        File.Move(temporary, path, overwrite: true);
    }

    private void ReleaseGuiStartupBarrier()
    {
        if (_guiStartupMutex is null)
            return;
        try { _guiStartupMutex.ReleaseMutex(); }
        catch (ApplicationException) { }
        _guiStartupMutex.Dispose();
        _guiStartupMutex = null;
    }


    private static bool WaitForPreviousGuiInstance(IReadOnlyList<string> args)
    {
        const string marker = "--restart-after-pid";
        int markerIndex = -1;
        for (int index = 0; index < args.Count; index++)
        {
            if (args[index].Equals(marker, StringComparison.OrdinalIgnoreCase))
            {
                markerIndex = index;
                break;
            }
        }

        if (markerIndex < 0 || markerIndex + 1 >= args.Count ||
            !int.TryParse(args[markerIndex + 1], out int processId) ||
            processId <= 0 || processId == Environment.ProcessId)
        {
            return true;
        }

        try
        {
            using Process previous = Process.GetProcessById(processId);
            return previous.WaitForExit(30000);
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            if (MainWindow is D10MotionControl.MainWindow mainWindow)
            {
                mainWindow.EnterFatalSafeState();
            }
            else
            {
                _viewModel?.EnterFatalWriteGuard();
            }
        }
        catch
        {
            // Fatal admission is best-effort at this outermost boundary; shutdown below remains
            // irreversible even if a damaged UI object cannot complete every cancellation hook.
        }

        string fatalTitle = "设置界面发生未处理异常";
        string fatalBody = $"为避免异常后的定时保存继续改写配置，设置界面将安全退出。\n\n{e.Exception.Message}";
        try
        {
            fatalTitle = D10MotionControl.Localization.LocalizationService.GetText(
                "Loc.B4.Fatal.Unhandled.Title",
                fatalTitle);
            fatalBody = D10MotionControl.Localization.LocalizationService.FormatText(
                "Loc.B4.Fatal.Unhandled.Body",
                "为避免异常后的定时保存继续改写配置，设置界面将安全退出。\n\n{0}",
                new D10MotionControl.Localization.UserFacingRawDetail(
                    e.Exception.Message,
                    "Loc.B4.RawDetail.Generic",
                    "详细信息请查看诊断或日志中的原始记录。"));
            NotificationDialog.ShowError(MainWindow, fatalTitle, fatalBody);
        }
        catch
        {
            try
            {
                System.Windows.MessageBox.Show(
                    fatalBody,
                    fatalTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
            }
        }
        finally
        {
            Shutdown(18);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (!_sessionEndingStarted && MainWindow is D10MotionControl.MainWindow mainWindow)
        {
            _sessionEndingStarted = true;
            try
            {
                _sessionEndingTask = mainWindow.PrepareForSessionEndingAsync();
                PumpDispatcherUntilCompleted(_sessionEndingTask, TimeSpan.FromSeconds(5));
                _ = _sessionEndingTask.Exception;
            }
            catch
            {
                // OnExit retains the final bounded best-effort client cleanup.
            }
        }

        base.OnSessionEnding(e);
    }

    private static void PumpDispatcherUntilCompleted(Task task, TimeSpan timeout)
    {
        if (task.IsCompleted)
        {
            return;
        }

        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = timeout
        };
        timer.Tick += (_, _) => frame.Continue = false;
        _ = task.ContinueWith(
            completedTask =>
            {
                _ = Current.Dispatcher.BeginInvoke(
                    DispatcherPriority.Send,
                    new Action(() => frame.Continue = false));
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_sessionEndingTask is { IsCompleted: false })
            {
                // The generic OS deadline expired inside the frozen FIX07 draft barrier.
                // Cancel polling synchronously, but do not dispose resources that the still-owned
                // barrier may be using; process teardown remains the bounded final fallback.
                _viewModel?.BeginShutdown();
            }
            else
            {
                _viewModel?.ShutdownAsync().GetAwaiter().GetResult();
                _client?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch
        {
            // 退出收尾失败时不阻断 Windows 关闭流程。
        }

        if (_profileAuthorityMutex is not null)
        {
            try
            {
                _profileAuthorityMutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
            _profileAuthorityMutex.Dispose();
            _profileAuthorityMutex = null;
        }

        ReleaseGuiStartupBarrier();
        _activateRegistration?.Unregister(null);
        _activateEvent?.Dispose();

        base.OnExit(e);
    }
}
