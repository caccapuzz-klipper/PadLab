// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.IO;

namespace D10MotionControl.Infrastructure;

public sealed class ServiceProcessLauncher
{
    private const int MachineOwnerUnavailableExitCode = 17;

    public bool TryStartAdjacentService(out string? error)
    {
        error = null;
        try
        {
            string servicePath = Path.Combine(AppContext.BaseDirectory, "D10MotionService.exe");
            if (!File.Exists(servicePath))
            {
                error = $"未找到后台程序：{servicePath}";
                return false;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = servicePath,
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (D10Motion.Protocol.Ipc.D10DeviceScope.InstanceId is { } deviceId)
            {
                // UseShellExecute requires a single argument string; instance ids contain no quotes.
                startInfo.Arguments = $"{D10Motion.Protocol.Ipc.D10DeviceScope.DeviceArgument} \"{deviceId}\"";
            }

            Process? process = Process.Start(startInfo);
            if (process is null)
            {
                error = "Windows 未返回 D10MotionService 进程句柄。";
                return false;
            }

            using (process)
            {
                if (process.WaitForExit(350))
                {
                    error = process.ExitCode == MachineOwnerUnavailableExitCode
                        ? "D10 P0U 机器级硬件 owner 已被占用；可能是同一用户的后台仍在启动，也可能是另一个 Windows 用户/会话持有。当前不允许第二个 CurrentUserOnly 后台启动。"
                        : $"D10MotionService 启动后立即退出，ExitCode={process.ExitCode}。";
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
