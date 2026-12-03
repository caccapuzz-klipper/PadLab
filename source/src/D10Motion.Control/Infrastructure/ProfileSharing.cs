// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using D10Motion.Protocol.Contracts;

namespace D10MotionControl.Infrastructure;

// External V1 files are independent of Workspace and the Service's last-applied caches.
public static class ProfileSharing
{
    public const int FormatVersion = 1;
    public const long MaximumBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public sealed record ProfilePayload(string Name, string IconColorKey, MotionProfile Motion, InputMappingProfile Mapping);

    public static string ExportProfile(string name, string color, MotionProfile motion, InputMappingProfile mapping)
    {
        ValidateProfile(motion, mapping);
        var portable = JsonSerializer.SerializeToNode(motion, Options)!.AsObject();
        foreach (string key in new[] { "Id", "QuickSlot", "AssociatedProcesses", "MotionInputEnabled", "CreatedAt", "ModifiedAt",
            "AccelOffsetX", "AccelOffsetY", "AccelOffsetZ", "AccelScaleX", "AccelScaleY", "AccelScaleZ" })
            portable.Remove(key);
        return CheckSize(new JsonObject
        {
            ["Format"] = "PadLab.Profile", ["FormatVersion"] = FormatVersion,
            ["Name"] = name, ["IconColorKey"] = color, ["MotionProfile"] = portable,
            ["InputMappingProfile"] = JsonSerializer.SerializeToNode(mapping, Options)
        }.ToJsonString(Options));
    }

    public static ProfilePayload ImportProfile(string json, MotionProfile localBaseline)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = ReadHeader(doc, "PadLab.Profile");
        string name = root.GetProperty("Name").GetString()?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 128) throw new InvalidDataException("Invalid profile name.");
        string color = root.GetProperty("IconColorKey").GetString() ?? string.Empty;
        JsonElement motionNode = root.GetProperty("MotionProfile"), mappingNode = root.GetProperty("InputMappingProfile");
        if (motionNode.GetProperty("SchemaVersion").GetInt32() != MotionProfile.CreateDefault().SchemaVersion ||
            mappingNode.GetProperty("SchemaVersion").GetInt32() is not (21 or InputMappingProfile.CurrentSchemaVersion))
            throw new InvalidDataException("Unsupported profile schema.");
        MotionProfile motion = motionNode.Deserialize<MotionProfile>(Options) ?? throw new InvalidDataException("Missing motion profile.");
        InputMappingProfile mapping = mappingNode.Deserialize<InputMappingProfile>(Options) ?? throw new InvalidDataException("Missing input mapping.");
        mapping.UpgradeToCurrentSchema();
        motion.Id = Guid.NewGuid();
        motion.Name = name;
        motion.QuickSlot = null;
        motion.AssociatedProcesses = new();
        motion.MotionInputEnabled = false;
        motion.CreatedAt = motion.ModifiedAt = DateTimeOffset.Now;
        motion.AccelOffsetX = localBaseline.AccelOffsetX;
        motion.AccelOffsetY = localBaseline.AccelOffsetY;
        motion.AccelOffsetZ = localBaseline.AccelOffsetZ;
        motion.AccelScaleX = localBaseline.AccelScaleX;
        motion.AccelScaleY = localBaseline.AccelScaleY;
        motion.AccelScaleZ = localBaseline.AccelScaleZ;
        ValidateProfile(motion, mapping);
        return new ProfilePayload(name, color, motion, mapping);
    }

    private static void ValidateProfile(MotionProfile motion, InputMappingProfile mapping)
    {
        motion.Validate();
        mapping.Validate();
        if (motion.AngleBindings.WithoutMissingMacros(mapping) != motion.AngleBindings)
            throw new InvalidDataException("Missing motion macro reference.");
    }

    public static string ExportMacro(MacroDefinition macro)
    {
        ValidateMacro(macro);
        return CheckSize(JsonSerializer.Serialize(new
        {
            Format = "PadLab.Macro", FormatVersion, InputMappingSchemaVersion = InputMappingProfile.CurrentSchemaVersion,
            Macro = macro
        }, Options));
    }

    public static MacroDefinition ImportMacro(string json, IEnumerable<string> existingNames)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = ReadHeader(doc, "PadLab.Macro");
        if (root.GetProperty("InputMappingSchemaVersion").GetInt32() is not (21 or InputMappingProfile.CurrentSchemaVersion))
            throw new InvalidDataException("Unsupported macro schema.");
        JsonElement macroNode = root.GetProperty("Macro");
        _ = macroNode.GetProperty("Name");
        _ = macroNode.GetProperty("PlaybackMode");
        _ = macroNode.GetProperty("Steps");
        MacroDefinition macro = macroNode.Deserialize<MacroDefinition>(Options)
            ?? throw new InvalidDataException("Missing macro.");
        ValidateMacro(macro);
        macro.Id = Guid.NewGuid();
        macro.Name = UniqueName(macro.Name.Trim(), existingNames, 64);
        return macro;
    }

    private static void ValidateMacro(MacroDefinition macro)
    {
        InputMappingProfile mapping = InputMappingProfile.CreateDefault();
        mapping.Macros.Add(macro);
        mapping.Validate();
    }

    private static JsonElement ReadHeader(JsonDocument doc, string format)
    {
        JsonElement root = doc.RootElement;
        if (root.GetProperty("Format").GetString() != format || root.GetProperty("FormatVersion").GetInt32() != FormatVersion)
            throw new InvalidDataException("Unsupported sharing file type or version.");
        return root;
    }

    public static string UniqueName(string name, IEnumerable<string> existingNames, int maximumLength)
    {
        var existing = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        string candidate = TruncateName(name, maximumLength);
        for (int i = 2; existing.Contains(candidate); i++)
        {
            string suffix = $" ({i})";
            candidate = TruncateName(name, maximumLength - suffix.Length) + suffix;
        }
        return candidate;
    }

    private static string TruncateName(string name, int maximumLength)
    {
        int length = Math.Min(name.Length, maximumLength);
        if (length > 0 && length < name.Length && char.IsSurrogatePair(name, length - 1))
            length--;
        return name[..length];
    }

    public static string CheckSize(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaximumBytes)
            throw new InvalidDataException("JSON exceeds the 16 MiB workspace limit.");
        return json;
    }
}
