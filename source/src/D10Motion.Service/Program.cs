// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using D10Motion.Core.Infrastructure;
using D10Motion.Core.Profiles;
using D10Motion.Core.Runtime;

namespace D10Motion.Service;

internal static class Program
{
    internal const int MachineOwnerUnavailableExitCode = 17;
    internal const int ProductStartupBlockedExitCode = 18;
    private const string ServiceStartupMutexName = @"Global\D10MotionControl.ProductStartup.Service.v1";
    private const string ServiceSingletonMutexName = @"Global\D10MotionService.P0U6A.Singleton";

    private static async Task<int> Main(string[] args)
    {
        // Multi-controller: "--device <InstanceId>" binds this Service to one controller and
        // scopes its pipe, mutexes and data folder, so several Services can run side by side.
        D10Motion.Protocol.Ipc.D10DeviceScope.Initialize(args);
        using var singleInstance = new Mutex(true, D10Motion.Protocol.Ipc.D10DeviceScope.Scope(ServiceSingletonMutexName), out var createdNew);
        if (!createdNew)
        {
            return MachineOwnerUnavailableExitCode;
        }

        using var startupBarrier = new Mutex(false, D10Motion.Protocol.Ipc.D10DeviceScope.Scope(ServiceStartupMutexName));
        bool ownsStartupBarrier;
        try { ownsStartupBarrier = startupBarrier.WaitOne(0); }
        catch (AbandonedMutexException) { ownsStartupBarrier = true; }
        if (!ownsStartupBarrier)
        {
            return ProductStartupBlockedExitCode;
        }

        using var lifetime = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelKeyHandler = (_, e) =>
        {
            e.Cancel = true;
            lifetime.Cancel();
        };
        EventHandler processExitHandler = (_, _) =>
        {
            try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
        };
        Console.CancelKeyPress += cancelKeyHandler;
        AppDomain.CurrentDomain.ProcessExit += processExitHandler;

        try
        {
            var log = new LogService();
            var logs = new RecentLogBuffer();
            log.LineWritten += logs.Add;
            var profiles = new ProfileRepository(log);
            var inputMappings = new InputMappingRepository(log);
            var runtime = new P0UWiredRuntime(log);

            using PowerSuspendMonitor? powerMonitor = PowerSuspendMonitor.TryCreate(
                () =>
                {
                    log.Warning("Windows suspend received; stopping Service so all runtime workers and WinUSB handles are released.");
                    lifetime.Cancel();
                },
                message => log.Warning(message));

            await using var application = new D10ServiceApplication(
                log,
                profiles,
                inputMappings,
                runtime,
                "PadLab v0.4.2 · Unified User-Mode Core",
                logs,
                lifetime.Cancel);
            application.Initialize();

            var host = new NamedPipeServiceHost(application);
            startupBarrier.ReleaseMutex();
            ownsStartupBarrier = false;
            await host.RunAsync(lifetime.Token).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            TryWriteStartupFailure(ex);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelKeyHandler;
            AppDomain.CurrentDomain.ProcessExit -= processExitHandler;
            if (ownsStartupBarrier)
            {
                try { startupBarrier.ReleaseMutex(); } catch (ApplicationException) { }
            }
        }
    }

    private static void TryWriteStartupFailure(Exception ex)
    {
        try { Console.Error.WriteLine("D10MotionService startup failed: " + ex); } catch { }
        try
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PadLab",
                "startup-failures");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(
                directory,
                $"service_startup_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss_fff}_{Environment.ProcessId}.txt");
            File.WriteAllText(path, ex.ToString());
        }
        catch
        {
            // Startup failure reporting must never mask the original startup exception.
        }
    }
}
