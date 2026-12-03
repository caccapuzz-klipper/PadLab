// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.IO;
using System.Windows;
using System.Windows.Input;
using D10Motion.Protocol.Contracts;
using D10MotionControl.Infrastructure;
using D10MotionControl.Dialogs;
using D10MotionControl.ViewModels;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;

namespace D10MotionControl;

public partial class MainWindow
{
    private string ShareFilter(bool macro) => macro
        ? B3L("Loc.Share.Macro.Filter", "PadLab 宏 (*.padlabmacro)|*.padlabmacro")
        : B3L("Loc.Share.Profile.Filter", "PadLab 配置 (*.padlabprofile)|*.padlabprofile");

    private string? PickShareFile(bool macro)
    {
        var dialog = new OpenFileDialog { Filter = ShareFilter(macro), Multiselect = false };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private bool SaveShareFile(bool macro, string name, string json)
    {
        string fileName = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).TrimEnd(' ', '.');
        var dialog = new SaveFileDialog
        {
            Filter = ShareFilter(macro), DefaultExt = macro ? ".padlabmacro" : ".padlabprofile",
            FileName = string.IsNullOrEmpty(fileName) ? "PadLab" : fileName,
            AddExtension = true, OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return false;
        SafeJsonFile.WriteAtomic(dialog.FileName, json, preservePreviousGood: false);
        return true;
    }

    private void ExportSharedProfile(EngineeringProfileEntry profile)
    {
        try
        {
            if (profile.Id == _engineeringActiveProfileId)
            {
                if (!FlushPendingEngineeringProfileDraftChanges())
                    throw new InvalidOperationException("Pending profile changes were not saved.");
                CaptureActiveProfileEditorSnapshots();
            }
            if (SaveShareFile(false, profile.Name, ProfileSharing.ExportProfile(profile.Name, profile.IconColorKey,
                    profile.MotionProfile, profile.InputMappingProfile)))
                NotificationDialog.ShowSuccess(this, B3L("Loc.Share.Profile.Export", "导出配置"), B3L("Loc.Share.Export.Done", "导出完成。"));
        }
        catch (Exception)
        {
            ShowProfileWorkspaceBanner(B3L("Loc.Share.Export.Failed", "导出失败：无法保存当前内容或写入文件。"));
        }
    }

    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureProfileEngineeringInitialized() || IsGlobalGuiTransitionActive || IsMacroDraftSessionActive) return;
        EngineeringProfileEntry? created = null;
        try
        {
            string? path = PickShareFile(false);
            if (path is null) return;
            if (IsGlobalGuiTransitionActive || _engineeringProfiles.Count >= ProfileWorkspaceMaximumProfiles)
                throw new InvalidOperationException("Workspace unavailable or full.");
            string json = SafeJsonFile.ReadAllTextBounded(path, ProfileWorkspaceMaximumBytes);
            MotionProfile localBaseline = GetProfile(DesktopProfileId)?.MotionProfile ?? MotionProfile.CreateDefault();
            var imported = ProfileSharing.ImportProfile(json, localBaseline);
            if (!FlushPendingEngineeringProfileDraftChanges())
                throw new InvalidOperationException("Pending profile changes were not saved.");
            string name = ProfileSharing.UniqueName(imported.Name, _engineeringProfiles.Select(p => p.Name), ProfileWorkspaceMaximumProfileNameLength);
            imported.Motion.Name = name;
            created = new EngineeringProfileEntry
            {
                Id = imported.Motion.Id, Name = name, IconColorKey = imported.IconColorKey,
                MotionProfile = imported.Motion, InputMappingProfile = imported.Mapping
            };
            _engineeringProfiles.Add(created);
            if (!SaveEngineeringProfileState())
                throw new InvalidOperationException("Workspace save failed.");
        }
        catch (Exception)
        {
            if (created is not null) _engineeringProfiles.Remove(created);
            RefreshEngineeringProfileUi();
            ShowProfileWorkspaceBanner(B3L("Loc.Share.Import.Failed", "导入失败：文件无效、版本不兼容、已达容量上限或无法保存。"));
            return;
        }
        RefreshEngineeringProfileUi();
        NotificationDialog.ShowSuccess(this, B3L("Loc.Share.Profile.Import", "导入配置"), B3L("Loc.Share.Import.Done", "导入完成。"));
    }

    private void ImportMacro_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEditInputMapping || IsMacroDraftSessionActive || IsGlobalGuiTransitionActive) return;
        try
        {
            Guid targetProfileId = _engineeringActiveProfileId;
            string? path = PickShareFile(true);
            if (path is null) return;
            if (targetProfileId != _engineeringActiveProfileId || IsGlobalGuiTransitionActive || !CanEditInputMapping)
                throw new InvalidOperationException("Active profile changed or unavailable.");
            if (_viewModel.InputMapping.Macros.Count >= 32)
                throw new InvalidOperationException("Macro library is full.");
            MacroDefinition macro = ProfileSharing.ImportMacro(SafeJsonFile.ReadAllTextBounded(path, ProfileWorkspaceMaximumBytes),
                _viewModel.InputMapping.Macros.Select(m => m.Name.Trim()));
            _macroEditCheckpoint = _viewModel.InputMapping.BeginDeferredEdit();
            OpenMacroEditor(_viewModel.InputMapping.AppendMacro(macro));
        }
        catch (Exception)
        {
            if (_macroEditCheckpoint is not null) DiscardMacroDraftAndClose();
            ShowMappingCompatibilityBanner(B3L("Loc.Share.Import.Failed", "导入失败：文件无效、版本不兼容、已达容量上限或无法保存。"));
        }
    }

    private void MacroPaletteItem_RightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || !TryParseMacroTargetId(element.Tag?.ToString(), out Guid id)) return;
        MacroEditorViewModel? macro = _viewModel.InputMapping.Macros.FirstOrDefault(m => m.Id == id);
        if (macro is null) return;
        ProfileContextPopup.Width = 190;
        ProfileContextItemsPanel.Children.Clear();
        AddContextFlyoutButton(B3L("Loc.Share.Macro.Export", "导出宏"), () => ExportSharedMacro(macro));
        ShowProfileEngineeringFlyoutAtScreenPoint(ProfileContextPopup, element.PointToScreen(e.GetPosition(element)));
        e.Handled = true;
    }

    private void ExportSharedMacro(MacroEditorViewModel macro)
    {
        try
        {
            if (SaveShareFile(true, macro.Name, ProfileSharing.ExportMacro(macro.Build())))
                NotificationDialog.ShowSuccess(this, B3L("Loc.Share.Macro.Export", "导出宏"), B3L("Loc.Share.Export.Done", "导出完成。"));
        }
        catch (Exception)
        {
            ShowMappingCompatibilityBanner(B3L("Loc.Share.Export.Failed", "导出失败：无法保存当前内容或写入文件。"));
        }
    }
}
