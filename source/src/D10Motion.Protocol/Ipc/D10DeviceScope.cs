// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Security.Cryptography;
using System.Text;

namespace D10Motion.Protocol.Ipc;

/// <summary>
/// Multi-controller support: every controller gets its own Service and GUI process, started
/// with <c>--device &lt;InstanceId&gt;</c>. The scope isolates everything that belongs to one
/// controller: the IPC pipe, the single-instance mutexes and the per-device data folder
/// (profiles, mappings, calibrations, logs). Without <c>--device</c> nothing is scoped and the
/// original single-controller names and folders are used.
/// </summary>
public static class D10DeviceScope
{
    public const string DeviceArgument = "--device";

    private static string? _instanceId;

    /// <summary>The device instance id this process is bound to, or null when unscoped.</summary>
    public static string? InstanceId => _instanceId;

    public static bool IsScoped => _instanceId is not null;

    /// <summary>Short stable key derived from the instance id (empty when unscoped).</summary>
    public static string Key => _instanceId is null ? string.Empty : KeyFor(_instanceId);

    /// <summary>Reads <c>--device &lt;id&gt;</c> from the command line. Call once at process start.</summary>
    public static void Initialize(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        for (int index = 0; index < args.Count - 1; index++)
        {
            if (args[index].Equals(DeviceArgument, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(args[index + 1]))
            {
                _instanceId = args[index + 1].Trim();
                return;
            }
        }
    }

    public static string KeyFor(string instanceId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(instanceId.Trim().ToUpperInvariant()));
        return Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
    }

    /// <summary>Appends the device key to a pipe or mutex name when this process is scoped.</summary>
    public static string Scope(string name) => IsScoped ? name + ".dev-" + Key : name;

    /// <summary>Same as <see cref="Scope"/> for an explicit device (used by the device picker).</summary>
    public static string ScopeFor(string name, string instanceId) => name + ".dev-" + KeyFor(instanceId);

    public static string GlobalDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PadLab");

    /// <summary>
    /// Root for per-controller data. Unscoped: %LOCALAPPDATA%\PadLab (original layout).
    /// Scoped: %LOCALAPPDATA%\PadLab\devices\&lt;key&gt;, seeded once from the original layout
    /// so the first controller keeps the settings it had before multi-controller support.
    /// </summary>
    public static string DataRoot
    {
        get
        {
            if (!IsScoped)
            {
                return GlobalDataRoot;
            }

            string root = Path.Combine(GlobalDataRoot, "devices", Key);
            EnsureSeeded(root);
            return root;
        }
    }

    private static readonly object SeedGate = new();
    private static bool _seeded;

    // Files and folders that belong to a controller; global UI preferences and Device Setup
    // state stay in the shared root.
    private static readonly string[] SeedFiles =
    {
        "ProfileWorkspace.Engineering.v2.json",
        "ProfileWorkspace.Engineering.v2.json.previous-good"
    };

    private static readonly string[] SeedDirectories =
    {
        "service-cache",
        "calibration",
        "hardware-calibration"
    };

    private static void EnsureSeeded(string root)
    {
        lock (SeedGate)
        {
            if (_seeded)
            {
                return;
            }

            _seeded = true;
            try
            {
                if (Directory.Exists(root))
                {
                    return;
                }

                string staging = root + ".seed-" + Environment.ProcessId;
                Directory.CreateDirectory(staging);
                foreach (string file in SeedFiles)
                {
                    string source = Path.Combine(GlobalDataRoot, file);
                    if (File.Exists(source))
                    {
                        File.Copy(source, Path.Combine(staging, file), overwrite: true);
                    }
                }

                foreach (string directory in SeedDirectories)
                {
                    string source = Path.Combine(GlobalDataRoot, directory);
                    if (Directory.Exists(source))
                    {
                        CopyDirectory(source, Path.Combine(staging, directory));
                    }
                }

                File.WriteAllText(Path.Combine(staging, "device.txt"), _instanceId);
                try
                {
                    Directory.Move(staging, root);
                }
                catch (IOException) when (Directory.Exists(root))
                {
                    // The Service and GUI of the same controller raced; the other copy won.
                    Directory.Delete(staging, recursive: true);
                }
            }
            catch
            {
                // Seeding is a convenience; the repositories create empty defaults if it fails.
                Directory.CreateDirectory(root);
            }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
