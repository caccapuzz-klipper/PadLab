# Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
# SPDX-License-Identifier: GPL-3.0-only
# See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

param(
    [Parameter(Mandatory)][string]$InnoCompilerPath,
    [string]$OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
[Console]::OutputEncoding=[Text.Encoding]::UTF8

$ReleaseDirectory=[IO.Path]::GetFullPath((Split-Path -Parent $MyInvocation.MyCommand.Path)).TrimEnd([char[]]@('\','/'))
$SourceRoot=[IO.Path]::GetFullPath((Split-Path -Parent $ReleaseDirectory)).TrimEnd([char[]]@('\','/'))
$Common=Join-Path $ReleaseDirectory 'Release_Package_Common.ps1'
$BoundedCommon=Join-Path $SourceRoot 'tools\D10_Bounded_Process_Common.ps1'
foreach($required in @($Common,$BoundedCommon)){if(-not(Test-Path -LiteralPath $required -PathType Leaf)){throw "Source Setup rebuild dependency missing: $required"}}
. $Common
. $BoundedCommon

if(-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess){throw 'Source Setup rebuild requires 64-bit Windows PowerShell.'}
$identityPath=Join-Path $SourceRoot 'SOURCE_RELEASE_IDENTITY.txt'
if(-not(Test-Path -LiteralPath $identityPath -PathType Leaf)){throw 'SOURCE_RELEASE_IDENTITY.txt missing.'}
$identity=@{}
foreach($line in @(Get-Content -LiteralPath $identityPath -Encoding UTF8)){
    if([string]::IsNullOrWhiteSpace($line)){continue}
    $i=$line.IndexOf('=');if($i -le 0){throw "Malformed SOURCE_RELEASE_IDENTITY row: $line"}
    $identity[$line.Substring(0,$i)]=$line.Substring($i+1)
}
if([string]$identity['Product'] -ne 'PadLab' -or [string]$identity['PublicVersion'] -ne '0.4.2'){throw 'Source identity is not PadLab v0.4.2.'}
$buildId=[string]$identity['ReleaseBuildId'];if([string]::IsNullOrWhiteSpace($buildId)){throw 'Source identity lacks ReleaseBuildId.'}
$version=[string]$identity['PublicVersion']
$inno=Get-PadLabInnoCompilerIdentity $InnoCompilerPath
if([string]::IsNullOrWhiteSpace($OutputDirectory)){
    $OutputDirectory=Join-Path $SourceRoot 'rebuilt-setup'
}elseif(-not [IO.Path]::IsPathRooted($OutputDirectory)){
    $OutputDirectory=Join-Path $SourceRoot $OutputDirectory
}
$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
Assert-PadLabReleaseOrdinaryPathChain $SourceRoot 'source release'
Assert-PadLabReleaseOrdinaryPathChain $OutputDirectory 'source rebuild output'
if(-not(Test-Path -LiteralPath $OutputDirectory -PathType Container)){New-Item -ItemType Directory -Path $OutputDirectory -Force|Out-Null}

$work=Join-Path ([IO.Path]::GetTempPath()) ('PadLab_SourceSetup_'+[Guid]::NewGuid().ToString('N'))
$publish=Join-Path $work 'publish'
$payload=Join-Path $work 'payload\PadLab'
$setupStage=Join-Path $work 'setup'
foreach($dir in @($publish,$payload,$setupStage)){New-Item -ItemType Directory -Path $dir -Force|Out-Null}
try{
    $dotnet=Resolve-D10BoundedExecutablePath -Executable 'dotnet.exe'
    $props=Join-Path $SourceRoot 'Directory.Build.props'
    $msbuildIsolation=@('/p:ImportDirectoryBuildTargets=false',('/p:DirectoryBuildPropsPath='+$props),('-p:ReleaseBuildId='+$buildId))
    $restoreArgs=@('restore',(Join-Path $SourceRoot 'D10MotionControl.sln'),'-r','win-x64','--nologo')+$msbuildIsolation
    $restore=Invoke-D10BoundedProcess -Executable $dotnet -Arguments $restoreArgs -WorkingDirectory $SourceRoot -TimeoutSeconds 600 -AllowedExitCodes @(0) -Label 'source release restore'
    if(-not [string]::IsNullOrWhiteSpace([string]$restore.Output)){Write-Host ([string]$restore.Output)}
    foreach($project in @('src\D10Motion.Service\D10Motion.Service.csproj','src\D10Motion.Control\D10Motion.Control.csproj','src\PadLab.V5.Standalone\PadLab.V5.Standalone.csproj')){
        $args=@('publish',(Join-Path $SourceRoot $project),'-c','Release','-r','win-x64','--self-contained','false','--no-restore','-o',$publish,'--nologo')+$msbuildIsolation
        $pub=Invoke-D10BoundedProcess -Executable $dotnet -Arguments $args -WorkingDirectory $SourceRoot -TimeoutSeconds 900 -AllowedExitCodes @(0) -Label ('source release publish '+$project)
        if(-not [string]::IsNullOrWhiteSpace([string]$pub.Output)){Write-Host ([string]$pub.Output)}
    }
    foreach($file in @(Get-ChildItem -LiteralPath $publish -File -Recurse -Force|Sort-Object FullName)){
        if($file.Extension -ieq '.pdb'){continue}
        $rel=$file.FullName.Substring($publish.Length).TrimStart([char[]]@('\','/')).Replace('\','/')
        $null=Copy-PadLabLockedFile $file.FullName (Resolve-PadLabReleasePath $payload $rel)
    }
    $null=Copy-PadLabLockedFile (Join-Path $ReleaseDirectory 'PUBLIC_README.txt') (Join-Path $payload 'README.txt')
    foreach($requiredExe in @('D10MotionControl.exe','D10MotionService.exe','PadLab.V5.Standalone.exe')){if(-not(Test-Path -LiteralPath (Join-Path $payload $requiredExe) -PathType Leaf)){throw "Source rebuilt payload lacks required executable: $requiredExe"}}
    @('Product=PadLab',('PublicVersion='+$version),('ReleaseBuildId='+$buildId),'RebuiltFromSource=true','InstalledPayloadManifest=RELEASE_PAYLOAD_SHA256.csv','License=GPL-3.0-only','Project=https://github.com/Murphy605/PadLab')|Set-Content -LiteralPath (Join-Path $payload 'RELEASE_IDENTITY.txt') -Encoding UTF8
    $payloadManifest=Join-Path $payload 'RELEASE_PAYLOAD_SHA256.csv'
    $rows=@(Write-PadLabHashManifest $payload $payloadManifest)
    Assert-PadLabExactByteMap $payload $rows 'source-rebuilt payload' @('RELEASE_PAYLOAD_SHA256.csv')|Out-Null
    $oldPayload=$env:PADLAB_RELEASE_PAYLOAD_ROOT;$oldOutput=$env:PADLAB_RELEASE_OUTPUT_DIR;$oldVersion=$env:PADLAB_RELEASE_VERSION
    try{
        $env:PADLAB_RELEASE_PAYLOAD_ROOT=$payload;$env:PADLAB_RELEASE_OUTPUT_DIR=$setupStage;$env:PADLAB_RELEASE_VERSION=$version
        $compile=Invoke-D10BoundedProcess -Executable ([string]$inno.Path) -Arguments @('/Qp',(Join-Path $ReleaseDirectory 'installer\PadLab.iss')) -WorkingDirectory $ReleaseDirectory -TimeoutSeconds 600 -AllowedExitCodes @(0) -Label 'source Setup compile'
        if(-not [string]::IsNullOrWhiteSpace([string]$compile.Output)){Write-Host ([string]$compile.Output)}
    }finally{$env:PADLAB_RELEASE_PAYLOAD_ROOT=$oldPayload;$env:PADLAB_RELEASE_OUTPUT_DIR=$oldOutput;$env:PADLAB_RELEASE_VERSION=$oldVersion}
    $name="PadLab-v$version-Setup.exe";$built=Join-Path $setupStage $name
    if(-not(Test-Path -LiteralPath $built -PathType Leaf)){throw "Source Setup rebuild did not produce expected output: $built"}
    $dest=Join-Path $OutputDirectory $name
    if(Test-Path -LiteralPath $dest){throw "Source Setup rebuild output already exists: $dest"}
    $null=Copy-PadLabLockedFile $built $dest
    Write-Host ('PADLAB_SOURCE_SETUP_REBUILD=PASSED; Path='+$dest+'; SHA256='+(Get-PadLabFileSHA256 $dest)) -ForegroundColor Green
}finally{
    if(Test-Path -LiteralPath $work){Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue}
}
