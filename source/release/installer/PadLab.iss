; Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
; SPDX-License-Identifier: GPL-3.0-only
; See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

#if Ver < EncodeVer(7,0,0)
  #error Inno Setup 7 or newer is required to compile PadLab.
#endif

#ifndef ReleasePayloadRoot
  #define ReleasePayloadRoot GetEnv("PADLAB_RELEASE_PAYLOAD_ROOT")
#endif
#ifndef ReleaseOutputDir
  #define ReleaseOutputDir GetEnv("PADLAB_RELEASE_OUTPUT_DIR")
#endif
#ifndef ReleaseVersion
  #define ReleaseVersion GetEnv("PADLAB_RELEASE_VERSION")
#endif

#if ReleasePayloadRoot == ""
  #error PADLAB_RELEASE_PAYLOAD_ROOT is required
#endif
#if ReleaseOutputDir == ""
  #error PADLAB_RELEASE_OUTPUT_DIR is required
#endif
#if ReleaseVersion == ""
  #error PADLAB_RELEASE_VERSION is required
#endif

[Setup]
AppId={{E60E0BD4-C61A-51FA-A470-E295AE184610}
AppName=PadLab
AppVersion={#ReleaseVersion}
AppVerName=PadLab v{#ReleaseVersion}
AppPublisher=PadLab
AppPublisherURL=https://github.com/Murphy605/PadLab
AppSupportURL=https://github.com/Murphy605/PadLab/issues
AppUpdatesURL=https://github.com/Murphy605/PadLab/releases
DefaultDirName={autopf}\PadLab
DefaultGroupName=PadLab
DisableProgramGroupPage=yes
PrivilegesRequired=admin
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputDir={#ReleaseOutputDir}
OutputBaseFilename=PadLab-v{#ReleaseVersion}-Setup
UninstallDisplayName=PadLab v{#ReleaseVersion}
UninstallDisplayIcon={app}\D10MotionControl.exe
LicenseFile={#ReleasePayloadRoot}\LICENSE.txt
SetupIconFile={#ReleasePayloadRoot}\PadLab.ico
AppMutex=Global\D10MotionControl.ProductStartup.GUI.v1,Local\D10MotionControl.ProfileAuthority.v1,Global\D10MotionService.P0U6A.Singleton,Global\PadLab.V5.Standalone.GuiAuthority.R2,Global\PadLab.V5.Standalone.MutationAuthority.R2
CloseApplications=no
RestartApplications=no
VersionInfoVersion={#ReleaseVersion}.0
VersionInfoProductName=PadLab
VersionInfoDescription=PadLab Windows Setup
VersionInfoCompany=Murphy605
VersionInfoCopyright=Copyright (C) 2026 Murphy605

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#ReleasePayloadRoot}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\PadLab"; Filename: "{app}\D10MotionControl.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\PadLab"; Filename: "{app}\D10MotionControl.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Code]
function IsDotNet8DesktopRuntimeX64Installed: Boolean;
var
  Versions: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(HKLM32,
    'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App',
    Versions) then
  begin
    for I := 0 to GetArrayLength(Versions) - 1 do
    begin
      if Pos('8.', Versions[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function InitializeSetup: Boolean;
begin
  if not IsDotNet8DesktopRuntimeX64Installed then
  begin
    MsgBox(
      'PadLab v{#ReleaseVersion} requires Microsoft .NET 8 Desktop Runtime x64.' + #13#10 + #13#10 +
      '请先安装 Microsoft .NET 8 Desktop Runtime x64，然后重新运行安装程序。' + #13#10 +
      'PadLab 不会静默下载或安装该运行库。',
      mbError, MB_OK);
    Result := False;
    Exit;
  end;
  Result := True;
end;
