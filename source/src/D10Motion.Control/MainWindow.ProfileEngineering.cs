// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using D10MotionControl.Dialogs;
using D10MotionControl.Infrastructure;
using D10MotionControl.Localization;
using D10MotionControl.ViewModels;
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using Image = System.Windows.Controls.Image;
using ScrollChangedEventArgs = System.Windows.Controls.ScrollChangedEventArgs;
using StackPanel = System.Windows.Controls.StackPanel;
using TextBlock = System.Windows.Controls.TextBlock;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using DataObject = System.Windows.DataObject;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using IDataObject = System.Windows.IDataObject;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Key = System.Windows.Input.Key;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using Cursors = System.Windows.Input.Cursors;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfBrush = System.Windows.Media.Brush;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfPath = System.Windows.Shapes.Path;
using WpfShape = System.Windows.Shapes.Shape;
using WpfTextBox = System.Windows.Controls.TextBox;
using IoPath = System.IO.Path;
using D10Motion.Protocol.Contracts;

using PadLab.Presentation;

namespace D10MotionControl;

public partial class MainWindow
{
    private static readonly Guid DesktopProfileId = Guid.Parse("d10d10d1-0000-4000-8000-000000000001");
    private const string ProfileWorkspaceStateFileName = "ProfileWorkspace.Engineering.v2.json";
    private const string ProfileWorkspaceLegacyStateFileName = "ProfileWorkspace.Engineering.v1.json";
    private const long ProfileWorkspaceMaximumBytes = ProfileSharing.MaximumBytes;
    private const int ProfileWorkspaceMaximumProfiles = 256;
    private const int ProfileWorkspaceMaximumApplications = 512;
    private const int ProfileWorkspaceMaximumProfileNameLength = 128;
    private const int ProfileWorkspaceMaximumApplicationNameLength = 256;
    private const int ProfileWorkspaceMaximumExecutablePathLength = 2048;
    private const int ProfileWorkspaceMaximumAssociatedProcesses = 256;
    private const int ProfileWorkspaceMaximumAssociatedProcessLength = 2048;
    private const string ProfileDragDataFormat = "D10Motion.ProfileWorkspace.EngineeringDrag";
    private const string ProfileReorderDataFormat = "D10Motion.ProfileWorkspace.EngineeringReorder";
    private const int ProfileWorkspaceSchemaVersion = 3;
    private const int EngineeringMotionProfileSchemaVersion = 9;
    private static readonly JsonSerializerOptions CurrentProfileWorkspaceJsonOptions = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private static readonly JsonSerializerOptions LegacyProfileWorkspaceJsonOptions = new()
    {
        WriteIndented = true
    };
    private static readonly TimeSpan ProfileDragHoldDelay = TimeSpan.FromMilliseconds(230);
    private const string DesktopProfileIconKey = "desktop";
    private const string DefaultProfileIconKey = "auto-initial";
    private const string DefaultProfileColorKey = "blue";
    private static readonly string[] EngineeringMotionPropertyNames =
    {
        nameof(ViewModels.MainViewModel.ProfileName),
        nameof(ViewModels.MainViewModel.MotionMode),
        nameof(ViewModels.MainViewModel.AngleSettings),
        nameof(ViewModels.MainViewModel.MouseMotionMode),
        nameof(ViewModels.MainViewModel.GyroStickSpace),
        nameof(ViewModels.MainViewModel.GyroStickFullScaleX),
        nameof(ViewModels.MainViewModel.GyroStickFullScaleY),
        nameof(ViewModels.MainViewModel.GyroStickInvertX),
        nameof(ViewModels.MainViewModel.GyroStickInvertY),
        nameof(ViewModels.MainViewModel.GyroStickActivationMode),
        nameof(ViewModels.MainViewModel.GyroStickActivationInput),
        nameof(ViewModels.MainViewModel.GyroStickTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.GyroStickHorizontalEnabled),
        nameof(ViewModels.MainViewModel.GyroStickVerticalEnabled),
        nameof(ViewModels.MainViewModel.GyroStickLowSpeedCutoff),
        nameof(ViewModels.MainViewModel.GyroStickAccelerationEnabled),
        nameof(ViewModels.MainViewModel.GyroStickAccelerationStartDps),
        nameof(ViewModels.MainViewModel.GyroStickAccelerationEndDps),
        nameof(ViewModels.MainViewModel.GyroStickAccelerationMultiplier),
        nameof(ViewModels.MainViewModel.GyroStickTemporaryMultiplierEnabled),
        nameof(ViewModels.MainViewModel.GyroStickTemporaryMultiplierInput),
        nameof(ViewModels.MainViewModel.GyroStickTemporaryMultiplier),
        nameof(ViewModels.MainViewModel.GyroStickTemporaryTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.GyroStickRightStick),
        nameof(ViewModels.MainViewModel.GyroStickKeepMappedStick),
        nameof(ViewModels.MainViewModel.GyroStickZeroDps),
        nameof(ViewModels.MainViewModel.GyroStickInnerPercent),
        nameof(ViewModels.MainViewModel.GyroStickOuterPercent),
        nameof(ViewModels.MainViewModel.GyroStickPower),
        nameof(ViewModels.MainViewModel.TiltKeepMappedStick),
        nameof(ViewModels.MainViewModel.MouseStickMask),
        nameof(ViewModels.MainViewModel.MouseActivationMode),
        nameof(ViewModels.MainViewModel.TiltActivationMode),
        nameof(ViewModels.MainViewModel.TiltActivationInput),
        nameof(ViewModels.MainViewModel.TiltTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.TiltSecondaryActivationInput),
        nameof(ViewModels.MainViewModel.TiltSecondaryTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.MouseSecondaryActivationInput),
        nameof(ViewModels.MainViewModel.MouseSecondaryTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.GyroStickSecondaryActivationInput),
        nameof(ViewModels.MainViewModel.GyroStickSecondaryTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.MouseActivationInput),
        nameof(ViewModels.MainViewModel.MouseTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.MouseHorizontalEnabled),
        nameof(ViewModels.MainViewModel.MouseVerticalEnabled),
        nameof(ViewModels.MainViewModel.MouseLowSpeedCutoff),
        nameof(ViewModels.MainViewModel.MouseAccelerationEnabled),
        nameof(ViewModels.MainViewModel.MouseAccelerationStartDps),
        nameof(ViewModels.MainViewModel.MouseAccelerationEndDps),
        nameof(ViewModels.MainViewModel.MouseAccelerationMultiplier),
        nameof(ViewModels.MainViewModel.MouseTemporaryMultiplierEnabled),
        nameof(ViewModels.MainViewModel.MouseTemporaryMultiplierInput),
        nameof(ViewModels.MainViewModel.MouseTemporaryMultiplier),
        nameof(ViewModels.MainViewModel.MouseTemporaryTriggerThresholdPercent),
        nameof(ViewModels.MainViewModel.MouseMotionSpace),
        nameof(ViewModels.MainViewModel.MouseMotionSensitivityX),
        nameof(ViewModels.MainViewModel.MouseMotionSensitivityY),
        nameof(ViewModels.MainViewModel.MouseMotionInvertX),
        nameof(ViewModels.MainViewModel.MouseMotionInvertY),
        nameof(ViewModels.MainViewModel.TiltRightStick),
        nameof(ViewModels.MainViewModel.TiltHorizontalEnabled),
        nameof(ViewModels.MainViewModel.TiltVerticalEnabled),
        nameof(ViewModels.MainViewModel.TiltHorizontalInverted),
        nameof(ViewModels.MainViewModel.TiltVerticalInverted),
        nameof(ViewModels.MainViewModel.VerticalFullScaleDegrees),
        nameof(ViewModels.MainViewModel.VerticalDeadzoneDegrees),
        nameof(ViewModels.MainViewModel.VerticalMidRangeBoostEnabled),
        nameof(ViewModels.MainViewModel.VerticalMidRangeBoostStartDegrees),
        nameof(ViewModels.MainViewModel.VerticalMidRangeBoostStrength),
        nameof(ViewModels.MainViewModel.FullScaleDegrees),
        nameof(ViewModels.MainViewModel.DeadzoneDegrees),
        nameof(ViewModels.MainViewModel.FilterTauSeconds),
        nameof(ViewModels.MainViewModel.GyroCountsPerDps),
        nameof(ViewModels.MainViewModel.VelocityLeadEnabled),
        nameof(ViewModels.MainViewModel.VelocityLeadTimeSeconds),
        nameof(ViewModels.MainViewModel.VelocityLeadMaximumDegrees),
        nameof(ViewModels.MainViewModel.MidRangeBoostEnabled),
        nameof(ViewModels.MainViewModel.MidRangeBoostStartDegrees),
        nameof(ViewModels.MainViewModel.MidRangeBoostStrength)
    };
    private static readonly int[] PinyinInitialCodeBoundaries =
    {
        -20319, -20284, -19776, -19219, -18711, -18527, -18240, -17923,
        -17418, -16475, -16213, -15641, -15166, -14923, -14915, -14631,
        -14150, -14091, -13319, -12839, -12557, -11848, -11056
    };
    private const string PinyinInitialLetters = "ABCDEFGHJKLMNOPQRSTWXYZ";
    private static readonly ProfileColorDefinition[] ProfileColorLibrary =
    {
        new("blue", "#3D73E0"),
        new("indigo", "#5262D6"),
        new("violet", "#7656C9"),
        new("purple", "#8B4FC0"),
        new("magenta", "#B34F9F"),
        new("rose", "#C65378"),
        new("red", "#C95252"),
        new("orange", "#D47A2B"),
        new("amber", "#B8891F"),
        new("olive", "#788A3A"),
        new("green", "#2E8B57"),
        new("teal", "#2D8F88"),
        new("cyan", "#2C7FA3"),
        new("navy", "#365B8C"),
        new("graphite", "#667085"),
        new("brown", "#8F5B3A")
    };

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern int WideCharToMultiByte(
        uint codePage,
        uint flags,
        string wideCharString,
        int wideCharCount,
        byte[] multiByteString,
        int multiByteCount,
        IntPtr defaultChar,
        IntPtr usedDefaultChar);


    private readonly List<EngineeringProfileEntry> _engineeringProfiles = new();
    private readonly List<EngineeringApplicationEntry> _engineeringApplications = new();
    private readonly Dictionary<Guid, Border> _engineeringProfileNodeElements = new();
    private readonly Dictionary<Guid, Border> _engineeringApplicationNodeElements = new();
    private readonly DispatcherTimer _profileWorkspaceBannerTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly DispatcherTimer _profileDraftAutoSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(320) };
    private readonly DispatcherTimer _engineeringProfileReconcileRetryTimer = new() { Interval = EngineeringProfileReconcileRetryDelay };
    private readonly SemaphoreSlim _engineeringProfileSwitchGate = new(1, 1);
    private readonly SemaphoreSlim _engineeringWorkspacePersistenceGate = new(1, 1);
    private readonly SemaphoreSlim _engineeringWorkspaceCacheSyncGate = new(1, 1);
    private CancellationTokenSource? _engineeringServiceCacheSyncCancellation;
    private long _engineeringWorkspaceSaveGeneration;
    private bool _engineeringDeferredInputMappingCommitInProgress;
    private bool _engineeringDeferredWorkspaceWritePending;

    private bool _profileEngineeringInitialized;
    private bool _profileEngineeringHandlersAttached;
    private bool _suspendEngineeringProfileDraftSync;
    private bool _profileDraftSavePending;
    private int _workspaceWritesInProgress;
    private bool _motionSettingsFeedbackPending;
    private bool _tiltSliderDragging;
    private bool _refreshingTiltSliders;
    private readonly DispatcherTimer _motionSettingsBannerTimer = new();
    private bool _profileWorkspaceRequiresPayloadMigration;
    private bool _profileWorkspaceNeedsCanonicalMigration;
    private string? _profileWorkspaceWriteBlockReason;
    private LocalizedMessage? _profileWorkspaceWriteBlockPresentation;
    private LocalizedMessage? _motionInputValidationMessage;
    private bool _profileWorkspaceCanonicalTrusted;
    private bool _engineeringProfileSwitchInProgress;
    private bool _engineeringProfileReconcilePending = true;
    private bool _engineeringProfileDeviceReady;
    private bool _engineeringProfileReconcileAttemptInProgress;
    private DateTimeOffset _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;
    private static readonly TimeSpan EngineeringProfileReconcileRetryDelay = TimeSpan.FromSeconds(5);

    // Batch 7 AutoSwitch owns only foreground observation/policy. Runtime mutation remains
    // exclusively inside ActivateEngineeringProfileAsync / the FIX07 transaction.
    private static readonly TimeSpan EngineeringAutoSwitchPollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan EngineeringAutoSwitchStableDelay = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan EngineeringAutoSwitchRetryDelay = TimeSpan.FromSeconds(5);
    private readonly ForegroundProcessObserver _engineeringForegroundProcessObserver = new();
    private readonly DispatcherTimer _engineeringAutoSwitchTimer = new() { Interval = EngineeringAutoSwitchPollInterval };
    private bool _engineeringAutoSwitchStarted;
    private bool _engineeringAutoSwitchEvaluationInProgress;
    private TaskCompletionSource<bool>? _engineeringAutoSwitchActivationCompletion;
    private string? _engineeringAutoSwitchCandidateExecutablePath;
    private DateTimeOffset _engineeringAutoSwitchCandidateSince = DateTimeOffset.MinValue;
    private string? _engineeringAutoSwitchStableExecutablePath;
    private string? _engineeringAutoSwitchLastExternalExecutablePath;
    private long _engineeringAutoSwitchForegroundGeneration;
    private string? _engineeringAutoSwitchManualOverrideExecutablePath;
    private long _engineeringAutoSwitchManualOverrideGeneration = -1;
    private Guid? _engineeringAutoSwitchRetryProfileId;
    private long _engineeringAutoSwitchRetryGeneration = -1;
    private DateTimeOffset _engineeringAutoSwitchNextRetryAt = DateTimeOffset.MinValue;

    private long _engineeringProfileSwitchGeneration;
    private long _engineeringProfileCommittedGeneration;
    private Guid _engineeringActiveProfileId = DesktopProfileId;
    private EngineeringShortcutState _engineeringShortcuts = new();
    private ProfileWorkspaceNodeRef? _profilePointerNode;
    private Point _profilePointerDownPoint;
    private DateTimeOffset _profilePointerDownAt;
    private bool _profileDragStarted;
    private ProfileWorkspaceNodeRef? _profileRelationNode;
    private ProfileWorkspaceNodeRef? _profileReorderPointerNode;
    private Point _profileReorderDownPoint;
    private bool _profileReorderDragStarted;
    private bool _profileEditorIsRename;
    private Guid? _profileEditorTargetId;
    private Guid? _profileSettingsTargetId;
    private bool _profileSettingsUpdating;
    private string? _profileShortcutPickerMode;
    private WpfPath? _profilePreviewPath;
    private Border? _profileReorderPreviewBorder;

    private sealed class EngineeringProfileEntry
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string IconKey { get; set; } = DefaultProfileIconKey;
        public string IconColorKey { get; set; } = DefaultProfileColorKey;
        public bool IsDesktop { get; set; }
        public bool ShortcutEnabled { get; set; }
        public bool IsDisabled { get; set; }
        public MotionProfile MotionProfile { get; set; } = MotionProfile.CreateDefault();
        public InputMappingProfile InputMappingProfile { get; set; } = InputMappingProfile.CreateDefault();
    }

    private sealed class EngineeringApplicationEntry
    {
        public Guid Id { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public Guid? ProfileId { get; set; }
        public bool AutoSwitchEnabled { get; set; } = false;
    }

    private sealed class EngineeringShortcutState
    {
        public string? RecenterDirection { get; set; }
        // Legacy field is retained only so old workspace JSON can be read; M+短按↑ is now fixed to motion toggle.
        public Guid? ShortUp { get; set; }
        public Guid? ShortRight { get; set; }
        public Guid? ShortDown { get; set; }
        public Guid? ShortLeft { get; set; }
        public Guid? LongRight { get; set; }
        public Guid? LongDown { get; set; }
        public Guid? LongLeft { get; set; }
    }

    private sealed class ProfileWorkspaceStateDto
    {
        public int SchemaVersion { get; set; } = ProfileWorkspaceSchemaVersion;
        public Guid ActiveProfileId { get; set; } = DesktopProfileId;
        public List<EngineeringProfileEntry> Profiles { get; set; } = new();
        public List<EngineeringApplicationEntry> Applications { get; set; } = new();
        public EngineeringShortcutState Shortcuts { get; set; } = new();
    }

    private sealed class WorkspaceResourceBudgetException : PersistedDataException
    {
        public WorkspaceResourceBudgetException(string message, LocalizedMessage presentation) : base(message)
        {
            Presentation = presentation;
        }

        public LocalizedMessage Presentation { get; }
    }

    private sealed class UnsupportedFutureWorkspaceSchemaException : Exception
    {
        public UnsupportedFutureWorkspaceSchemaException(string message, LocalizedMessage presentation) : base(message)
        {
            Presentation = presentation;
        }

        public LocalizedMessage Presentation { get; }
    }

    private sealed record ProfileColorDefinition(string Key, string Hex);
    private sealed record ProfileWorkspaceNodeRef(bool IsProfile, Guid Id);
    private sealed record ProfileReorderHandleRef(ProfileWorkspaceNodeRef Node);

    private enum EngineeringProfileActivationMode
    {
        UserSwitch,
        AutoSwitch,
        Reconcile
    }

    private enum EngineeringAutoSwitchActivationResult
    {
        Succeeded,
        Deferred,
        Failed
    }

    private readonly record struct EngineeringAutoSwitchManualIntent(
        string? ExecutablePath,
        long ForegroundGeneration,
        bool ExecutableWasStableAtCapture);

    private void ProfileWorkspace_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
    }

    private bool EnsureProfileEngineeringInitialized()
    {
        if (_profileEngineeringInitialized)
        {
            return true;
        }

        if (!_profileEngineeringHandlersAttached)
        {
            _profileWorkspaceBannerTimer.Tick += (_, _) =>
            {
                _profileWorkspaceBannerTimer.Stop();
                if (ProfileWorkspaceBanner is not null)
                {
                    ProfileWorkspaceBanner.Visibility = Visibility.Collapsed;
                }
            };
            _profileDraftAutoSaveTimer.Tick += async (_, _) => await FlushEngineeringProfileDraftAutoSaveAsync();
            _motionSettingsBannerTimer.Tick += (_, _) => HideMotionSettingsBanner();
            _engineeringProfileReconcileRetryTimer.Tick += (_, _) =>
            {
                _engineeringProfileReconcileRetryTimer.Stop();
                // The timer itself has already enforced the retry delay. Clear the wall-clock
                // guard before invoking the observer so clock/tick granularity cannot lose the
                // only scheduled retry by landing a few milliseconds before the stored deadline.
                _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;
                HandleInputMappingDevicePresenceChanged();
            };
            _profileEngineeringHandlersAttached = true;
        }

        try
        {
            LoadEngineeringProfileState();
            NormalizeEngineeringProfileState();
            if (_profileWorkspaceNeedsCanonicalMigration &&
                !_profileWorkspaceRequiresPayloadMigration &&
                string.IsNullOrWhiteSpace(_profileWorkspaceWriteBlockReason))
            {
                if (SaveEngineeringProfileState(migrationCommit: true))
                {
                    _profileWorkspaceNeedsCanonicalMigration = false;
                }
            }
            TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors();
            _profileEngineeringInitialized = true;
            LoadEngineeringActiveProfileIntoEditors(_engineeringProfileCommittedGeneration);
            RefreshEngineeringProfileUi();
            return true;
        }
        catch (Exception ex)
        {
            _profileEngineeringInitialized = false;
            _engineeringProfiles.Clear();
            _engineeringApplications.Clear();
            _engineeringShortcuts = new EngineeringShortcutState();
            _engineeringActiveProfileId = DesktopProfileId;
            _profileWorkspaceRequiresPayloadMigration = true;
            _profileWorkspaceNeedsCanonicalMigration = true;
            _viewModel.ReportEngineeringAutoSaveFailure("配置文件初始化失败：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.Init", "配置文件初始化失败：{0}", WorkspaceErrorDetail(ex)));
            return false;
        }
    }

    private string GetEngineeringStatePath()
    {
        string directory = IoPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadLab");
        return IoPath.Combine(directory, ProfileWorkspaceStateFileName);
    }

    private static string GetPreviousV5EngineeringStatePath()
    {
        string directory = IoPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PadLab",
            "V5");
        return IoPath.Combine(directory, ProfileWorkspaceStateFileName);
    }

    private static string GetPreviousLocalEngineeringStatePath()
    {
        string directory = IoPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "D10MotionControl");
        return IoPath.Combine(directory, ProfileWorkspaceStateFileName);
    }

    private static string GetLegacyEngineeringStatePath()
    {
        string directory = IoPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "D10MotionControl");
        return IoPath.Combine(directory, ProfileWorkspaceLegacyStateFileName);
    }

    private void LoadEngineeringProfileState()
    {
        _engineeringProfiles.Clear();
        _engineeringApplications.Clear();
        _engineeringShortcuts = new EngineeringShortcutState();
        _engineeringActiveProfileId = DesktopProfileId;
        _profileWorkspaceRequiresPayloadMigration = false;
        _profileWorkspaceNeedsCanonicalMigration = false;
        _profileWorkspaceWriteBlockReason = null;
        _profileWorkspaceWriteBlockPresentation = null;
        _profileWorkspaceCanonicalTrusted = false;

        string canonicalPath = GetEngineeringStatePath();
        string previousV5Path = GetPreviousV5EngineeringStatePath();
        string previousLocalPath = GetPreviousLocalEngineeringStatePath();
        string legacyPath = GetLegacyEngineeringStatePath();
        PersistedPathProbe canonicalProbe = SafeJsonFile.ProbePath(canonicalPath);
        if (canonicalProbe.Presence == PersistedPathPresence.Unknown)
        {
            BlockEngineeringWorkspaceWrites(
                "无法确认 Workspace canonical 是否存在；为避免把暂时不可见的数据当成缺失，本次会话禁止迁移、创建或覆盖。" +
                (canonicalProbe.Error is null ? string.Empty : " " + canonicalProbe.Error.Message),
                new LocalizedMessage("Loc.R1.Workspace.CanonicalUnknown", "无法确认 Workspace canonical 是否存在；为避免把暂时不可见的数据当成缺失，本次会话禁止迁移、创建或覆盖。{0}", canonicalProbe.Error?.Message));
            return;
        }
        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent &&
            TryRecoverMissingEngineeringWorkspace(canonicalPath))
        {
            return;
        }
        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent &&
            TryLoadPreviousLocalEngineeringWorkspace(previousV5Path))
        {
            return;
        }
        if (canonicalProbe.Presence == PersistedPathPresence.ConfirmedAbsent &&
            TryLoadPreviousLocalEngineeringWorkspace(previousLocalPath))
        {
            return;
        }

        string? sourcePath = canonicalProbe.Presence == PersistedPathPresence.Present
            ? canonicalPath
            : null;
        if (sourcePath is null)
        {
            PersistedPathProbe legacyProbe = SafeJsonFile.ProbePath(legacyPath);
            if (legacyProbe.Presence == PersistedPathPresence.Unknown)
            {
                BlockEngineeringWorkspaceWrites(
                    "无法确认旧版 Workspace 是否存在；为避免跳过可能的数据源后创建新 canonical，本次会话禁止写入。" +
                    (legacyProbe.Error is null ? string.Empty : " " + legacyProbe.Error.Message),
                    new LocalizedMessage("Loc.R1.Workspace.LegacyUnknown", "无法确认旧版 Workspace 是否存在；为避免跳过可能的数据源后创建新 canonical，本次会话禁止写入。{0}", legacyProbe.Error?.Message));
                return;
            }
            if (legacyProbe.Presence == PersistedPathPresence.Present)
            {
                sourcePath = legacyPath;
            }
        }
        if (sourcePath is null)
        {
            PersistedPathPresence historicalPayloadPresence =
                ProbeHistoricalSharedEngineeringPayloadPresence(out string? historicalPayloadDetail);
            if (historicalPayloadPresence == PersistedPathPresence.Unknown)
            {
                BlockEngineeringWorkspaceWrites(
                    "无法确认旧版 shared Motion/InputMapping payload 是否存在；为避免把暂时不可见的老用户配置当成全新环境，本次会话禁止创建或覆盖 Workspace。" +
                    (string.IsNullOrWhiteSpace(historicalPayloadDetail) ? string.Empty : " " + historicalPayloadDetail),
                    new LocalizedMessage("Loc.R1.Workspace.PayloadUnknown", "无法确认旧版 shared Motion/InputMapping payload 是否存在；本次会话禁止创建或覆盖 Workspace。{0}", historicalPayloadDetail));
                return;
            }

            _profileWorkspaceRequiresPayloadMigration =
                historicalPayloadPresence == PersistedPathPresence.Present;
            _profileWorkspaceNeedsCanonicalMigration = true;
            return;
        }

        bool sourceIsLegacy = !string.Equals(sourcePath, canonicalPath, StringComparison.OrdinalIgnoreCase);
        try
        {
            ProfileWorkspaceStateDto state = ReadEngineeringWorkspaceState(sourcePath, out int schemaVersion);
            ApplyEngineeringWorkspaceState(state);
            _profileWorkspaceRequiresPayloadMigration = schemaVersion < 2;
            _profileWorkspaceNeedsCanonicalMigration = sourceIsLegacy || schemaVersion < ProfileWorkspaceSchemaVersion ||
                (state.Profiles?.Any(p => p.InputMappingProfile?.SchemaVersion < InputMappingProfile.CurrentSchemaVersion) == true);
            _profileWorkspaceCanonicalTrusted = !sourceIsLegacy;
        }
        catch (UnsupportedFutureWorkspaceSchemaException ex)
        {
            BlockEngineeringWorkspaceWrites(ex.Message, ex.Presentation);
        }
        catch (CurrentSchemaIncompatibleException ex)
        {
            BlockEngineeringWorkspaceWrites(ex.Message, ex.Presentation);
        }
        catch (WorkspaceResourceBudgetException ex)
        {
            BlockEngineeringWorkspaceWrites($"Workspace 超过模型资源预算；原文件保持不变，本次会话禁止写入：{ex.Message}",
                new LocalizedMessage("Loc.R1.Workspace.ResourceBudget", "Workspace 超过模型资源预算；原文件保持不变，本次会话禁止写入：{0}", WorkspaceErrorDetail(ex)));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException)
        {
            if (!TryPreserveEngineeringWorkspaceEvidence(sourcePath, "invalid", out string? evidenceError))
            {
                BlockEngineeringWorkspaceWrites($"Workspace 损坏且无法保留证据，禁止覆盖原文件：{evidenceError}",
                    new LocalizedMessage("Loc.R1.Workspace.Evidence", "Workspace 损坏且无法保留证据，禁止覆盖原文件：{0}", evidenceError));
                return;
            }

            if (!sourceIsLegacy)
            {
                try
                {
                    if (TryLoadPreviousGoodEngineeringWorkspace(canonicalPath))
                    {
                        _profileWorkspaceNeedsCanonicalMigration = true;
                        return;
                    }
                }
                catch (Exception recoveryEx) when (recoveryEx is UnsupportedFutureWorkspaceSchemaException or CurrentSchemaIncompatibleException or WorkspaceResourceBudgetException or JsonFileTooLargeException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    BlockEngineeringWorkspaceWrites("Workspace canonical 无效，且 previous-good 不能由当前版本安全恢复；禁止自动生成替代文件：" + recoveryEx.Message,
                        new LocalizedMessage("Loc.R1.Workspace.CanonicalInvalid", "Workspace canonical 无效，且 previous-good 不能由当前版本安全恢复；禁止自动生成替代文件：{0}", WorkspaceErrorDetail(recoveryEx)));
                    return;
                }
            }

            _profileWorkspaceRequiresPayloadMigration = true;
            _profileWorkspaceNeedsCanonicalMigration = true;
        }
        catch (JsonFileTooLargeException ex)
        {
            BlockEngineeringWorkspaceWrites($"Workspace 超过安全大小预算；原文件保持不变，本次会话禁止写入：{ex.Message}",
                new LocalizedMessage("Loc.R1.Workspace.SizeBudget", "Workspace 超过安全大小预算；原文件保持不变，本次会话禁止写入：{0}", WorkspaceErrorDetail(ex)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockEngineeringWorkspaceWrites($"Workspace 暂时无法读取，本次会话禁止写入：{ex.Message}",
                new LocalizedMessage("Loc.R1.Workspace.Unreadable", "Workspace 暂时无法读取，本次会话禁止写入：{0}", WorkspaceErrorDetail(ex)));
        }
    }

    private static PersistedPathPresence ProbeHistoricalSharedEngineeringPayloadPresence(
        out string? detail)
    {
        string roamingRoot = IoPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "D10MotionControl");
        string legacyMotionProfilePath = IoPath.Combine(roamingRoot, "profiles", "Default.json");

        PersistedPathProbe motionProbe = SafeJsonFile.ProbePath(legacyMotionProfilePath);
        if (motionProbe.Presence == PersistedPathPresence.Present)
        {
            return ClassifyHistoricalPayloadPath(legacyMotionProfilePath, out detail);
        }
        if (motionProbe.Presence == PersistedPathPresence.Unknown)
        {
            detail = "无法确认旧版 MotionProfile：" + legacyMotionProfilePath +
                (motionProbe.Error is null ? string.Empty : "；" + motionProbe.Error.Message);
            return PersistedPathPresence.Unknown;
        }

        PersistedPathProbe roamingRootProbe = SafeJsonFile.ProbePath(roamingRoot);
        if (roamingRootProbe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            detail = null;
            return PersistedPathPresence.ConfirmedAbsent;
        }
        if (roamingRootProbe.Presence == PersistedPathPresence.Unknown)
        {
            detail = "无法确认旧版 InputMapping 根目录：" + roamingRoot +
                (roamingRootProbe.Error is null ? string.Empty : "；" + roamingRootProbe.Error.Message);
            return PersistedPathPresence.Unknown;
        }

        try
        {
            foreach (string candidatePath in Directory.EnumerateFileSystemEntries(
                roamingRoot,
                "InputMapping*.json",
                SearchOption.TopDirectoryOnly))
            {
                string fileName = IoPath.GetFileName(candidatePath);
                if (IsHistoricalInputMappingCanonicalName(fileName))
                {
                    return ClassifyHistoricalPayloadPath(candidatePath, out detail);
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            detail = null;
            return PersistedPathPresence.ConfirmedAbsent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            detail = "枚举旧版 InputMapping 失败：" + ex.Message;
            return PersistedPathPresence.Unknown;
        }

        detail = null;
        return PersistedPathPresence.ConfirmedAbsent;
    }

    private static PersistedPathPresence ClassifyHistoricalPayloadPath(
        string path,
        out string? detail)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                detail = "历史 payload 路径不是普通文件：" + path;
                return PersistedPathPresence.Unknown;
            }

            detail = path;
            return PersistedPathPresence.Present;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            detail = "无法确认历史 payload 文件类型：" + path + "；" + ex.Message;
            return PersistedPathPresence.Unknown;
        }
    }

    private static bool IsHistoricalInputMappingCanonicalName(string fileName)
    {
        if (string.Equals(fileName, "InputMapping.json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        const string prefix = "InputMapping.v";
        const string suffix = ".json";
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
            fileName.Length <= prefix.Length + suffix.Length)
        {
            return false;
        }

        int versionStart = prefix.Length;
        int versionLength = fileName.Length - prefix.Length - suffix.Length;
        for (int i = 0; i < versionLength; i++)
        {
            if (!char.IsDigit(fileName[versionStart + i]))
            {
                return false;
            }
        }

        return true;
    }

    private static ProfileWorkspaceStateDto ReadEngineeringWorkspaceState(string path, out int schemaVersion)
    {
        string json = SafeJsonFile.ReadAllTextBounded(path, ProfileWorkspaceMaximumBytes);
        schemaVersion = SafeJsonFile.ReadRequiredSchemaVersion(json, "SchemaVersion");
        if (schemaVersion > ProfileWorkspaceSchemaVersion)
        {
            throw new UnsupportedFutureWorkspaceSchemaException(
                $"检测到未来 Workspace Schema {schemaVersion}，当前仅支持 {ProfileWorkspaceSchemaVersion}；原文件保持不变。",
                    new LocalizedMessage("Loc.R1.Workspace.FutureSchema", "检测到未来 Workspace Schema {0}，当前仅支持 {1}；原文件保持不变。", schemaVersion, ProfileWorkspaceSchemaVersion));
        }
        if (schemaVersion < 1)
        {
            throw new InvalidDataException($"不支持的 Workspace Schema {schemaVersion}。");
        }

        UnsupportedFutureWorkspaceSchemaException? nestedFuture = FindUnsupportedFutureWorkspacePayload(json);
        if (nestedFuture is not null)
        {
            throw nestedFuture;
        }

        JsonSerializerOptions options = schemaVersion >= 2
            ? CurrentProfileWorkspaceJsonOptions
            : LegacyProfileWorkspaceJsonOptions;
        ProfileWorkspaceStateDto state;
        try
        {
            state = JsonSerializer.Deserialize<ProfileWorkspaceStateDto>(json, options)
                ?? throw new InvalidDataException("Workspace JSON 反序列化结果为空。");
        }
        catch (JsonException ex) when (schemaVersion >= 2)
        {
            throw new CurrentSchemaIncompatibleException(
                "Workspace JSON/Schema header 有效，但当前 Schema 的字段形状无法由本版本完整理解；原文件保持只读。",
                ex, new LocalizedMessage("Loc.R1.Workspace.SchemaShape", "Workspace JSON/Schema header 有效，但当前 Schema 的字段形状无法由本版本完整理解；原文件保持只读。"));
        }

        ValidateEngineeringWorkspaceResourceBudget(state);
        if (schemaVersion >= 2)
        {
            ValidateCurrentEngineeringWorkspacePayloads(state);
        }
        return state;
    }

    private bool TryLoadPreviousLocalEngineeringWorkspace(string previousLocalPath)
    {
        PreviousLocalJsonCandidateSet candidates;
        try
        {
            candidates = PreviousLocalJsonCandidates.Enumerate(previousLocalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockEngineeringWorkspaceWrites("无法确认上一代 Local Workspace recovery 状态；本次会话禁止写入：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.PreviousRecovery", "无法确认上一代 Local Workspace recovery 状态；本次会话禁止写入：{0}", WorkspaceErrorDetail(ex)));
            return true;
        }

        foreach (string candidatePath in candidates.Paths)
        {
            try
            {
                ProfileWorkspaceStateDto state = ReadEngineeringWorkspaceState(candidatePath, out int schemaVersion);
                ApplyEngineeringWorkspaceState(state);
                _profileWorkspaceRequiresPayloadMigration = schemaVersion < 2;
                _profileWorkspaceNeedsCanonicalMigration = true;
                _profileWorkspaceCanonicalTrusted = false;
                return true;
            }
            catch (Exception ex) when (ex is UnsupportedFutureWorkspaceSchemaException or CurrentSchemaIncompatibleException or WorkspaceResourceBudgetException or JsonFileTooLargeException)
            {
                BlockEngineeringWorkspaceWrites($"上一代 Local Workspace 不能由当前版本安全迁移：{candidatePath}；{ex.Message}",
                    new LocalizedMessage("Loc.R1.Workspace.PreviousMigration", "上一代 Local Workspace 不能由当前版本安全迁移：{0}；{1}", candidatePath, WorkspaceErrorDetail(ex)));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                BlockEngineeringWorkspaceWrites($"上一代 Local Workspace 暂时无法读取：{candidatePath}；{ex.Message}",
                    new LocalizedMessage("Loc.R1.Workspace.PreviousUnreadable", "上一代 Local Workspace 暂时无法读取：{0}；{1}", candidatePath, WorkspaceErrorDetail(ex)));
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                _viewModel.ReportEngineeringAutoSaveFailure($"忽略已确认损坏/不完整的上一代 Local Workspace 候选：{candidatePath}；{ex.Message}",
                    new LocalizedMessage("Loc.R1.Workspace.PreviousInvalid", "忽略已确认损坏/不完整的上一代 Local Workspace 候选：{0}；{1}", candidatePath, WorkspaceErrorDetail(ex)));
            }
        }

        if (candidates.CanonicalPresence == PersistedPathPresence.Present)
        {
            // Preserve the prior current-canonical behavior: do not silently downgrade to older Roaming state.
            _profileWorkspaceRequiresPayloadMigration = true;
            _profileWorkspaceNeedsCanonicalMigration = true;
            _profileWorkspaceCanonicalTrusted = false;
            return true;
        }

        return false;
    }

    private bool TryRecoverMissingEngineeringWorkspace(string canonicalPath)
    {
        IEnumerable<string> stagingCandidates;
        try
        {
            stagingCandidates = SafeJsonFile.EnumerateStagingCandidates(canonicalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockEngineeringWorkspaceWrites(
                "canonical 已确认缺失，但无法确认 Workspace staging 状态；禁止创建替代 canonical：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.StagingUnknown", "canonical 已确认缺失，但无法确认 Workspace staging 状态；禁止创建替代 canonical：{0}", WorkspaceErrorDetail(ex)));
            return true;
        }

        foreach (string stagingPath in stagingCandidates)
        {
            try
            {
                ProfileWorkspaceStateDto state = ReadEngineeringWorkspaceState(stagingPath, out int schemaVersion);
                if (schemaVersion < 2)
                {
                    continue;
                }
                ApplyEngineeringWorkspaceState(state);
                NormalizeEngineeringProfileState();
                _profileWorkspaceCanonicalTrusted = false;
                _profileWorkspaceRequiresPayloadMigration = false;
                _profileWorkspaceNeedsCanonicalMigration = true;
                if (SaveEngineeringProfileState(migrationCommit: true))
                {
                    SafeJsonFile.BestEffortDelete(stagingPath);
                    _profileWorkspaceNeedsCanonicalMigration = false;
                }
                return true;
            }
            catch (Exception ex) when (ex is UnsupportedFutureWorkspaceSchemaException or CurrentSchemaIncompatibleException or WorkspaceResourceBudgetException or JsonFileTooLargeException)
            {
                BlockEngineeringWorkspaceWrites($"canonical 缺失，但发现不可由当前版本安全降级处理的 Workspace staging：{stagingPath}；禁止创建旧 canonical。原因：{ex.Message}",
                    new LocalizedMessage("Loc.R1.Workspace.StagingIncompatible", "canonical 缺失，但发现不可由当前版本安全降级处理的 Workspace staging：{0}；禁止创建旧 canonical。原因：{1}", stagingPath, WorkspaceErrorDetail(ex)));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                BlockEngineeringWorkspaceWrites($"canonical 缺失，读取最新 Workspace staging 发生存储错误；为避免架空崩溃前数据，禁止创建旧 canonical：{ex.Message}",
                    new LocalizedMessage("Loc.R1.Workspace.StagingUnreadable", "canonical 缺失，读取最新 Workspace staging 发生存储错误；禁止创建旧 canonical：{0}", WorkspaceErrorDetail(ex)));
                return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or PersistedDataException or InvalidOperationException)
            {
                _viewModel.ReportEngineeringAutoSaveFailure($"忽略已确认损坏/不完整的 Workspace staging：{stagingPath}；{ex.Message}",
                    new LocalizedMessage("Loc.R1.Workspace.StagingInvalid", "忽略已确认损坏/不完整的 Workspace staging：{0}；{1}", stagingPath, WorkspaceErrorDetail(ex)));
            }
        }

        try
        {
            if (TryLoadPreviousGoodEngineeringWorkspace(canonicalPath))
            {
                NormalizeEngineeringProfileState();
                _profileWorkspaceNeedsCanonicalMigration = true;
                if (SaveEngineeringProfileState(migrationCommit: true))
                {
                    _profileWorkspaceNeedsCanonicalMigration = false;
                }
                return true;
            }
        }
        catch (Exception ex) when (ex is UnsupportedFutureWorkspaceSchemaException or CurrentSchemaIncompatibleException or WorkspaceResourceBudgetException or JsonFileTooLargeException)
        {
            BlockEngineeringWorkspaceWrites("canonical 缺失，而 Workspace previous-good 不能由当前版本安全解释；禁止创建旧 canonical：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.PreviousGoodIncompatible", "canonical 缺失，而 Workspace previous-good 不能由当前版本安全解释；禁止创建旧 canonical：{0}", WorkspaceErrorDetail(ex)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            BlockEngineeringWorkspaceWrites("canonical 缺失，Workspace previous-good 暂时无法读取；禁止创建旧 canonical：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.PreviousGoodUnreadable", "canonical 缺失，Workspace previous-good 暂时无法读取；禁止创建旧 canonical：{0}", WorkspaceErrorDetail(ex)));
            return true;
        }

        return false;
    }

    private static void ValidateCurrentEngineeringWorkspacePayloads(ProfileWorkspaceStateDto state)
    {
        try
        {
            foreach (EngineeringProfileEntry profile in state.Profiles ?? new List<EngineeringProfileEntry>())
            {
                if (profile.MotionProfile is null || profile.InputMappingProfile is null)
                {
                    throw new InvalidDataException("当前 Workspace Schema 的 Profile payload 不完整。");
                }
                _ = profile.MotionProfile.CloneValidated();
                _ = profile.InputMappingProfile.CloneValidated();
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or PersistedDataException or InvalidOperationException or ArgumentException)
        {
            throw new CurrentSchemaIncompatibleException(
                "Workspace 顶层 Schema 有效，但当前 Schema 的嵌套 Motion/InputMapping payload 无法由本版本安全验证；禁止自动迁移/覆盖原 canonical。",
                ex, new LocalizedMessage("Loc.R1.Workspace.SchemaNested", "Workspace 顶层 Schema 有效，但当前 Schema 的嵌套 Motion/InputMapping payload 无法由本版本安全验证；禁止自动迁移/覆盖原 canonical。"));
        }
    }

    private static void ValidateEngineeringWorkspaceResourceBudget(ProfileWorkspaceStateDto state)
    {
        if ((state.Profiles?.Count ?? 0) > ProfileWorkspaceMaximumProfiles)
        {
            throw new WorkspaceResourceBudgetException($"Workspace Profile 数量超过限制 {ProfileWorkspaceMaximumProfiles}。",
                new LocalizedMessage("Loc.R1.Workspace.Budget.ProfileCount", "Workspace Profile 数量超过限制 {0}。", ProfileWorkspaceMaximumProfiles));
        }
        ValidateEngineeringApplicationCount(state.Applications?.Count ?? 0);

        foreach (EngineeringProfileEntry profile in state.Profiles ?? new List<EngineeringProfileEntry>())
        {
            if ((profile.Name?.Length ?? 0) > ProfileWorkspaceMaximumProfileNameLength)
            {
                throw new WorkspaceResourceBudgetException($"Workspace Profile 名称长度超过限制 {ProfileWorkspaceMaximumProfileNameLength}。",
                    new LocalizedMessage("Loc.R1.Workspace.Budget.ProfileNameLength", "Workspace Profile 名称长度超过限制 {0}。", ProfileWorkspaceMaximumProfileNameLength));
            }
            MotionProfile? motion = profile.MotionProfile;
            if ((motion?.AssociatedProcesses?.Count ?? 0) > ProfileWorkspaceMaximumAssociatedProcesses)
            {
                throw new WorkspaceResourceBudgetException($"Workspace MotionProfile AssociatedProcesses 数量超过限制 {ProfileWorkspaceMaximumAssociatedProcesses}。",
                    new LocalizedMessage("Loc.R1.Workspace.Budget.ProcessCount", "Workspace MotionProfile AssociatedProcesses 数量超过限制 {0}。", ProfileWorkspaceMaximumAssociatedProcesses));
            }
            foreach (string process in motion?.AssociatedProcesses ?? new List<string>())
            {
                if ((process?.Length ?? 0) > ProfileWorkspaceMaximumAssociatedProcessLength)
                {
                    throw new WorkspaceResourceBudgetException($"Workspace MotionProfile AssociatedProcesses 单项长度超过限制 {ProfileWorkspaceMaximumAssociatedProcessLength}。",
                        new LocalizedMessage("Loc.R1.Workspace.Budget.ProcessLength", "Workspace MotionProfile AssociatedProcesses 单项长度超过限制 {0}。", ProfileWorkspaceMaximumAssociatedProcessLength));
                }
            }
        }

        foreach (EngineeringApplicationEntry app in state.Applications ?? new List<EngineeringApplicationEntry>())
        {
            ValidateEngineeringApplicationFields(app.DisplayName, app.ExecutablePath);
        }
    }

    private static void ValidateEngineeringApplicationCount(int count)
    {
        if (count > ProfileWorkspaceMaximumApplications)
        {
            throw new WorkspaceResourceBudgetException($"Workspace Application 数量超过限制 {ProfileWorkspaceMaximumApplications}。",
                new LocalizedMessage("Loc.R1.Workspace.Budget.ApplicationCount", "Workspace Application 数量超过限制 {0}。", ProfileWorkspaceMaximumApplications));
        }
    }

    private static void ValidateEngineeringApplicationFields(string? displayName, string? executablePath)
    {
        if ((displayName?.Length ?? 0) > ProfileWorkspaceMaximumApplicationNameLength)
        {
            throw new WorkspaceResourceBudgetException($"Workspace Application 名称长度超过限制 {ProfileWorkspaceMaximumApplicationNameLength}。",
                new LocalizedMessage("Loc.R1.Workspace.Budget.ApplicationNameLength", "Workspace Application 名称长度超过限制 {0}。", ProfileWorkspaceMaximumApplicationNameLength));
        }
        if ((executablePath?.Length ?? 0) > ProfileWorkspaceMaximumExecutablePathLength)
        {
            throw new WorkspaceResourceBudgetException($"Workspace executable path 长度超过限制 {ProfileWorkspaceMaximumExecutablePathLength}。",
                new LocalizedMessage("Loc.R1.Workspace.Budget.ExecutablePathLength", "Workspace executable path 长度超过限制 {0}。", ProfileWorkspaceMaximumExecutablePathLength));
        }
    }

    private void ApplyEngineeringWorkspaceState(ProfileWorkspaceStateDto state)
    {
        _engineeringProfiles.Clear();
        _engineeringApplications.Clear();
        _engineeringProfiles.AddRange(state.Profiles ?? new List<EngineeringProfileEntry>());
        _engineeringApplications.AddRange(state.Applications ?? new List<EngineeringApplicationEntry>());
        _engineeringShortcuts = state.Shortcuts ?? new EngineeringShortcutState();
        _engineeringActiveProfileId = state.ActiveProfileId;
    }

    private bool TryLoadPreviousGoodEngineeringWorkspace(string canonicalPath)
    {
        string previousGoodPath = SafeJsonFile.GetPreviousGoodPath(canonicalPath);
        PersistedPathProbe probe = SafeJsonFile.ProbePath(previousGoodPath);
        if (probe.Presence == PersistedPathPresence.ConfirmedAbsent)
        {
            return false;
        }
        if (probe.Presence == PersistedPathPresence.Unknown)
        {
            throw new IOException("无法确认 Workspace previous-good 状态。", probe.Error);
        }

        try
        {
            ProfileWorkspaceStateDto state = ReadEngineeringWorkspaceState(previousGoodPath, out int schemaVersion);
            ApplyEngineeringWorkspaceState(state);
            _profileWorkspaceRequiresPayloadMigration = schemaVersion < 2;
            _profileWorkspaceCanonicalTrusted = false;
            return true;
        }
        catch (UnsupportedFutureWorkspaceSchemaException)
        {
            throw;
        }
        catch (CurrentSchemaIncompatibleException)
        {
            throw;
        }
        catch (WorkspaceResourceBudgetException)
        {
            throw;
        }
        catch (JsonFileTooLargeException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static object WorkspaceErrorDetail(Exception exception) => exception switch
    {
        UnsupportedFutureWorkspaceSchemaException future => future.Presentation,
        WorkspaceResourceBudgetException budget => budget.Presentation,
        CurrentSchemaIncompatibleException { Presentation: { } presentation } => presentation,
        _ => exception.Message
    };

    private void BlockEngineeringWorkspaceWrites(string reason, LocalizedMessage? presentation = null)
    {
        _profileWorkspaceWriteBlockReason = reason;
        _profileWorkspaceWriteBlockPresentation = presentation;
        _profileWorkspaceRequiresPayloadMigration = false;
        _profileWorkspaceNeedsCanonicalMigration = false;
        _viewModel.ReportEngineeringAutoSaveFailure(reason, presentation);
    }

    private static bool TryPreserveEngineeringWorkspaceEvidence(string path, string reason, out string? error)
    {
        try
        {
            SafeJsonFile.CopyEvidence(path, reason);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static UnsupportedFutureWorkspaceSchemaException? FindUnsupportedFutureWorkspacePayload(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("Profiles", out JsonElement profilesElement) ||
            profilesElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement profile in profilesElement.EnumerateArray())
        {
            if (profile.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            UnsupportedFutureWorkspaceSchemaException? motionReason = FindUnsupportedNestedSchema(
                profile,
                "MotionProfile",
                EngineeringMotionProfileSchemaVersion,
                "MotionProfile");
            if (motionReason is not null)
            {
                return motionReason;
            }

            UnsupportedFutureWorkspaceSchemaException? mappingReason = FindUnsupportedNestedSchema(
                profile,
                "InputMappingProfile",
                InputMappingProfile.CurrentSchemaVersion,
                "InputMappingProfile");
            if (mappingReason is not null)
            {
                return mappingReason;
            }
        }

        return null;
    }

    private static UnsupportedFutureWorkspaceSchemaException? FindUnsupportedNestedSchema(
        JsonElement profile,
        string propertyName,
        int supportedSchemaVersion,
        string displayName)
    {
        if (!profile.TryGetProperty(propertyName, out JsonElement payload) ||
            payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Workspace {displayName} payload 必须是对象。");
        }
        if (!payload.TryGetProperty("SchemaVersion", out JsonElement schemaElement) ||
            schemaElement.ValueKind != JsonValueKind.Number ||
            !schemaElement.TryGetInt32(out int schemaVersion))
        {
            throw new InvalidDataException($"Workspace {displayName} payload 缺少有效 SchemaVersion。");
        }
        if (schemaVersion > supportedSchemaVersion)
        {
            return new UnsupportedFutureWorkspaceSchemaException(
                $"检测到未来 {displayName} Schema {schemaVersion}，当前仅支持 {supportedSchemaVersion}；Workspace 原文件保持不变。",
                    new LocalizedMessage("Loc.R1.Workspace.FutureNestedSchema", "检测到未来 {0} Schema {1}，当前仅支持 {2}；Workspace 原文件保持不变。", displayName, schemaVersion, supportedSchemaVersion));
        }

        return null;
    }

    private void NormalizeEngineeringProfileState()
    {
        var desktop = _engineeringProfiles.FirstOrDefault(profile => profile.Id == DesktopProfileId);
        if (desktop is null)
        {
            desktop = new EngineeringProfileEntry
            {
                Id = DesktopProfileId,
                Name = "桌面配置",
                IconKey = DesktopProfileIconKey,
                IconColorKey = DefaultProfileColorKey,
                IsDesktop = true,
                ShortcutEnabled = true,
                IsDisabled = false,
                MotionProfile = CreateDefaultEngineeringMotionProfile("桌面配置"),
                InputMappingProfile = CreateDefaultEngineeringInputMappingProfile()
            };
            _engineeringProfiles.Insert(0, desktop);
        }
        else
        {
            desktop.IsDesktop = true;
            desktop.IconKey = DesktopProfileIconKey;
            desktop.IconColorKey = DefaultProfileColorKey;
            desktop.ShortcutEnabled = true;
            desktop.IsDisabled = false;
            if (string.IsNullOrWhiteSpace(desktop.Name))
            {
                desktop.Name = "桌面配置";
            }
        }

        foreach (var profile in _engineeringProfiles)
        {
            if (profile.Id != DesktopProfileId)
            {
                profile.IsDesktop = false;
                profile.IconKey = DefaultProfileIconKey;

                if (string.IsNullOrWhiteSpace(profile.IconColorKey) ||
                    !ProfileColorLibrary.Any(color => color.Key.Equals(profile.IconColorKey, StringComparison.Ordinal)))
                {
                    profile.IconColorKey = DefaultProfileColorKey;
                }
            }
            else
            {
                profile.IconColorKey = DefaultProfileColorKey;
            }

            profile.MotionProfile = (profile.MotionProfile ?? CreateDefaultEngineeringMotionProfile(profile.Name)).CloneValidated();
            profile.MotionProfile.Id = profile.Id;
            // Six-axis enable/disable is runtime-global. Strip any historical per-Profile
            // value as soon as workspace data is normalized, including Profiles the user
            // has not opened in this GUI session.
            profile.MotionProfile.MotionInputEnabled = false;
            profile.MotionProfile.Name = string.IsNullOrWhiteSpace(profile.Name) ? profile.MotionProfile.Name : profile.Name;
            profile.InputMappingProfile = (profile.InputMappingProfile ?? CreateDefaultEngineeringInputMappingProfile()).CloneValidated();
            profile.InputMappingProfile.UpgradeToCurrentSchema();
        }

        var seenProfileIds = new HashSet<Guid>();
        for (int i = 0; i < _engineeringProfiles.Count;)
        {
            if (!seenProfileIds.Add(_engineeringProfiles[i].Id))
            {
                _engineeringProfiles.RemoveAt(i);
                continue;
            }
            i++;
        }

        int desktopIndex = _engineeringProfiles.FindIndex(profile => profile.Id == DesktopProfileId);
        if (desktopIndex > 0)
        {
            var desktopEntry = _engineeringProfiles[desktopIndex];
            _engineeringProfiles.RemoveAt(desktopIndex);
            _engineeringProfiles.Insert(0, desktopEntry);
        }

        var seenApplicationIds = new HashSet<Guid>();
        var seenExecutablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _engineeringApplications.Count;)
        {
            var app = _engineeringApplications[i];
            if (app.Id == Guid.Empty || !seenApplicationIds.Add(app.Id))
            {
                app.Id = Guid.NewGuid();
                seenApplicationIds.Add(app.Id);
            }

            if (TryNormalizeEngineeringExecutablePath(app.ExecutablePath, out string normalizedExecutablePath))
            {
                app.ExecutablePath = normalizedExecutablePath;
                if (!seenExecutablePaths.Add(normalizedExecutablePath))
                {
                    _engineeringApplications.RemoveAt(i);
                    continue;
                }
            }
            else
            {
                app.ExecutablePath = app.ExecutablePath?.Trim() ?? string.Empty;
                app.AutoSwitchEnabled = false;
            }

            i++;
        }

        var validProfileIds = _engineeringProfiles.Select(profile => profile.Id).ToHashSet();
        foreach (var app in _engineeringApplications)
        {
            if (!app.ProfileId.HasValue || !validProfileIds.Contains(app.ProfileId.Value))
            {
                // Unbound or stale bindings can never carry an effective automatic-switch flag.
                SetApplicationProfileBinding(app, null);
            }
        }

        var activeProfile = GetProfile(_engineeringActiveProfileId);
        if (activeProfile is null || activeProfile.IsDisabled)
        {
            _engineeringActiveProfileId = DesktopProfileId;
        }

        var shortcutEligible = _engineeringProfiles
            .Where(profile => !profile.IsDesktop && !profile.IsDisabled)
            .Select(profile => profile.Id)
            .ToHashSet();
        _engineeringShortcuts.ShortUp = null; // Reserved system shortcut: M + short Up toggles motion.
        _engineeringShortcuts.ShortRight = NormalizeShortcut(_engineeringShortcuts.ShortRight, shortcutEligible);
        _engineeringShortcuts.ShortDown = NormalizeShortcut(_engineeringShortcuts.ShortDown, shortcutEligible);
        _engineeringShortcuts.ShortLeft = NormalizeShortcut(_engineeringShortcuts.ShortLeft, shortcutEligible);
        string? recenterDirection = _engineeringShortcuts.RecenterDirection;
        if (recenterDirection is not ("↓" or "←" or "→") ||
            GetShortcutSlot("Short", recenterDirection).HasValue)
            _engineeringShortcuts.RecenterDirection = null;
        _engineeringShortcuts.LongRight = NormalizeShortcut(_engineeringShortcuts.LongRight, shortcutEligible);
        _engineeringShortcuts.LongDown = NormalizeShortcut(_engineeringShortcuts.LongDown, shortcutEligible);
        _engineeringShortcuts.LongLeft = NormalizeShortcut(_engineeringShortcuts.LongLeft, shortcutEligible);

        // Engineering1 allowed one profile to occupy multiple slots. The Profile menu model is one profile -> at most one shortcut.
        var seenShortcutProfiles = new HashSet<Guid>();
        _engineeringShortcuts.ShortRight = NormalizeUniqueShortcut(_engineeringShortcuts.ShortRight, seenShortcutProfiles);
        _engineeringShortcuts.ShortDown = NormalizeUniqueShortcut(_engineeringShortcuts.ShortDown, seenShortcutProfiles);
        _engineeringShortcuts.ShortLeft = NormalizeUniqueShortcut(_engineeringShortcuts.ShortLeft, seenShortcutProfiles);
        _engineeringShortcuts.LongRight = NormalizeUniqueShortcut(_engineeringShortcuts.LongRight, seenShortcutProfiles);
        _engineeringShortcuts.LongDown = NormalizeUniqueShortcut(_engineeringShortcuts.LongDown, seenShortcutProfiles);
        _engineeringShortcuts.LongLeft = NormalizeUniqueShortcut(_engineeringShortcuts.LongLeft, seenShortcutProfiles);

        foreach (var profile in _engineeringProfiles.Where(profile => !profile.IsDesktop))
        {
            bool hasSlot = HasShortcutAssignment(profile.Id);
            if (hasSlot)
            {
                profile.ShortcutEnabled = true;
            }
            else if (!profile.ShortcutEnabled || profile.IsDisabled)
            {
                profile.ShortcutEnabled = false;
            }
        }
    }

    private static Guid? NormalizeUniqueShortcut(Guid? profileId, HashSet<Guid> seen)
    {
        return profileId.HasValue && !seen.Add(profileId.Value) ? null : profileId;
    }

    private static Guid? NormalizeShortcut(Guid? profileId, HashSet<Guid> validProfileIds)
    {
        return profileId.HasValue && !validProfileIds.Contains(profileId.Value) ? null : profileId;
    }

    private bool SaveEngineeringProfileState()
    {
        bool saved = SaveEngineeringProfileState(migrationCommit: false);
        CompleteMotionSettingsFeedback(saved);
        return saved;
    }

    private bool SaveEngineeringProfileState(bool migrationCommit)
    {
        try
        {
            if (_engineeringDeferredInputMappingCommitInProgress)
            {
                // Never let a generic metadata/barrier writer interleave with an explicit Macro
                // commit. Remember the skipped full-Workspace write and replay it after the Macro
                // transaction finishes; while deferred, Mapping capture continues to expose baseline.
                _engineeringDeferredWorkspaceWritePending = true;
                _profileDraftSavePending = true;
                return false;
            }

            if (!CanPersistEngineeringWorkspace(migrationCommit))
            {
                _profileDraftSavePending = true;
                return false;
            }

            // A synchronous metadata save captures both active payload editors. Preserve any
            // Motion payload-sync obligation and remember whether Mapping was dirty before the
            // durable Workspace acknowledgement clears InputMapping.IsDirty.
            bool activePayloadSyncPending = _profileDraftSavePending;
            bool mappingPayloadSyncPending = _viewModel.InputMapping.IsDirty;
            if (_profileEngineeringInitialized && !_suspendEngineeringProfileDraftSync)
            {
                CaptureActiveProfileEditorSnapshots(allowRecovery: migrationCommit);
            }

            ProfileWorkspaceStateDto state = CaptureEngineeringWorkspaceStateForPersistence();
            EngineeringProfileEntry? durableActive = state.Profiles.FirstOrDefault(profile => profile.Id == state.ActiveProfileId);
            MotionAngleSettings? previousAngles = PrepareAngleMacroReferences(durableActive);
            string json = ProfileSharing.CheckSize(JsonSerializer.Serialize(state, CurrentProfileWorkspaceJsonOptions));
            using IDisposable? writeLease = _viewModel.TryEnterGuiWrite();
            if (writeLease is null)
            {
                return false;
            }
            long generation = Interlocked.Increment(ref _engineeringWorkspaceSaveGeneration);
            _engineeringWorkspacePersistenceGate.Wait();
            try
            {
                SafeJsonFile.WriteAtomic(
                    GetEngineeringStatePath(),
                    json,
                    preservePreviousGood: _profileWorkspaceCanonicalTrusted);
            }
            finally
            {
                _engineeringWorkspacePersistenceGate.Release();
            }

            _profileWorkspaceCanonicalTrusted = true;
            _profileWorkspaceNeedsCanonicalMigration = false;
            if (generation == Volatile.Read(ref _engineeringWorkspaceSaveGeneration))
            {
                _viewModel.ClearEngineeringWorkspaceSaveError();
            }
            _profileDraftSavePending = activePayloadSyncPending;
            bool angleReferencesChanged = ApplyCommittedAngleMacroReferences(durableActive, previousAngles);
            if (durableActive is not null)
            {
                _viewModel.InputMapping.AcknowledgeEngineeringWorkspaceDurable(durableActive.InputMappingProfile);
            }
            if (mappingPayloadSyncPending || angleReferencesChanged)
            {
                // The metadata write made this Mapping draft durable and may have cleared its
                // independent 350 ms dirty/save path. Keep runtime/cache convergence explicit even
                // if that pending Mapping autosave is later cancelled or superseded.
                ScheduleEngineeringProfileReconcileRetry();
            }
            if (activePayloadSyncPending &&
                !_calibrationFlowActive &&
                !_suspendEngineeringProfileDraftSync &&
                !IsGlobalGuiTransitionActive &&
                !_exitInProgress &&
                !_applicationLifetime.IsCancellationRequested)
            {
                _profileDraftAutoSaveTimer.Stop();
                _profileDraftAutoSaveTimer.Start();
            }
            return true;
        }
        catch (Exception ex)
        {
            // Keep an explicit dirty/degraded state even for metadata operations whose callers do
            // not synchronously roll the UI model back. The error banner tells the user that the
            // current in-memory Workspace is newer than durable storage, and exit/manual flush can
            // still retry it instead of pretending the mutation was committed.
            _profileDraftSavePending = true;
            _viewModel.ReportEngineeringAutoSaveFailure("配置文件状态保存失败：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.Save", "配置文件状态保存失败：{0}", WorkspaceErrorDetail(ex)));
            return false;
        }
    }

    private bool CanPersistEngineeringWorkspace(bool migrationCommit)
    {
        if (_viewModel.IsFatalWriteGuardEngaged)
        {
            return false;
        }
        if (!string.IsNullOrWhiteSpace(_profileWorkspaceWriteBlockReason))
        {
            _viewModel.ReportEngineeringAutoSaveFailure("配置文件状态处于只读保护：" + _profileWorkspaceWriteBlockReason,
                new LocalizedMessage("Loc.R1.Workspace.ReadOnly", "配置文件状态处于只读保护：{0}", (object?)_profileWorkspaceWriteBlockPresentation ?? _profileWorkspaceWriteBlockReason));
            return false;
        }
        if (_profileWorkspaceRequiresPayloadMigration && !migrationCommit)
        {
            _viewModel.ReportEngineeringAutoSaveFailure("配置文件状态仍等待旧版 payload 迁移，暂不覆盖持久化文件。",
                new LocalizedMessage("Loc.R1.Workspace.AwaitMigration", "配置文件状态仍等待旧版 payload 迁移，暂不覆盖持久化文件。"));
            return false;
        }
        return true;
    }

    // Work on the private persistence DTO, not on the live Macro draft or Motion editor.
    private MotionAngleSettings? PrepareAngleMacroReferences(EngineeringProfileEntry? active, bool explicitMacroCommit = false)
    {
        if (active is null) return null;
        MotionAngleSettings previous = active.MotionProfile.AngleBindings;
        MotionAngleSettings next = previous.WithoutMissingMacros(active.InputMappingProfile);
        if (explicitMacroCommit && _macroBindNewAngle && _macroAngleOrigin is int direction &&
            _viewModel.InputMapping.SelectedMacro is MacroEditorViewModel macro)
        {
            next = next.WithDirection(direction, new MotionAngleBinding(InputBindingKind.Macro, 0, next.Get(direction).Degrees, macro.Id));
        }
        active.MotionProfile.AngleBindings = next;
        return previous;
    }

    private bool ApplyCommittedAngleMacroReferences(EngineeringProfileEntry? durable, MotionAngleSettings? previous)
    {
        if (durable is null || previous is null || durable.Id != _engineeringActiveProfileId) return false;
        MotionAngleSettings next = _viewModel.AngleSettings;
        MotionAngleSettings committed = durable.MotionProfile.AngleBindings;
        for (int i = 0; i < 4; i++)
        {
            MotionAngleBinding before = previous.Get(i);
            MotionAngleBinding after = committed.Get(i);
            MotionAngleBinding current = next.Get(i);
            // Keep newer Motion edits; apply only reference changes actually committed by this save.
            if (before != after && current.Kind == before.Kind && current.Target == before.Target && current.MacroId == before.MacroId)
                next = next.WithDirection(i, after with { Degrees = current.Degrees });
        }
        if (next == _viewModel.AngleSettings) return false;
        EngineeringProfileEntry? shared = GetProfile(_engineeringActiveProfileId);
        if (shared is not null) shared.MotionProfile.AngleBindings = next;
        bool wasSuspended = _suspendEngineeringProfileDraftSync;
        _suspendEngineeringProfileDraftSync = true;
        try { _viewModel.AngleSettings = next; }
        finally { _suspendEngineeringProfileDraftSync = wasSuspended; }
        return true;
    }

    private ProfileWorkspaceStateDto CaptureEngineeringWorkspaceStateForPersistence()
    {
        NormalizeEngineeringProfileState();
        var state = new ProfileWorkspaceStateDto
        {
            SchemaVersion = ProfileWorkspaceSchemaVersion,
            ActiveProfileId = _engineeringActiveProfileId,
            Profiles = _engineeringProfiles.Select(profile => new EngineeringProfileEntry
            {
                Id = profile.Id,
                Name = profile.Name,
                IconKey = profile.IconKey,
                IconColorKey = profile.IconColorKey,
                IsDesktop = profile.IsDesktop,
                ShortcutEnabled = profile.ShortcutEnabled,
                IsDisabled = profile.IsDisabled,
                MotionProfile = profile.MotionProfile?.CloneValidated() ?? CreateDefaultEngineeringMotionProfile(profile.Name),
                InputMappingProfile = profile.InputMappingProfile?.CloneValidated() ?? CreateDefaultEngineeringInputMappingProfile()
            }).ToList(),
            Applications = _engineeringApplications.Select(app => new EngineeringApplicationEntry
            {
                Id = app.Id,
                DisplayName = app.DisplayName,
                ExecutablePath = app.ExecutablePath,
                ProfileId = app.ProfileId,
                AutoSwitchEnabled = app.AutoSwitchEnabled
            }).ToList(),
            Shortcuts = new EngineeringShortcutState
            {
                RecenterDirection = _engineeringShortcuts.RecenterDirection,
                ShortUp = _engineeringShortcuts.ShortUp,
                ShortRight = _engineeringShortcuts.ShortRight,
                ShortDown = _engineeringShortcuts.ShortDown,
                ShortLeft = _engineeringShortcuts.ShortLeft,
                LongRight = _engineeringShortcuts.LongRight,
                LongDown = _engineeringShortcuts.LongDown,
                LongLeft = _engineeringShortcuts.LongLeft
            }
        };
        ValidateEngineeringWorkspaceResourceBudget(state);
        return state;
    }

    private async Task<EngineeringWorkspaceSaveOutcome> PersistEngineeringWorkspaceDraftAsync(
        ProfileWorkspaceStateDto state,
        long generation,
        bool preservePreviousGood)
    {
        _workspaceWritesInProgress++;
        try
        {
            string json = await Task.Run(() =>
                ProfileSharing.CheckSize(JsonSerializer.Serialize(state, CurrentProfileWorkspaceJsonOptions)));

            return await Task.Run(() =>
            {
                using IDisposable? writeLease = _viewModel.TryEnterGuiWrite();
                if (writeLease is null)
                {
                    return EngineeringWorkspaceSaveOutcome.Superseded;
                }
                _engineeringWorkspacePersistenceGate.Wait();
                try
                {
                    if (generation != Volatile.Read(ref _engineeringWorkspaceSaveGeneration))
                    {
                        return EngineeringWorkspaceSaveOutcome.Superseded;
                    }
                    SafeJsonFile.WriteAtomic(
                        GetEngineeringStatePath(),
                        json,
                        preservePreviousGood);
                    return EngineeringWorkspaceSaveOutcome.Committed;
                }
                finally
                {
                    _engineeringWorkspacePersistenceGate.Release();
                }
            });
        }
        catch (Exception ex)
        {
            _viewModel.ReportEngineeringAutoSaveFailure("配置文件后台自动保存失败：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.AutoSave", "配置文件后台自动保存失败：{0}", WorkspaceErrorDetail(ex)));
            return EngineeringWorkspaceSaveOutcome.Failed;
        }
        finally
        {
            _workspaceWritesInProgress--;
        }
    }

    private enum EngineeringWorkspaceSaveOutcome
    {
        Committed,
        Superseded,
        Failed
    }

    private void RefreshEngineeringProfileUi()
    {
        if (!_profileEngineeringInitialized)
        {
            return;
        }

        string activeName = GetProfileDisplayName(_engineeringActiveProfileId) ?? B3L("Loc.B3.Profile.DesktopAlias", "桌面配置");
        ProfileSelectorCurrentText.Text = activeName;
        ProfileSelectorButton.ToolTip = activeName;
        RebuildProfileNodes();
        RebuildApplicationNodes();
        RefreshProfileSelectorPopupItems();
        RefreshRecenterShortcutChoices();
        Dispatcher.BeginInvoke(RedrawProfileConnections, DispatcherPriority.Loaded);
    }

    private void RefreshProfileEngineeringLocalizedPresentation()
    {
        // Presentation-only rebuild from the existing semantic snapshot. No persistence, activation,
        // binding, order, AutoSwitch, shortcut, or user-name authority is changed here.
        if (!_profileEngineeringInitialized)
        {
            return;
        }
        RefreshEngineeringProfileUi();
        if (_motionInputValidationMessage is not null)
            MotionInputValidationText.Text = _motionInputValidationMessage.Resolve();
        EngineeringProfileEntry? settingsProfile = _profileSettingsTargetId.HasValue
            ? GetProfile(_profileSettingsTargetId.Value)
            : null;
        if (settingsProfile is not null && ProfileSettingsPopup.Visibility == Visibility.Visible)
        {
            RefreshProfileSettingsUi(settingsProfile);
        }
    }

    private string? GetProfileName(Guid profileId)
        => _engineeringProfiles.FirstOrDefault(profile => profile.Id == profileId)?.Name;

    private string? GetProfileDisplayName(Guid profileId)
    {
        EngineeringProfileEntry? profile = GetProfile(profileId);
        return profile is null ? null : GetProfileDisplayName(profile);
    }

    private string GetProfileDisplayName(EngineeringProfileEntry profile) =>
        profile.IsDesktop ? B3L("Loc.B3.Profile.DesktopAlias", "桌面配置") : profile.Name;

    private EngineeringProfileEntry? GetProfile(Guid profileId)
        => _engineeringProfiles.FirstOrDefault(profile => profile.Id == profileId);

    private EngineeringApplicationEntry? GetApplication(Guid appId)
        => _engineeringApplications.FirstOrDefault(app => app.Id == appId);

    private void CaptureInitialEngineeringAutoSwitchForeground()
    {
        // MainWindow is constructed before App.Show(), so this sample preserves the external
        // foreground identity that launched/opened the control panel. That closes the one startup
        // gap where a manual choice made immediately in the GUI could otherwise be undone when
        // returning to the same game.
        ForegroundProcessSnapshot? snapshot = _engineeringForegroundProcessObserver.TryCapture();
        if (!snapshot.HasValue || snapshot.Value.ProcessId == (uint)Environment.ProcessId ||
            !TryNormalizeEngineeringExecutablePath(snapshot.Value.ExecutablePath, out string executablePath))
        {
            return;
        }

        // Seed predecessor identity only. It is deliberately not promoted to stable foreground:
        // the first post-GUI return must still satisfy the ordinary 600ms debounce.
        _engineeringAutoSwitchLastExternalExecutablePath = executablePath;
    }

    private void StartEngineeringAutoSwitchObserver()
    {
        if (_engineeringAutoSwitchStarted || !_profileEngineeringInitialized)
        {
            return;
        }

        _engineeringAutoSwitchTimer.Tick += EngineeringAutoSwitchTimer_Tick;
        _engineeringAutoSwitchStarted = true;
        _engineeringAutoSwitchTimer.Start();
    }

    private void StopEngineeringAutoSwitchObserver()
    {
        if (!_engineeringAutoSwitchStarted)
        {
            return;
        }

        _engineeringAutoSwitchTimer.Stop();
        _engineeringAutoSwitchTimer.Tick -= EngineeringAutoSwitchTimer_Tick;
        _engineeringAutoSwitchStarted = false;
        _engineeringAutoSwitchCandidateExecutablePath = null;
        _engineeringAutoSwitchCandidateSince = DateTimeOffset.MinValue;
    }

    private void EngineeringAutoSwitchTimer_Tick(object? sender, EventArgs e)
    {
        if (_engineeringAutoSwitchEvaluationInProgress || _exitInProgress)
        {
            return;
        }

        _engineeringAutoSwitchEvaluationInProgress = true;
        try
        {
            EvaluateEngineeringAutoSwitch();
        }
        catch
        {
            // Foreground identity is advisory input. Any unexpected observation/policy error
            // must fail closed instead of destabilizing the GUI or guessing a Profile.
        }
        finally
        {
            _engineeringAutoSwitchEvaluationInProgress = false;
        }
    }

    private void EvaluateEngineeringAutoSwitch()
    {
        ForegroundProcessSnapshot? snapshot = _engineeringForegroundProcessObserver.TryCapture();
        if (!snapshot.HasValue)
        {
            ResetEngineeringAutoSwitchCandidate();
            return;
        }

        // Foreground observation is deliberately independent from Runtime activation. Even while
        // another global transaction or a previous AutoSwitch activation is busy, keep advancing
        // the external foreground generation so a finished transaction cannot act on stale intent.
        if (snapshot.Value.ProcessId == (uint)Environment.ProcessId)
        {
            ResetEngineeringAutoSwitchCandidate();
            return;
        }

        if (!TryNormalizeEngineeringExecutablePath(snapshot.Value.ExecutablePath, out string observedPath))
        {
            ResetEngineeringAutoSwitchCandidate();
            return;
        }

        _engineeringAutoSwitchLastExternalExecutablePath = observedPath;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(_engineeringAutoSwitchStableExecutablePath) &&
            EngineeringExecutablePathsEqual(_engineeringAutoSwitchStableExecutablePath, observedPath))
        {
            ResetEngineeringAutoSwitchCandidate();
            // A successful manual intent captured against an as-yet-unstable external app keeps a
            // pending path reservation. If foreground instead returns to the already-stable app,
            // that is a real external change relative to the manual intent, so release it now.
            if (_engineeringAutoSwitchManualOverrideGeneration < 0 &&
                !string.IsNullOrWhiteSpace(_engineeringAutoSwitchManualOverrideExecutablePath) &&
                !EngineeringExecutablePathsEqual(_engineeringAutoSwitchManualOverrideExecutablePath, observedPath))
            {
                ClearEngineeringAutoSwitchManualOverride();
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(_engineeringAutoSwitchCandidateExecutablePath) ||
                !EngineeringExecutablePathsEqual(_engineeringAutoSwitchCandidateExecutablePath, observedPath))
            {
                _engineeringAutoSwitchCandidateExecutablePath = observedPath;
                _engineeringAutoSwitchCandidateSince = now;
                return;
            }

            if (now - _engineeringAutoSwitchCandidateSince < EngineeringAutoSwitchStableDelay)
            {
                return;
            }

            _engineeringAutoSwitchStableExecutablePath = observedPath;
            long stableGeneration = Interlocked.Increment(ref _engineeringAutoSwitchForegroundGeneration);
            if (!string.IsNullOrWhiteSpace(_engineeringAutoSwitchManualOverrideExecutablePath) &&
                EngineeringExecutablePathsEqual(_engineeringAutoSwitchManualOverrideExecutablePath, observedPath))
            {
                // The manual intent was captured while this executable was still inside debounce.
                // Carry that intent into the newly committed generation instead of treating its
                // own stabilization as a later foreground change.
                _engineeringAutoSwitchManualOverrideGeneration = stableGeneration;
            }
            else
            {
                ClearEngineeringAutoSwitchManualOverride();
            }
            ResetEngineeringAutoSwitchCandidate();
            ResetEngineeringAutoSwitchRetry();
        }

        if (string.IsNullOrWhiteSpace(_engineeringAutoSwitchStableExecutablePath) ||
            _engineeringAutoSwitchManualOverrideGeneration == _engineeringAutoSwitchForegroundGeneration)
        {
            return;
        }

        Guid? targetProfileId = ResolveEngineeringAutoSwitchTarget(
            _engineeringApplications,
            _engineeringProfiles,
            _engineeringAutoSwitchStableExecutablePath);
        if (!targetProfileId.HasValue)
        {
            ResetEngineeringAutoSwitchRetry();
            return;
        }

        // Observation never waits for activation. Admission blockers are a Deferred outcome, not a
        // failed switch, and therefore must not consume the five-second real-failure retry budget.
        if (_engineeringAutoSwitchActivationCompletion is not null ||
            IsEngineeringAutoSwitchActivationDeferred())
        {
            return;
        }

        if (_engineeringAutoSwitchRetryProfileId == targetProfileId &&
            _engineeringAutoSwitchRetryGeneration == _engineeringAutoSwitchForegroundGeneration &&
            now < _engineeringAutoSwitchNextRetryAt)
        {
            return;
        }

        StartEngineeringAutoSwitchActivation(
            targetProfileId.Value,
            _engineeringAutoSwitchForegroundGeneration);
    }

    private void StartEngineeringAutoSwitchActivation(Guid targetProfileId, long foregroundGeneration)
    {
        if (_engineeringAutoSwitchActivationCompletion is not null)
        {
            return;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _engineeringAutoSwitchActivationCompletion = completion;
        _ = RunEngineeringAutoSwitchActivationAsync(targetProfileId, foregroundGeneration, completion);
    }

    private async Task RunEngineeringAutoSwitchActivationAsync(
        Guid targetProfileId,
        long foregroundGeneration,
        TaskCompletionSource<bool> completion)
    {
        EngineeringAutoSwitchActivationResult result;
        try
        {
            if (IsEngineeringAutoSwitchActivationDeferred())
            {
                result = EngineeringAutoSwitchActivationResult.Deferred;
            }
            else
            {
                bool switched = await ActivateEngineeringProfileAsync(
                    targetProfileId,
                    EngineeringProfileActivationMode.AutoSwitch,
                    showFailureBanner: false);
                result = ClassifyEngineeringAutoSwitchActivation(
                    switched,
                    !switched && IsEngineeringAutoSwitchActivationDeferred());
            }
        }
        catch
        {
            result = EngineeringAutoSwitchActivationResult.Failed;
        }
        finally
        {
            if (ReferenceEquals(_engineeringAutoSwitchActivationCompletion, completion))
            {
                _engineeringAutoSwitchActivationCompletion = null;
            }
            completion.TrySetResult(true);
        }

        // The foreground may change while the serialized Runtime transaction is in flight. Its
        // result belongs only to the generation that admitted it; never penalize or clear a newer
        // foreground intent with a stale completion.
        if (foregroundGeneration != _engineeringAutoSwitchForegroundGeneration ||
            string.IsNullOrWhiteSpace(_engineeringAutoSwitchStableExecutablePath) ||
            ResolveEngineeringAutoSwitchTarget(
                _engineeringApplications,
                _engineeringProfiles,
                _engineeringAutoSwitchStableExecutablePath) != targetProfileId)
        {
            return;
        }

        if (result == EngineeringAutoSwitchActivationResult.Succeeded)
        {
            ResetEngineeringAutoSwitchRetry();
            return;
        }

        if (!ShouldRetryEngineeringAutoSwitchActivation(result))
        {
            return;
        }

        _engineeringAutoSwitchRetryProfileId = targetProfileId;
        _engineeringAutoSwitchRetryGeneration = foregroundGeneration;
        _engineeringAutoSwitchNextRetryAt = DateTimeOffset.UtcNow + EngineeringAutoSwitchRetryDelay;
    }

    private bool IsEngineeringAutoSwitchActivationDeferred() =>
        IsGlobalGuiTransitionActive ||
        _engineeringProfileReconcilePending ||
        _engineeringProfileReconcileAttemptInProgress ||
        _powerRuntimeSuspended ||
        _powerResumeReconcilePending ||
        !_viewModel.CanCommitEngineeringProfile ||
        IsEngineeringProfileActivationBlockedByMotionTransition();

    private static EngineeringAutoSwitchActivationResult ClassifyEngineeringAutoSwitchActivation(
        bool switched,
        bool deferred) =>
        switched
            ? EngineeringAutoSwitchActivationResult.Succeeded
            : deferred
                ? EngineeringAutoSwitchActivationResult.Deferred
                : EngineeringAutoSwitchActivationResult.Failed;

    private static bool ShouldRetryEngineeringAutoSwitchActivation(
        EngineeringAutoSwitchActivationResult result) =>
        result == EngineeringAutoSwitchActivationResult.Failed;

    private static Guid? ResolveEngineeringAutoSwitchTarget(
        IReadOnlyList<EngineeringApplicationEntry> applications,
        IReadOnlyList<EngineeringProfileEntry> profiles,
        string executablePath)
    {
        var matchingApplications = new List<EngineeringApplicationEntry>();
        foreach (EngineeringApplicationEntry app in applications)
        {
            if (TryNormalizeEngineeringExecutablePath(app.ExecutablePath, out string appPath) &&
                EngineeringExecutablePathsEqual(appPath, executablePath))
            {
                matchingApplications.Add(app);
            }
        }

        // A stable external executable with no Application identity uses the permanent Desktop
        // Profile as the baseline. Ambiguous duplicate identities remain fail-closed.
        if (matchingApplications.Count == 0)
        {
            return DesktopProfileId;
        }

        if (matchingApplications.Count > 1)
        {
            return null;
        }

        EngineeringApplicationEntry match = matchingApplications[0];
        // Merely adding an Application must not pin the previously active Profile. Until it is
        // bound, the permanent Desktop Profile remains the baseline for that executable.
        if (!match.ProfileId.HasValue)
        {
            return DesktopProfileId;
        }

        // An explicit Application-level opt-out remains transparent: it must not be reinterpreted
        // as a request to switch either to Desktop or to the bound Profile.
        if (!match.AutoSwitchEnabled)
        {
            return null;
        }

        EngineeringProfileEntry? profile = profiles.FirstOrDefault(profile => profile.Id == match.ProfileId.Value);
        return profile is not null && !profile.IsDisabled ? profile.Id : null;
    }

    private async Task<bool> ActivateEngineeringProfileFromUserAsync(
        Guid profileId,
        bool showFailureBanner = true)
    {
        // Capture manual ownership at intent time, before waiting behind an already-started
        // AutoSwitch transaction. This prevents debounce or a foreground change during the
        // transaction from rebinding the user's override to the wrong application generation.
        EngineeringAutoSwitchManualIntent manualIntent = CaptureEngineeringAutoSwitchManualIntent();

        // If AutoSwitch already owns the atomic FIX07 transaction, do not cancel it halfway and
        // do not drop the user's hardware/manual intent. Queue the user request directly behind
        // that one AutoSwitch transaction; UserSwitch then becomes authoritative for the
        // captured foreground application only. Other FIX07 owners retain fail-closed behavior.
        Task? activeAutoSwitch = _engineeringAutoSwitchActivationCompletion?.Task;
        if (activeAutoSwitch is not null)
        {
            await activeAutoSwitch;
            if (IsGlobalGuiTransitionActive || _exitInProgress)
            {
                return false;
            }
        }

        bool activated = await ActivateEngineeringProfileAsync(
            profileId,
            EngineeringProfileActivationMode.UserSwitch,
            showFailureBanner);
        if (activated)
        {
            // Commit the captured intent only after the UserSwitch/no-op succeeds. A different
            // stable external app observed in the meantime invalidates the old manual ownership.
            CommitEngineeringAutoSwitchManualOverride(manualIntent);
        }
        return activated;
    }

    private EngineeringAutoSwitchManualIntent CaptureEngineeringAutoSwitchManualIntent()
    {
        string? executablePath = null;
        ForegroundProcessSnapshot? snapshot = _engineeringForegroundProcessObserver.TryCapture();
        if (snapshot.HasValue)
        {
            if (snapshot.Value.ProcessId == (uint)Environment.ProcessId)
            {
                // The control panel is transparent: bind GUI manual intent to the most recently
                // observed external executable, including one that is still inside debounce.
                executablePath = _engineeringAutoSwitchLastExternalExecutablePath ??
                                 _engineeringAutoSwitchStableExecutablePath;
            }
            else if (TryNormalizeEngineeringExecutablePath(snapshot.Value.ExecutablePath, out string observedPath))
            {
                executablePath = observedPath;
                _engineeringAutoSwitchLastExternalExecutablePath = observedPath;
            }
        }

        bool wasStable = !string.IsNullOrWhiteSpace(executablePath) &&
                         !string.IsNullOrWhiteSpace(_engineeringAutoSwitchStableExecutablePath) &&
                         EngineeringExecutablePathsEqual(executablePath, _engineeringAutoSwitchStableExecutablePath);
        return new EngineeringAutoSwitchManualIntent(
            executablePath,
            _engineeringAutoSwitchForegroundGeneration,
            wasStable);
    }

    private void CommitEngineeringAutoSwitchManualOverride(EngineeringAutoSwitchManualIntent intent)
    {
        if (string.IsNullOrWhiteSpace(intent.ExecutablePath))
        {
            return;
        }

        long currentGeneration = _engineeringAutoSwitchForegroundGeneration;
        bool stableMatchesIntent = !string.IsNullOrWhiteSpace(_engineeringAutoSwitchStableExecutablePath) &&
                                   EngineeringExecutablePathsEqual(
                                       _engineeringAutoSwitchStableExecutablePath,
                                       intent.ExecutablePath);

        if (intent.ExecutableWasStableAtCapture)
        {
            // Once an already-stable foreground changes, even a later return to the same EXE is a
            // new generation and must not resurrect an older manual override.
            if (currentGeneration != intent.ForegroundGeneration || !stableMatchesIntent)
            {
                return;
            }

            _engineeringAutoSwitchManualOverrideExecutablePath = intent.ExecutablePath;
            _engineeringAutoSwitchManualOverrideGeneration = currentGeneration;
            return;
        }

        if (currentGeneration == intent.ForegroundGeneration)
        {
            // The intent occurred while this executable was still being debounced. Keep a pending
            // path reservation; EvaluateEngineeringAutoSwitch promotes it only if that same
            // executable becomes the next stable external foreground.
            _engineeringAutoSwitchManualOverrideExecutablePath = intent.ExecutablePath;
            _engineeringAutoSwitchManualOverrideGeneration = stableMatchesIntent ? currentGeneration : -1;
            return;
        }

        if (currentGeneration == intent.ForegroundGeneration + 1 && stableMatchesIntent)
        {
            _engineeringAutoSwitchManualOverrideExecutablePath = intent.ExecutablePath;
            _engineeringAutoSwitchManualOverrideGeneration = currentGeneration;
        }
    }

    private void ClearEngineeringAutoSwitchManualOverride()
    {
        _engineeringAutoSwitchManualOverrideExecutablePath = null;
        _engineeringAutoSwitchManualOverrideGeneration = -1;
    }

    private void ResetEngineeringAutoSwitchCandidate()
    {
        _engineeringAutoSwitchCandidateExecutablePath = null;
        _engineeringAutoSwitchCandidateSince = DateTimeOffset.MinValue;
    }

    private void ResetEngineeringAutoSwitchRetry()
    {
        _engineeringAutoSwitchRetryProfileId = null;
        _engineeringAutoSwitchRetryGeneration = -1;
        _engineeringAutoSwitchNextRetryAt = DateTimeOffset.MinValue;
    }

    private static bool TryNormalizeEngineeringExecutablePath(string? executablePath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        try
        {
            string trimmedPath = executablePath.Trim();
            if (!IoPath.IsPathFullyQualified(trimmedPath))
            {
                return false;
            }

            normalizedPath = IoPath.GetFullPath(trimmedPath);
            return !string.IsNullOrWhiteSpace(normalizedPath);
        }
        catch
        {
            return false;
        }
    }

    private static bool EngineeringExecutablePathsEqual(string left, string right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool SetApplicationProfileBinding(EngineeringApplicationEntry app, Guid? profileId)
    {
        if (app.ProfileId == profileId)
        {
            if (!profileId.HasValue)
            {
                app.AutoSwitchEnabled = false;
            }
            return false;
        }

        app.ProfileId = profileId;
        // Binding or re-binding establishes an Application-level automatic switching relationship
        // by default. Unbinding clears that authority; an explicit user opt-out is preserved when
        // the binding itself does not change.
        app.AutoSwitchEnabled = profileId.HasValue;
        return true;
    }

    private WpfBrush UiBrush(string resourceKey)
        => (WpfBrush)FindResource(resourceKey);

    private WpfBrush GetProfileIconBackgroundBrush(EngineeringProfileEntry profile)
    {
        if (profile.IsDesktop)
        {
            return UiBrush("MutedBrush");
        }

        string key = string.IsNullOrWhiteSpace(profile.IconColorKey) ? DefaultProfileColorKey : profile.IconColorKey;
        var definition = ProfileColorLibrary.FirstOrDefault(color => color.Key.Equals(key, StringComparison.Ordinal))
            ?? ProfileColorLibrary[0];
        return new SolidColorBrush((Color)WpfColorConverter.ConvertFromString(definition.Hex));
    }

    private Border CreateProfileIcon(EngineeringProfileEntry profile, double size = 28)
    {
        var background = (SolidColorBrush)GetProfileIconBackgroundBrush(profile);
        static double Linear(byte value)
        {
            double s = value / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        Color color = background.Color;
        double luminance = 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        WpfBrush foreground = profile.IsDesktop ? ThemePalette.Brush("DesktopIconTextBrush")
            : luminance > 0.179 ? Brushes.Black : Brushes.White;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size >= 34 ? 12 : 8),
            Background = background,
            VerticalAlignment = VerticalAlignment.Center,
            Child = profile.IsDesktop
                ? new TextBlock
                {
                    Text = "⌂",
                    FontFamily = new WpfFontFamily("Segoe UI Symbol"),
                    Foreground = foreground,
                    FontWeight = FontWeights.Bold,
                    FontSize = size >= 34 ? 17 : 13,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                }
                : new TextBlock
                {
                    Text = GetProfileNameInitial(profile.Name),
                    Foreground = foreground,
                    FontWeight = FontWeights.Bold,
                    FontSize = size >= 34 ? 16.5 : 12.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                }
        };
    }

    private static string GetProfileNameInitial(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return "P";
        }

        char first = trimmed[0];
        if (first <= 0x7F)
        {
            return char.IsLetter(first)
                ? char.ToUpperInvariant(first).ToString()
                : first.ToString();
        }

        if (first >= '\u4E00' && first <= '\u9FFF' && TryGetPinyinInitial(first, out char pinyinInitial))
        {
            return pinyinInitial.ToString();
        }

        string upper = first.ToString().ToUpperInvariant();
        return string.IsNullOrWhiteSpace(upper) ? "P" : upper;
    }

    private static bool TryGetPinyinInitial(char value, out char initial)
    {
        initial = default;
        var buffer = new byte[4];
        string text = value.ToString();
        int length;
        try
        {
            length = WideCharToMultiByte(936, 0, text, text.Length, buffer, buffer.Length, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            return false;
        }

        if (length < 2 || buffer[0] < 0x80)
        {
            return false;
        }

        int code = buffer[0] * 256 + buffer[1] - 65536;
        for (int index = PinyinInitialCodeBoundaries.Length - 1; index >= 0; index--)
        {
            if (code >= PinyinInitialCodeBoundaries[index])
            {
                initial = PinyinInitialLetters[index];
                return true;
            }
        }

        return false;
    }

    private void RebuildProfileNodes()
    {
        ProfileNodesPanel.Children.Clear();
        _engineeringProfileNodeElements.Clear();

        foreach (var profile in _engineeringProfiles)
        {
            Border node = CreateProfileNode(profile);
            ProfileNodesPanel.Children.Add(node);
            _engineeringProfileNodeElements[profile.Id] = node;
        }

        if (_engineeringProfiles.Count == 0)
        {
            ProfileNodesPanel.Children.Add(CreateEmptyHint(B3L("Loc.B3.Profile.EmptyProfiles", "暂无配置")));
        }
    }

    private Border CreateProfileNode(EngineeringProfileEntry profile)
    {
        bool active = profile.Id == _engineeringActiveProfileId;
        var nodeRef = new ProfileWorkspaceNodeRef(true, profile.Id);
        var root = new Border
        {
            Tag = nodeRef,
            Background = active ? ThemePalette.Brush("AccentSurfaceBrush") : ThemePalette.Brush("PanelBackground"),
            BorderBrush = active ? UiBrush("PrimaryBrush") : UiBrush("BorderBrush"),
            BorderThickness = new Thickness(active ? 1.4 : 1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 14),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            MinHeight = 68,
            Opacity = profile.IsDisabled ? 0.62 : 1.0
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (!profile.IsDesktop)
        {
            var handle = CreateReorderHandle(nodeRef);
            Grid.SetColumn(handle, 0);
            grid.Children.Add(handle);
        }

        var icon = CreateProfileIcon(profile);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        var textStack = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(textStack, 2);
        textStack.Children.Add(new TextBlock
        {
            Text = GetProfileDisplayName(profile),
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 13.5
        });
        textStack.Children.Add(new TextBlock
        {
            Text = profile.IsDisabled
                ? B3L("Loc.B3.Profile.Disabled", "已禁用")
                : profile.IsDesktop ? B3L("Loc.B3.Profile.SystemDesktopAnchor", "系统桌面锚点") : GetProfileAssociationSummary(profile.Id),
            Foreground = UiBrush("MutedBrush"),
            FontSize = 10.5,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        grid.Children.Add(textStack);

        var statusStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        if (active)
        {
            statusStack.Children.Add(new Border
            {
                Background = ThemePalette.Brush("AccentSurfaceBrush"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = new TextBlock
                {
                    Text = B3L("Loc.B3.Profile.Active", "当前使用"),
                    Foreground = ThemePalette.Brush("AccentTextBrush"),
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            });
        }
        statusStack.Children.Add(new TextBlock
        {
            Text = GetProfileShortcutCardText(profile),
            Foreground = UiBrush("TextBrush"),
            FontSize = 8.5,
            Margin = new Thickness(0, active ? 3 : 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 112,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        Grid.SetColumn(statusStack, 3);
        grid.Children.Add(statusStack);

        root.Child = grid;
        AttachProfileWorkspaceNodeEvents(root);
        return root;
    }

    private string GetProfileShortcutCardText(EngineeringProfileEntry profile)
    {
        if (profile.IsDesktop)
        {
            return B3L("Loc.B3.Profile.Shortcut.Desktop", "M + 长按方向键 ↑");
        }

        var assignment = GetShortcutAssignment(profile.Id);
        if (!profile.ShortcutEnabled)
        {
            return B3L("Loc.B3.Profile.Shortcut.Disabled", "未启用快捷键");
        }

        return assignment.HasValue
            ? B3LF("Loc.B3.Profile.Shortcut.Assigned", $"M + {assignment.Value.ModeText}方向键 {assignment.Value.Direction}")
            : B3L("Loc.B3.Profile.Shortcut.Unselected", "M + 未选择快捷键");
    }

    private string GetProfileAssociationSummary(Guid profileId)
    {
        int count = _engineeringApplications.Count(app => app.ProfileId == profileId);
        return count == 0 ? B3L("Loc.B3.Profile.Association.None", "未关联软件") : B3LF("Loc.B3.Profile.Association.Count", $"已关联 {count} 个软件");
    }

    private void RebuildApplicationNodes()
    {
        ApplicationNodesPanel.Children.Clear();
        _engineeringApplicationNodeElements.Clear();

        foreach (var app in _engineeringApplications)
        {
            Border node = CreateApplicationNode(app);
            ApplicationNodesPanel.Children.Add(node);
            _engineeringApplicationNodeElements[app.Id] = node;
        }

        if (_engineeringApplications.Count == 0)
        {
            ApplicationNodesPanel.Children.Add(CreateEmptyHint(B3L("Loc.B3.Profile.EmptyApplications", "尚未添加游戏或软件")));
        }
    }

    private Border CreateApplicationNode(EngineeringApplicationEntry app)
    {
        var nodeRef = new ProfileWorkspaceNodeRef(false, app.Id);
        var root = new Border
        {
            Tag = nodeRef,
            Background = ThemePalette.Brush("PanelBackground"),
            BorderBrush = UiBrush("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 14),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            MinHeight = 68
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var handle = CreateReorderHandle(nodeRef);
        Grid.SetColumn(handle, 0);
        grid.Children.Add(handle);

        FrameworkElement iconElement = CreateApplicationIcon(app.ExecutablePath);
        iconElement.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(iconElement, 1);
        grid.Children.Add(iconElement);

        var textStack = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(textStack, 2);
        textStack.Children.Add(new TextBlock
        {
            Text = app.DisplayName,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(app.ExecutablePath) ? B3L("Loc.B3.Profile.ExeNotFound", "未定位 EXE") : IoPath.GetFileName(app.ExecutablePath),
            Foreground = UiBrush("MutedBrush"),
            FontSize = 10.5,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        string boundName = app.ProfileId.HasValue ? GetProfileDisplayName(app.ProfileId.Value) ?? B3L("Loc.B3.Profile.Unknown", "未知配置") : B3L("Loc.B3.Profile.Unbound", "未绑定配置");
        textStack.Children.Add(new TextBlock
        {
            Text = boundName,
            Foreground = app.ProfileId.HasValue ? ThemePalette.Brush("AccentTextBrush") : UiBrush("MutedBrush"),
            FontSize = 10.5,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        grid.Children.Add(textStack);

        root.Child = grid;
        AttachProfileWorkspaceNodeEvents(root);
        return root;
    }

    private Border CreateReorderHandle(ProfileWorkspaceNodeRef nodeRef)
    {
        var visual = new Border
        {
            Width = 6,
            Height = 34,
            CornerRadius = new CornerRadius(2),
            Background = UiBrush("MutedBrush"),
            Opacity = 0.42,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var handle = new Border
        {
            Tag = new ProfileReorderHandleRef(nodeRef),
            Width = 24,
            Height = 46,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.SizeNS,
            ToolTip = B3L("Loc.B3.Profile.DragReorder", "拖拽排序"),
            Child = visual
        };
        handle.MouseEnter += (_, _) =>
        {
            visual.Background = UiBrush("PrimaryBrush");
            visual.Opacity = 0.62;
        };
        handle.MouseLeave += (_, _) =>
        {
            if (!_profileReorderDragStarted)
            {
                visual.Background = UiBrush("MutedBrush");
                visual.Opacity = 0.42;
            }
        };
        handle.PreviewMouseLeftButtonDown += ProfileReorderHandle_PreviewMouseLeftButtonDown;
        handle.PreviewMouseMove += ProfileReorderHandle_PreviewMouseMove;
        handle.PreviewMouseLeftButtonUp += ProfileReorderHandle_PreviewMouseLeftButtonUp;
        return handle;
    }

    private static Border? GetReorderHandleVisual(Border handle)
        => handle.Child as Border;

    private FrameworkElement CreateApplicationIcon(string executablePath)
    {
        try
        {
            if (File.Exists(executablePath))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(executablePath);
                if (icon is not null)
                {
                    BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                        icon.Handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(28, 28));
                    source.Freeze();
                    return new Image { Source = source, Width = 28, Height = 28, Stretch = Stretch.Uniform };
                }
            }
        }
        catch
        {
        }

        return new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = ThemePalette.Brush("InsetBrush"),
            Child = new TextBlock
            {
                Text = "▣",
                Foreground = UiBrush("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.SemiBold
            }
        };
    }

    private Border CreateEmptyHint(string text)
        => new()
        {
            Background = ThemePalette.Brush("InsetBrush"),
            BorderBrush = UiBrush("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 18, 14, 18),
            Child = new TextBlock
            {
                Text = text,
                Foreground = UiBrush("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                FontSize = 11.5
            }
        };

    private void AttachProfileWorkspaceNodeEvents(Border node)
    {
        node.PreviewMouseLeftButtonDown += ProfileNode_PreviewMouseLeftButtonDown;
        node.PreviewMouseMove += ProfileNode_PreviewMouseMove;
        node.PreviewMouseLeftButtonUp += ProfileNode_PreviewMouseLeftButtonUp;
        node.PreviewMouseUp += ProfileNode_PreviewMouseUp;
        node.MouseRightButtonUp += ProfileNode_MouseRightButtonUp;
        node.DragEnter += ProfileNode_DragEnter;
        node.DragOver += ProfileNode_DragOver;
        node.DragLeave += ProfileNode_DragLeave;
        node.Drop += ProfileNode_Drop;
    }

    private static bool IsReorderHandleSource(DependencyObject source, Border node)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, node))
        {
            if (current is FrameworkElement element && element.Tag is ProfileReorderHandleRef)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void ProfileNode_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
        if (sender is not Border node || node.Tag is not ProfileWorkspaceNodeRef nodeRef)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsReorderHandleSource(source, node))
        {
            return;
        }

        CloseProfileRelationPopup();
        HideProfileEngineeringFlyout(ProfileContextPopup);
        _profilePointerNode = nodeRef;
        _profilePointerDownPoint = e.GetPosition(node);
        _profilePointerDownAt = DateTimeOffset.UtcNow;
        _profileDragStarted = false;
        node.CaptureMouse();
    }

    private void ProfileNode_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_profilePointerNode is null || e.LeftButton != MouseButtonState.Pressed || sender is not Border node)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsReorderHandleSource(source, node))
        {
            return;
        }

        if (node.Tag is not ProfileWorkspaceNodeRef nodeRef || nodeRef != _profilePointerNode)
        {
            return;
        }

        Point current = e.GetPosition(node);
        Vector delta = current - _profilePointerDownPoint;
        if (Math.Abs(delta.X) < 5 && Math.Abs(delta.Y) < 5)
        {
            return;
        }

        if (DateTimeOffset.UtcNow - _profilePointerDownAt < ProfileDragHoldDelay)
        {
            return;
        }

        _profileDragStarted = true;
        if (node.IsMouseCaptured)
        {
            node.ReleaseMouseCapture();
        }

        var data = new DataObject(ProfileDragDataFormat, nodeRef);
        try
        {
            DragDrop.DoDragDrop(node, data, DragDropEffects.Link);
        }
        finally
        {
            RemoveProfileDragPreview();
            _profilePointerNode = null;
        }
    }

    private async void ProfileNode_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border node || node.Tag is not ProfileWorkspaceNodeRef nodeRef)
        {
            _profilePointerNode = null;
            return;
        }

        if (e.OriginalSource is DependencyObject source && IsReorderHandleSource(source, node))
        {
            return;
        }

        if (node.IsMouseCaptured)
        {
            node.ReleaseMouseCapture();
        }

        if (!_profileDragStarted && _profilePointerNode == nodeRef)
        {
            e.Handled = true;
            if (nodeRef.IsProfile)
            {
                await ActivateEngineeringProfileFromUserAsync(nodeRef.Id);
            }
            else
            {
                OpenProfileRelationPopup(node, nodeRef);
            }
        }

        _profilePointerNode = null;
        _profileDragStarted = false;
    }

    private void ProfileNode_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not Border node ||
            node.Tag is not ProfileWorkspaceNodeRef nodeRef || !nodeRef.IsProfile)
        {
            return;
        }

        if (node.IsMouseCaptured)
        {
            node.ReleaseMouseCapture();
        }
        _profilePointerNode = null;
        _profileDragStarted = false;
        OpenProfileRelationPopup(node, nodeRef);
        e.Handled = true;
    }

    private void ProfileReorderHandle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border handle || handle.Tag is not ProfileReorderHandleRef handleRef)
        {
            return;
        }

        CloseProfileRelationPopup();
        HideProfileEngineeringFlyout(ProfileContextPopup);
        _profilePointerNode = null;
        _profileDragStarted = false;
        _profileReorderPointerNode = handleRef.Node;
        _profileReorderDownPoint = e.GetPosition(handle);
        _profileReorderDragStarted = false;
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void ProfileReorderHandle_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Border handle || handle.Tag is not ProfileReorderHandleRef handleRef ||
            _profileReorderPointerNode != handleRef.Node || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point current = e.GetPosition(handle);
        Vector delta = current - _profileReorderDownPoint;
        if (Math.Abs(delta.X) < 4 && Math.Abs(delta.Y) < 4)
        {
            return;
        }

        _profileReorderDragStarted = true;
        if (handle.IsMouseCaptured)
        {
            handle.ReleaseMouseCapture();
        }
        if (GetReorderHandleVisual(handle) is Border activeHandleVisual)
        {
            activeHandleVisual.Background = UiBrush("PrimaryBrush");
            activeHandleVisual.Opacity = 0.72;
        }

        var data = new DataObject(ProfileReorderDataFormat, handleRef.Node);
        try
        {
            DragDrop.DoDragDrop(handle, data, DragDropEffects.Move);
        }
        finally
        {
            _profileReorderPointerNode = null;
            _profileReorderDragStarted = false;
            RemoveProfileReorderPreview();
            if (GetReorderHandleVisual(handle) is Border restoredHandleVisual)
            {
                restoredHandleVisual.Background = UiBrush("MutedBrush");
                restoredHandleVisual.Opacity = 0.42;
            }
        }
        e.Handled = true;
    }

    private void ProfileReorderHandle_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border handle && handle.IsMouseCaptured)
        {
            handle.ReleaseMouseCapture();
        }
        _profileReorderPointerNode = null;
        _profileReorderDragStarted = false;
        e.Handled = true;
    }

    private void ProfileNode_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
        if (sender is not Border node || node.Tag is not ProfileWorkspaceNodeRef nodeRef)
        {
            return;
        }

        if (node.IsMouseCaptured)
        {
            node.ReleaseMouseCapture();
        }
        _profilePointerNode = null;
        _profileDragStarted = false;
        CloseProfileRelationPopup();
        Point screenPoint = node.PointToScreen(e.GetPosition(node));
        if (nodeRef.IsProfile)
        {
            OpenProfileContextMenu(nodeRef.Id, node, screenPoint);
        }
        else
        {
            OpenApplicationContextMenu(nodeRef.Id, screenPoint);
        }
        e.Handled = true;
    }

    private void OpenProfileContextMenu(Guid profileId, FrameworkElement node, Point screenPoint)
    {
        var profile = GetProfile(profileId);
        if (profile is null)
        {
            return;
        }

        ProfileContextPopup.Width = 190;
        ProfileContextItemsPanel.Children.Clear();
        AddContextFlyoutButton(B3L("Loc.B3.Profile.Context.OpenMenu", "打开配置菜单"), () => OpenProfileSettings(profile));
        AddContextFlyoutSeparator();
        AddContextFlyoutButton(B3L("Loc.B3.Profile.Context.Rename", "重命名"), () => OpenProfileEditor(node, profile, rename: true));
        AddContextFlyoutAsyncButton(B3L("Loc.B3.Profile.Context.Copy", "复制"), () => CopyEngineeringProfileAsync(profile));
        AddContextFlyoutButton(B3L("Loc.Share.Profile.Export", "导出配置"), () => ExportSharedProfile(profile));
        if (!profile.IsDesktop)
        {
            AddContextFlyoutSeparator();
            AddContextFlyoutAsyncButton(B3L("Loc.B3.Profile.Context.DeleteProfile", "删除配置"), () => DeleteEngineeringProfileAsync(profile), danger: true);
        }
        ShowProfileEngineeringFlyoutAtScreenPoint(ProfileContextPopup, screenPoint);
    }

    private void OpenApplicationContextMenu(Guid appId, Point screenPoint)
    {
        var app = GetApplication(appId);
        if (app is null)
        {
            return;
        }

        ProfileContextPopup.Width = 230;
        ProfileContextItemsPanel.Children.Clear();
        AddContextFlyoutButton(B3L("Loc.B3.Profile.Context.ReselectProgram", "重新选择程序"), () => ReselectEngineeringApplication(app));
        AddContextFlyoutButton(B3L("Loc.B3.Profile.Context.OpenFileLocation", "打开文件位置"), () => OpenEngineeringApplicationLocation(app), enabled: File.Exists(app.ExecutablePath));
        AddContextFlyoutSeparator();
        AddContextFlyoutButton(B3L("Loc.B3.Profile.Context.DeleteApplication", "删除软件"), () => DeleteEngineeringApplication(app), danger: true);
        AddContextFlyoutSeparator();
        AddContextFlyoutCheckBoxButton(
            B3L("Loc.B3.Profile.Context.EnableAutoSwitch", "启用自动配置文件切换"),
            app.AutoSwitchEnabled,
            app.ProfileId.HasValue,
            isChecked =>
            {
                app.AutoSwitchEnabled = app.ProfileId.HasValue && isChecked;
                SaveEngineeringProfileState();
                RefreshEngineeringProfileUi();
            });
        ShowProfileEngineeringFlyoutAtScreenPoint(ProfileContextPopup, screenPoint);
    }

    private void AddContextFlyoutSeparator()
    {
        ProfileContextItemsPanel.Children.Add(new Border
        {
            Height = 1,
            Background = UiBrush("BorderBrush"),
            Margin = new Thickness(6, 5, 6, 5)
        });
    }

    private void AddContextFlyoutButton(string text, Action action, bool enabled = true, bool danger = false)
    {
        var button = new Button
        {
            Style = (System.Windows.Style)FindResource("ButtonBaseStyle"),
            Content = text,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            MinHeight = 36,
            Padding = new Thickness(12, 7, 12, 7),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsEnabled = enabled,
            Foreground = danger ? UiBrush("DangerBrush") : UiBrush("TextBrush")
        };
        button.Click += (_, _) =>
        {
            HideProfileEngineeringFlyout(ProfileContextPopup);
            action();
        };
        ProfileContextItemsPanel.Children.Add(button);
    }

    private void AddContextFlyoutAsyncButton(string text, Func<Task> action, bool enabled = true, bool danger = false)
    {
        var button = new Button
        {
            Style = (System.Windows.Style)FindResource("ButtonBaseStyle"),
            Content = text,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            MinHeight = 36,
            Padding = new Thickness(12, 7, 12, 7),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsEnabled = enabled,
            Foreground = danger ? UiBrush("DangerBrush") : UiBrush("TextBrush")
        };
        button.Click += async (_, _) =>
        {
            HideProfileEngineeringFlyout(ProfileContextPopup);
            await action();
        };
        ProfileContextItemsPanel.Children.Add(button);
    }

    private void AddContextFlyoutCheckBoxButton(string text, bool isChecked, bool enabled, Action<bool> changed)
    {
        var check = new CheckBox
        {
            IsChecked = enabled && isChecked,
            IsHitTestVisible = false,
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        var label = new TextBlock
        {
            Text = text,
            Foreground = enabled ? UiBrush("TextBrush") : UiBrush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var content = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(check);
        content.Children.Add(label);

        var button = new Button
        {
            Style = (System.Windows.Style)FindResource("ButtonBaseStyle"),
            Content = content,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            MinHeight = 36,
            Padding = new Thickness(12, 7, 12, 7),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsEnabled = enabled,
            Foreground = enabled ? UiBrush("TextBrush") : UiBrush("MutedBrush"),
            ToolTip = enabled ? null : B3L("Loc.B3.Profile.BindFirst", "请先为该软件绑定配置文件")
        };
        button.Click += (_, _) =>
        {
            bool next = check.IsChecked != true;
            HideProfileEngineeringFlyout(ProfileContextPopup);
            changed(next);
        };
        ProfileContextItemsPanel.Children.Add(button);
    }

    private static bool IsDesktopProfileNode(ProfileWorkspaceNodeRef nodeRef)
        => nodeRef.IsProfile && nodeRef.Id == DesktopProfileId;

    private static bool CanReorderWorkspaceNodes(ProfileWorkspaceNodeRef source, ProfileWorkspaceNodeRef target)
        => source.IsProfile == target.IsProfile && source.Id != target.Id && !IsDesktopProfileNode(source);

    private static bool ResolveReorderInsertAfter(ProfileWorkspaceNodeRef target, double pointerY, double targetHeight)
        => IsDesktopProfileNode(target) || pointerY >= targetHeight / 2.0;

    private void DrawProfileReorderPreview(Border target, ProfileWorkspaceNodeRef source, ProfileWorkspaceNodeRef targetRef, bool insertAfter)
    {
        RemoveProfileReorderPreview();
        if (!CanReorderWorkspaceNodes(source, targetRef))
        {
            return;
        }

        Point origin = target.TranslatePoint(new Point(0, 0), ProfileConnectorCanvas);
        const double previewHeight = 10;
        double top = insertAfter
            ? origin.Y + target.ActualHeight + 2
            : origin.Y - previewHeight - 2;
        _profileReorderPreviewBorder = new Border
        {
            Width = Math.Max(24, target.ActualWidth),
            Height = previewHeight,
            Background = ThemePalette.Brush("AccentSurfaceBrush"),
            BorderBrush = UiBrush("PrimaryBrush"),
            BorderThickness = new Thickness(1.4),
            CornerRadius = new CornerRadius(12),
            Opacity = 0.96,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_profileReorderPreviewBorder, origin.X);
        Canvas.SetTop(_profileReorderPreviewBorder, Math.Max(0, top));
        ProfileConnectorCanvas.Children.Add(_profileReorderPreviewBorder);
    }

    private void RemoveProfileReorderPreview()
    {
        if (_profileReorderPreviewBorder is null)
        {
            return;
        }

        ProfileConnectorCanvas.Children.Remove(_profileReorderPreviewBorder);
        _profileReorderPreviewBorder = null;
    }

    private void ProfileNode_DragEnter(object sender, DragEventArgs e)
    {
        if (sender is not Border target || target.Tag is not ProfileWorkspaceNodeRef targetRef)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        if (TryGetProfileReorderDrag(e.Data, out var reorderSource))
        {
            if (!CanReorderWorkspaceNodes(reorderSource, targetRef))
            {
                RemoveProfileReorderPreview();
                e.Effects = DragDropEffects.None;
                return;
            }
            bool insertAfter = ResolveReorderInsertAfter(targetRef, e.GetPosition(target).Y, target.ActualHeight);
            DrawProfileReorderPreview(target, reorderSource, targetRef, insertAfter);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (!TryGetProfileDrag(e.Data, out var source) || source.IsProfile == targetRef.IsProfile)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        target.BorderBrush = UiBrush("PrimaryBrush");
        target.BorderThickness = new Thickness(1.7);
        e.Effects = DragDropEffects.Link;
        e.Handled = true;
    }

    private void ProfileNode_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not Border target || target.Tag is not ProfileWorkspaceNodeRef targetRef)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        if (TryGetProfileReorderDrag(e.Data, out var reorderSource))
        {
            if (CanReorderWorkspaceNodes(reorderSource, targetRef))
            {
                bool insertAfter = ResolveReorderInsertAfter(targetRef, e.GetPosition(target).Y, target.ActualHeight);
                DrawProfileReorderPreview(target, reorderSource, targetRef, insertAfter);
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                RemoveProfileReorderPreview();
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
            return;
        }

        if (!TryGetProfileDrag(e.Data, out var source) || source.IsProfile == targetRef.IsProfile)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Link;
        e.Handled = true;
    }

    private void ProfileNode_DragLeave(object sender, DragEventArgs e)
    {
        if (TryGetProfileReorderDrag(e.Data, out _))
        {
            RemoveProfileReorderPreview();
            return;
        }

        if (sender is Border target)
        {
            RestoreEngineeringNodeBorder(target);
        }
    }

    private void ProfileNode_Drop(object sender, DragEventArgs e)
    {
        RemoveProfileDragPreview();
        if (sender is not Border target || target.Tag is not ProfileWorkspaceNodeRef targetRef)
        {
            return;
        }

        RestoreEngineeringNodeBorder(target);
        if (TryGetProfileReorderDrag(e.Data, out var reorderSource))
        {
            RemoveProfileReorderPreview();
            if (CanReorderWorkspaceNodes(reorderSource, targetRef))
            {
                bool insertAfter = ResolveReorderInsertAfter(targetRef, e.GetPosition(target).Y, target.ActualHeight);
                MoveEngineeringWorkspaceNode(reorderSource, targetRef, insertAfter);
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
            return;
        }

        if (!TryGetProfileDrag(e.Data, out var source) || source.IsProfile == targetRef.IsProfile)
        {
            return;
        }

        Guid profileId = source.IsProfile ? source.Id : targetRef.Id;
        Guid appId = source.IsProfile ? targetRef.Id : source.Id;
        var app = GetApplication(appId);
        var profile = GetProfile(profileId);
        if (app is null || profile is null || profile.IsDisabled)
        {
            return;
        }

        if (app.ProfileId.HasValue)
        {
            if (app.ProfileId.Value == profileId)
            {
                e.Handled = true;
                return;
            }

            string previousName = GetProfileDisplayName(app.ProfileId.Value) ?? B3L("Loc.B3.Profile.OtherProfile", "其他配置文件");
            bool confirmed = SimpleYesNoDialog.Show(
                this,
                B3LF("Loc.B3.Profile.RebindQuestion", $"是否将『{app.DisplayName}』从『{previousName}』改绑到『{GetProfileDisplayName(profile)}』？"));
            if (!confirmed)
            {
                e.Handled = true;
                return;
            }
        }

        SetApplicationProfileBinding(app, profileId);
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
        e.Handled = true;
    }

    private static bool TryGetProfileDrag(IDataObject data, out ProfileWorkspaceNodeRef nodeRef)
    {
        nodeRef = null!;
        if (!data.GetDataPresent(ProfileDragDataFormat))
        {
            return false;
        }

        if (data.GetData(ProfileDragDataFormat) is not ProfileWorkspaceNodeRef payload)
        {
            return false;
        }

        nodeRef = payload;
        return true;
    }

    private static bool TryGetProfileReorderDrag(IDataObject data, out ProfileWorkspaceNodeRef nodeRef)
    {
        nodeRef = null!;
        if (!data.GetDataPresent(ProfileReorderDataFormat))
        {
            return false;
        }

        if (data.GetData(ProfileReorderDataFormat) is not ProfileWorkspaceNodeRef payload)
        {
            return false;
        }

        nodeRef = payload;
        return true;
    }

    private void MoveEngineeringWorkspaceNode(ProfileWorkspaceNodeRef source, ProfileWorkspaceNodeRef target, bool insertAfter)
    {
        if (!CanReorderWorkspaceNodes(source, target))
        {
            return;
        }

        if (source.IsProfile)
        {
            int sourceIndex = _engineeringProfiles.FindIndex(profile => profile.Id == source.Id);
            int targetIndex = _engineeringProfiles.FindIndex(profile => profile.Id == target.Id);
            if (sourceIndex < 0 || targetIndex < 0)
            {
                return;
            }
            var item = _engineeringProfiles[sourceIndex];
            _engineeringProfiles.RemoveAt(sourceIndex);
            targetIndex = _engineeringProfiles.FindIndex(profile => profile.Id == target.Id);
            if (target.Id == DesktopProfileId)
            {
                insertAfter = true;
            }
            if (insertAfter)
            {
                targetIndex++;
            }
            _engineeringProfiles.Insert(Math.Clamp(targetIndex, 0, _engineeringProfiles.Count), item);
        }
        else
        {
            int sourceIndex = _engineeringApplications.FindIndex(app => app.Id == source.Id);
            int targetIndex = _engineeringApplications.FindIndex(app => app.Id == target.Id);
            if (sourceIndex < 0 || targetIndex < 0)
            {
                return;
            }
            var item = _engineeringApplications[sourceIndex];
            _engineeringApplications.RemoveAt(sourceIndex);
            targetIndex = _engineeringApplications.FindIndex(app => app.Id == target.Id);
            if (insertAfter)
            {
                targetIndex++;
            }
            _engineeringApplications.Insert(Math.Clamp(targetIndex, 0, _engineeringApplications.Count), item);
        }

        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
    }

    private void RestoreEngineeringNodeBorder(Border target)
    {
        if (target.Tag is not ProfileWorkspaceNodeRef nodeRef)
        {
            return;
        }

        bool activeProfile = nodeRef.IsProfile && nodeRef.Id == _engineeringActiveProfileId;
        target.BorderBrush = activeProfile ? UiBrush("PrimaryBrush") : UiBrush("BorderBrush");
        target.BorderThickness = new Thickness(activeProfile ? 1.4 : 1);
    }

    private void ProfileWorkspaceSurface_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (TryGetProfileReorderDrag(e.Data, out _))
        {
            RemoveProfileDragPreview();
            RemoveProfileReorderPreview();
            e.Effects = DragDropEffects.Move;
            return;
        }

        if (!TryGetProfileDrag(e.Data, out var source))
        {
            return;
        }

        Border? sourceElement = source.IsProfile
            ? _engineeringProfileNodeElements.GetValueOrDefault(source.Id)
            : _engineeringApplicationNodeElements.GetValueOrDefault(source.Id);
        if (sourceElement is null)
        {
            return;
        }

        Point start = source.IsProfile
            ? sourceElement.TranslatePoint(new Point(sourceElement.ActualWidth, sourceElement.ActualHeight / 2), ProfileConnectorCanvas)
            : sourceElement.TranslatePoint(new Point(0, sourceElement.ActualHeight / 2), ProfileConnectorCanvas);
        Point end = e.GetPosition(ProfileConnectorCanvas);
        DrawProfileDragPreview(start, end, source.IsProfile);
    }

    private void DrawProfileDragPreview(Point start, Point end, bool fromProfile)
    {
        if (_profilePreviewPath is null)
        {
            _profilePreviewPath = new WpfPath
            {
                Stroke = UiBrush("PrimaryBrush"),
                Opacity = 0.68,
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false
            };
            ProfileConnectorCanvas.Children.Add(_profilePreviewPath);
        }

        _profilePreviewPath.Data = BuildConnectionGeometry(start, end, fromProfile);
    }

    private void RemoveProfileDragPreview()
    {
        if (_profilePreviewPath is null)
        {
            return;
        }

        ProfileConnectorCanvas.Children.Remove(_profilePreviewPath);
        _profilePreviewPath = null;
    }

    private void ProfileWorkspaceSurface_Drop(object sender, DragEventArgs e)
    {
        RemoveProfileDragPreview();
        RemoveProfileReorderPreview();
    }

    private void ProfileWorkspaceSurface_DragLeave(object sender, DragEventArgs e)
    {
        if (!ProfileWorkspaceSurface.IsMouseOver)
        {
            RemoveProfileDragPreview();
            RemoveProfileReorderPreview();
        }
    }

    private void ProfileWorkspaceSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(RedrawProfileConnections, DispatcherPriority.Background);
    }

    private void ProfileWorkspaceScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(RedrawProfileConnections, DispatcherPriority.Background);
    }

    private void RedrawProfileConnections()
    {
        if (!_profileEngineeringInitialized || ProfileConnectorCanvas is null)
        {
            return;
        }

        bool hadPreview = _profilePreviewPath is not null;
        ProfileConnectorCanvas.Children.Clear();
        _profilePreviewPath = null;
        _profileReorderPreviewBorder = null;

        foreach (var app in _engineeringApplications)
        {
            if (!app.ProfileId.HasValue ||
                !_engineeringProfileNodeElements.TryGetValue(app.ProfileId.Value, out var profileNode) ||
                !_engineeringApplicationNodeElements.TryGetValue(app.Id, out var appNode))
            {
                continue;
            }

            Point start = profileNode.TranslatePoint(
                new Point(profileNode.ActualWidth, profileNode.ActualHeight / 2),
                ProfileConnectorCanvas);
            Point end = appNode.TranslatePoint(
                new Point(0, appNode.ActualHeight / 2),
                ProfileConnectorCanvas);

            var path = new WpfPath
            {
                Data = BuildConnectionGeometry(start, end, fromProfile: true),
                Stroke = app.ProfileId == _engineeringActiveProfileId ? UiBrush("PrimaryBrush") : UiBrush("MutedBrush"),
                StrokeThickness = app.ProfileId == _engineeringActiveProfileId ? 2.3 : 1.7,
                Opacity = app.ProfileId == _engineeringActiveProfileId ? 0.96 : 0.46,
                IsHitTestVisible = false
            };
            ProfileConnectorCanvas.Children.Add(path);
        }

        if (hadPreview)
        {
            _profilePreviewPath = null;
        }
    }

    private static Geometry BuildConnectionGeometry(Point start, Point end, bool fromProfile)
    {
        double distance = Math.Max(50, Math.Abs(end.X - start.X));
        double bend = Math.Clamp(distance * 0.42, 55, 190);
        Point c1 = fromProfile
            ? new Point(start.X + bend, start.Y)
            : new Point(start.X - bend, start.Y);
        Point c2 = fromProfile
            ? new Point(end.X - bend, end.Y)
            : new Point(end.X + bend, end.Y);
        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new BezierSegment(c1, c2, end, isStroked: true));
        return new PathGeometry(new[] { figure });
    }

    private void ShowProfileWorkspaceBanner(string text)
    {
        ProfileWorkspaceBannerText.Text = text;
        ProfileWorkspaceBanner.Visibility = Visibility.Visible;
        _profileWorkspaceBannerTimer.Stop();
        _profileWorkspaceBannerTimer.Start();
    }

    private void DismissProfileWorkspaceBanner_Click(object sender, RoutedEventArgs e)
    {
        _profileWorkspaceBannerTimer.Stop();
        ProfileWorkspaceBanner.Visibility = Visibility.Collapsed;
    }

    private async void ManualSaveProfileFromErrorBanner_Click(object sender, RoutedEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
        var profile = GetProfile(_engineeringActiveProfileId);
        if (profile is null)
        {
            return;
        }

        if (_viewModel.IsMotionPage && _profileDraftSavePending) _motionSettingsFeedbackPending = true;
        if (await PersistEngineeringWorkspaceAuthorityAsync(CancellationToken.None))
        {
            _viewModel.ClearEngineeringWorkspaceSaveError();
        }
    }

    private enum ProfileEngineeringFlyoutPlacement
    {
        Below,
        Right,
        Left
    }

    private FrameworkElement[] GetProfileEngineeringFlyouts()
        => new FrameworkElement[]
        {
            ProfileSelectorPopup,
            ProfileRelationPopup,
            ProfileContextPopup,
            ProfileSettingsPopup,
            ProfileCreatePopup
        };

    private void CollapseProfileEngineeringFlyouts(FrameworkElement? except = null)
    {
        foreach (var flyout in GetProfileEngineeringFlyouts())
        {
            if (!ReferenceEquals(flyout, except))
            {
                flyout.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ShowProfileEngineeringFlyout(
        FrameworkElement flyout,
        FrameworkElement target,
        ProfileEngineeringFlyoutPlacement placement,
        double gap = 7.0)
    {
        if (ProfileEngineeringFlyoutLayer is null || flyout is null || target is null)
        {
            return;
        }

        CollapseProfileEngineeringFlyouts(flyout);
        ProfileEngineeringFlyoutLayer.Visibility = Visibility.Visible;
        ProfileEngineeringFlyoutLayer.UpdateLayout();
        flyout.Visibility = Visibility.Visible;
        flyout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        flyout.UpdateLayout();

        Point anchor = target.TranslatePoint(new Point(0, 0), ProfileEngineeringFlyoutLayer);
        double flyoutWidth = GetFlyoutWidth(flyout);
        double flyoutHeight = GetFlyoutHeight(flyout);

        double x;
        double y;
        switch (placement)
        {
            case ProfileEngineeringFlyoutPlacement.Right:
                x = anchor.X + target.ActualWidth + gap;
                y = anchor.Y;
                if (x + flyoutWidth > ProfileEngineeringFlyoutLayer.ActualWidth - 8)
                {
                    x = anchor.X - flyoutWidth - gap;
                }
                break;
            case ProfileEngineeringFlyoutPlacement.Left:
                x = anchor.X - flyoutWidth - gap;
                y = anchor.Y;
                if (x < 8)
                {
                    x = anchor.X + target.ActualWidth + gap;
                }
                break;
            default:
                x = anchor.X;
                y = anchor.Y + target.ActualHeight + gap;
                if (y + flyoutHeight > ProfileEngineeringFlyoutLayer.ActualHeight - 8)
                {
                    y = anchor.Y - flyoutHeight - gap;
                }
                break;
        }

        PlaceProfileEngineeringFlyout(flyout, x, y, flyoutWidth, flyoutHeight);
    }

    private static double GetFlyoutWidth(FrameworkElement flyout)
        => double.IsNaN(flyout.Width) || flyout.Width <= 0
            ? Math.Max(flyout.ActualWidth, flyout.DesiredSize.Width)
            : flyout.Width;

    private static double GetFlyoutHeight(FrameworkElement flyout)
        => double.IsNaN(flyout.Height) || flyout.Height <= 0
            ? Math.Max(flyout.ActualHeight, flyout.DesiredSize.Height)
            : flyout.Height;

    private void PlaceProfileEngineeringFlyout(FrameworkElement flyout, double x, double y, double flyoutWidth, double flyoutHeight)
    {
        double maxX = Math.Max(8, ProfileEngineeringFlyoutLayer.ActualWidth - flyoutWidth - 8);
        double maxY = Math.Max(40, ProfileEngineeringFlyoutLayer.ActualHeight - flyoutHeight - 8);
        x = Math.Clamp(x, 8, maxX);
        y = Math.Clamp(y, 40, maxY);
        Canvas.SetLeft(flyout, x);
        Canvas.SetTop(flyout, y);
    }

    private void ShowProfileEngineeringFlyoutAtScreenPoint(FrameworkElement flyout, Point screenPoint)
    {
        CollapseProfileEngineeringFlyouts(flyout);
        ProfileEngineeringFlyoutLayer.Visibility = Visibility.Visible;
        ProfileEngineeringFlyoutLayer.UpdateLayout();
        flyout.Visibility = Visibility.Visible;
        flyout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        flyout.UpdateLayout();

        Point point = ProfileEngineeringFlyoutLayer.PointFromScreen(screenPoint);
        PlaceProfileEngineeringFlyout(flyout, point.X + 2, point.Y + 2, GetFlyoutWidth(flyout), GetFlyoutHeight(flyout));
    }

    private void ShowProfileEngineeringCenteredFlyout(FrameworkElement flyout)
    {
        CollapseProfileEngineeringFlyouts(flyout);
        ProfileEngineeringFlyoutLayer.Visibility = Visibility.Visible;
        ProfileEngineeringFlyoutLayer.UpdateLayout();
        flyout.Visibility = Visibility.Visible;
        flyout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        flyout.UpdateLayout();

        double flyoutWidth = GetFlyoutWidth(flyout);
        double flyoutHeight = GetFlyoutHeight(flyout);
        double x = (ProfileEngineeringFlyoutLayer.ActualWidth - flyoutWidth) / 2.0;
        double y = (ProfileEngineeringFlyoutLayer.ActualHeight - flyoutHeight) / 2.0;
        PlaceProfileEngineeringFlyout(flyout, x, y, flyoutWidth, flyoutHeight);
    }

    private void HideProfileEngineeringFlyout(FrameworkElement flyout)
    {
        if (flyout is not null)
        {
            flyout.Visibility = Visibility.Collapsed;
        }

        if (GetProfileEngineeringFlyouts().All(item => item.Visibility != Visibility.Visible))
        {
            ProfileEngineeringFlyoutLayer.Visibility = Visibility.Collapsed;
        }
    }

    private void CloseAllProfileEngineeringFlyouts()
    {
        CollapseProfileEngineeringFlyouts();
        ProfileEngineeringFlyoutLayer.Visibility = Visibility.Collapsed;
        _profileRelationNode = null;
        _profileSettingsTargetId = null;
        _profileShortcutPickerMode = null;
        if (ProfileShortcutPickerPanel is not null)
        {
            ProfileShortcutPickerPanel.Visibility = Visibility.Collapsed;
        }
    }

    private static bool IsVisualDescendantOf(DependencyObject source, DependencyObject ancestor)
    {
        DependencyObject? current = source;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private async void MainWindow_ProfileFlyoutOutsideClick_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ProfileEngineeringFlyoutLayer is null || ProfileEngineeringFlyoutLayer.Visibility != Visibility.Visible)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject source)
        {
            foreach (FrameworkElement flyout in GetProfileEngineeringFlyouts())
            {
                if (flyout.Visibility == Visibility.Visible && IsVisualDescendantOf(source, flyout))
                {
                    return;
                }
            }

            // Keep the selector button as the toggle owner when its own flyout is open.
            // Otherwise Window preview would close it first and Button.Click would reopen it.
            if (ProfileSelectorPopup.Visibility == Visibility.Visible &&
                IsVisualDescendantOf(source, ProfileSelectorButton))
            {
                return;
            }
        }

        // Preserve the immediate-save name contract before an outside click hides settings.
        // Invalid input keeps the settings surface open and consumes this click; otherwise the
        // validation text would be hidden immediately and the underlying action could still fire.
        if (ProfileSettingsPopup.Visibility == Visibility.Visible &&
            !await CommitProfileSettingsNameAsync())
        {
            ProfileSettingsNameTextBox.Focus();
            ProfileSettingsNameTextBox.SelectAll();
            e.Handled = true;
            return;
        }

        // A successful commit may close the flyout without consuming the click. The same click
        // must still reach its real target (including the window close button).
        CloseAllProfileEngineeringFlyouts();
    }

    private void OpenProfileRelationPopup(Border target, ProfileWorkspaceNodeRef nodeRef)
    {
        EnsureProfileEngineeringInitialized();
        _profileRelationNode = nodeRef;
        ProfileRelationPopupTitle.Text = nodeRef.IsProfile
            ? GetProfileDisplayName(nodeRef.Id) ?? B3L("Loc.B3.Profile.Relation.Profile", "配置关联")
            : GetApplication(nodeRef.Id)?.DisplayName ?? B3L("Loc.B3.Profile.Relation.Application", "软件关联");
        ProfileRelationOptionsPanel.Children.Clear();

        if (nodeRef.IsProfile)
        {
            PopulateProfileRelationChoices(nodeRef.Id);
            ShowProfileEngineeringFlyout(ProfileRelationPopup, target, ProfileEngineeringFlyoutPlacement.Right, 8);
        }
        else
        {
            PopulateApplicationRelationChoices(nodeRef.Id);
            ShowProfileEngineeringFlyout(ProfileRelationPopup, target, ProfileEngineeringFlyoutPlacement.Left, 8);
        }
    }

    private void PopulateProfileRelationChoices(Guid profileId)
    {
        if (_engineeringApplications.Count == 0)
        {
            ProfileRelationOptionsPanel.Children.Add(new TextBlock
            {
                Text = B3L("Loc.B3.Profile.EmptyApplications", "尚未添加游戏或软件"),
                Foreground = UiBrush("MutedBrush"),
                Margin = new Thickness(4, 8, 4, 12)
            });
            return;
        }

        foreach (var app in _engineeringApplications)
        {
            bool ownedByThis = app.ProfileId == profileId;
            bool ownedByOther = app.ProfileId.HasValue && app.ProfileId.Value != profileId;
            var check = new CheckBox
            {
                Tag = app.Id,
                IsChecked = ownedByThis,
                IsEnabled = true,
                Margin = new Thickness(2, 4, 2, 4),
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = BuildApplicationRelationRow(app, ownedByOther)
            };
            ProfileRelationOptionsPanel.Children.Add(check);
        }
    }

    private FrameworkElement BuildApplicationRelationRow(EngineeringApplicationEntry app, bool ownedByOther)
    {
        var grid = new Grid { Width = 278 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = CreateApplicationIcon(app.ExecutablePath);
        icon.Width = 24;
        icon.Height = 24;
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);
        var stack = new StackPanel { Margin = new Thickness(7, 0, 0, 0) };
        Grid.SetColumn(stack, 1);
        stack.Children.Add(new TextBlock
        {
            Text = app.DisplayName,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (ownedByOther && app.ProfileId.HasValue)
        {
            stack.Children.Add(new TextBlock
            {
                Text = B3LF("Loc.B3.Profile.Relation.BoundTo", $"已绑定：{GetProfileDisplayName(app.ProfileId.Value) ?? B3L("Loc.B3.Profile.Other", "其他配置")}"),
                Foreground = UiBrush("DangerBrush"),
                FontSize = 10.5,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }
        grid.Children.Add(stack);
        return grid;
    }

    private void PopulateApplicationRelationChoices(Guid appId)
    {
        var app = GetApplication(appId);
        if (app is null)
        {
            return;
        }

        foreach (var profile in _engineeringProfiles)
        {
            var check = new CheckBox
            {
                Tag = profile.Id,
                IsChecked = app.ProfileId == profile.Id,
                Margin = new Thickness(2, 4, 2, 4),
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = BuildProfileRelationRow(profile)
            };
            check.Click += ApplicationRelationProfileCheckBox_Click;
            ProfileRelationOptionsPanel.Children.Add(check);
        }
    }

    private FrameworkElement BuildProfileRelationRow(EngineeringProfileEntry profile)
    {
        var grid = new Grid { Width = 278 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = CreateProfileIcon(profile, 24);
        icon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(icon);

        var stack = new StackPanel { Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(stack, 1);
        stack.Children.Add(new TextBlock
        {
            Text = GetProfileDisplayName(profile),
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (profile.IsDisabled)
        {
            stack.Children.Add(new TextBlock
            {
                Text = B3L("Loc.B3.Profile.Disabled", "已禁用"),
                Foreground = UiBrush("MutedBrush"),
                FontSize = 10.5,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }
        grid.Children.Add(stack);
        return grid;
    }

    private void ApplicationRelationProfileCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox selected || selected.IsChecked != true)
        {
            return;
        }

        foreach (var other in ProfileRelationOptionsPanel.Children.OfType<CheckBox>())
        {
            if (!ReferenceEquals(other, selected))
            {
                other.IsChecked = false;
            }
        }
    }

    private void ProfileRelationConfirm_Click(object sender, RoutedEventArgs e)
    {
        if (_profileRelationNode is null)
        {
            CloseProfileRelationPopup();
            return;
        }

        if (_profileRelationNode.IsProfile)
        {
            // Middle-click profile relation popup stays a quick path: explicit choices apply directly on confirm,
            // including moving an application from another profile without a second confirmation dialog.
            Guid profileId = _profileRelationNode.Id;
            foreach (var child in ProfileRelationOptionsPanel.Children.OfType<CheckBox>())
            {
                if (child.Tag is not Guid appId)
                {
                    continue;
                }

                var app = GetApplication(appId);
                if (app is null)
                {
                    continue;
                }

                bool desired = child.IsChecked == true;
                if (desired)
                {
                    SetApplicationProfileBinding(app, profileId);
                }
                else if (app.ProfileId == profileId)
                {
                    SetApplicationProfileBinding(app, null);
                }
            }
        }
        else
        {
            // Left-click application popup is the fast single-select path. Checkbox visuals, single-select semantics.
            var app = GetApplication(_profileRelationNode.Id);
            if (app is not null)
            {
                var selected = ProfileRelationOptionsPanel.Children
                    .OfType<CheckBox>()
                    .FirstOrDefault(check => check.IsChecked == true && check.Tag is Guid);
                Guid? selectedId = selected?.Tag is Guid id ? id : null;
                SetApplicationProfileBinding(app, selectedId);
            }
        }

        SaveEngineeringProfileState();
        CloseProfileRelationPopup();
        RefreshEngineeringProfileUi();
    }

    private void ProfileRelationCancel_Click(object sender, RoutedEventArgs e)
    {
        CloseProfileRelationPopup();
    }

    private void CloseProfileRelationPopup()
    {
        HideProfileEngineeringFlyout(ProfileRelationPopup);
        _profileRelationNode = null;
    }

    private void ProfileWorkspaceBackground_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == sender || e.OriginalSource is WpfShape)
        {
            CloseProfileRelationPopup();
        }
    }

    private void ProfileSelectorButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
        if (ProfileSelectorPopup.Visibility == Visibility.Visible)
        {
            HideProfileEngineeringFlyout(ProfileSelectorPopup);
            return;
        }

        RefreshProfileSelectorPopupItems();
        ShowProfileEngineeringFlyout(ProfileSelectorPopup, ProfileSelectorButton, ProfileEngineeringFlyoutPlacement.Below, 6);
    }

    private void RefreshProfileSelectorPopupItems()
    {
        if (ProfileSelectorItemsPanel is null)
        {
            return;
        }

        ProfileSelectorItemsPanel.Children.Clear();
        foreach (var profile in _engineeringProfiles)
        {
            var nodeRef = new ProfileWorkspaceNodeRef(true, profile.Id);
            var row = new Border
            {
                Tag = nodeRef,
                Background = profile.Id == _engineeringActiveProfileId
                    ? ThemePalette.Brush("AccentSurfaceBrush")
                    : Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                AllowDrop = true,
                Margin = new Thickness(0, 0, 0, 2)
            };
            row.DragOver += ProfileSelectorItem_DragOver;
            row.DragLeave += ProfileSelectorItem_DragLeave;
            row.Drop += ProfileSelectorItem_Drop;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (!profile.IsDesktop)
            {
                var handle = CreateReorderHandle(nodeRef);
                handle.Height = 38;
                Grid.SetColumn(handle, 0);
                grid.Children.Add(handle);
            }

            var icon = CreateProfileIcon(profile, 24);
            Grid.SetColumn(icon, 1);
            grid.Children.Add(icon);

            var selectorText = new StackPanel
            {
                Orientation = WpfOrientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center
            };
            selectorText.Children.Add(new TextBlock
            {
                Text = profile.IsDisabled ? B3LF("Loc.B3.Profile.DisabledName", $"{GetProfileDisplayName(profile)} · 已禁用") : GetProfileDisplayName(profile),
                FontWeight = profile.Id == _engineeringActiveProfileId ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            selectorText.Children.Add(new TextBlock
            {
                Text = GetProfileShortcutCardText(profile),
                Foreground = UiBrush("MutedBrush"),
                FontSize = 10.2,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var button = new Button
            {
                Style = (System.Windows.Style)FindResource("ButtonBaseStyle"),
                Tag = profile.Id,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 8, 10, 8),
                Cursor = Cursors.Hand,
                IsEnabled = !profile.IsDisabled,
                Content = selectorText
            };
            button.Click += ProfileSelectorProfile_Click;
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
            row.Child = grid;
            ProfileSelectorItemsPanel.Children.Add(row);
        }

        var add = new Button
        {
            Style = (System.Windows.Style)FindResource("ButtonBaseStyle"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            Cursor = Cursors.Hand
        };
        var addGrid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        addGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var addIconHost = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(8),
            Background = ThemePalette.Brush("AccentSurfaceBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "+",
                FontSize = 16,
                Foreground = ThemePalette.Brush("AccentTextBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                FontWeight = FontWeights.SemiBold
            }
        };
        Grid.SetColumn(addIconHost, 1);
        addGrid.Children.Add(addIconHost);
        var addText = new TextBlock
        {
            Text = B3L("Loc.B3.Profile.AddProfile", "添加配置"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 10, 0),
            FontWeight = FontWeights.SemiBold
        };
        Grid.SetColumn(addText, 2);
        addGrid.Children.Add(addText);
        add.Content = addGrid;
        add.Click += (_, _) =>
        {
            HideProfileEngineeringFlyout(ProfileSelectorPopup);
            OpenProfileEditor(ProfileSelectorButton, null, rename: false);
        };
        ProfileSelectorItemsPanel.Children.Add(add);
    }

    private void ProfileSelectorItem_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not Border row || row.Tag is not ProfileWorkspaceNodeRef target ||
            !TryGetProfileReorderDrag(e.Data, out var source) || !CanReorderWorkspaceNodes(source, target))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        bool insertAfter = ResolveReorderInsertAfter(target, e.GetPosition(row).Y, row.ActualHeight);
        row.BorderBrush = UiBrush("PrimaryBrush");
        row.BorderThickness = insertAfter ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void ProfileSelectorItem_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border row)
        {
            row.BorderBrush = Brushes.Transparent;
            row.BorderThickness = new Thickness(0);
        }
    }

    private void ProfileSelectorItem_Drop(object sender, DragEventArgs e)
    {
        if (sender is not Border row || row.Tag is not ProfileWorkspaceNodeRef target ||
            !TryGetProfileReorderDrag(e.Data, out var source) || !CanReorderWorkspaceNodes(source, target))
        {
            return;
        }

        bool insertAfter = ResolveReorderInsertAfter(target, e.GetPosition(row).Y, row.ActualHeight);
        row.BorderBrush = Brushes.Transparent;
        row.BorderThickness = new Thickness(0);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        Dispatcher.BeginInvoke(() => MoveEngineeringWorkspaceNode(source, target, insertAfter), DispatcherPriority.Background);
    }

    private async void ProfileSelectorProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is Guid id)
        {
            await ActivateEngineeringProfileFromUserAsync(id);
        }
        HideProfileEngineeringFlyout(ProfileSelectorPopup);
    }

    private void ProfileSelectorManage_Click(object sender, RoutedEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
        HideProfileEngineeringFlyout(ProfileSelectorPopup);
        _viewModel.NavigateCommand.Execute("Profiles");
    }

    private bool IsEngineeringProfileActivationBlockedByMotionTransition()
        => IsGlobalGuiTransitionActive ||
           _exitInProgress ||
           _calibrationFlowActive ||
           _viewModel.IsMotionCommandInFlight ||
           _viewModel.MotionInputEnabled ||
           _viewModel.IsMotionRunning ||
           _viewModel.IsMotionCalibrating ||
           IsMacroProfileActivationBlocked ||
           _engineeringProfileSwitchInProgress;

    private void ScheduleEngineeringProfileReconcileRetry()
    {
        _engineeringProfileReconcilePending = true;
        if (!string.IsNullOrWhiteSpace(_profileWorkspaceWriteBlockReason))
        {
            // Future/current-incompatible/read-only Workspace state is not transient. Keep the
            // visible pending/degraded state, but do not spin a permanent five-second retry loop.
            _engineeringProfileReconcileRetryTimer.Stop();
            _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;
            return;
        }

        _engineeringProfileReconcileRetryTimer.Stop();
        if (_powerRuntimeSuspended ||
            IsGlobalGuiTransitionActive ||
            _exitInProgress ||
            _applicationLifetime.IsCancellationRequested)
        {
            // EndGlobalGuiTransition / Resume owns replay. Keep the obligation pending without
            // arming a one-shot timer that can fire while admission is still blocked and die.
            _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;
            return;
        }

        _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.UtcNow + EngineeringProfileReconcileRetryDelay;
        _engineeringProfileReconcileRetryTimer.Start();
    }

    private void ReplayEngineeringProfileDeferredWorkAfterGlobalTransition()
    {
        if (!_profileEngineeringInitialized ||
            _powerRuntimeSuspended ||
            IsGlobalGuiTransitionActive ||
            _exitInProgress ||
            _applicationLifetime.IsCancellationRequested)
        {
            return;
        }

        if (_engineeringProfileReconcilePending && !_engineeringProfileReconcileAttemptInProgress)
        {
            ScheduleEngineeringProfileReconcileRetry();
        }

        if (_profileDraftSavePending &&
            !_engineeringDeferredInputMappingCommitInProgress &&
            !_suspendEngineeringProfileDraftSync &&
            !_calibrationFlowActive)
        {
            _profileDraftAutoSaveTimer.Stop();
            _profileDraftAutoSaveTimer.Start();
        }
    }

    private async Task InitializeEngineeringProfileAuthorityAsync()
    {
        if (_viewModel.IsServiceConnected && _viewModel.IsP0URuntimeDevicePresent && _viewModel.IsDriverOpen &&
            !_viewModel.InputMapping.IsLoaded)
        {
            try
            {
                using var loadTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _viewModel.InputMapping.EnsureLoadedAsync(loadTimeout.Token);
            }
            catch
            {
                _engineeringProfileReconcilePending = true;
            }
        }

        if (!EnsureProfileEngineeringInitialized())
        {
            return;
        }

        TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors();
        if (_profileWorkspaceRequiresPayloadMigration && !_viewModel.InputMapping.IsLoaded)
        {
            // Initialization has no later property transition to guarantee a retry. Arm the
            // independent timer now so a transient supplemental-load failure cannot strand startup.
            ScheduleEngineeringProfileReconcileRetry();
            return;
        }
        _engineeringProfileDeviceReady = _viewModel.CanCommitEngineeringProfile;
        if (!_engineeringProfileDeviceReady)
        {
            if (_viewModel.IsP0URuntimeDevicePresent)
            {
                ScheduleEngineeringProfileReconcileRetry();
            }
            else
            {
                _engineeringProfileReconcilePending = true;
            }
            LoadEngineeringActiveProfileIntoEditors(_engineeringProfileCommittedGeneration);
            return;
        }

        bool reconciled = await ActivateEngineeringProfileAsync(
            _engineeringActiveProfileId,
            EngineeringProfileActivationMode.Reconcile,
            showFailureBanner: false,
            allowPowerLifecycleReconcile: true);
        if (reconciled)
        {
            _engineeringProfileReconcilePending = false;
            _engineeringProfileReconcileRetryTimer.Stop();
            _engineeringProfileNextReconcileAttemptAt = DateTimeOffset.MinValue;
        }
        else
        {
            // Initial reconciliation failed after startup reached a ready device; there may be no
            // later device/service property transition, so explicitly start the retry chain.
            ScheduleEngineeringProfileReconcileRetry();
        }
    }

    private async Task<bool> ActivateEngineeringProfileAsync(
        Guid profileId,
        EngineeringProfileActivationMode mode,
        bool showFailureBanner = true,
        bool allowPowerLifecycleReconcile = false)
    {
        if (!EnsureProfileEngineeringInitialized())
        {
            return false;
        }

        if (mode != EngineeringProfileActivationMode.Reconcile &&
            profileId == _engineeringActiveProfileId)
        {
            // A repeated user selection is a strict no-op. AutoSwitch shares that no-op;
            // startup/reconnect reconciliation deliberately still pushes both runtime surfaces.
            return true;
        }

        if (((_powerRuntimeSuspended || _powerResumeReconcilePending) &&
             !allowPowerLifecycleReconcile) ||
            IsEngineeringProfileActivationBlockedByMotionTransition())
        {
            if (showFailureBanner)
            {
                ShowProfileWorkspaceBanner(B4L("Loc.B4.Profile.Runtime.TransactionBusy", "当前六轴、宏或配置事务尚未结束，暂不能切换配置。"));
            }
            return false;
        }

        await _engineeringProfileSwitchGate.WaitAsync();
        if (!TryBeginGlobalGuiTransition(GlobalGuiTransitionOwner.ProfileSwitch))
        {
            _engineeringProfileSwitchGate.Release();
            if (showFailureBanner)
            {
                ShowProfileWorkspaceBanner(B4L("Loc.B4.Profile.Runtime.GlobalBusy", "当前已有全局配置、驱动、六轴或退出事务，暂不能切换配置。"));
            }
            return false;
        }

        long generation = Interlocked.Increment(ref _engineeringProfileSwitchGeneration);
        Guid previousProfileId = _engineeringActiveProfileId;
        EngineeringProfileEntry? previousProfile = null;
        MotionProfile? previousMotion = null;
        InputMappingProfile? previousMapping = null;
        bool runtimeCommitAttempted = false;
        bool cacheSyncGateAcquired = false;
        _engineeringProfileSwitchInProgress = true;
        try
        {
            EngineeringProfileEntry? target = GetProfile(profileId);
            if (target is null || target.IsDisabled)
            {
                return false;
            }

            if (mode != EngineeringProfileActivationMode.Reconcile &&
                profileId == _engineeringActiveProfileId)
            {
                return true;
            }

            if (_profileWorkspaceRequiresPayloadMigration)
            {
                if (!_viewModel.InputMapping.IsLoaded)
                {
                    try
                    {
                        using var loadTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await _viewModel.InputMapping.EnsureLoadedAsync(loadTimeout.Token);
                    }
                    catch
                    {
                        _engineeringProfileReconcilePending = true;
                        return false;
                    }
                }
                if (!TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors())
                {
                    _engineeringProfileReconcilePending = true;
                    return false;
                }
            }

            CommitEngineeringProfileUiInputBarrier();
            _profileDraftAutoSaveTimer.Stop();
            _profileDraftSavePending = false;
            CaptureActiveProfileEditorSnapshots();
            previousProfile = GetProfile(previousProfileId);
            if (previousProfile is null || !SaveEngineeringProfileState())
            {
                return false;
            }

            previousMotion = previousProfile.MotionProfile.CloneValidated();
            previousMapping = previousProfile.InputMappingProfile.CloneValidated();

            if (!_viewModel.CanCommitEngineeringProfile)
            {
                _engineeringProfileReconcilePending = true;
                if (showFailureBanner)
                {
                    ShowProfileWorkspaceBanner(B4L("Loc.B4.Profile.Runtime.RuntimeUnavailable", "当前 D10/后台不可用或六轴仍在运行，配置未切换。"));
                }
                return false;
            }

            if (!await _viewModel.InputMapping.FlushPendingSaveAsync())
            {
                if (showFailureBanner)
                {
                    ShowProfileWorkspaceBanner(B4L("Loc.B4.Profile.Runtime.InputDraftUncommitted", "旧配置的按键草稿尚未可靠提交，配置未切换。"));
                }
                return false;
            }

            // Drain any older Workspace->Service cache synchronization before mutating Runtime.
            // Holding this gate through the Profile transaction prevents an already-admitted old
            // generation from waiting on a ViewModel save gate and writing G1 after G2 commits.
            await _engineeringWorkspaceCacheSyncGate.WaitAsync();
            cacheSyncGateAcquired = true;

            MotionProfile targetMotion = target.MotionProfile.CloneValidated();
            targetMotion.Id = target.Id;
            targetMotion.Name = target.Name;
            targetMotion.MotionInputEnabled = false;
            InputMappingProfile targetMapping = target.InputMappingProfile.CloneValidated();

            runtimeCommitAttempted = true;
            MotionProfile? verifiedMotion = await _viewModel.CommitEngineeringMotionProfileAsync(targetMotion);
            if (verifiedMotion is null)
            {
                bool restored = await RollbackEngineeringRuntimeAsync(previousMotion, previousMapping);
                RestoreEngineeringProfileEditorAuthority(previousProfileId, generation);
                if (showFailureBanner)
                {
                    ShowProfileWorkspaceBanner(restored
                        ? B4L("Loc.B4.Profile.Runtime.MotionCommitFailedRestored", "六轴配置提交失败；已恢复原配置。")
                        : B4L("Loc.B4.Profile.Runtime.MotionCommitFailedUnrestored", "六轴配置提交失败且自动恢复未完成；已保持原工作区并等待重新对账。"));
                }
                return false;
            }

            InputMappingProfile? verifiedMapping = await _viewModel.InputMapping.CommitEngineeringSnapshotAsync(targetMapping);
            if (verifiedMapping is null)
            {
                bool restored = await RollbackEngineeringRuntimeAsync(previousMotion, previousMapping);
                RestoreEngineeringProfileEditorAuthority(previousProfileId, generation);
                if (showFailureBanner)
                {
                    ShowProfileWorkspaceBanner(restored
                        ? B4L("Loc.B4.Profile.Runtime.InputCommitFailedRestored", "按键映射提交失败；已恢复原配置。")
                        : B4L("Loc.B4.Profile.Runtime.InputCommitFailedUnrestored", "按键映射提交失败且自动恢复未完成；已保持原工作区并等待重新对账。"));
                }
                return false;
            }

            target.MotionProfile = verifiedMotion.CloneValidated();
            target.MotionProfile.Id = target.Id;
            target.MotionProfile.Name = target.Name;
            target.MotionProfile.MotionInputEnabled = false;
            target.InputMappingProfile = verifiedMapping.CloneValidated();
            _engineeringActiveProfileId = target.Id;
            _engineeringProfileCommittedGeneration = generation;
            LoadEngineeringActiveProfileIntoEditors(generation);

            if (!SaveEngineeringProfileState())
            {
                bool restored = await RollbackEngineeringRuntimeAsync(previousMotion, previousMapping);
                RestoreEngineeringProfileEditorAuthority(previousProfileId, generation);
                SaveEngineeringProfileState();
                if (showFailureBanner)
                {
                    ShowProfileWorkspaceBanner(restored
                        ? B4L("Loc.B4.Profile.Runtime.WorkspaceCommitFailedRestored", "配置工作区落盘失败；已恢复原配置。")
                        : B4L("Loc.B4.Profile.Runtime.WorkspaceCommitFailedUnrestored", "配置工作区落盘失败且自动恢复未完成；已保持原工作区并等待重新对账。"));
                }
                return false;
            }

            _engineeringProfileReconcilePending = false;
            RefreshEngineeringProfileUi();
            return true;
        }
        catch (Exception ex)
        {
            bool restored = false;
            if (runtimeCommitAttempted && previousMotion is not null && previousMapping is not null)
            {
                restored = await RollbackEngineeringRuntimeAsync(previousMotion, previousMapping);
            }
            else
            {
                _engineeringProfileReconcilePending = true;
            }
            RestoreEngineeringProfileEditorAuthority(previousProfileId, generation);
            SaveEngineeringProfileState();
            if (showFailureBanner)
            {
                string recoverySuffix = runtimeCommitAttempted && !restored
                    ? B4L("Loc.B4.Profile.Runtime.RecoveryPendingSuffix", "；自动恢复未完成，等待重新对账。")
                    : string.Empty;
                ShowProfileWorkspaceBanner(B4LF(
                    "Loc.B4.Profile.Runtime.SwitchFailed",
                    $"配置切换失败：{B4Detail(ex.Message)}{recoverySuffix}"));
            }
            return false;
        }
        finally
        {
            if (cacheSyncGateAcquired)
            {
                _engineeringWorkspaceCacheSyncGate.Release();
            }
            _engineeringProfileSwitchInProgress = false;
            EndGlobalGuiTransition(GlobalGuiTransitionOwner.ProfileSwitch);
            _engineeringProfileSwitchGate.Release();
        }
    }

    private async Task<bool> RollbackEngineeringRuntimeAsync(
        MotionProfile previousMotion,
        InputMappingProfile previousMapping)
    {
        MotionProfile? motion = await _viewModel.CommitEngineeringMotionProfileAsync(previousMotion);
        InputMappingProfile? mapping = await _viewModel.InputMapping.CommitEngineeringSnapshotAsync(previousMapping);
        bool restored = motion is not null && mapping is not null;
        if (restored)
        {
            _engineeringProfileReconcilePending = false;
        }
        else
        {
            // The failure banner promises a later reconciliation. Make that promise executable
            // even when D10/Service properties do not change after the partial rollback.
            ScheduleEngineeringProfileReconcileRetry();
        }
        return restored;
    }

    private void RestoreEngineeringProfileEditorAuthority(Guid previousProfileId, long generation)
    {
        _engineeringActiveProfileId = previousProfileId;
        _engineeringProfileCommittedGeneration = generation;
        LoadEngineeringActiveProfileIntoEditors(generation);
    }

    private void CommitEngineeringProfileUiInputBarrier()
    {
        CommitFocusedStickInput();
        CommitFocusedAnalogPercentInput();
        if (System.Windows.Input.Keyboard.FocusedElement is WpfTextBox focusedTextBox)
        {
            if (focusedTextBox.Tag is Action commitVibration)
            {
                commitVibration();
            }
            else if (IsEngineeringMotionNumericInput(focusedTextBox))
            {
                TryCommitEngineeringMotionNumericInput(focusedTextBox);
            }
            else
            {
                focusedTextBox.GetBindingExpression(WpfTextBox.TextProperty)?.UpdateSource();
            }
        }
        System.Windows.Input.Keyboard.ClearFocus();
        Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
    }

    private static bool IsEngineeringMotionNumericInput(WpfTextBox textBox)
        => textBox.Tag is string tag && tag.StartsWith("motion:", StringComparison.Ordinal);

    private void MotionNumericInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is WpfTextBox textBox)
        {
            e.Handled = true;
            TryCommitEngineeringMotionNumericInput(textBox);
        }
    }

    private void ShowMotionSettingsBanner(bool saved)
    {
        if (!_viewModel.IsMotionPage || _exitInProgress) return;
        MotionSettingsBanner.Style = (System.Windows.Style)FindResource(saved ? "SuccessBannerStyle" : "DangerBannerStyle");
        MotionSettingsBannerText.SetResourceReference(TextBlock.TextProperty, saved ? "Loc.R7.Tilt.Applied" : "Loc.R7.Tilt.NotApplied");
        MotionSettingsBanner.Visibility = Visibility.Visible;
        _motionSettingsBannerTimer.Stop();
        _motionSettingsBannerTimer.Interval = TimeSpan.FromSeconds(saved ? 2.2 : 5);
        _motionSettingsBannerTimer.Start();
    }

    private void CompleteMotionSettingsFeedback(bool saved)
    {
        if (!_motionSettingsFeedbackPending || _tiltSliderDragging) return;
        _motionSettingsFeedbackPending = false;
        ShowMotionSettingsBanner(saved);
    }

    private void HideMotionSettingsBanner()
    {
        _motionSettingsBannerTimer.Stop();
        MotionSettingsBanner.Visibility = Visibility.Collapsed;
    }

    private void DismissMotionSettingsBanner_Click(object sender, RoutedEventArgs e) => HideMotionSettingsBanner();

    private void TiltSlider_DragStarted(object sender, DragStartedEventArgs e)
    {
        _tiltSliderDragging = true;
        _profileDraftAutoSaveTimer.Stop();
        HideMotionSettingsBanner();
    }

    private void TiltSlider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _tiltSliderDragging = false;
        if (_profileDraftSavePending) QueueEngineeringProfileDraftAutoSave();
    }

    private (double X, double Y) LinkedTiltValues(string propertyName) => propertyName switch
    {
        "LinkedGyroStickFullScale" => (_viewModel.GyroStickFullScaleX, _viewModel.GyroStickFullScaleY),
        "LinkedMouseSensitivity" => (_viewModel.MouseMotionSensitivityX, _viewModel.MouseMotionSensitivityY),
        "LinkedFullScaleDegrees" => (_viewModel.FullScaleDegrees, _viewModel.VerticalFullScaleDegrees),
        "LinkedDeadzoneDegrees" => (_viewModel.DeadzoneDegrees, _viewModel.VerticalDeadzoneDegrees),
        "LinkedMidRangeBoostStartDegrees" => (_viewModel.MidRangeBoostStartDegrees, _viewModel.VerticalMidRangeBoostStartDegrees),
        "LinkedMidRangeBoostStrength" => (_viewModel.MidRangeBoostStrength, _viewModel.VerticalMidRangeBoostStrength),
        "LinkedMidRangeBoostEnabled" => (_viewModel.MidRangeBoostEnabled ? 1 : 0, _viewModel.VerticalMidRangeBoostEnabled ? 1 : 0),
        _ => throw new ArgumentOutOfRangeException(nameof(propertyName))
    };

    private bool TryCommitTiltEditorValue(string propertyName, double value, out LocalizedMessage? error)
    {
        if (!propertyName.StartsWith("Linked", StringComparison.Ordinal))
            return _viewModel.TryCommitEngineeringMotionNumericEdit(propertyName, value, out error);

        var previous = LinkedTiltValues(propertyName);
        if (previous.X == value && previous.Y == value)
        {
            error = null;
            return true;
        }
        bool accepted;
        _suspendEngineeringProfileDraftSync = true;
        try { accepted = _viewModel.TryCommitEngineeringMotionNumericEdit(propertyName, value, out error); }
        finally { _suspendEngineeringProfileDraftSync = false; }
        if (accepted) HandleActiveEngineeringMotionEditorChanged();
        return accepted;
    }

    private void TiltLinkedBoost_Click(object sender, RoutedEventArgs e)
    {
        bool enable = sender is CheckBox checkBox ? checkBox.IsChecked == true : (string)((Button)sender).Tag == "on";
        if (!TryCommitTiltEditorValue("LinkedMidRangeBoostEnabled", enable ? 1 : 0, out LocalizedMessage? error))
        {
            _motionInputValidationMessage = error;
            MotionInputValidationText.Text = error?.Resolve() ?? B4L("Loc.B4.Profile.Validation.Invalid", "参数值无效。");
            MotionInputValidationText.Visibility = Visibility.Visible;
            _motionSettingsFeedbackPending = false;
            ShowMotionSettingsBanner(false);
        }
        else
        {
            _motionInputValidationMessage = null;
            MotionInputValidationText.Visibility = Visibility.Collapsed;
        }
        RefreshTiltResponseEditor();
    }

    private void TiltSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_refreshingTiltSliders || _viewModel is null || _suspendEngineeringProfileDraftSync ||
            sender is not System.Windows.Controls.Slider slider || !slider.IsLoaded || !slider.IsEnabled || !_viewModel.CanEditMotionParameters) return;
        int digits = slider.SmallChange == 1 ? 0 : slider.SmallChange == 0.1 ? 1 : 2;
        string propertyName = (string)slider.Tag;
        bool converted = MotionDisplayScale.IsConverted(propertyName);
        double value = converted && (e.NewValue == slider.Minimum || e.NewValue == slider.Maximum)
            ? e.NewValue : Math.Clamp(Math.Round(e.NewValue, digits), slider.Minimum, slider.Maximum);
        if (converted)
        {
            var range = _viewModel.MotionDisplayRawRange(propertyName);
            value = MotionDisplayScale.ToRaw(propertyName, value, range.Minimum, range.Maximum);
        }
        _refreshingTiltSliders = true;
        bool accepted;
        LocalizedMessage? error;
        try { accepted = TryCommitTiltEditorValue(propertyName, value, out error); }
        finally { _refreshingTiltSliders = false; }
        if (!accepted)
        {
            _motionInputValidationMessage = error;
            MotionInputValidationText.Text = error?.Resolve() ?? B4L("Loc.B4.Profile.Validation.Invalid", "参数值无效。");
            MotionInputValidationText.Visibility = Visibility.Visible;
            _motionSettingsFeedbackPending = false;
            ShowMotionSettingsBanner(false);
        }
        else
        {
            _motionInputValidationMessage = null;
            MotionInputValidationText.Visibility = Visibility.Collapsed;
        }
        RefreshTiltResponseEditor();
    }

    private void TiltCurveAxis_Checked(object sender, RoutedEventArgs e)
    {
        if (TiltCurveLinkedPanel is null || TiltCurveHorizontalPanel is null || TiltCurveVerticalPanel is null) return;
        TiltCurveLinkedPanel.Visibility = TiltCurveLinked.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TiltCurveHorizontalPanel.Visibility = TiltCurveHorizontal.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TiltCurveVerticalPanel.Visibility = TiltCurveVertical.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RefreshTiltResponseEditor();
    }

    private void SelectDefaultTiltCurveAxis()
    {
        if (_viewModel.TiltHorizontalEnabled && !_viewModel.TiltVerticalEnabled) TiltCurveHorizontal.IsChecked = true;
        else if (_viewModel.TiltVerticalEnabled && !_viewModel.TiltHorizontalEnabled) TiltCurveVertical.IsChecked = true;
        else TiltCurveLinked.IsChecked = true;
    }

    private void SelectDefaultMouseCurveAxis()
    {
        if (_viewModel.MouseHorizontalEnabled && !_viewModel.MouseVerticalEnabled) MouseCurveX.IsChecked = true;
        else if (_viewModel.MouseVerticalEnabled && !_viewModel.MouseHorizontalEnabled) MouseCurveY.IsChecked = true;
        else MouseCurveLinked.IsChecked = true;
    }

    private void SelectDefaultGyroStickCurveAxis()
    {
        if (_viewModel.GyroStickHorizontalEnabled && !_viewModel.GyroStickVerticalEnabled) GyroStickCurveX.IsChecked = true;
        else if (_viewModel.GyroStickVerticalEnabled && !_viewModel.GyroStickHorizontalEnabled) GyroStickCurveY.IsChecked = true;
        else GyroStickCurveLinked.IsChecked = true;
    }

    private void TiltResponseCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawTiltResponseCurve();

    private void RestoreMotionDefaults_Click(object sender, RoutedEventArgs e)
    {
        CommitEngineeringProfileUiInputBarrier();
        _suspendEngineeringProfileDraftSync = true;
        try
        {
            _viewModel.RestoreEngineeringMotionDefaults();
        }
        finally { _suspendEngineeringProfileDraftSync = false; }
        _motionInputValidationMessage = null;
        MotionInputValidationText.Visibility = Visibility.Collapsed;
        if (_viewModel.GyroStickMode) SelectDefaultGyroStickCurveAxis();
        else if (_viewModel.MouseMotionMode) SelectDefaultMouseCurveAxis();
        else SelectDefaultTiltCurveAxis();
        RefreshTiltResponseEditor();
        HandleActiveEngineeringMotionEditorChanged();
    }

    private void RefreshTiltResponseEditor()
    {
        if (_viewModel is null || TiltSliderVerticalMidRangeBoostStrength is null || _suspendEngineeringProfileDraftSync || !_viewModel.IsMotionPage) return;
        _refreshingTiltSliders = true;
        try
        {
            void SetSlider(System.Windows.Controls.Slider slider, double value, double minimum, double maximum)
            {
                slider.Minimum = minimum;
                slider.Maximum = maximum;
                slider.Value = value;
            }
            void SetDisplaySlider(System.Windows.Controls.Slider slider, double value)
            {
                string name = (string)slider.Tag;
                var range = _viewModel.MotionDisplayRawRange(name);
                double a = MotionDisplayScale.ToDisplay(name, range.Minimum), b = MotionDisplayScale.ToDisplay(name, range.Maximum);
                SetSlider(slider, MotionDisplayScale.ToDisplay(name, value), Math.Min(a, b), Math.Max(a, b));
            }
            SetDisplaySlider(TiltSliderFullScaleDegrees, _viewModel.FullScaleDegrees);
            SetSlider(TiltSliderDeadzoneDegrees, _viewModel.DeadzoneDegrees, 0, Math.BitDecrement(_viewModel.FullScaleDegrees));
            SetSlider(TiltSliderMidRangeBoostStartDegrees, _viewModel.MidRangeBoostStartDegrees, 0, Math.BitDecrement(_viewModel.FullScaleDegrees));
            SetSlider(TiltSliderMidRangeBoostStrength, _viewModel.MidRangeBoostStrength, 0, 0.30);
            SetDisplaySlider(TiltSliderVerticalFullScaleDegrees, _viewModel.VerticalFullScaleDegrees);
            SetSlider(TiltSliderVerticalDeadzoneDegrees, _viewModel.VerticalDeadzoneDegrees, 0, Math.BitDecrement(_viewModel.VerticalFullScaleDegrees));
            SetSlider(TiltSliderVerticalMidRangeBoostStartDegrees, _viewModel.VerticalMidRangeBoostStartDegrees, 0, Math.BitDecrement(_viewModel.VerticalFullScaleDegrees));
            SetSlider(TiltSliderVerticalMidRangeBoostStrength, _viewModel.VerticalMidRangeBoostStrength, 0, 0.30);
            bool both = _viewModel.TiltHorizontalEnabled && _viewModel.TiltVerticalEnabled;
            TiltCurveLinked.IsEnabled = both;
            TiltCurveLinkedPanel.IsEnabled = both;
            void SetLinked(System.Windows.Controls.Slider slider, WpfTextBox input, TextBlock mixed, double minimum, double maximum)
            {
                string name = (string)slider.Tag;
                var values = LinkedTiltValues(name);
                bool different = values.X != values.Y;
                bool hasRange = minimum <= maximum;
                slider.IsEnabled = input.IsEnabled = hasRange;
                if (MotionDisplayScale.IsConverted(name))
                {
                    double a = MotionDisplayScale.ToDisplay(name, Math.Min(minimum, maximum));
                    double b = MotionDisplayScale.ToDisplay(name, maximum);
                    SetSlider(slider, different ? Math.Min(a, b) : MotionDisplayScale.ToDisplay(name, values.X), Math.Min(a, b), Math.Max(a, b));
                }
                else SetSlider(slider, different ? Math.Min(minimum, maximum) : values.X, Math.Min(minimum, maximum), maximum);
                slider.Opacity = different ? 0.6 : 1;
                if (!input.IsKeyboardFocused) input.Text = different ? string.Empty : MotionDisplayScale.Format(name, values.X);
                mixed.Text = different ? $"{B4L("Loc.R9.Tilt.Mixed", "数值不同")}: X {MotionDisplayScale.Format(name, values.X)} / Y {MotionDisplayScale.Format(name, values.Y)}" : string.Empty;
                if (!hasRange)
                    mixed.Text += " " + B4L("Loc.R9.Tilt.NoCommonRange", "无共同角度范围，请先调整死区或增强起点。");
                mixed.Visibility = different || !hasRange ? Visibility.Visible : Visibility.Collapsed;
            }
            var linkedRange = _viewModel.MotionDisplayRawRange("LinkedFullScaleDegrees");
            double upper = Math.BitDecrement(Math.Min(_viewModel.FullScaleDegrees, _viewModel.VerticalFullScaleDegrees));
            SetLinked(TiltSliderLinkedFullScaleDegrees, TiltInputLinkedFullScaleDegrees, TiltMixedFullScaleDegrees, linkedRange.Minimum, linkedRange.Maximum);
            SetLinked(TiltSliderLinkedDeadzoneDegrees, TiltInputLinkedDeadzoneDegrees, TiltMixedDeadzoneDegrees, 0, upper);
            SetLinked(TiltSliderLinkedMidRangeBoostStartDegrees, TiltInputLinkedMidRangeBoostStartDegrees, TiltMixedMidRangeBoostStartDegrees, 0, upper);
            SetLinked(TiltSliderLinkedMidRangeBoostStrength, TiltInputLinkedMidRangeBoostStrength, TiltMixedMidRangeBoostStrength, 0, 0.30);
            bool boostX = _viewModel.MidRangeBoostEnabled, boostY = _viewModel.VerticalMidRangeBoostEnabled;
            TiltLinkedBoost.Visibility = boostX == boostY ? Visibility.Visible : Visibility.Collapsed;
            TiltLinkedBoost.IsChecked = boostX && boostY;
            TiltMixedBoost.Visibility = boostX == boostY ? Visibility.Collapsed : Visibility.Visible;
            string BoostText(bool enabled) => enabled ? B4L("Loc.R9.Tilt.MixedBoostOn", "开启") : B4L("Loc.R9.Tilt.MixedBoostOff", "关闭");
            TiltMixedBoostText.Text = $"{B4L("Loc.R9.Tilt.Mixed", "数值不同")}: X {BoostText(boostX)} / Y {BoostText(boostY)}";
            TiltLinkedBoostParameters.IsEnabled = boostX && boostY;
            if (MouseSliderLinkedMouseSensitivity is not null)
            {
                bool mouseBoth = _viewModel.MouseHorizontalEnabled && _viewModel.MouseVerticalEnabled;
                MouseCurveLinked.IsEnabled = mouseBoth;
                MouseCurveLinkedPanel.IsEnabled = mouseBoth;
                double x = _viewModel.MouseMotionSensitivityX, y = _viewModel.MouseMotionSensitivityY;
                bool mixed = x != y;
                SetDisplaySlider(MouseSliderLinkedMouseSensitivity, mixed ? .01 : x);
                MouseSliderLinkedMouseSensitivity.Opacity = mixed ? .6 : 1;
                if (!MouseLinkedInput.IsKeyboardFocused) MouseLinkedInput.Text = mixed ? string.Empty : MotionDisplayScale.Format("LinkedMouseSensitivity", x);
                MouseLinkedMixed.Text = mixed ? $"{B4L("Loc.R9.Tilt.Mixed", "数值不同")}: X {MotionDisplayScale.Format("LinkedMouseSensitivity", x)} / Y {MotionDisplayScale.Format("LinkedMouseSensitivity", y)}" : string.Empty;
                MouseLinkedMixed.Visibility = mixed ? Visibility.Visible : Visibility.Collapsed;
                SetDisplaySlider(MouseSliderMouseMotionSensitivityX,x);
                SetDisplaySlider(MouseSliderMouseMotionSensitivityY,y);
                SetSlider(MouseSliderMouseLowSpeedCutoff,_viewModel.MouseLowSpeedCutoff,0,2);
                SetSlider(MouseSliderMouseAccelerationStartDps,_viewModel.MouseAccelerationStartDps,0,Math.BitDecrement(_viewModel.MouseAccelerationEndDps));
                SetSlider(MouseSliderMouseAccelerationEndDps,_viewModel.MouseAccelerationEndDps,Math.BitIncrement(_viewModel.MouseAccelerationStartDps),300);
                SetSlider(MouseSliderMouseAccelerationMultiplier,_viewModel.MouseAccelerationMultiplier,1,4);
                SetSlider(MouseSliderMouseTemporaryMultiplier,_viewModel.MouseTemporaryMultiplier,.1,3);
            }
            if (GyroStickSliderLinkedGyroStickFullScale is not null)
            {
                bool mouseBoth = _viewModel.GyroStickHorizontalEnabled && _viewModel.GyroStickVerticalEnabled;
                GyroStickCurveLinked.IsEnabled = mouseBoth;
                GyroStickCurveLinkedPanel.IsEnabled = mouseBoth;
                double x = _viewModel.GyroStickFullScaleX, y = _viewModel.GyroStickFullScaleY;
                bool mixed = x != y;
                SetDisplaySlider(GyroStickSliderLinkedGyroStickFullScale, mixed ? 300 : x);
                GyroStickSliderLinkedGyroStickFullScale.Opacity = mixed ? .6 : 1;
                if (!GyroStickLinkedInput.IsKeyboardFocused) GyroStickLinkedInput.Text = mixed ? string.Empty : MotionDisplayScale.Format("LinkedGyroStickFullScale", x);
                GyroStickLinkedMixed.Text = mixed ? $"{B4L("Loc.R9.Tilt.Mixed", "数值不同")}: X {MotionDisplayScale.Format("LinkedGyroStickFullScale", x)} / Y {MotionDisplayScale.Format("LinkedGyroStickFullScale", y)}" : string.Empty;
                GyroStickLinkedMixed.Visibility = mixed ? Visibility.Visible : Visibility.Collapsed;
                SetDisplaySlider(GyroStickSliderGyroStickFullScaleX,x);
                SetDisplaySlider(GyroStickSliderGyroStickFullScaleY,y);
                SetSlider(GyroStickSliderGyroStickLowSpeedCutoff,_viewModel.GyroStickLowSpeedCutoff,0,2);
                SetSlider(GyroStickSliderGyroStickAccelerationStartDps,_viewModel.GyroStickAccelerationStartDps,0,Math.BitDecrement(_viewModel.GyroStickAccelerationEndDps));
                SetSlider(GyroStickSliderGyroStickAccelerationEndDps,_viewModel.GyroStickAccelerationEndDps,Math.BitIncrement(_viewModel.GyroStickAccelerationStartDps),300);
                SetSlider(GyroStickSliderGyroStickAccelerationMultiplier,_viewModel.GyroStickAccelerationMultiplier,1,4);
                SetSlider(GyroStickSliderGyroStickTemporaryMultiplier,_viewModel.GyroStickTemporaryMultiplier,.1,3);
                SetSlider(GyroStickSliderGyroStickZeroDps,_viewModel.GyroStickZeroDps,0,5);
                SetSlider(GyroStickSliderGyroStickInnerPercent,_viewModel.GyroStickInnerPercent,0,30);
                SetDisplaySlider(GyroStickSliderGyroStickOuterPercent,_viewModel.GyroStickOuterPercent);
                SetSlider(GyroStickSliderGyroStickPower,_viewModel.GyroStickPower,0.5,4);
            }


        }
        finally { _refreshingTiltSliders = false; }
        DrawTiltResponseCurve();
        DrawMouseResponseCurve();
        DrawGyroStickResponseCurve();
    }

    private void MouseResponseCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMouseResponseCurve();
    private void MouseCurveOption_Changed(object sender, RoutedEventArgs e) => DrawMouseResponseCurve();
    private void MouseVelocityCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMouseVelocity();
    private void DrawMouseVelocity()
    {
        if (_viewModel is null || MouseVelocityCanvas is null || !MouseVelocityCanvas.IsVisible) return;
        var canvas = MouseVelocityCanvas;
        const double cx=112, cy=112, radius=96;
        if (canvas.Tag is not System.Windows.Shapes.Line[] arrows)
        {
            canvas.Children.Clear();
            var frame = new System.Windows.Shapes.Rectangle { Width=208, Height=208, RadiusX=8, RadiusY=8, Stroke=ThemePalette.Brush("PlotGridBrush"), Fill=ThemePalette.Brush("PlotBackgroundBrush") };
            Canvas.SetLeft(frame,8); Canvas.SetTop(frame,8); canvas.Children.Add(frame);
            var circle = new System.Windows.Shapes.Ellipse { Width=2*radius, Height=2*radius, Stroke=ThemePalette.Brush("PlotGridBrush") };
            Canvas.SetLeft(circle,cx-radius); Canvas.SetTop(circle,cy-radius); canvas.Children.Add(circle);
            void Line(double x1,double y1,double x2,double y2,WpfBrush brush,double thickness) => canvas.Children.Add(new System.Windows.Shapes.Line { X1=x1,Y1=y1,X2=x2,Y2=y2,Stroke=brush,StrokeThickness=thickness });
            Line(cx-radius,cy,cx+radius,cy,circle.Stroke,1); Line(cx,cy-radius,cx,cy+radius,circle.Stroke,1);
            var center = new System.Windows.Shapes.Ellipse { Width=6, Height=6, Fill=ThemePalette.Brush("MutedBrush") };
            Canvas.SetLeft(center,cx-3); Canvas.SetTop(center,cy-3); canvas.Children.Add(center);
            arrows = Enumerable.Range(0, 3).Select(_ => new System.Windows.Shapes.Line { Stroke=ThemePalette.Brush("BlueDataBrush"), StrokeThickness=2.5 }).ToArray();
            foreach (var arrow in arrows) canvas.Children.Add(arrow);
            canvas.Tag = arrows;
        }
        double x=_viewModel.MouseVelocityX, y=_viewModel.MouseVelocityY, speed=Math.Sqrt(x*x+y*y);
        foreach (var arrow in arrows) arrow.Visibility = speed==0 ? Visibility.Collapsed : Visibility.Visible;
        if (speed==0) return;
        double length=Math.Min(radius,speed/1000*radius), dx=x/speed, dy=y/speed;
        double tx=cx+dx*length, ty=cy+dy*length, head=Math.Min(9,length/2);
        void Move(System.Windows.Shapes.Line line,double x1,double y1,double x2,double y2)
        { line.X1=x1; line.Y1=y1; line.X2=x2; line.Y2=y2; }
        Move(arrows[0],cx,cy,tx,ty);
        Move(arrows[1],tx,ty,tx-head*(dx+dy),ty-head*(dy-dx));
        Move(arrows[2],tx,ty,tx-head*(dx-dy),ty-head*(dy+dx));
    }
    private void DrawMouseResponseCurve()
    {
        if (_viewModel is null || MouseResponseCanvas is null || MouseResponseCanvas.ActualWidth < 100 || !_viewModel.IsMotionPage || !_viewModel.MouseMotionMode || _suspendEngineeringProfileDraftSync) return;
        MotionProfile p=_viewModel.CaptureCurrentEngineeringMotionSnapshot(_viewModel.ProfileName);
        bool fine=MouseFineCurve?.IsChecked==true, wide=MouseWideCurve?.IsChecked==true;
        double maxX=fine?2:300, maxY=fine?(wide?800:40):(wide?120000:12000);
        double left=58,top=20,right=MouseResponseCanvas.ActualWidth-22,bottom=MouseResponseCanvas.ActualHeight-34;
        if (bottom<=top || right<=left) return;
        double X(double x)=>left+x/maxX*(right-left);
        double Y(double y)=>bottom-y/maxY*(bottom-top);
        MouseResponseCanvas.Children.Clear();
        void Line(double x1,double y1,double x2,double y2,WpfBrush brush)=>MouseResponseCanvas.Children.Add(new System.Windows.Shapes.Line { X1=x1,Y1=y1,X2=x2,Y2=y2,Stroke=brush,StrokeThickness=1 });
        void Label(string text,double x,double y) { var label=new TextBlock {Text=text,FontSize=10,Foreground=ThemePalette.Brush("MutedBrush")}; Canvas.SetLeft(label,x);Canvas.SetTop(label,y);MouseResponseCanvas.Children.Add(label); }
        for(int i=0;i<=4;i++) { double u=i/4.0; Line(left,Y(u*maxY),right,Y(u*maxY),ThemePalette.Brush("PlotGridBrush")); Label((u*maxY).ToString("G"),2,Y(u*maxY)-7); Line(X(u*maxX),top,X(u*maxX),bottom,ThemePalette.Brush("PlotGridBrush")); Label((u*maxX).ToString("G"),X(u*maxX)-8,bottom+3); }
        Label("counts/s",2,0);
        Label("°/s",right-12,bottom+17);
        var plot=new Canvas { Width=right-left,Height=bottom-top,ClipToBounds=true }; Canvas.SetLeft(plot,left);Canvas.SetTop(plot,top);MouseResponseCanvas.Children.Add(plot);
        var reference=new System.Windows.Shapes.Line {X1=0,Y1=bottom-top,X2=right-left,Y2=Y(maxX*10)-top,Stroke=ThemePalette.Brush("PlotOutlineBrush"),StrokeThickness=1,StrokeDashArray=new DoubleCollection{4,3}};plot.Children.Add(reference);
        void Curve(bool vertical,WpfBrush brush,double thickness,bool dashed)
        {
            var line=new Polyline {Stroke=brush,StrokeThickness=thickness}; if(dashed)line.StrokeDashArray=new DoubleCollection{5,3};
            for(int i=0;i<=240;i++) { double u=maxX*i/240, rate=u*MouseResponseMapping.LowSpeedFactor(u,p.MouseLowSpeedCutoff); var r=MouseResponseMapping.Map(p,vertical?0:rate,vertical?rate:0); line.Points.Add(new Point(X(u)-left,Y(Math.Abs(vertical?r.Y:r.X))-top)); }
            plot.Children.Add(line);
        }
        if(p.MouseHorizontalEnabled)Curve(false,ThemePalette.Brush("BlueDataBrush"),MouseCurveY?.IsChecked==true?1:2.5,false);
        if(p.MouseVerticalEnabled)Curve(true,ThemePalette.Brush("GreenDataBrush"),MouseCurveX?.IsChecked==true?1:2.5,true);
    }

    private void GyroStickResponseCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawGyroStickResponseCurve();
    private void GyroStickCurveOption_Changed(object sender, RoutedEventArgs e) => DrawGyroStickResponseCurve();
    private void DrawGyroStickResponseCurve()
    {
        if (_viewModel is null || GyroStickResponseCanvas is null || GyroStickResponseCanvas.ActualWidth < 100 || !_viewModel.IsMotionPage || !_viewModel.GyroStickMode || _suspendEngineeringProfileDraftSync) return;
        MotionProfile p=_viewModel.CaptureCurrentEngineeringMotionSnapshot(_viewModel.ProfileName);
        bool fine=GyroStickFineCurve?.IsChecked==true;
        double maxX=fine?5:300, maxY=100;
        double left=58,top=20,right=GyroStickResponseCanvas.ActualWidth-22,bottom=GyroStickResponseCanvas.ActualHeight-34;
        if (bottom<=top || right<=left) return;
        double X(double x)=>left+x/maxX*(right-left);
        double Y(double y)=>bottom-y/maxY*(bottom-top);
        GyroStickResponseCanvas.Children.Clear();
        void Line(double x1,double y1,double x2,double y2,WpfBrush brush)=>GyroStickResponseCanvas.Children.Add(new System.Windows.Shapes.Line { X1=x1,Y1=y1,X2=x2,Y2=y2,Stroke=brush,StrokeThickness=1 });
        void Label(string text,double x,double y) { var label=new TextBlock {Text=text,FontSize=10,Foreground=ThemePalette.Brush("MutedBrush")}; Canvas.SetLeft(label,x);Canvas.SetTop(label,y);GyroStickResponseCanvas.Children.Add(label); }
        for(int i=0;i<=4;i++) { double u=i/4.0; Line(left,Y(u*maxY),right,Y(u*maxY),ThemePalette.Brush("PlotGridBrush")); Label((u*maxY).ToString("G"),2,Y(u*maxY)-7); Line(X(u*maxX),top,X(u*maxX),bottom,ThemePalette.Brush("PlotGridBrush")); Label((u*maxX).ToString("G"),X(u*maxX)-8,bottom+3); }
        Label("%",2,0);
        Label("°/s",right-12,bottom+17);
        var plot=new Canvas { Width=right-left,Height=bottom-top,ClipToBounds=true }; Canvas.SetLeft(plot,left);Canvas.SetTop(plot,top);GyroStickResponseCanvas.Children.Add(plot);
        void Curve(MotionProfile settings,bool vertical,WpfBrush brush,double thickness,bool dashed)
        {
            var line=new Polyline {Stroke=brush,StrokeThickness=thickness}; if(dashed)line.StrokeDashArray=new DoubleCollection{5,3};
            for(int i=0;i<=240;i++) { double u=maxX*i/240, rate=u*MouseResponseMapping.LowSpeedFactor(u,settings.GyroStickLowSpeedCutoff); var r=GyroStickResponseMapping.Map(settings,vertical?0:rate,vertical?rate:0); line.Points.Add(new Point(X(u)-left,Y(100*Math.Abs(vertical?r.Y:r.X))-top)); }
            plot.Children.Add(line);
        }
        bool linked = GyroStickCurveLinked?.IsChecked == true && p.GyroStickHorizontalEnabled && p.GyroStickVerticalEnabled;
        bool referenceVertical = p.GyroStickVerticalEnabled && (!p.GyroStickHorizontalEnabled || GyroStickCurveY?.IsChecked == true);
        if ((p.GyroStickHorizontalEnabled || p.GyroStickVerticalEnabled) && (!linked || p.GyroStickFullScaleX == p.GyroStickFullScaleY))
        {
            MotionProfile linear = p.CloneValidated();
            linear.GyroStickLowSpeedCutoff = linear.GyroStickZeroDps = linear.GyroStickInnerPercent = linear.GyroStickOuterPercent = 0;
            linear.GyroStickPower = 1;
            linear.GyroStickAccelerationEnabled = false;
            Curve(linear,referenceVertical,ThemePalette.Brush("PlotOutlineBrush"),1,true);
        }
        if(p.GyroStickHorizontalEnabled)Curve(p,false,ThemePalette.Brush("BlueDataBrush"),GyroStickCurveY?.IsChecked==true?1:2.5,false);
        if(p.GyroStickVerticalEnabled)Curve(p,true,ThemePalette.Brush("GreenDataBrush"),GyroStickCurveX?.IsChecked==true?1:2.5,true);
    }

    private void DrawTiltResponseCurve()
    {
        if (_viewModel is null || TiltResponseCanvas is null || TiltResponseCanvas.ActualWidth < 80 || _suspendEngineeringProfileDraftSync || !_viewModel.IsMotionPage) return;
        MotionProfile profile = _viewModel.CaptureCurrentEngineeringMotionSnapshot(_viewModel.ProfileName);
        double left = 37, top = 10, bottom = TiltResponseCanvas.ActualHeight - 23, right = TiltResponseCanvas.ActualWidth - 20;
        double X(double angle) => left + angle / 90 * (right - left);
        double Y(double value) => bottom - value * (bottom - top);
        TiltResponseCanvas.Children.Clear();
        void Line(double x1, double y1, double x2, double y2, WpfBrush brush)
            => TiltResponseCanvas.Children.Add(new System.Windows.Shapes.Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = 1 });
        void Label(string text, double x, double y)
        {
            var label = new TextBlock { Text = text, FontSize = 10, Foreground = ThemePalette.Brush("MutedBrush") };
            Canvas.SetLeft(label, x); Canvas.SetTop(label, y); TiltResponseCanvas.Children.Add(label);
        }
        for (int i = 0; i <= 4; i++)
        {
            double y = Y(i / 4.0); Line(left, y, right, y, ThemePalette.Brush("PlotGridBrush")); Label($"{i * 25}%", 2, y - 7);
        }
        for (int i = 0; i <= 3; i++)
        {
            double x = X(i * 30); Line(x, top, x, bottom, ThemePalette.Brush("PlotGridBrush")); Label($"{i * 30}°", x - 9, bottom + 3);
        }
        if (!profile.TiltHorizontalEnabled && !profile.TiltVerticalEnabled) return;
        bool vertical = profile.TiltVerticalEnabled && (!profile.TiltHorizontalEnabled || TiltCurveVertical?.IsChecked == true);
        double deadzone = vertical ? profile.VerticalDeadzoneDegrees : profile.DeadzoneDegrees;
        bool linked = TiltCurveLinked?.IsChecked == true && profile.TiltHorizontalEnabled && profile.TiltVerticalEnabled;
        bool commonReference = !linked || (profile.FullScaleDegrees == profile.VerticalFullScaleDegrees && profile.DeadzoneDegrees == profile.VerticalDeadzoneDegrees);
        if (deadzone > 0 && commonReference)
        {
            var shade = new System.Windows.Shapes.Rectangle { Width = X(Math.Min(90, deadzone)) - left, Height = bottom - top, Fill = ThemePalette.Brush("PlotDeadBrush"), Opacity = 0.35 };
            Canvas.SetLeft(shade, left); Canvas.SetTop(shade, top); TiltResponseCanvas.Children.Add(shade);
        }
        void Curve(MotionProfile p, bool axisY, WpfBrush brush, double thickness, bool dashed = false)
        {
            var line = new Polyline { Stroke = brush, StrokeThickness = thickness };
            if (dashed) line.StrokeDashArray = new DoubleCollection { 4, 3 };
            for (int i = 0; i <= 180; i++)
            {
                double angle = i / 2.0;
                line.Points.Add(new Point(X(angle), Y(TiltResponseMapping.MapAngle(p, angle, axisY).FinalNormalized)));
            }
            TiltResponseCanvas.Children.Add(line);
        }
        MotionProfile linear = profile.CloneValidated();
        linear.MidRangeBoostEnabled = linear.VerticalMidRangeBoostEnabled = false;
        if (commonReference) Curve(linear, vertical, ThemePalette.Brush("PlotOutlineBrush"), 1, true);
        if (_viewModel.TiltHorizontalEnabled) Curve(profile, false, ThemePalette.Brush("BlueDataBrush"), linked ? 2.5 : vertical ? 1.5 : 2.5);
        if (_viewModel.TiltVerticalEnabled) Curve(profile, true, ThemePalette.Brush("GreenDataBrush"), linked ? 2.5 : vertical ? 2.5 : 1.5, linked);
    }

    private void MotionNumericInput_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is WpfTextBox textBox)
        {
            TryCommitEngineeringMotionNumericInput(textBox);
        }
    }

    private bool TryCommitEngineeringMotionNumericInput(WpfTextBox textBox)
    {
        if (textBox.Tag is not string tag || !tag.StartsWith("motion:", StringComparison.Ordinal))
        {
            return true;
        }

        string raw = (textBox.Text ?? string.Empty).Trim();
        bool parsed = double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
                      double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        string propertyName = tag["motion:".Length..];
        bool linked = propertyName.StartsWith("Linked", StringComparison.Ordinal);
        if (linked && (_suspendEngineeringProfileDraftSync || _refreshingTiltSliders)) return true;
        if (linked && raw.Length == 0)
        {
            var values = LinkedTiltValues(propertyName);
            if (values.X != values.Y) return true;
        }
        if (MotionDisplayScale.IsConverted(propertyName))
        {
            // Display rounding is not an edit. In particular, focus loss after loading a
            // historical value must not quantize its underlying physical parameter.
            var current = linked ? LinkedTiltValues(propertyName) :
                (_viewModel.MotionDisplayRawValue(propertyName), _viewModel.MotionDisplayRawValue(propertyName));
            if (current.Item1 == current.Item2 && raw == MotionDisplayScale.Format(propertyName, current.Item1)) return true;
            if (parsed)
            {
                var range = _viewModel.MotionDisplayRawRange(propertyName);
                value = MotionDisplayScale.ToRaw(propertyName, value, range.Minimum, range.Maximum);
            }
        }
        void RestoreAcceptedText()
        {
            if (linked)
            {
                var values = LinkedTiltValues(propertyName);
                textBox.Text = values.X == values.Y ? MotionDisplayScale.Format(propertyName, values.X) : string.Empty;
            }
            else textBox.GetBindingExpression(WpfTextBox.TextProperty)?.UpdateTarget();
        }
        LocalizedMessage? error = null;
        bool accepted = parsed && TryCommitTiltEditorValue(propertyName, value, out error);
        if (!accepted)
        {
            // Keep the accepted editor model authoritative: invalid text is rejected visibly and the
            // textbox is restored to the last accepted value instead of silently persisting stale data.
            RestoreAcceptedText();
            _motionInputValidationMessage = parsed
                ? error ?? new LocalizedMessage("Loc.B4.Profile.Validation.Invalid", "参数值无效。")
                : new LocalizedMessage("Loc.B4.Profile.Validation.Number", "请输入有效数字。");
            MotionInputValidationText.Text = _motionInputValidationMessage.Resolve();
            MotionInputValidationText.Visibility = Visibility.Visible;
            _motionSettingsFeedbackPending = false;
            ShowMotionSettingsBanner(false);
            return false;
        }

        RestoreAcceptedText();
        if (linked) RefreshTiltResponseEditor();
        _motionInputValidationMessage = null;
        MotionInputValidationText.Visibility = Visibility.Collapsed;
        return true;
    }

    private void SetEngineeringProfileSwitchUiBusy(bool busy)
    {
        bool effectiveBusy = busy || IsGlobalGuiTransitionActive || _engineeringProfileSwitchInProgress || _exitInProgress;
        ProfileSelectorButton.IsEnabled = !effectiveBusy;
        ProfileWorkspaceRoot.IsEnabled = !effectiveBusy;
        ProfileEngineeringFlyoutLayer.IsEnabled = !effectiveBusy;
        InputMappingLayoutGrid.IsEnabled = !effectiveBusy;
        MotionPageRoot.IsEnabled = !effectiveBusy;
        VibrationPageRoot.IsEnabled = !effectiveBusy;
        Mouse.OverrideCursor = effectiveBusy ? Cursors.Wait : null;
    }

    private static MotionProfile CreateDefaultEngineeringMotionProfile(string profileName)
    {
        MotionProfile profile = MotionProfile.CreateDefault();
        if (!string.IsNullOrWhiteSpace(profileName))
        {
            profile.Name = profileName.Trim();
        }

        profile.ModifiedAt = DateTimeOffset.Now;
        profile.Validate();
        return profile;
    }

    private static InputMappingProfile CreateDefaultEngineeringInputMappingProfile()
        => InputMappingProfile.CreateDefault().CloneValidated();

    private bool ShouldTrackEngineeringMotionProperty(string? propertyName)
        => !string.IsNullOrWhiteSpace(propertyName) && EngineeringMotionPropertyNames.Contains(propertyName, StringComparer.Ordinal);

    private void InputMapping_EngineeringSnapshotChanged(object? sender, EventArgs e)
    {
        if (_stickEditorRow is not null && !ReferenceEquals(_stickEditorRow, _viewModel.InputMapping.SelectedAnalogBinding)) CloseStickTuning();
        if (TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors())
        {
            return;
        }

        // Once Workspace authority is active, InputMapping keeps its established 0/350ms save
        // cadence but routes that save into PersistEngineeringWorkspaceAuthorityAsync. Do not
        // enqueue a second 320ms Workspace timer for the same edit.
        if (_viewModel.InputMapping.UsesEngineeringWorkspaceAuthority)
        {
            return;
        }

        QueueEngineeringProfileDraftAutoSave();
    }

    private void RestoreEngineeringProfileDraftAutoSaveAfterSupersession()
    {
        // Supersession means a newer durable Workspace generation exists or is being written. Keep
        // one payload-sync obligation alive so the newest generation eventually advances both
        // Service last-applied caches. Unlike a disk failure, this is not an error retry loop.
        _profileDraftSavePending = true;
        _profileDraftAutoSaveTimer.Stop();
        if (!_profileEngineeringInitialized ||
            _suspendEngineeringProfileDraftSync ||
            _calibrationFlowActive ||
            IsGlobalGuiTransitionActive ||
            _exitInProgress ||
            _applicationLifetime.IsCancellationRequested)
        {
            return;
        }

        _profileDraftAutoSaveTimer.Start();
    }

    private bool TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors()
    {
        if (!_profileWorkspaceRequiresPayloadMigration ||
            !string.IsNullOrWhiteSpace(_profileWorkspaceWriteBlockReason) ||
            !_viewModel.InputMapping.IsLoaded)
        {
            return false;
        }

        string activeName = GetProfileName(_engineeringActiveProfileId) ?? "桌面配置";
        MotionProfile sharedMotion = _viewModel.CaptureEngineeringMotionSnapshot(activeName);
        InputMappingProfile sharedInput = _viewModel.InputMapping.CaptureEngineeringSnapshot();
        var previousPayloads = _engineeringProfiles.ToDictionary(
            profile => profile.Id,
            profile => (Motion: profile.MotionProfile.CloneValidated(), Input: profile.InputMappingProfile.CloneValidated()));

        _suspendEngineeringProfileDraftSync = true;
        try
        {
            foreach (var profile in _engineeringProfiles)
            {
                profile.MotionProfile = sharedMotion.CloneValidated();
                profile.MotionProfile.Name = profile.Name;
                profile.InputMappingProfile = sharedInput.CloneValidated();
            }
        }
        finally
        {
            _suspendEngineeringProfileDraftSync = false;
        }

        if (!SaveEngineeringProfileState(migrationCommit: true))
        {
            foreach (var profile in _engineeringProfiles)
            {
                if (previousPayloads.TryGetValue(profile.Id, out var previous))
                {
                    profile.MotionProfile = previous.Motion;
                    profile.InputMappingProfile = previous.Input;
                }
            }
            return false;
        }

        _profileWorkspaceRequiresPayloadMigration = false;
        _profileWorkspaceNeedsCanonicalMigration = false;
        return true;
    }

    private void HandleActiveEngineeringMotionEditorChanged()
    {
        if (_suspendEngineeringProfileDraftSync) return;
        if (_initializationCompleted && _profileEngineeringInitialized && _viewModel.IsMotionPage)
        {
            _motionSettingsFeedbackPending = true;
            HideMotionSettingsBanner();
        }
        if (TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors())
        {
            return;
        }

        QueueEngineeringProfileDraftAutoSave();
    }

    private void QueueEngineeringProfileDraftAutoSave()
    {
        if (_viewModel.IsFatalWriteGuardEngaged ||
            !_profileEngineeringInitialized ||
            _suspendEngineeringProfileDraftSync)
        {
            return;
        }

        _profileDraftSavePending = true;
        _profileDraftAutoSaveTimer.Stop();
        if (_calibrationFlowActive || _tiltSliderDragging)
        {
            return;
        }
        _profileDraftAutoSaveTimer.Start();
    }

    private bool FlushPendingEngineeringProfileDraftChanges()
    {
        if (!EnsureProfileEngineeringInitialized() ||
            !CanPersistEngineeringWorkspace(migrationCommit: false))
        {
            CompleteMotionSettingsFeedback(false);
            return false;
        }

        bool motionDraftPending = _profileDraftSavePending || _workspaceWritesInProgress > 0;
        bool mappingDraftPending = _viewModel.InputMapping.IsDirty;
        if (!motionDraftPending && !mappingDraftPending)
        {
            return true;
        }

        _profileDraftAutoSaveTimer.Stop();
        bool saved = SaveEngineeringProfileState();
        _profileDraftSavePending = !saved;
        if (saved && (motionDraftPending || mappingDraftPending))
        {
            // The barrier made the exact pending payloads durable, but durability alone does not
            // advance the Service last-applied caches. Keep reconciliation explicit for BOTH
            // Motion and Mapping: a cancelled calibration prompt, inactive-profile metadata edit,
            // or a superseded independent autosave must not strand Service behind Workspace.
            ScheduleEngineeringProfileReconcileRetry();
        }
        return saved;
    }

    private Task<bool> PersistEngineeringWorkspaceAuthorityAsync(CancellationToken cancellationToken)
    {
        if (_engineeringDeferredInputMappingCommitInProgress)
        {
            _engineeringDeferredWorkspaceWritePending = true;
            _profileDraftSavePending = true;
            return Task.FromResult(false);
        }

        return PersistEngineeringWorkspaceAuthorityCoreAsync(null, cancellationToken);
    }

    private async Task<bool> PersistEngineeringDeferredInputMappingAuthorityAsync(
        InputMappingProfile deferredDraft,
        CancellationToken cancellationToken)
    {
        if (_engineeringDeferredInputMappingCommitInProgress)
        {
            return false;
        }

        _engineeringDeferredInputMappingCommitInProgress = true;
        _engineeringDeferredWorkspaceWritePending = false;
        try
        {
            bool committed = await PersistEngineeringWorkspaceAuthorityCoreAsync(deferredDraft, cancellationToken);
            if (committed)
            {
                // The explicit draft was injected only into the private persistence DTO while the
                // shared Workspace model intentionally remained on the deferred baseline. Once the
                // draft is durable, hand the exact same payload back to the shared active entry
                // before generic writers are released. Otherwise create-from-current/copy/rename can
                // consume the stale baseline even though the Macro save already reported success.
                EngineeringProfileEntry? sharedActive = GetProfile(_engineeringActiveProfileId);
                if (sharedActive is not null)
                {
                    sharedActive.InputMappingProfile = deferredDraft.CloneValidated();
                }

                // Close the ViewModel persistence transaction while generic Workspace writers are
                // still excluded. Releasing this writer lock first would briefly expose the old
                // deferred baseline after the draft was already durable, allowing a background or
                // hardware-triggered generic writer to overwrite the successful Macro commit.
                _viewModel.InputMapping.AcceptDeferredPersistenceCommit();
            }
            return committed;
        }
        finally
        {
            _engineeringDeferredInputMappingCommitInProgress = false;
            bool replayDeferredWorkspaceWrite = _engineeringDeferredWorkspaceWritePending;
            _engineeringDeferredWorkspaceWritePending = false;
            if (replayDeferredWorkspaceWrite &&
                _profileDraftSavePending &&
                !_calibrationFlowActive &&
                !_suspendEngineeringProfileDraftSync &&
                !IsGlobalGuiTransitionActive &&
                !_exitInProgress &&
                !_applicationLifetime.IsCancellationRequested)
            {
                _profileDraftAutoSaveTimer.Stop();
                _profileDraftAutoSaveTimer.Start();
            }
        }
    }

    private async Task<bool> PersistEngineeringWorkspaceAuthorityCoreAsync(
        InputMappingProfile? explicitInputMappingDraft,
        CancellationToken cancellationToken)
    {
        if (!EnsureProfileEngineeringInitialized() ||
            !CanPersistEngineeringWorkspace(migrationCommit: false))
        {
            CompleteMotionSettingsFeedback(false);
            return false;
        }

        _profileDraftAutoSaveTimer.Stop();
        // Consume only the Motion payload obligation represented by the snapshot we are about to
        // capture. If a newer Motion edit arrives while this asynchronous Workspace save is in
        // flight, QueueEngineeringProfileDraftAutoSave() will set the flag again; a successful
        // completion of this older snapshot must never clear that newer obligation.
        _profileDraftSavePending = false;
        ProfileWorkspaceStateDto state;
        EngineeringProfileEntry? activeState;
        MotionAngleSettings? previousAngles;
        long generation;
        bool preservePreviousGood;
        try
        {
            CaptureActiveProfileEditorSnapshots();
            state = CaptureEngineeringWorkspaceStateForPersistence();
            activeState = state.Profiles.FirstOrDefault(profile => profile.Id == state.ActiveProfileId);
            if (explicitInputMappingDraft is not null)
            {
                if (activeState is null)
                {
                    throw new InvalidOperationException("当前活动配置不存在，无法提交宏草稿。");
                }
                // Generic capture above intentionally saw the deferred baseline. Override only the
                // private persistence DTO for this explicit Macro transaction; the shared editor/
                // Workspace model therefore remains baseline-isolated until the commit succeeds.
                activeState.InputMappingProfile = explicitInputMappingDraft.CloneValidated();
            }
            previousAngles = PrepareAngleMacroReferences(activeState, explicitInputMappingDraft is not null);
            ValidateEngineeringWorkspaceResourceBudget(state);
            preservePreviousGood = _profileWorkspaceCanonicalTrusted;
            generation = Interlocked.Increment(ref _engineeringWorkspaceSaveGeneration);
        }
        catch (Exception ex)
        {
            _profileDraftSavePending = true;
            _viewModel.ReportEngineeringAutoSaveFailure("配置工作区保存快照失败：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.Snapshot", "配置工作区保存快照失败：{0}", WorkspaceErrorDetail(ex)));
            CompleteMotionSettingsFeedback(false);
            return false;
        }

        EngineeringWorkspaceSaveOutcome outcome = await PersistEngineeringWorkspaceDraftAsync(
            state,
            generation,
            preservePreviousGood);
        if (outcome != EngineeringWorkspaceSaveOutcome.Committed ||
            generation != Volatile.Read(ref _engineeringWorkspaceSaveGeneration))
        {
            if (outcome == EngineeringWorkspaceSaveOutcome.Failed)
            {
                if (generation == Volatile.Read(ref _engineeringWorkspaceSaveGeneration) && !_profileDraftSavePending)
                    CompleteMotionSettingsFeedback(false);
                _profileDraftSavePending = true;
            }
            else
            {
                RestoreEngineeringProfileDraftAutoSaveAfterSupersession();
            }
            return false;
        }

        _profileWorkspaceCanonicalTrusted = true;
        _profileWorkspaceNeedsCanonicalMigration = false;
        _viewModel.ClearEngineeringWorkspaceSaveError();
        if (!_profileDraftSavePending) CompleteMotionSettingsFeedback(true);
        // Do not assign _profileDraftSavePending here. A newer Motion edit can arrive while the
        // snapshot above is in Task.Run/disk I/O; its pending flag/timer belongs to that newer edit.

        ApplyCommittedAngleMacroReferences(activeState, previousAngles);
        if (activeState is not null)
        {
            await SynchronizeEngineeringServiceCachesAsync(activeState, generation);
        }

        return true;
    }

    private async Task FlushEngineeringProfileDraftAutoSaveAsync()
    {
        _profileDraftAutoSaveTimer.Stop();
        if (_engineeringDeferredInputMappingCommitInProgress)
        {
            _engineeringDeferredWorkspaceWritePending = true;
            _profileDraftSavePending = true;
            return;
        }
        if (!_profileDraftSavePending || _suspendEngineeringProfileDraftSync || _tiltSliderDragging)
        {
            return;
        }

        _profileDraftSavePending = false;
        if (!CanPersistEngineeringWorkspace(migrationCommit: false))
        {
            _profileDraftSavePending = true;
            CompleteMotionSettingsFeedback(false);
            return;
        }

        ProfileWorkspaceStateDto state;
        EngineeringProfileEntry? activeState;
        MotionAngleSettings? previousAngles;
        long generation;
        bool preservePreviousGood;
        try
        {
            CaptureActiveProfileEditorSnapshots();
            state = CaptureEngineeringWorkspaceStateForPersistence();
            activeState = state.Profiles.FirstOrDefault(profile => profile.Id == state.ActiveProfileId);
            previousAngles = PrepareAngleMacroReferences(activeState);
            preservePreviousGood = _profileWorkspaceCanonicalTrusted;
            generation = Interlocked.Increment(ref _engineeringWorkspaceSaveGeneration);
        }
        catch (Exception ex)
        {
            _profileDraftSavePending = true;
            _viewModel.ReportEngineeringAutoSaveFailure("配置文件自动保存快照失败：" + ex.Message,
                new LocalizedMessage("Loc.R1.Workspace.AutoSaveSnapshot", "配置文件自动保存快照失败：{0}", WorkspaceErrorDetail(ex)));
            CompleteMotionSettingsFeedback(false);
            return;
        }

        EngineeringWorkspaceSaveOutcome outcome = await PersistEngineeringWorkspaceDraftAsync(
            state,
            generation,
            preservePreviousGood);
        if (outcome != EngineeringWorkspaceSaveOutcome.Committed ||
            generation != Volatile.Read(ref _engineeringWorkspaceSaveGeneration))
        {
            if (outcome == EngineeringWorkspaceSaveOutcome.Failed)
            {
                if (generation == Volatile.Read(ref _engineeringWorkspaceSaveGeneration) && !_profileDraftSavePending)
                    CompleteMotionSettingsFeedback(false);
                // I/O failure remains degraded/passive; do not create a tight 320 ms disk retry.
                _profileDraftSavePending = true;
            }
            else
            {
                RestoreEngineeringProfileDraftAutoSaveAfterSupersession();
            }
            return;
        }

        _profileWorkspaceCanonicalTrusted = true;
        _profileWorkspaceNeedsCanonicalMigration = false;
        _viewModel.ClearEngineeringWorkspaceSaveError();
        if (!_profileDraftSavePending) CompleteMotionSettingsFeedback(true);

        // Workspace is the user authority. Only after its exact generation is durably committed may
        // the Service last-applied cache be advanced to the same editor snapshot.
        ApplyCommittedAngleMacroReferences(activeState, previousAngles);
        if (activeState is not null)
        {
            await SynchronizeEngineeringServiceCachesAsync(activeState, generation);
        }
    }

    private bool IsEngineeringServiceCacheSynchronizationBlocked =>
        _powerRuntimeSuspended ||
        _powerResumeReconcilePending ||
        IsGlobalGuiTransitionActive ||
        _exitInProgress ||
        _applicationLifetime.IsCancellationRequested;

    private void MarkEngineeringServiceCacheSynchronizationDeferred()
    {
        _engineeringProfileReconcilePending = true;
        if (!IsEngineeringServiceCacheSynchronizationBlocked &&
            !_engineeringProfileReconcileAttemptInProgress)
        {
            ScheduleEngineeringProfileReconcileRetry();
        }
    }

    private void CancelEngineeringServiceCacheSynchronization()
    {
        CancellationTokenSource? cancellation = Volatile.Read(ref _engineeringServiceCacheSyncCancellation);
        if (cancellation is null)
        {
            return;
        }

        MarkEngineeringServiceCacheSynchronizationDeferred();
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task DrainEngineeringServiceCacheSynchronizationAsync()
    {
        await _engineeringWorkspaceCacheSyncGate.WaitAsync();
        _engineeringWorkspaceCacheSyncGate.Release();
    }

    private async Task SynchronizeEngineeringServiceCachesAsync(
        EngineeringProfileEntry durableActiveState,
        long generation)
    {
        MotionProfile durableMotion = durableActiveState.MotionProfile.CloneValidated();
        InputMappingProfile durableMapping = durableActiveState.InputMappingProfile.CloneValidated();

        // The Workspace commit is already authoritative even when the disposable Service cache must
        // wait. Acknowledge the local editor before applying the Runtime/cache admission barrier.
        _viewModel.InputMapping.AcknowledgeEngineeringWorkspaceDurable(durableMapping);
        if (IsEngineeringServiceCacheSynchronizationBlocked)
        {
            MarkEngineeringServiceCacheSynchronizationDeferred();
            return;
        }

        await _engineeringWorkspaceCacheSyncGate.WaitAsync();
        CancellationTokenSource? syncCancellation = null;
        try
        {
            if (generation != Volatile.Read(ref _engineeringWorkspaceSaveGeneration) ||
                IsEngineeringServiceCacheSynchronizationBlocked)
            {
                MarkEngineeringServiceCacheSynchronizationDeferred();
                return;
            }

            syncCancellation = CancellationTokenSource.CreateLinkedTokenSource(_applicationLifetime.Token);
            CancellationTokenSource? prior = Interlocked.Exchange(
                ref _engineeringServiceCacheSyncCancellation,
                syncCancellation);
            prior?.Dispose();

            // Service files are disposable last-applied caches. Serialize cache synchronization
            // across Workspace generations so a slower older generation can never overwrite a
            // newer durable Workspace payload. Global/Power admission cancels this disposable leg
            // and leaves Workspace authoritative for later reconciliation.
            bool motionSynchronized = await _viewModel.TryPersistEngineeringMotionSnapshotAsync(
                durableMotion,
                syncCancellation.Token);
            if (syncCancellation.IsCancellationRequested ||
                generation != Volatile.Read(ref _engineeringWorkspaceSaveGeneration) ||
                IsEngineeringServiceCacheSynchronizationBlocked)
            {
                MarkEngineeringServiceCacheSynchronizationDeferred();
                return;
            }

            bool mappingSynchronized = await _viewModel.InputMapping.TryPersistEngineeringCacheSnapshotAsync(
                durableMapping,
                syncCancellation.Token);
            if (syncCancellation.IsCancellationRequested ||
                generation != Volatile.Read(ref _engineeringWorkspaceSaveGeneration) ||
                IsEngineeringServiceCacheSynchronizationBlocked)
            {
                MarkEngineeringServiceCacheSynchronizationDeferred();
                return;
            }

            if (!motionSynchronized || !mappingSynchronized)
            {
                MarkEngineeringServiceCacheSynchronizationDeferred();
            }
        }
        finally
        {
            if (syncCancellation is not null)
            {
                Interlocked.CompareExchange(
                    ref _engineeringServiceCacheSyncCancellation,
                    null,
                    syncCancellation);
                syncCancellation.Dispose();
            }
            _engineeringWorkspaceCacheSyncGate.Release();
        }
    }

    private async Task<bool> FlushEngineeringProfileDraftsForExitAsync()
    {
        if (!EnsureProfileEngineeringInitialized())
        {
            return false;
        }

        await _engineeringProfileSwitchGate.WaitAsync();
        try
        {
            SetEngineeringProfileSwitchUiBusy(true);
            CommitEngineeringProfileUiInputBarrier();
            _profileDraftAutoSaveTimer.Stop();
            _profileDraftSavePending = false;
            CaptureActiveProfileEditorSnapshots();
            bool workspaceSaved = SaveEngineeringProfileState();
            await _viewModel.InputMapping.DrainPendingSaveAsync();
            await _viewModel.DrainEngineeringMotionSaveAsync();
            return workspaceSaved;
        }
        finally
        {
            _engineeringProfileSwitchGate.Release();
        }
    }

    private void CaptureActiveProfileEditorSnapshots(bool allowRecovery = false)
    {
        if (!_profileEngineeringInitialized || _suspendEngineeringProfileDraftSync)
        {
            return;
        }

        var profile = GetProfile(_engineeringActiveProfileId);
        if (profile is null)
        {
            return;
        }

        profile.MotionProfile = allowRecovery
            ? _viewModel.CaptureEngineeringMotionSnapshot(profile.Name)
            : _viewModel.CaptureCurrentEngineeringMotionSnapshot(profile.Name);
        profile.InputMappingProfile = _viewModel.InputMapping.CaptureEngineeringSnapshot();
    }

    private void LoadEngineeringActiveProfileIntoEditors(long generation)
    {
        if (generation < _engineeringProfileCommittedGeneration)
        {
            return;
        }

        if (_profileWorkspaceRequiresPayloadMigration && !TryMigrateLegacyEngineeringProfilePayloadsFromCurrentEditors())
        {
            return;
        }

        var profile = GetProfile(_engineeringActiveProfileId);
        if (profile is null)
        {
            return;
        }

        CloseMotionActivationEditor();
        CloseAngleBindingEditor();
        _suspendEngineeringProfileDraftSync = true;
        try
        {
            _viewModel.LoadEngineeringMotionSnapshot(profile.MotionProfile, profile.Name);
            _motionSettingsFeedbackPending = false;
            HideMotionSettingsBanner();
            _motionInputValidationMessage = null;
            MotionInputValidationText.Visibility = Visibility.Collapsed;
            _viewModel.InputMapping.LoadEngineeringSnapshot(profile.InputMappingProfile);
        }
        finally
        {
            _suspendEngineeringProfileDraftSync = false;
        }
        SelectDefaultTiltCurveAxis();
        SelectDefaultMouseCurveAxis();
        SelectDefaultGyroStickCurveAxis();
        RefreshTiltResponseEditor();
    }

    private void AddProfileButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
        OpenProfileEditor(sender as FrameworkElement ?? ProfileSelectorButton, null, rename: false);
    }

    private void OpenProfileEditor(FrameworkElement placementTarget, EngineeringProfileEntry? profile, bool rename)
    {
        EnsureProfileEngineeringInitialized();
        _profileEditorIsRename = rename;
        _profileEditorTargetId = profile?.Id;
        ProfileCreateTitle.Text = rename ? B3L("Loc.B3.Profile.Editor.RenameTitle", "重命名配置") : B3L("Loc.B3.Profile.AddProfile", "添加配置");
        ProfileCreateNameTextBox.Text = rename ? profile?.Name ?? string.Empty : string.Empty;
        ProfileCreateSourcePanel.Visibility = rename ? Visibility.Collapsed : Visibility.Visible;
        ProfileCreateConfirmButton.Content = rename ? B3L("Loc.B3.Profile.Editor.Save", "保存") : B3L("Loc.B3.Profile.Editor.Create", "创建");
        if (!rename)
        {
            ProfileCreateFromDesktopRadio.IsChecked = true;
            ProfileCreateFromCurrentRadio.IsChecked = false;
            ProfileCreateFromDefaultRadio.IsChecked = false;
        }
        ShowProfileEngineeringFlyout(ProfileCreatePopup, placementTarget, ProfileEngineeringFlyoutPlacement.Below, 7);
        Dispatcher.BeginInvoke(() =>
        {
            ProfileCreateNameTextBox.Focus();
            ProfileCreateNameTextBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private async void ProfileCreateConfirm_Click(object sender, RoutedEventArgs e)
    {
        string name = (ProfileCreateNameTextBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ProfileCreateValidationText.Text = B3L("Loc.B3.Profile.Editor.NameRequired", "请输入配置名称");
            ProfileCreateValidationText.Visibility = Visibility.Visible;
            return;
        }

        if (_engineeringProfiles.Any(profile =>
            profile.Id != _profileEditorTargetId &&
            profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ProfileCreateValidationText.Text = B3L("Loc.B3.Profile.Editor.DuplicateName", "已存在同名配置");
            ProfileCreateValidationText.Visibility = Visibility.Visible;
            return;
        }

        if (!_profileEditorIsRename && IsEngineeringProfileActivationBlockedByMotionTransition())
        {
            return;
        }

        FlushPendingEngineeringProfileDraftChanges();
        ProfileCreateValidationText.Visibility = Visibility.Collapsed;
        if (_profileEditorIsRename && _profileEditorTargetId.HasValue)
        {
            var target = GetProfile(_profileEditorTargetId.Value);
            if (target is not null)
            {
                target.Name = name;
                target.MotionProfile.Name = name;
                if (target.Id == _engineeringActiveProfileId)
                {
                    LoadEngineeringActiveProfileIntoEditors(_engineeringProfileCommittedGeneration);
                    if (!await ActivateEngineeringProfileAsync(
                            target.Id,
                            EngineeringProfileActivationMode.Reconcile))
                    {
                        ScheduleEngineeringProfileReconcileRetry();
                    }
                }
            }
        }
        else
        {
            EngineeringProfileEntry? sourceProfile = null;
            bool createDefault = ProfileCreateFromDefaultRadio.IsChecked == true;
            if (!createDefault)
            {
                if (ProfileCreateFromCurrentRadio.IsChecked == true)
                {
                    sourceProfile = GetProfile(_engineeringActiveProfileId);
                }
                else
                {
                    sourceProfile = GetProfile(DesktopProfileId);
                }
            }

            MotionProfile motionSnapshot = createDefault
                ? CreateDefaultEngineeringMotionProfile(name)
                : sourceProfile?.MotionProfile?.CloneValidated() ?? CreateDefaultEngineeringMotionProfile(name);
            motionSnapshot.Name = name;
            motionSnapshot.ModifiedAt = DateTimeOffset.Now;

            InputMappingProfile inputSnapshot = createDefault
                ? CreateDefaultEngineeringInputMappingProfile()
                : sourceProfile?.InputMappingProfile?.CloneValidated() ?? CreateDefaultEngineeringInputMappingProfile();

            var created = new EngineeringProfileEntry
            {
                Id = Guid.NewGuid(),
                Name = name,
                IconKey = DefaultProfileIconKey,
                IconColorKey = createDefault ? DefaultProfileColorKey : sourceProfile?.IconColorKey ?? DefaultProfileColorKey,
                IsDesktop = false,
                ShortcutEnabled = false,
                IsDisabled = false,
                MotionProfile = motionSnapshot,
                InputMappingProfile = inputSnapshot
            };
            created.MotionProfile.Id = created.Id;
            _engineeringProfiles.Add(created);
            if (!await ActivateEngineeringProfileFromUserAsync(created.Id))
            {
                SaveEngineeringProfileState();
            }
        }

        SaveEngineeringProfileState();
        HideProfileEngineeringFlyout(ProfileCreatePopup);
        RefreshEngineeringProfileUi();
    }

    private void ProfileCreateCancel_Click(object sender, RoutedEventArgs e)
    {
        HideProfileEngineeringFlyout(ProfileCreatePopup);
        ProfileCreateValidationText.Visibility = Visibility.Collapsed;
    }

    private async Task CopyEngineeringProfileAsync(EngineeringProfileEntry source)
    {
        if (IsEngineeringProfileActivationBlockedByMotionTransition())
        {
            return;
        }

        FlushPendingEngineeringProfileDraftChanges();
        string baseName = source.Name + B3L("Loc.B3.Profile.CopySuffix", " - 副本");
        string candidate = baseName;
        int suffix = 2;
        while (_engineeringProfiles.Any(profile => profile.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseName}{suffix++}";
        }

        var copy = new EngineeringProfileEntry
        {
            Id = Guid.NewGuid(),
            Name = candidate,
            IconKey = DefaultProfileIconKey,
            IconColorKey = source.IconColorKey,
            IsDesktop = false,
            ShortcutEnabled = false,
            IsDisabled = false,
            MotionProfile = source.MotionProfile?.CloneValidated() ?? CreateDefaultEngineeringMotionProfile(candidate),
            InputMappingProfile = source.InputMappingProfile?.CloneValidated() ?? CreateDefaultEngineeringInputMappingProfile()
        };
        copy.MotionProfile.Name = candidate;
        copy.MotionProfile.Id = copy.Id;
        _engineeringProfiles.Add(copy);
        if (!await ActivateEngineeringProfileFromUserAsync(copy.Id))
        {
            SaveEngineeringProfileState();
        }
        RefreshEngineeringProfileUi();
    }

    private async Task DeleteEngineeringProfileAsync(EngineeringProfileEntry profile)
    {
        if (profile.IsDesktop || (IsEngineeringProfileActivationBlockedByMotionTransition() && _engineeringActiveProfileId == profile.Id))
        {
            return;
        }

        bool confirmed = ConfirmationDialog.ShowWarning(
            this,
            B3L("Loc.B3.Profile.Delete.Title", "删除配置"),
            B3LF("Loc.B3.Profile.Delete.Confirm", $"确定删除『{profile.Name}』吗？\n\n该配置的软件关联和快捷键引用也会一并移除。"),
            B3L("Loc.B3.Main.Common.Delete", "删除"));
        if (!confirmed)
        {
            return;
        }

        if (_engineeringActiveProfileId == profile.Id &&
            !await ActivateEngineeringProfileFromUserAsync(DesktopProfileId))
        {
            return;
        }

        foreach (var app in _engineeringApplications.Where(app => app.ProfileId == profile.Id))
        {
            SetApplicationProfileBinding(app, null);
        }
        ClearShortcutReferences(profile.Id);
        _engineeringProfiles.Remove(profile);
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
    }

    private void ClearShortcutReferences(Guid profileId)
    {
        if (_engineeringShortcuts.ShortUp == profileId) _engineeringShortcuts.ShortUp = null;
        if (_engineeringShortcuts.ShortRight == profileId) _engineeringShortcuts.ShortRight = null;
        if (_engineeringShortcuts.ShortDown == profileId) _engineeringShortcuts.ShortDown = null;
        if (_engineeringShortcuts.ShortLeft == profileId) _engineeringShortcuts.ShortLeft = null;
        if (_engineeringShortcuts.LongRight == profileId) _engineeringShortcuts.LongRight = null;
        if (_engineeringShortcuts.LongDown == profileId) _engineeringShortcuts.LongDown = null;
        if (_engineeringShortcuts.LongLeft == profileId) _engineeringShortcuts.LongLeft = null;
    }

    private void AddApplicationButton_Click(object sender, RoutedEventArgs e)
    {
        EnsureProfileEngineeringInitialized();
        var dialog = new OpenFileDialog
        {
            Title = B3L("Loc.B3.Profile.FileDialog.Add", "添加游戏或软件"),
            Filter = B3L("Loc.B3.Profile.FileDialog.Filter", "Windows 程序 (*.exe)|*.exe|所有文件 (*.*)|*.*"),
            Multiselect = false,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        string fullPath = IoPath.GetFullPath(dialog.FileName);
        var existing = _engineeringApplications.FirstOrDefault(app =>
            app.ExecutablePath.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ShowProfileWorkspaceBanner(B3L("Loc.B3.Profile.ApplicationAlreadyAdded", "当前软件已添加到工作台"));
            return;
        }

        string displayName = GetEngineeringApplicationDisplayName(fullPath);
        try
        {
            ValidateEngineeringApplicationCount(_engineeringApplications.Count + 1);
            ValidateEngineeringApplicationFields(displayName, fullPath);
        }
        catch (WorkspaceResourceBudgetException ex)
        {
            ShowProfileWorkspaceBanner(ex.Presentation.Resolve());
            return;
        }

        _engineeringApplications.Add(new EngineeringApplicationEntry
        {
            Id = Guid.NewGuid(),
            DisplayName = displayName,
            ExecutablePath = fullPath,
            ProfileId = null,
            AutoSwitchEnabled = false
        });
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
    }

    private void ReselectEngineeringApplication(EngineeringApplicationEntry app)
    {
        var dialog = new OpenFileDialog
        {
            Title = B3L("Loc.B3.Profile.FileDialog.Reselect", "重新选择程序"),
            Filter = B3L("Loc.B3.Profile.FileDialog.Filter", "Windows 程序 (*.exe)|*.exe|所有文件 (*.*)|*.*"),
            Multiselect = false,
            CheckFileExists = true,
            FileName = File.Exists(app.ExecutablePath) ? app.ExecutablePath : string.Empty
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        string fullPath = IoPath.GetFullPath(dialog.FileName);
        if (_engineeringApplications.Any(other =>
            other.Id != app.Id &&
            other.ExecutablePath.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            ShowProfileWorkspaceBanner(B3L("Loc.B3.Profile.ApplicationAlreadyAdded", "当前软件已添加到工作台"));
            return;
        }

        string displayName = GetEngineeringApplicationDisplayName(fullPath);
        try
        {
            ValidateEngineeringApplicationFields(displayName, fullPath);
        }
        catch (WorkspaceResourceBudgetException ex)
        {
            ShowProfileWorkspaceBanner(ex.Presentation.Resolve());
            return;
        }

        app.ExecutablePath = fullPath;
        app.DisplayName = displayName;
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
    }

    private static string GetEngineeringApplicationDisplayName(string executablePath)
    {
        try
        {
            var version = FileVersionInfo.GetVersionInfo(executablePath);
            string? friendly = string.IsNullOrWhiteSpace(version.FileDescription) ? version.ProductName : version.FileDescription;
            if (!string.IsNullOrWhiteSpace(friendly))
            {
                return friendly.Trim();
            }
        }
        catch
        {
        }

        return IoPath.GetFileNameWithoutExtension(executablePath);
    }

    private static void OpenEngineeringApplicationLocation(EngineeringApplicationEntry app)
    {
        if (!File.Exists(app.ExecutablePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{app.ExecutablePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void DeleteEngineeringApplication(EngineeringApplicationEntry app)
    {
        _engineeringApplications.Remove(app);
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
    }

    private void OpenProfileSettings(EngineeringProfileEntry profile)
    {
        EnsureProfileEngineeringInitialized();
        _profileSettingsTargetId = profile.Id;
        RefreshProfileSettingsUi(profile);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private void RefreshProfileSettingsUi(EngineeringProfileEntry profile)
    {
        _profileSettingsUpdating = true;
        try
        {
            ProfileSettingsNameTextBox.Text = profile.Name;
            ProfileSettingsNameValidationText.Visibility = Visibility.Collapsed;
            ProfileSettingsIconButton.Content = CreateProfileIcon(profile, 32);
            ProfileSettingsIconButton.IsEnabled = !profile.IsDesktop;
            ProfileSettingsIconButton.ToolTip = profile.IsDesktop
                ? B3L("Loc.B3.Profile.Settings.DesktopIconFixed", "桌面配置图标固定")
                : B3L("Loc.B3.Profile.Settings.IconGenerated", "图标字母由配置名称自动生成；点击更改颜色");
            ProfileColorPickerPanel.Visibility = Visibility.Collapsed;
            RefreshProfileSettingsApplicationManagement(profile);
            ProfileShortcutPickerPanel.Visibility = Visibility.Collapsed;
            _profileShortcutPickerMode = null;

            if (profile.IsDesktop)
            {
                ProfileShortcutEnabledCheckBox.IsChecked = true;
                ProfileShortcutEnabledCheckBox.IsEnabled = false;
                ProfileShortcutSelectorButton.Content = B3L("Loc.B3.Profile.Settings.DesktopShortcut", "长按方向键 ↑ · 1.5 秒");
                ProfileShortcutSelectorButton.IsEnabled = false;
                ProfileShortcutPickerPanel.Visibility = Visibility.Visible;
                ProfileShortcutPickerPanel.Opacity = 1.0;
                ProfileShortcutPickerPanel.IsHitTestVisible = false;
                _profileShortcutPickerMode = "Long";
                UpdateShortcutModeVisuals("Long");
                PopulateShortcutDirectionChoices(profile, "Long", lockedDesktop: true);
                ProfileDisableButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                ProfileShortcutPickerPanel.Opacity = 1.0;
                ProfileShortcutPickerPanel.IsHitTestVisible = true;
                ProfileShortcutEnabledCheckBox.IsEnabled = !profile.IsDisabled;
                ProfileShortcutEnabledCheckBox.IsChecked = profile.ShortcutEnabled;
                var assignment = GetShortcutAssignment(profile.Id);
                ProfileShortcutSelectorButton.Content = assignment.HasValue
                    ? B3LF("Loc.B3.Profile.Settings.ShortcutAssigned", $"{assignment.Value.ModeText}方向键 {assignment.Value.Direction}")
                    : B3L("Loc.B3.Profile.Settings.SelectShortcut", "选择快捷键");
                ProfileShortcutSelectorButton.IsEnabled = profile.ShortcutEnabled && !profile.IsDisabled;
                ProfileDisableButton.Visibility = Visibility.Visible;
                ProfileDisableButton.Content = profile.IsDisabled ? B3L("Loc.B3.Profile.Settings.EnableProfile", "启用配置文件") : B3L("Loc.B3.Profile.Settings.DisableProfile", "禁用配置文件");
            }
        }
        finally
        {
            _profileSettingsUpdating = false;
        }
    }

    private enum ProfileApplicationManagementGroup
    {
        Current,
        Other,
        Unbound
    }

    private void RefreshProfileSettingsApplicationManagement(EngineeringProfileEntry profile)
    {
        ProfileApplicationsManagementPanel.Children.Clear();
        bool hasApplications = _engineeringApplications.Count > 0;
        ProfileApplicationsColumnHeaderGrid.Visibility = hasApplications ? Visibility.Visible : Visibility.Collapsed;
        ProfileApplicationsScrollViewer.Visibility = hasApplications ? Visibility.Visible : Visibility.Collapsed;
        if (!hasApplications)
        {
            return;
        }

        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var current = _engineeringApplications
            .Where(app => app.ProfileId == profile.Id)
            .OrderBy(app => app.DisplayName, comparer)
            .ThenBy(app => app.ExecutablePath, comparer)
            .ToList();
        var other = _engineeringApplications
            .Where(app => app.ProfileId.HasValue && app.ProfileId.Value != profile.Id)
            .OrderBy(app => app.DisplayName, comparer)
            .ThenBy(app => app.ExecutablePath, comparer)
            .ToList();
        var unbound = _engineeringApplications
            .Where(app => !app.ProfileId.HasValue)
            .OrderBy(app => app.DisplayName, comparer)
            .ThenBy(app => app.ExecutablePath, comparer)
            .ToList();

        AddProfileApplicationManagementGroup(profile, B3L("Loc.B3.Profile.AppGroup.Current", "已绑定当前配置文件"), current, ProfileApplicationManagementGroup.Current);
        AddProfileApplicationManagementGroup(profile, B3L("Loc.B3.Profile.AppGroup.Other", "已绑定其他配置文件"), other, ProfileApplicationManagementGroup.Other);
        AddProfileApplicationManagementGroup(profile, B3L("Loc.B3.Profile.AppGroup.Unbound", "未绑定任何配置文件"), unbound, ProfileApplicationManagementGroup.Unbound);
    }

    private void AddProfileApplicationManagementGroup(
        EngineeringProfileEntry profile,
        string title,
        IReadOnlyList<EngineeringApplicationEntry> applications,
        ProfileApplicationManagementGroup group)
    {
        if (applications.Count == 0)
        {
            return;
        }

        ProfileApplicationsManagementPanel.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 10.5,
            Foreground = UiBrush("MutedBrush"),
            Margin = new Thickness(2, ProfileApplicationsManagementPanel.Children.Count == 0 ? 5 : 12, 2, 4)
        });

        foreach (var app in applications)
        {
            ProfileApplicationsManagementPanel.Children.Add(BuildProfileApplicationManagementRow(profile, app, group));
        }
    }

    private FrameworkElement BuildProfileApplicationManagementRow(
        EngineeringProfileEntry profile,
        EngineeringApplicationEntry app,
        ProfileApplicationManagementGroup group)
    {
        bool current = group == ProfileApplicationManagementGroup.Current;
        bool other = group == ProfileApplicationManagementGroup.Other;
        bool unbound = group == ProfileApplicationManagementGroup.Unbound;

        var root = new Border
        {
            Background = unbound ? ThemePalette.Brush("InsetBrush") : Brushes.Transparent,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4, 6, 4, 6),
            Margin = new Thickness(0, 1, 0, 1)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });

        var bindingCheck = new CheckBox
        {
            Tag = app.Id,
            IsChecked = current,
            IsEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = current ? B3L("Loc.B3.Profile.Binding.UnbindCurrent", "解除与当前配置文件的绑定") : B3L("Loc.B3.Profile.Binding.BindCurrent", "绑定到当前配置文件")
        };
        bindingCheck.Click += ProfileApplicationBindingCheckBox_Click;
        grid.Children.Add(bindingCheck);

        var identity = new Grid
        {
            Margin = new Thickness(2, 0, 8, 0),
            Opacity = unbound ? 0.42 : 1.0
        };
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = CreateApplicationIcon(app.ExecutablePath);
        icon.Width = 24;
        icon.Height = 24;
        icon.VerticalAlignment = VerticalAlignment.Center;
        identity.Children.Add(icon);
        var nameStack = new StackPanel { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(nameStack, 1);
        nameStack.Children.Add(new TextBlock
        {
            Text = app.DisplayName,
            FontWeight = FontWeights.SemiBold,
            Foreground = unbound ? UiBrush("MutedBrush") : UiBrush("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (other && app.ProfileId.HasValue)
        {
            nameStack.Children.Add(new TextBlock
            {
                Text = B3LF("Loc.B3.Profile.Binding.Current", $"当前绑定：{GetProfileDisplayName(app.ProfileId.Value) ?? B3L("Loc.B3.Profile.OtherProfile", "其他配置文件")}"),
                Foreground = ThemePalette.Brush("AccentTextBrush"),
                FontSize = 10,
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        identity.Children.Add(nameStack);
        Grid.SetColumn(identity, 1);
        grid.Children.Add(identity);

        var autoPanel = new StackPanel
        {
            Orientation = WpfOrientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            // Only completely unbound software is globally grayed. Other-bound rows stay readable,
            // while their auto-switch checkbox remains disabled until the software is moved here.
            Opacity = unbound ? 0.35 : 1.0
        };
        var autoCheck = new CheckBox
        {
            Tag = app.Id,
            IsChecked = app.AutoSwitchEnabled,
            IsEnabled = current,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = current ? B3L("Loc.B3.Profile.Context.EnableAutoSwitch", "启用自动配置文件切换") : (unbound ? B3L("Loc.B3.Profile.Binding.BindFirst", "请先绑定到当前配置文件") : B3L("Loc.B3.Profile.Binding.RebindFirst", "请先改绑到当前配置文件"))
        };
        autoCheck.Click += ProfileApplicationAutoSwitchCheckBox_Click;
        autoPanel.Children.Add(autoCheck);
        autoPanel.Children.Add(new TextBlock
        {
            Text = app.AutoSwitchEnabled ? B3L("Loc.B3.Profile.Yes", "是") : B3L("Loc.B3.Profile.No", "否"),
            Foreground = unbound
                ? UiBrush("MutedBrush")
                : (app.AutoSwitchEnabled ? UiBrush("TextBrush") : UiBrush("DangerBrush")),
            FontWeight = unbound ? FontWeights.Normal : FontWeights.SemiBold,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(autoPanel, 2);
        grid.Children.Add(autoPanel);

        root.Child = grid;
        return root;
    }

    private void ProfileApplicationBindingCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_profileSettingsUpdating || !_profileSettingsTargetId.HasValue ||
            sender is not CheckBox check || check.Tag is not Guid appId)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        var app = GetApplication(appId);
        if (profile is null || app is null)
        {
            return;
        }

        bool wantsBinding = check.IsChecked == true;
        if (!wantsBinding)
        {
            if (app.ProfileId == profile.Id)
            {
                SetApplicationProfileBinding(app, null);
            }
        }
        else if (app.ProfileId.HasValue && app.ProfileId.Value != profile.Id)
        {
            string previousName = GetProfileDisplayName(app.ProfileId.Value) ?? B3L("Loc.B3.Profile.OtherProfile", "其他配置文件");
            bool confirmed = ConfirmationDialog.ShowWarning(
                this,
                B3L("Loc.B3.Profile.Rebind.Title", "更改软件绑定"),
                B3LF("Loc.B3.Profile.Rebind.Confirm", $"『{app.DisplayName}』当前已绑定到『{previousName}』。\n\n是否改为绑定到『{GetProfileDisplayName(profile)}』？"),
                B3L("Loc.B3.Profile.Rebind.Action", "改绑"));
            if (!confirmed)
            {
                check.IsChecked = false;
                return;
            }
            SetApplicationProfileBinding(app, profile.Id);
        }
        else
        {
            SetApplicationProfileBinding(app, profile.Id);
        }

        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
        RefreshProfileSettingsApplicationManagement(profile);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private void ProfileApplicationAutoSwitchCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_profileSettingsUpdating || !_profileSettingsTargetId.HasValue ||
            sender is not CheckBox check || check.Tag is not Guid appId)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        var app = GetApplication(appId);
        if (profile is null || app is null || app.ProfileId != profile.Id)
        {
            if (check is not null)
            {
                check.IsChecked = false;
            }
            return;
        }

        app.AutoSwitchEnabled = check.IsChecked == true;
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
        RefreshProfileSettingsApplicationManagement(profile);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private void ProfileSettingsIconButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_profileSettingsTargetId.HasValue)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null || profile.IsDesktop)
        {
            return;
        }

        bool show = ProfileColorPickerPanel.Visibility != Visibility.Visible;
        ProfileColorPickerPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            PopulateProfileColorPicker(profile);
        }
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private void PopulateProfileColorPicker(EngineeringProfileEntry profile)
    {
        ProfileColorPickerItemsPanel.Children.Clear();
        foreach (var definition in ProfileColorLibrary)
        {
            bool selected = definition.Key.Equals(profile.IconColorKey, StringComparison.Ordinal);
            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush((Color)WpfColorConverter.ConvertFromString(definition.Hex)),
                BorderBrush = ThemePalette.Brush("ControlBorderBrush"),
                BorderThickness = new Thickness(1)
            };
            var button = new Button
            {
                Style = (System.Windows.Style)FindResource("ButtonBaseStyle"),
                Tag = definition.Key,
                Width = 34,
                Height = 34,
                MinWidth = 34,
                MinHeight = 34,
                Padding = new Thickness(0),
                Margin = new Thickness(3),
                Background = selected ? ThemePalette.Brush("AccentSurfaceBrush") : Brushes.Transparent,
                BorderBrush = selected ? UiBrush("PrimaryBrush") : UiBrush("BorderBrush"),
                BorderThickness = new Thickness(selected ? 1.4 : 1),
                Content = swatch
            };
            button.Click += ProfileColorPickerButton_Click;
            ProfileColorPickerItemsPanel.Children.Add(button);
        }
    }

    private void ProfileColorPickerButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string colorKey || !_profileSettingsTargetId.HasValue)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null || profile.IsDesktop ||
            !ProfileColorLibrary.Any(color => color.Key.Equals(colorKey, StringComparison.Ordinal)))
        {
            return;
        }

        profile.IconColorKey = colorKey;
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
        RefreshProfileSettingsUi(profile);
        ProfileColorPickerPanel.Visibility = Visibility.Visible;
        PopulateProfileColorPicker(profile);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private async void ProfileSettingsNameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        await CommitProfileSettingsNameAsync();
    }

    private async void ProfileSettingsNameTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            await CommitProfileSettingsNameAsync();
            ProfileShortcutEnabledCheckBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _profileSettingsTargetId.HasValue)
        {
            var profile = GetProfile(_profileSettingsTargetId.Value);
            if (profile is not null)
            {
                ProfileSettingsNameTextBox.Text = profile.Name;
                ProfileSettingsNameValidationText.Visibility = Visibility.Collapsed;
                ProfileShortcutEnabledCheckBox.Focus();
            }
            e.Handled = true;
        }
    }

    private async Task<bool> CommitProfileSettingsNameAsync()
    {
        if (_profileSettingsUpdating || !_profileSettingsTargetId.HasValue)
        {
            return false;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null)
        {
            return false;
        }

        string name = (ProfileSettingsNameTextBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ProfileSettingsNameValidationText.Text = B3L("Loc.B3.Profile.Editor.NameRequired", "请输入配置名称");
            ProfileSettingsNameValidationText.Visibility = Visibility.Visible;
            return false;
        }
        if (_engineeringProfiles.Any(other => other.Id != profile.Id &&
            other.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ProfileSettingsNameValidationText.Text = B3L("Loc.B3.Profile.Editor.DuplicateName", "已存在同名配置");
            ProfileSettingsNameValidationText.Visibility = Visibility.Visible;
            return false;
        }

        ProfileSettingsNameValidationText.Visibility = Visibility.Collapsed;
        if (!profile.Name.Equals(name, StringComparison.Ordinal))
        {
            profile.Name = name;
            profile.MotionProfile.Name = name;
            if (_engineeringActiveProfileId == profile.Id)
            {
                CaptureActiveProfileEditorSnapshots();
                profile.MotionProfile.Name = name;
                LoadEngineeringActiveProfileIntoEditors(_engineeringProfileCommittedGeneration);
                if (!await ActivateEngineeringProfileAsync(
                        profile.Id,
                        EngineeringProfileActivationMode.Reconcile))
                {
                    ScheduleEngineeringProfileReconcileRetry();
                }
            }
            SaveEngineeringProfileState();
            RefreshEngineeringProfileUi();
            ProfileSettingsIconButton.Content = CreateProfileIcon(profile, 32);
        }
        return true;
    }

    private void ProfileSettingsClose_Click(object sender, RoutedEventArgs e)
    {
        HideProfileEngineeringFlyout(ProfileSettingsPopup);
        _profileSettingsTargetId = null;
        _profileShortcutPickerMode = null;
        ProfileShortcutPickerPanel.Visibility = Visibility.Collapsed;
        ProfileColorPickerPanel.Visibility = Visibility.Collapsed;
    }

    private async void ProfileSettingsEditInput_Click(object sender, RoutedEventArgs e)
    {
        if (IsEngineeringProfileActivationBlockedByMotionTransition())
        {
            return;
        }

        if (_profileSettingsTargetId.HasValue)
        {
            var profile = GetProfile(_profileSettingsTargetId.Value);
            if (profile is not null && !profile.IsDisabled)
            {
                if (!await ActivateEngineeringProfileFromUserAsync(profile.Id))
                {
                    return;
                }
            }
        }
        CloseAllProfileEngineeringFlyouts();
        _viewModel.NavigateCommand.Execute("InputMapping");
    }

    private async void ProfileSettingsEditMotion_Click(object sender, RoutedEventArgs e)
    {
        if (IsEngineeringProfileActivationBlockedByMotionTransition())
        {
            return;
        }

        if (_profileSettingsTargetId.HasValue)
        {
            var profile = GetProfile(_profileSettingsTargetId.Value);
            if (profile is not null && !profile.IsDisabled)
            {
                if (!await ActivateEngineeringProfileFromUserAsync(profile.Id))
                {
                    return;
                }
            }
        }
        CloseAllProfileEngineeringFlyouts();
        _viewModel.NavigateCommand.Execute("Motion");
    }

    private void ProfileShortcutEnabledCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_profileSettingsUpdating || !_profileSettingsTargetId.HasValue)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null || profile.IsDesktop || profile.IsDisabled)
        {
            return;
        }

        profile.ShortcutEnabled = ProfileShortcutEnabledCheckBox.IsChecked == true;
        if (!profile.ShortcutEnabled)
        {
            ClearShortcutReferences(profile.Id);
            ProfileShortcutPickerPanel.Visibility = Visibility.Collapsed;
            _profileShortcutPickerMode = null;
        }
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
        RefreshProfileSettingsUi(profile);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private void ProfileShortcutSelectorButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_profileSettingsTargetId.HasValue)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null || profile.IsDesktop || profile.IsDisabled || !profile.ShortcutEnabled)
        {
            return;
        }

        bool opening = ProfileShortcutPickerPanel.Visibility != Visibility.Visible;
        ProfileShortcutPickerPanel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        if (opening)
        {
            var assignment = GetShortcutAssignment(profile.Id);
            _profileShortcutPickerMode = assignment?.Mode;
            UpdateShortcutModeVisuals(_profileShortcutPickerMode);
            if (!string.IsNullOrWhiteSpace(_profileShortcutPickerMode))
            {
                PopulateShortcutDirectionChoices(profile, _profileShortcutPickerMode);
            }
            else
            {
                ProfileShortcutDirectionPanel.Children.Clear();
                ProfileShortcutDirectionPanel.Children.Add(new TextBlock
                {
                    Text = B3L("Loc.B3.Profile.Shortcut.SelectModeFirst", "先选择长按或短按"),
                    Style = (System.Windows.Style)FindResource("CaptionStyle"),
                    Margin = new Thickness(5, 8, 5, 8)
                });
            }
        }
        else
        {
            _profileShortcutPickerMode = null;
        }
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private void ProfileShortcutMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string mode || !_profileSettingsTargetId.HasValue)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null || profile.IsDesktop || profile.IsDisabled || !profile.ShortcutEnabled)
        {
            return;
        }

        _profileShortcutPickerMode = mode;
        UpdateShortcutModeVisuals(mode);
        PopulateShortcutDirectionChoices(profile, mode);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private void UpdateShortcutModeVisuals(string? selectedMode)
    {
        ApplyShortcutChoiceVisual(ProfileShortcutShortModeButton, selectedMode == "Short");
        ApplyShortcutChoiceVisual(ProfileShortcutLongModeButton, selectedMode == "Long");
    }

    private void ApplyShortcutChoiceVisual(Button button, bool selected)
    {
        button.Background = selected ? ThemePalette.Brush("AccentSurfaceBrush") : Brushes.Transparent;
        button.BorderBrush = selected ? UiBrush("BorderBrush") : Brushes.Transparent;
        button.BorderThickness = new Thickness(selected ? 1 : 0);
    }

    private void PopulateShortcutDirectionChoices(EngineeringProfileEntry profile, string mode, bool lockedDesktop = false)
    {
        ProfileShortcutDirectionPanel.Children.Clear();
        var directions = lockedDesktop
            ? new[] { "↑", "↓", "←", "→" }
            : new[] { "↓", "←", "→" };
        (string Mode, string Direction) current = (string.Empty, string.Empty);
        if (profile.IsDesktop)
        {
            current = ("Long", "↑");
        }
        else
        {
            var assignment = GetShortcutAssignment(profile.Id);
            if (assignment.HasValue)
            {
                current = (assignment.Value.Mode, assignment.Value.Direction);
            }
        }

        bool any = false;
        foreach (string direction in directions)
        {
            if (!lockedDesktop && mode == "Short" && direction == _engineeringShortcuts.RecenterDirection) continue;
            Guid? occupiedBy = lockedDesktop ? null : GetShortcutSlot(mode, direction);
            if (!lockedDesktop && occupiedBy.HasValue && occupiedBy.Value != profile.Id)
            {
                continue;
            }

            any = true;
            bool selected = current.Mode == mode && current.Direction == direction;
            var button = new Button
            {
                Style = (System.Windows.Style)FindResource("ButtonBaseStyle"),
                Content = B3LF("Loc.B3.Profile.Shortcut.Direction", $"方向键 {direction}"),
                Tag = direction,
                Background = selected ? ThemePalette.Brush("AccentSurfaceBrush") : Brushes.Transparent,
                BorderBrush = selected ? UiBrush("BorderBrush") : Brushes.Transparent,
                BorderThickness = new Thickness(selected ? 1 : 0),
                MinHeight = 36,
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = !lockedDesktop
            };
            if (!lockedDesktop)
            {
                button.Click += ProfileShortcutDirection_Click;
            }
            ProfileShortcutDirectionPanel.Children.Add(button);
        }

        if (!any)
        {
            ProfileShortcutDirectionPanel.Children.Add(new TextBlock
            {
                Text = B3L("Loc.B3.Profile.Shortcut.NoneRemaining", "当前没有剩余快捷键"),
                Style = (System.Windows.Style)FindResource("CaptionStyle"),
                Margin = new Thickness(5, 8, 5, 8)
            });
        }
    }

    private void ProfileShortcutDirection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string direction ||
            string.IsNullOrWhiteSpace(_profileShortcutPickerMode) || !_profileSettingsTargetId.HasValue)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null || profile.IsDesktop || profile.IsDisabled)
        {
            return;
        }

        Guid? occupiedBy = GetShortcutSlot(_profileShortcutPickerMode, direction);
        if ((_profileShortcutPickerMode == "Short" && direction == _engineeringShortcuts.RecenterDirection) ||
            (occupiedBy.HasValue && occupiedBy.Value != profile.Id))
        {
            PopulateShortcutDirectionChoices(profile, _profileShortcutPickerMode);
            return;
        }

        ClearShortcutReferences(profile.Id);
        SetShortcutSlot(_profileShortcutPickerMode, direction, profile.Id);
        profile.ShortcutEnabled = true;
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
        RefreshProfileSettingsUi(profile);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private async void ProfileDisableButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_profileSettingsTargetId.HasValue)
        {
            return;
        }

        var profile = GetProfile(_profileSettingsTargetId.Value);
        if (profile is null || profile.IsDesktop)
        {
            return;
        }

        bool disablingActiveProfile = !profile.IsDisabled && _engineeringActiveProfileId == profile.Id;
        if (disablingActiveProfile && IsEngineeringProfileActivationBlockedByMotionTransition())
        {
            return;
        }
        if (disablingActiveProfile)
        {
            if (!await ActivateEngineeringProfileFromUserAsync(DesktopProfileId))
            {
                return;
            }
        }

        profile.IsDisabled = !profile.IsDisabled;
        if (profile.IsDisabled)
        {
            profile.ShortcutEnabled = false;
            ClearShortcutReferences(profile.Id);
        }
        SaveEngineeringProfileState();
        RefreshEngineeringProfileUi();
        RefreshProfileSettingsUi(profile);
        ShowProfileEngineeringCenteredFlyout(ProfileSettingsPopup);
    }

    private bool HasShortcutAssignment(Guid profileId)
        => _engineeringShortcuts.ShortRight == profileId ||
           _engineeringShortcuts.ShortDown == profileId ||
           _engineeringShortcuts.ShortLeft == profileId ||
           _engineeringShortcuts.LongRight == profileId ||
           _engineeringShortcuts.LongDown == profileId ||
           _engineeringShortcuts.LongLeft == profileId;

    private (string Mode, string ModeText, string Direction)? GetShortcutAssignment(Guid profileId)
    {
        if (_engineeringShortcuts.ShortRight == profileId) return ("Short", B3L("Loc.B3.Profile.Shortcut.Short", "短按"), "→");
        if (_engineeringShortcuts.ShortDown == profileId) return ("Short", B3L("Loc.B3.Profile.Shortcut.Short", "短按"), "↓");
        if (_engineeringShortcuts.ShortLeft == profileId) return ("Short", B3L("Loc.B3.Profile.Shortcut.Short", "短按"), "←");
        if (_engineeringShortcuts.LongRight == profileId) return ("Long", B3L("Loc.B3.Profile.Shortcut.Long", "长按"), "→");
        if (_engineeringShortcuts.LongDown == profileId) return ("Long", B3L("Loc.B3.Profile.Shortcut.Long", "长按"), "↓");
        if (_engineeringShortcuts.LongLeft == profileId) return ("Long", B3L("Loc.B3.Profile.Shortcut.Long", "长按"), "←");
        return null;
    }

    private Guid? GetShortcutSlot(string mode, string direction)
        => (mode, direction) switch
        {
            ("Short", "→") => _engineeringShortcuts.ShortRight,
            ("Short", "↓") => _engineeringShortcuts.ShortDown,
            ("Short", "←") => _engineeringShortcuts.ShortLeft,
            ("Long", "→") => _engineeringShortcuts.LongRight,
            ("Long", "↓") => _engineeringShortcuts.LongDown,
            ("Long", "←") => _engineeringShortcuts.LongLeft,
            _ => null
        };

    private void SetShortcutSlot(string mode, string direction, Guid profileId)
    {
        switch ((mode, direction))
        {
            case ("Short", "→"): _engineeringShortcuts.ShortRight = profileId; break;
            case ("Short", "↓"): _engineeringShortcuts.ShortDown = profileId; break;
            case ("Short", "←"): _engineeringShortcuts.ShortLeft = profileId; break;
            case ("Long", "→"): _engineeringShortcuts.LongRight = profileId; break;
            case ("Long", "↓"): _engineeringShortcuts.LongDown = profileId; break;
            case ("Long", "←"): _engineeringShortcuts.LongLeft = profileId; break;
        }
    }

    private async Task<bool> ActivateEngineeringProfileFromShortcutAsync(Guid profileId)
    {
        // Preserve the frozen feedback rule: reselecting the Profile that was current when the
        // gesture arrived gives no success vibration. Still route the gesture through the manual
        // wrapper so it can queue behind AutoSwitch and assert manual ownership.
        bool wasCurrentAtGesture = _engineeringActiveProfileId == profileId;
        bool activated = await ActivateEngineeringProfileFromUserAsync(profileId);
        return activated && !wasCurrentAtGesture;
    }

    private void RefreshRecenterShortcutChoices()
    {
        RecenterShortcutCombo.SelectionChanged -= RecenterShortcut_SelectionChanged;
        RecenterShortcutCombo.Items.Clear();
        RecenterShortcutCombo.Items.Add(new System.Windows.Controls.ComboBoxItem
        {
            Content = B4L("Loc.R4.Grip.NoShortcut", "不绑定快捷键"), Tag = ""
        });
        foreach (string direction in new[] { "↓", "←", "→" })
        {
            if (!GetShortcutSlot("Short", direction).HasValue)
                RecenterShortcutCombo.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = B4LF("Loc.R4.Grip.Shortcut", $"短按 M＋{direction}"), Tag = direction });
        }
        RecenterShortcutCombo.SelectedItem = RecenterShortcutCombo.Items.OfType<System.Windows.Controls.ComboBoxItem>()
            .FirstOrDefault(item => (string)item.Tag == (_engineeringShortcuts.RecenterDirection ?? ""));
        RecenterShortcutCombo.SelectionChanged += RecenterShortcut_SelectionChanged;
    }

    private void RecenterShortcut_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (RecenterShortcutCombo.SelectedItem is not System.Windows.Controls.ComboBoxItem item) return;
        string? previous = _engineeringShortcuts.RecenterDirection;
        string direction = (string)item.Tag;
        _engineeringShortcuts.RecenterDirection = direction.Length == 0 ? null : direction;
        if (_engineeringShortcuts.RecenterDirection == previous) return;
        bool saved = SaveEngineeringProfileState();
        if (!saved) _engineeringShortcuts.RecenterDirection = previous;
        RefreshEngineeringProfileUi();
        ShowMotionSettingsBanner(saved);
    }

    private async Task<bool> HandleEngineeringShortcutGestureAsync(
        D10ShortcutGestureModeSnapshot mode,
        D10ShortcutDirectionSnapshot direction)
    {
        EnsureProfileEngineeringInitialized();

        // Two Up gestures are fixed system slots and never belong to configurable profiles.
        if (mode == D10ShortcutGestureModeSnapshot.Long &&
            direction == D10ShortcutDirectionSnapshot.Up)
        {
            return await ActivateEngineeringProfileFromShortcutAsync(DesktopProfileId);
        }

        string modeKey = mode == D10ShortcutGestureModeSnapshot.Long ? "Long" : "Short";
        string directionKey = direction switch
        {
            D10ShortcutDirectionSnapshot.Right => "→",
            D10ShortcutDirectionSnapshot.Down => "↓",
            D10ShortcutDirectionSnapshot.Left => "←",
            _ => string.Empty
        };
        if (string.IsNullOrEmpty(directionKey))
        {
            return false;
        }

        if (modeKey == "Short" && directionKey == _engineeringShortcuts.RecenterDirection)
            return await RecenterMotionCoreAsync(prepareGrip: false);

        Guid? profileId = GetShortcutSlot(modeKey, directionKey);
        if (!profileId.HasValue)
        {
            return false;
        }

        EngineeringProfileEntry? profile = GetProfile(profileId.Value);
        if (profile is null || profile.IsDisabled || !profile.ShortcutEnabled)
        {
            return false;
        }

        return await ActivateEngineeringProfileFromShortcutAsync(profile.Id);
    }

}
