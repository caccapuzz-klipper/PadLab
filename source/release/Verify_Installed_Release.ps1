# Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
# SPDX-License-Identifier: GPL-3.0-only
# See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

param(
    [ValidateSet('Installed','SnapshotState','CompareState','Uninstalled')]
    [string]$Mode = 'Installed',

    [string]$InstallRoot = (Join-Path $env:ProgramFiles 'PadLab'),
    [string]$SnapshotPath,
    [string]$PayloadManifestPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8

$ReleaseDirectory=Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $ReleaseDirectory 'Release_Package_Common.ps1')

function Get-PreservedStateRows {
    $scopes=@(
        [pscustomobject]@{Name='LocalAppData_PadLab';Path=(Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'PadLab')},
        [pscustomobject]@{Name='LocalAppData_D10MotionControl';Path=(Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'D10MotionControl')},
        [pscustomobject]@{Name='RoamingAppData_D10MotionControl';Path=(Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'D10MotionControl')}
    )
    $rows=New-Object System.Collections.Generic.List[object]
    foreach($scope in $scopes){
        $exists=Test-Path -LiteralPath $scope.Path -PathType Container
        $rows.Add([pscustomobject][ordered]@{Scope=$scope.Name;RelativePath='__ROOT__';RootExists=[bool]$exists;Size='';SHA256=''})
        if(-not $exists){continue}
        foreach($file in @(Get-ChildItem -LiteralPath $scope.Path -File -Recurse -Force|Sort-Object FullName)){
            $rel=$file.FullName.Substring($scope.Path.Length).TrimStart([char[]]@('\','/')).Replace('\','/')
            $rows.Add([pscustomobject][ordered]@{Scope=$scope.Name;RelativePath=$rel;RootExists=$true;Size=[string]$file.Length;SHA256=(Get-PadLabFileSHA256 $file.FullName)})
        }
    }
    return $rows.ToArray()
}

if($Mode -eq 'SnapshotState'){
    if([string]::IsNullOrWhiteSpace($SnapshotPath)){throw 'SnapshotState requires -SnapshotPath.'}
    $full=[IO.Path]::GetFullPath($SnapshotPath)
    $parent=Split-Path -Parent $full;if(-not(Test-Path -LiteralPath $parent -PathType Container)){New-Item -ItemType Directory -Path $parent -Force|Out-Null}
    @(Get-PreservedStateRows)|Export-Csv -NoTypeInformation -Encoding UTF8 -LiteralPath $full
    Write-Host ('PADLAB_RELEASE_STATE_SNAPSHOT=PASSED; Path='+$full) -ForegroundColor Green
    exit 0
}

if($Mode -eq 'CompareState'){
    if([string]::IsNullOrWhiteSpace($SnapshotPath) -or -not(Test-Path -LiteralPath $SnapshotPath -PathType Leaf)){throw 'CompareState requires an existing -SnapshotPath.'}
    $before=@(Import-Csv -LiteralPath $SnapshotPath)
    $after=@(Get-PreservedStateRows)
    $beforeText=(@($before|ConvertTo-Csv -NoTypeInformation) -join "`n")
    $afterText=(@($after|ConvertTo-Csv -NoTypeInformation) -join "`n")
    if($beforeText -cne $afterText){throw 'Preserved PadLab/D10MotionControl AppData state changed across the measured installer/uninstaller interval.'}
    Write-Host 'PADLAB_RELEASE_PRESERVED_STATE=PASSED; PadLab/D10MotionControl AppData exact snapshot unchanged' -ForegroundColor Green
    exit 0
}

$InstallRoot=[IO.Path]::GetFullPath($InstallRoot).TrimEnd([char[]]@('\','/'))

if($Mode -eq 'Installed'){
    if(-not(Test-Path -LiteralPath $InstallRoot -PathType Container)){throw "PadLab install root missing: $InstallRoot"}
    if([string]::IsNullOrWhiteSpace($PayloadManifestPath) -or -not(Test-Path -LiteralPath $PayloadManifestPath -PathType Leaf)){throw 'Installed mode requires the external release payload manifest via -PayloadManifestPath.'}
    $manifest=Join-Path $InstallRoot 'RELEASE_PAYLOAD_SHA256.csv'
    if(-not(Test-Path -LiteralPath $manifest -PathType Leaf)){throw 'Installed payload manifest is missing.'}
    $externalManifest=[IO.Path]::GetFullPath($PayloadManifestPath)
    if(-not(Get-PadLabFileSHA256 $manifest).Equals((Get-PadLabFileSHA256 $externalManifest),[StringComparison]::OrdinalIgnoreCase)){throw 'Installed payload manifest differs from the external Release-run manifest.'}
    $rows=@(Import-Csv -LiteralPath $externalManifest)
    if($rows.Count -lt 1){throw 'Installed payload manifest is empty.'}
    $expected=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($row0 in $rows){
        $row=New-PadLabByteMapRow ([string]$row0.RelativePath) ([int64]$row0.Size) ([string]$row0.SHA256)
        if($expected.ContainsKey([string]$row.RelativePath)){throw "Duplicate installed manifest path: $($row.RelativePath)"}
        $expected.Add([string]$row.RelativePath,$row)
    }
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($file in @(Get-ChildItem -LiteralPath $InstallRoot -File -Recurse -Force)){
        $rel=$file.FullName.Substring($InstallRoot.Length).TrimStart([char[]]@('\','/')).Replace('\','/')
        if($rel -ieq 'RELEASE_PAYLOAD_SHA256.csv'){continue}
        if($rel -match '^unins\d+\.(?:exe|dat|msg)$'){continue}
        if(-not $seen.Add($rel)){throw "Installed payload duplicate/case-colliding path: $rel"}
        if(-not $expected.ContainsKey($rel)){throw "Unexpected installed file: $rel"}
        $want=$expected[$rel]
        if([int64]$file.Length -ne [int64]$want.Size){throw "Installed size mismatch: $rel"}
        if(-not(Get-PadLabFileSHA256 $file.FullName).Equals([string]$want.SHA256,[StringComparison]::OrdinalIgnoreCase)){throw "Installed hash mismatch: $rel"}
    }
    foreach($rel in $expected.Keys){if(-not $seen.Contains($rel)){throw "Installed expected file missing: $rel"}}
    $forbidden=@(Get-ChildItem -LiteralPath $InstallRoot -Force -Recurse|Where-Object{
        $_.Name -in @('src','tests','gates','build_logs') -or ($_.PSIsContainer -eq $false -and $_.Extension -ieq '.pdb')
    })
    if($forbidden.Count -ne 0){throw ('Installed tree contains forbidden engineering material: '+(($forbidden|ForEach-Object{$_.FullName}) -join ', '))}
    $identity=Join-Path $InstallRoot 'RELEASE_IDENTITY.txt'
    if(-not(Test-Path -LiteralPath $identity -PathType Leaf)){throw 'Installed RELEASE_IDENTITY.txt missing.'}
    $identityText=Get-Content -LiteralPath $identity -Raw -Encoding UTF8
    if($identityText -notmatch '(?m)^Product=PadLab\r?$' -or $identityText -notmatch '(?m)^PublicVersion=0\.4\.2\r?$'){throw 'Installed release identity is not PadLab v0.4.2.'}
    Write-Host ('PADLAB_RELEASE_INSTALL=PASSED; payload_files='+$rows.Count+'; root='+$InstallRoot) -ForegroundColor Green
    exit 0
}

if($Mode -eq 'Uninstalled'){
    if([string]::IsNullOrWhiteSpace($PayloadManifestPath) -or -not(Test-Path -LiteralPath $PayloadManifestPath -PathType Leaf)){throw 'Uninstalled mode requires the external release payload manifest via -PayloadManifestPath.'}
    $rows=@(Import-Csv -LiteralPath $PayloadManifestPath)
    foreach($row in $rows){
        $rel=Normalize-PadLabReleaseRelative ([string]$row.RelativePath)
        $path=Join-Path $InstallRoot ($rel.Replace('/','\'))
        if(Test-Path -LiteralPath $path -PathType Leaf){throw "Installer-owned PadLab payload file remains after uninstall: $rel"}
    }
    if(Test-Path -LiteralPath (Join-Path $InstallRoot 'RELEASE_PAYLOAD_SHA256.csv') -PathType Leaf){throw 'Installed payload manifest remains after uninstall.'}
    $shortcutCandidates=@(
        (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'PadLab.lnk'),
        (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'PadLab.lnk')
    )
    foreach($shortcut in $shortcutCandidates){if(Test-Path -LiteralPath $shortcut -PathType Leaf){throw "Installer-owned shortcut remains after uninstall: $shortcut"}}
    Write-Host 'PADLAB_RELEASE_UNINSTALL=PASSED; installer-owned payload files and shortcuts removed' -ForegroundColor Green
    exit 0
}
