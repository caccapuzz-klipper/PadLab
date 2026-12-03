// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO;
using System.Threading;
using System.Windows;
using PadLab.V5.Core;

using PadLab.Presentation;

namespace PadLab.V5.Standalone;

public partial class App : Application
{
    private Mutex? _guiAuthorityMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 1 && e.Args[0].Equals("--self-test", StringComparison.OrdinalIgnoreCase))
        {
            Shutdown(CoreSelfTests.Run());
            return;
        }

        if (TryRunWorker(e.Args, out int exitCode))
        {
            Shutdown(exitCode);
            return;
        }

        if (!TryParseIntegratedInvocation(e.Args, out bool integrated, out string restoreTarget, out string languageCode, out bool uiSmoke, out bool darkMode))
        {
            Shutdown((int)WorkerExitCode.InvalidArguments);
            return;
        }

        StandaloneLocalization.Configure(languageCode);

        if (!uiSmoke && !TryAcquireGuiAuthority())
        {
            Shutdown(70);
            return;
        }

        ThemePalette.Apply(darkMode);
        var window = uiSmoke
            ? new MainWindow(suppressStartupRefresh: true)
            : new MainWindow(suppressStartupRefresh: false, integrated, restoreTarget);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseGuiAuthority();
        base.OnExit(e);
    }

    internal void ReleaseGuiAuthority()
    {
        _guiAuthorityMutex?.Dispose();
        _guiAuthorityMutex = null;
    }


    private static bool TryParseIntegratedInvocation(
        string[] args,
        out bool integrated,
        out string restoreTarget,
        out string languageCode,
        out bool uiSmoke,
        out bool darkMode)
    {
        integrated = false;
        restoreTarget = string.Empty;
        languageCode = StandaloneLocalization.DefaultLanguageCode;
        uiSmoke = false;
        darkMode = false;

        if (args.Length == 0)
        {
            return true;
        }

        int index;
        if (args[0].Equals("--ui-smoke", StringComparison.OrdinalIgnoreCase))
        {
            uiSmoke = true;
            index = 1;
        }
        else if (args[0].Equals("--integrated", StringComparison.OrdinalIgnoreCase))
        {
            integrated = true;
            index = 1;
        }
        else
        {
            return false;
        }

        while (index < args.Length)
        {
            if (args[index].Equals("--dark-mode", StringComparison.OrdinalIgnoreCase))
            {
                darkMode = true;
                index++;
                continue;
            }

            if (args[index].Equals("--language", StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
            {
                if (!StandaloneLocalization.IsSupported(args[index + 1]))
                    return false;
                languageCode = args[index + 1];
                index += 2;
                continue;
            }

            if (integrated && args[index].Equals("--setup-target", StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
            {
                // Multi-controller: the device picker names the controller whose card was clicked.
                if (!V5InstanceId.IsTopLevelCandidate(args[index + 1]))
                    return false;
                global::PadLab.V5.Standalone.MainWindow.SetupTargetInstanceId = args[index + 1];
                index += 2;
                continue;
            }

            if (integrated && args[index].Equals("--restore-target", StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
            {
                if (!V5InstanceId.IsTopLevelCandidate(args[index + 1]))
                    return false;
                restoreTarget = args[index + 1];
                index += 2;
                continue;
            }

            return false;
        }

        return true;
    }

    private bool TryAcquireGuiAuthority()
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: false, V5Constants.GuiAuthorityMutexName, out bool createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return false;
            }

            _guiAuthorityMutex = mutex;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    private static bool TryRunWorker(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || !args[0].Equals("--worker", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (args.Length != 4 || !args[2].Equals("--target", StringComparison.OrdinalIgnoreCase))
        {
            exitCode = (int)WorkerExitCode.InvalidArguments;
            return true;
        }

        if (!Enum.TryParse(args[1], ignoreCase: true, out WorkerOperation operation) ||
            string.IsNullOrWhiteSpace(args[3]))
        {
            exitCode = (int)WorkerExitCode.InvalidArguments;
            return true;
        }

        MutationExecutionResult result = DeviceMutationService.Execute(operation, args[3]);
        exitCode = (int)result.ExitCode;
        return true;
    }
}

internal static class StandaloneLocalization
{
    public const string DefaultLanguageCode = "zh-CN";
    public const string EnglishLanguageCode = "en";
    private static string _languageCode = DefaultLanguageCode;

    private static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PadLab 设备设置"] = "PadLab Device Setup",
        ["设备模式与首次设置"] = "Device mode and first-time setup",
        ["按步骤完成设备确认和模式切换；首次成功后不再重复拔插。"] = "Confirm the device and switch modes step by step. After the first successful setup, unplug/replug confirmation is no longer required.",
        ["确认设备"] = "Confirm device",
        ["切换模式"] = "Switch mode",
        ["重新启动（按需）"] = "Restart (if needed)",
        ["正在确认"] = "Confirming",
        ["完成"] = "Done",
        ["正在检查设备…"] = "Checking device…",
        ["检查中"] = "Checking",
        ["正在读取 Windows 设备状态。"] = "Reading the Windows device state.",
        ["候选设备"] = "Candidate device",
        ["下一步"] = "Next",
        ["正在准备…"] = "Preparing…",
        ["稍后"] = "Later",
        ["恢复 Windows 官方模式"] = "Restore Windows official mode",
        ["重新检查"] = "Check again",
        ["高级详情"] = "Advanced details",
        ["当前设备"] = "Current device",
        ["诊断"] = "Diagnostics",
        ["GUI 启动自检"] = "GUI startup self-test",
        ["窗口已成功创建。"] = "The window was created successfully.",
        ["界面启动正常"] = "UI startup is healthy",
        ["Smoke 模式不会读取或修改设备。"] = "Smoke mode does not read or modify devices.",
        ["目标设备当前未检测到"] = "The target device is not currently detected",
        ["请重新插入目标设备后再继续。"] = "Reconnect the target device to continue.",
        ["未检测到"] = "Not detected",
        ["无法读取目标设备"] = "Unable to read the target device",
        ["上一次操作记录损坏"] = "The previous operation record is damaged",
        ["PadLab 无法读取上一次操作记录，因此不会启动恢复操作。"] = "PadLab cannot read the previous operation record, so recovery will not start.",
        ["恢复目标冲突"] = "Recovery target conflict",
        ["当前 pending 属于另一台 exact target；PadLab 不会覆盖它。"] = "The current pending operation belongs to a different exact target; PadLab will not overwrite it.",
        ["无法唯一确认拔出的设备"] = "Unable to uniquely identify the unplugged device",
        ["已找到刚刚拔掉的设备"] = "The unplugged device was identified",
        ["请重新插入刚才拔掉的同一设备。"] = "Reconnect the same device you just unplugged.",
        ["等待插回"] = "Waiting for reconnect",
        ["等待设备重新出现"] = "Waiting for the device to reappear",
        ["插回后会在列表中重新显示。"] = "It will reappear in the list after you reconnect it.",
        ["检测到后再由你确认继续。"] = "Once detected, you can confirm and continue.",
        ["无法唯一确认插回的设备"] = "Unable to uniquely identify the reconnected device",
        ["刚才拔掉的设备已重新检测到"] = "The unplugged device has been detected again",
        ["确认设备已经重新插好，然后继续。"] = "Confirm that the device is reconnected, then continue.",
        ["等待确认"] = "Waiting for confirmation",
        ["确认设备已重新插入"] = "Confirm device reconnection",
        ["点击时 PadLab 会重新读取这一个目标。"] = "PadLab will reread this exact target when you continue.",
        ["确认并继续"] = "Confirm and continue",
        ["设备检查失败"] = "Device check failed",
        ["设备确认失败"] = "Device confirmation failed",
        ["没有可确认的设备"] = "No device is available to confirm",
        ["请插入有线 D10 或 2.4G 接收器。"] = "Connect a wired D10 or the 2.4G receiver.",
        ["等待候选设备"] = "Waiting for a candidate device",
        ["插入后列表会自动更新。"] = "The list updates automatically after connection.",
        ["请拔掉你准备设置的有线 D10 或 2.4G 接收器。"] = "Unplug the wired D10 or 2.4G receiver you want to configure.",
        ["等待拔出"] = "Waiting for unplug",
        ["等待设备拔出"] = "Waiting for the device to be unplugged",
        ["列表会直接显示候选变化。"] = "The candidate list will show the change directly.",
        ["设备尚未重新插好"] = "The device has not been reconnected yet",
        ["设备已确认"] = "Device confirmed",
        ["这是你刚才插拔的设备。下一步把它切换到 PadLab 模式。"] = "This is the device you just unplugged and reconnected. Next, switch it to PadLab mode.",
        ["已确认"] = "Confirmed",
        ["当前模式：Windows 官方模式"] = "Current mode: Windows official mode",
        ["切换到 PadLab 模式"] = "Switch to PadLab mode",
        ["点击后 Windows 会请求管理员权限。"] = "Windows will request administrator permission after you click.",
        ["当前状态无法继续"] = "The current state cannot continue",
        ["设备已确认，但当前模式需要先重新检查。"] = "The device is confirmed, but its current mode must be checked again first.",
        ["已停止"] = "Stopped",
        ["查看设备当前状态。"] = "Read the current device state.",
        ["PadLab 无法确认是否拥有未完成的设备修改，因此不会猜测或自动修改。"] = "PadLab cannot confirm ownership of an unfinished device change, so it will not guess or modify anything automatically.",
        ["检测到多个已验证设备"] = "Multiple verified devices detected",
        ["请暂时只保留一台需要操作的设备。列表会自动更新。"] = "Temporarily keep only the device you want to operate. The list updates automatically.",
        ["需要选择"] = "Selection required",
        ["等待设备变化"] = "Waiting for device changes",
        ["调整连接后会自动更新。"] = "The list updates automatically after you change the connection.",
        ["这台设备已经验证过，不需要重新拔插。"] = "This device is already verified; unplug/replug confirmation is not required.",
        ["已验证"] = "Verified",
        ["PadLab 模式已就绪。"] = "PadLab mode is ready.",
        ["已就绪"] = "Ready",
        ["当前模式：PadLab 模式 · 已就绪"] = "Current mode: PadLab mode · Ready",
        ["PadLab 模式已就绪"] = "PadLab mode is ready",
        ["设备驱动和 P0U 状态正常。"] = "The device driver and P0U state are healthy.",
        ["设备状态需要处理"] = "The device state needs attention",
        ["当前模式没有正常收口。"] = "The current mode did not finish cleanly.",
        ["需要处理"] = "Needs attention",
        ["当前模式：未知/部分状态"] = "Current mode: Unknown / partial state",
        ["先读取设备当前状态。"] = "Read the current device state first.",
        ["未发现候选设备"] = "No candidate device detected",
        ["开始首次设置"] = "Start first-time setup",
        ["首次设置"] = "First-time setup",
        ["开始后只拔掉你准备设置的那一台。"] = "After starting, unplug only the device you want to configure.",
        ["集成恢复目标尚未验证。"] = "The integrated recovery target is not verified.",
        ["设备尚未安装驱动 (Code 28)"] = "Device driver not installed (Code 28)",
        ["请先恢复 Windows 官方模式，再进行 PadLab 设置。"] = "Restore Windows official mode before setting up PadLab.",
        ["当前模式：未安装驱动"] = "Current mode: Driver not installed",
        ["无法自动确认 Windows 重启"] = "Unable to automatically confirm Windows restart",
        ["请先手动重新启动 Windows，再打开本工具确认；随后将重新读取设备状态。"] = "Restart Windows manually, reopen this tool and confirm; the device state will then be checked again.",
        ["我已重新启动 Windows，继续"] = "I have restarted Windows; continue",
        ["需要重新启动 Windows"] = "Windows restart required",
        ["Windows 需要一次真实重启才能继续。"] = "Windows must perform a real restart before setup can continue.",
        ["需要重启"] = "Restart required",
        ["重启后重新打开本工具；不需要重新拔插设备。"] = "Reopen this tool after Windows restarts. You do not need to unplug/replug the device again.",
        ["无法解除重启恢复标记"] = "Unable to clear the restart-resume marker",
        ["已经观察到新的 Windows boot，但本地 pending 无法更新。"] = "A new Windows boot was observed, but the local pending record could not be updated.",
        ["无法完成当前流程"] = "Unable to complete the current flow",
        ["恢复完成"] = "Restore completed",
        ["设备已回到 Windows 官方模式。"] = "The device is back in Windows official mode.",
        ["已完成"] = "Completed",
        ["Windows 官方模式已就绪"] = "Windows official mode is ready",
        ["以后仍可直接切回 PadLab 模式。"] = "You can switch back to PadLab mode at any time.",
        ["PadLab 模式设置尚未完成"] = "PadLab mode setup is not complete",
        ["你可以继续完成 PadLab 模式，或恢复 Windows 官方模式。"] = "You can continue PadLab mode setup or restore Windows official mode.",
        ["继续完成"] = "Continue setup",
        ["继续完成 PadLab 模式。"] = "Continue and complete PadLab mode setup.",
        ["继续恢复 Windows 官方模式"] = "Continue restoring Windows official mode",
        ["上一次恢复尚未完成。"] = "The previous restore operation is not complete.",
        ["需要继续"] = "Continue required",
        ["继续恢复"] = "Continue restore",
        ["继续恢复 Windows 官方模式。"] = "Continue restoring Windows official mode.",
        ["等待目标设备重新出现"] = "Waiting for the target device to reappear",
        ["请重新插入刚才操作的有线 D10 或 2.4G 接收器。"] = "Reconnect the wired D10 or 2.4G receiver you were operating.",
        ["等待设备"] = "Waiting for device",
        ["等待目标设备"] = "Waiting for target device",
        ["重新插入后会自动继续读取当前状态。"] = "After reconnection, the current state will be read automatically.",
        ["无法安全继续上一次操作"] = "Unable to safely continue the previous operation",
        ["正在确认设备"] = "Confirming device",
        ["正在确认这台设备是否可以正常用于 PadLab。"] = "Checking whether this device can be used normally with PadLab.",
        ["确认中"] = "Confirming",
        ["live proof 已通过，但 pending record 已损坏，无法安全收口。"] = "Live proof passed, but the pending record is damaged and cannot be closed safely.",
        ["设备已验证，但无法保存结果"] = "Device verified, but the result could not be saved",
        ["请重新检查后再继续。"] = "Check again before continuing.",
        ["设备验证成功；本地记录尚未保存"] = "Device verification succeeded; the local record has not been saved",
        ["重新读取当前状态。"] = "Read the current state again.",
        ["设置完成"] = "Setup complete",
        ["有线"] = "Wired",
        ["2.4G 接收器"] = "2.4G Receiver",
        ["以后这台设备不需要重复拔插确认。"] = "This device will not require unplug/replug confirmation again.",
        ["设备验证未通过"] = "Device verification did not pass",
        ["这次设置没有完成，请恢复 Windows 官方模式。"] = "Setup did not complete. Restore Windows official mode.",
        ["需要恢复"] = "Restore required",
        ["当前模式：未确认"] = "Current mode: Unconfirmed",
        ["恢复后可以重新开始。"] = "You can start again after restoring.",
        ["设备确认未通过"] = "Device confirmation did not pass",
        ["无法确认这是受支持的 D10。"] = "Unable to confirm that this is a supported D10.",
        ["未确认"] = "Unconfirmed",
        ["当前模式：保持不变"] = "Current mode: Unchanged",
        ["设备不会被保存为已验证设备。"] = "The device will not be saved as a verified device.",
        ["设备验证失败"] = "Device verification failed",
        ["没有可操作的设备"] = "No device is available to operate",
        ["当前没有可继续操作的目标设备。"] = "There is currently no target device available to continue.",
        ["重新插入后列表会自动更新。"] = "The list updates automatically after reconnection.",
        ["无法开始设备操作"] = "Unable to start the device operation",
        ["正在切换到 PadLab 模式"] = "Switching to PadLab mode",
        ["正在恢复 Windows 官方模式"] = "Restoring Windows official mode",
        ["Windows 可能请求管理员权限。"] = "Windows may request administrator permission.",
        ["处理中"] = "Processing",
        ["设备操作没有开始"] = "The device operation did not start",
        ["请重新检查设备当前状态。"] = "Check the current device state again.",
        ["设备没有被修改。"] = "The device was not modified.",
        ["请重新检查当前设备状态。"] = "Check the current device state again.",
        ["需要检查"] = "Check required",
        ["重新读取设备状态。"] = "Read the device state again.",
        ["设备没有被修改"] = "The device was not modified",
        ["这次操作没有开始。"] = "This operation did not start.",
        ["未修改"] = "Not modified",
        ["设备操作需要重启后继续。"] = "The device operation requires a restart before continuing.",
        ["Windows 需要重启才能完成这一步。"] = "Windows must restart to complete this step.",
        ["设备操作尚未完全结束，Windows 要求先重启。"] = "The device operation is not fully complete; Windows requires a restart first.",
        ["设备操作尚未完成"] = "The device operation is not complete",
        ["重新读取设备当前状态。"] = "Read the current device state again.",
        ["已取消管理员操作"] = "Administrator operation canceled",
        ["已取消"] = "Canceled",
        ["需要时可以再次发起操作。"] = "You can start the operation again when needed.",
        ["管理员操作已取消"] = "Administrator operation was canceled",
        ["管理员操作未启动"] = "Administrator operation did not start",
        ["需要时可以再次尝试。"] = "You can try again when needed.",
        ["无法唯一确认目标设备，请重新开始。"] = "Unable to uniquely confirm the target device. Start again.",
        ["重新开始"] = "Start again",
        ["一次只拔插一台目标设备。"] = "Unplug/replug only one target device at a time.",
        ["重新开始首次设置"] = "Restart first-time setup",
        ["当前状态无法继续，请重新检查。"] = "The current state cannot continue. Check again.",
        ["重新启动 Windows"] = "Restart Windows",
        ["重启后重新打开本工具，流程会继续。"] = "Reopen this tool after Windows restarts; the flow will continue.",
        ["立即重新启动 Windows"] = "Restart Windows now",
        ["无法启动 Windows 重启"] = "Unable to start Windows restart",
        ["请手动重新启动 Windows。"] = "Restart Windows manually.",
        ["已重新检测"] = "Detected again",
        ["已检测"] = "Detected",
        ["刚刚未检测到"] = "Just disconnected",
        ["当前未检测到候选"] = "No candidates currently detected",
        ["当前没有检测到候选设备。"] = "No candidate devices are currently detected.",
    };

    public static bool IsSupported(string? languageCode) =>
        string.Equals(languageCode, DefaultLanguageCode, StringComparison.Ordinal) ||
        string.Equals(languageCode, EnglishLanguageCode, StringComparison.Ordinal);

    public static void Configure(string? languageCode)
    {
        _languageCode = string.Equals(languageCode, EnglishLanguageCode, StringComparison.Ordinal)
            ? EnglishLanguageCode
            : DefaultLanguageCode;
    }

    public static bool IsEnglish => _languageCode == EnglishLanguageCode;

    public static string T(string text) =>
        IsEnglish && English.TryGetValue(text, out string? translated) ? translated : text;

    public static string TF(string zhFormat, string enFormat, params object[] args) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, IsEnglish ? enFormat : zhFormat, args);
}
