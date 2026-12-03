# Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
# SPDX-License-Identifier: GPL-3.0-only
# See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

param(
    [Parameter(Mandatory)]
    [string]$InnoCompilerPath,

    [string]$OutputRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$ReleaseDirectory = [IO.Path]::GetFullPath((Split-Path -Parent $MyInvocation.MyCommand.Path)).TrimEnd([char[]]@('\','/'))
$SourceRoot = [IO.Path]::GetFullPath((Split-Path -Parent $ReleaseDirectory)).TrimEnd([char[]]@('\','/'))
$PublishRoot = Join-Path $SourceRoot 'publish'
$Common = Join-Path $ReleaseDirectory 'Release_Package_Common.ps1'
$BoundedCommon = Join-Path $SourceRoot 'tools\D10_Bounded_Process_Common.ps1'
foreach ($required in @($Common,$BoundedCommon)) { if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Release dependency missing: $required" } }
. $Common
. $BoundedCommon

$PublicVersion = '0.4.2'
$SetupName = "PadLab-v$PublicVersion-Setup.exe"
$SourceZipName = "PadLab-v$PublicVersion-Source.zip"
$SourceZipRootName = "PadLab-v$PublicVersion-Source"

if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path (Split-Path -Parent $SourceRoot) 'PadLab_Release_Output'
}
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$sourcePrefix = $SourceRoot + [IO.Path]::DirectorySeparatorChar
if ($OutputRoot.Equals($SourceRoot,[StringComparison]::OrdinalIgnoreCase) -or $OutputRoot.StartsWith($sourcePrefix,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Release output must be outside the engineering candidate root.'
}
Assert-PadLabReleaseOrdinaryPathChain $SourceRoot 'engineering candidate'
Assert-PadLabReleaseOrdinaryPathChain $OutputRoot 'release output'
if (-not [Environment]::Is64BitOperatingSystem) { throw 'PadLab Release pipeline requires 64-bit Windows.' }
if (-not [Environment]::Is64BitProcess) { throw 'PadLab Release pipeline requires 64-bit Windows PowerShell.' }

$formal = Assert-PadLabFormalPublishCurrent $SourceRoot $PublishRoot
$inno = Get-PadLabInnoCompilerIdentity $InnoCompilerPath

$runId = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssfffZ') + '_' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$runRoot = Join-Path $OutputRoot ("PadLab_v$PublicVersion" + '_' + $runId)
$payloadRoot = Join-Path $runRoot 'payload\PadLab'
$sourceStageRoot = Join-Path $runRoot ('source\' + $SourceZipRootName)
$assetsRoot = Join-Path $runRoot 'assets'
$assetStageRoot = Join-Path $runRoot 'staging\assets'
$evidenceRoot = Join-Path $runRoot 'evidence'
foreach ($dir in @($payloadRoot,$sourceStageRoot,$assetStageRoot,$evidenceRoot)) {
    if (Test-Path -LiteralPath $dir) { throw "Unique Release run path already exists: $dir" }
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

function Add-SourceRelative([Collections.Generic.HashSet[string]]$Set,[string]$Relative) {
    $rel = Normalize-PadLabReleaseRelative $Relative
    $path = Resolve-PadLabReleasePath $SourceRoot $rel
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Corresponding-source input missing: $rel" }
    $null = $Set.Add($rel)
}

# 1) Build the corresponding-source snapshot from the current accepted engineering tree.
$sourceSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'src') -File -Recurse -Force)) {
    Add-SourceRelative $sourceSet ($file.FullName.Substring($SourceRoot.Length).TrimStart([char[]]@('\','/')).Replace('\','/'))
}
foreach ($rel in @('D10MotionControl.sln','Directory.Build.props','global.json','CURRENT_PRODUCT_SOURCE_SHA256.csv','lib/Nefarius.ViGEm.Client.dll','tools/D10_Bounded_Process_Common.ps1')) {
    Add-SourceRelative $sourceSet $rel
}
foreach ($file in @(Get-ChildItem -LiteralPath $ReleaseDirectory -File -Recurse -Force)) {
    Add-SourceRelative $sourceSet ($file.FullName.Substring($SourceRoot.Length).TrimStart([char[]]@('\','/')).Replace('\','/'))
}

foreach ($rel in @($sourceSet | Sort-Object)) {
    $src = Resolve-PadLabReleasePath $SourceRoot $rel
    $dst = Resolve-PadLabReleasePath $sourceStageRoot $rel
    $null = Copy-PadLabLockedFile $src $dst
}
Copy-Item -LiteralPath (Join-Path $ReleaseDirectory 'SOURCE_RELEASE_README.md') -Destination (Join-Path $sourceStageRoot 'README.md') -Force
Copy-Item -LiteralPath (Join-Path $ReleaseDirectory 'LICENSE.txt') -Destination (Join-Path $sourceStageRoot 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $ReleaseDirectory 'COPYRIGHT.txt') -Destination (Join-Path $sourceStageRoot 'COPYRIGHT.txt') -Force
Copy-Item -LiteralPath (Join-Path $ReleaseDirectory 'THIRD_PARTY_NOTICES.txt') -Destination (Join-Path $sourceStageRoot 'THIRD_PARTY_NOTICES.txt') -Force
$sourceLicenseRoot = Join-Path $sourceStageRoot 'licenses'
if (-not (Test-Path -LiteralPath $sourceLicenseRoot -PathType Container)) { New-Item -ItemType Directory -Path $sourceLicenseRoot -Force | Out-Null }
Copy-Item -LiteralPath (Join-Path $ReleaseDirectory 'licenses\Nefarius.ViGEm.Client.LICENSE.txt') -Destination (Join-Path $sourceLicenseRoot 'Nefarius.ViGEm.Client.LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $ReleaseDirectory 'licenses\Inno_Setup.LICENSE.txt') -Destination (Join-Path $sourceLicenseRoot 'Inno_Setup.LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $ReleaseDirectory 'licenses\Microsoft.Fluent.SystemIcons.LICENSE.txt') -Destination (Join-Path $sourceLicenseRoot 'Microsoft.Fluent.SystemIcons.LICENSE.txt') -Force

$sourceIdentity = @(
    'Product=PadLab',
    ('PublicVersion=' + $PublicVersion),
    ('ReleaseBuildId=' + [string]$formal.ReleaseBuildId),
    ('PublishManifestSHA256=' + [string]$formal.PublishManifestSHA256),
    ('CurrentProductSourceLedgerSHA256=' + (Get-PadLabFileSHA256 (Join-Path $SourceRoot 'CURRENT_PRODUCT_SOURCE_SHA256.csv'))),
    ('NefariusViGEmClientSHA256=' + (Get-PadLabFileSHA256 (Join-Path $SourceRoot 'lib\Nefarius.ViGEm.Client.dll'))),
    ('GeneratedAtUtc=' + [DateTimeOffset]::UtcNow.ToString('o')),
    ('CorrespondingBinaryAsset=' + $SetupName),
    'License=GPL-3.0-only',
    'Project=https://github.com/Murphy605/PadLab'
)
$sourceIdentity | Set-Content -LiteralPath (Join-Path $sourceStageRoot 'SOURCE_RELEASE_IDENTITY.txt') -Encoding UTF8
$sourceManifestPath = Join-Path $sourceStageRoot 'SOURCE_SHA256.csv'
$sourceManifestRows = @(Write-PadLabHashManifest $sourceStageRoot $sourceManifestPath)
$sourceAllRows = @(Get-PadLabRootByteMap $sourceStageRoot)
$sourceZipPath = Join-Path $assetStageRoot $SourceZipName
$null = New-PadLabZipFromRoot $sourceStageRoot $sourceZipPath $SourceZipRootName
Assert-PadLabZipExact $sourceZipPath $SourceZipRootName $sourceAllRows 'corresponding source ZIP' | Out-Null
$sourceZipSHA = Get-PadLabFileSHA256 $sourceZipPath

# 2) Stage the public runtime from the exact tested formal publish. No product rebuild occurs here.
$publishRows = @($formal.PublishRows | Sort-Object RelativePath)
foreach ($row in $publishRows) {
    $rel = Normalize-PadLabReleaseRelative ([string]$row.RelativePath)
    if ($rel -ieq 'CURRENT_BUILD_INPUT_SHA256.csv') { continue }
    if ([IO.Path]::GetExtension($rel).Equals('.pdb',[StringComparison]::OrdinalIgnoreCase)) { continue }
    $src = Resolve-PadLabReleasePath $PublishRoot $rel
    $dst = Resolve-PadLabReleasePath $payloadRoot $rel
    $null = Copy-PadLabLockedFile $src $dst ([int64]$row.Size) ([string]$row.SHA256)
}

$null = Copy-PadLabLockedFile (Join-Path $ReleaseDirectory 'PUBLIC_README.txt') (Join-Path $payloadRoot 'README.txt')

$releaseIdentity = @(
    'Product=PadLab',
    ('PublicVersion=' + $PublicVersion),
    ('ReleaseBuildId=' + [string]$formal.ReleaseBuildId),
    ('PublishManifestSHA256=' + [string]$formal.PublishManifestSHA256),
    ('CorrespondingSource=' + $SourceZipName),
    ('CorrespondingSourceSHA256=' + $sourceZipSHA),
    'InstalledPayloadManifest=RELEASE_PAYLOAD_SHA256.csv',
    'License=GPL-3.0-only',
    'Project=https://github.com/Murphy605/PadLab'
)
$releaseIdentity | Set-Content -LiteralPath (Join-Path $payloadRoot 'RELEASE_IDENTITY.txt') -Encoding UTF8
$payloadManifestPath = Join-Path $payloadRoot 'RELEASE_PAYLOAD_SHA256.csv'
$payloadManifestRows = @(Write-PadLabHashManifest $payloadRoot $payloadManifestPath)
Assert-PadLabExactByteMap $payloadRoot $payloadManifestRows 'release payload' @('RELEASE_PAYLOAD_SHA256.csv') | Out-Null

$forbiddenPayload = @(Get-ChildItem -LiteralPath $payloadRoot -File -Recurse -Force | Where-Object {
    $_.Extension -ieq '.pdb' -or
    $_.FullName.Substring($payloadRoot.Length).TrimStart([char[]]@('\','/')).Replace('\','/') -match '^(?:src|tests|tools/gates|build_logs|docs|release)/'
})
if ($forbiddenPayload.Count -ne 0) { throw ('Release payload contains forbidden engineering files: ' + (($forbiddenPayload | ForEach-Object { $_.FullName }) -join ', ')) }

# 3) Record Inno compiler identity and build the installer from the staged payload.
$innoIdentityPath = Join-Path $evidenceRoot 'INNO_COMPILER_IDENTITY.txt'
@(
    ('Path=' + [string]$inno.Path),
    ('EngineVersion=' + [string]$inno.EngineVersion),
    ('FileVersion=' + [string]$inno.FileVersion),
    ('SHA256=' + [string]$inno.SHA256),
    ('SignatureStatus=' + [string]$inno.SignatureStatus),
    ('SignerSubject=' + [string]$inno.SignerSubject)
) | Set-Content -LiteralPath $innoIdentityPath -Encoding UTF8

$oldPayload=$env:PADLAB_RELEASE_PAYLOAD_ROOT
$oldOutput=$env:PADLAB_RELEASE_OUTPUT_DIR
$oldVersion=$env:PADLAB_RELEASE_VERSION
try {
    $env:PADLAB_RELEASE_PAYLOAD_ROOT=$payloadRoot
    $env:PADLAB_RELEASE_OUTPUT_DIR=$assetStageRoot
    $env:PADLAB_RELEASE_VERSION=$PublicVersion
    $issPath=Join-Path $ReleaseDirectory 'installer\PadLab.iss'
    $compile=Invoke-D10BoundedProcess -Executable ([string]$inno.Path) -Arguments @('/Qp',$issPath) -WorkingDirectory $ReleaseDirectory -TimeoutSeconds 600 -AllowedExitCodes @(0) -Label 'Inno Setup compile'
    if(-not [string]::IsNullOrWhiteSpace([string]$compile.Output)){Write-Host ([string]$compile.Output)}
}
finally {
    $env:PADLAB_RELEASE_PAYLOAD_ROOT=$oldPayload
    $env:PADLAB_RELEASE_OUTPUT_DIR=$oldOutput
    $env:PADLAB_RELEASE_VERSION=$oldVersion
}

$setupPath=Join-Path $assetStageRoot $SetupName
if(-not(Test-Path -LiteralPath $setupPath -PathType Leaf)){throw "Inno Setup did not produce expected asset: $setupPath"}
if(([IO.FileInfo](Get-Item -LiteralPath $setupPath -Force)).Length -lt 1048576){throw 'Setup executable is unexpectedly small.'}
$setupSHA=Get-PadLabFileSHA256 $setupPath

# 4) Public SHA list covers exactly the binary Setup and corresponding source ZIP.
$shaPath=Join-Path $assetStageRoot 'SHA256SUMS.txt'
@(
    ($setupSHA + '  ' + $SetupName),
    ($sourceZipSHA + '  ' + $SourceZipName)
) | Set-Content -LiteralPath $shaPath -Encoding ASCII
$assets=@(Get-ChildItem -LiteralPath $assetStageRoot -File -Force | Sort-Object Name)
$expectedAssetNames=@($SetupName,$SourceZipName,'SHA256SUMS.txt')
$actualNames=@($assets | ForEach-Object{$_.Name})
if(@($actualNames|Where-Object{$_ -notin $expectedAssetNames}).Count -ne 0 -or @($expectedAssetNames|Where-Object{$_ -notin $actualNames}).Count -ne 0 -or $actualNames.Count -ne 3){throw 'Public release asset set is not exactly Setup + Source + SHA256SUMS.'}

# Verify the two public hashes from SHA256SUMS after writing it.
$sumLines=@(Get-Content -LiteralPath $shaPath -Encoding ASCII)
if($sumLines.Count -ne 2){throw 'SHA256SUMS must contain exactly two asset rows.'}
foreach($line in $sumLines){
    if($line -notmatch '^(?<sha>[0-9A-F]{64})  (?<name>[^\\/:]+)$'){throw "Malformed SHA256SUMS row: $line"}
    $assetPath=Join-Path $assetStageRoot $Matches.name
    if(-not(Test-Path -LiteralPath $assetPath -PathType Leaf)){throw "SHA256SUMS asset missing: $($Matches.name)"}
    if(-not(Get-PadLabFileSHA256 $assetPath).Equals($Matches.sha,[StringComparison]::OrdinalIgnoreCase)){throw "SHA256SUMS mismatch: $($Matches.name)"}
}


# Final assets appear only after source ZIP, payload, installer compile and staged asset verification all succeeded.
if(Test-Path -LiteralPath $assetsRoot){throw "Final assets path unexpectedly exists before promotion: $assetsRoot"}
[IO.Directory]::Move($assetStageRoot,$assetsRoot)
$setupPath=Join-Path $assetsRoot $SetupName
$sourceZipPath=Join-Path $assetsRoot $SourceZipName
$shaPath=Join-Path $assetsRoot 'SHA256SUMS.txt'
$finalNames=@(Get-ChildItem -LiteralPath $assetsRoot -File -Force|ForEach-Object{$_.Name})
if($finalNames.Count -ne 3 -or @($finalNames|Where-Object{$_ -notin $expectedAssetNames}).Count -ne 0 -or @($expectedAssetNames|Where-Object{$_ -notin $finalNames}).Count -ne 0){throw 'Final public release asset set changed during promotion.'}
if(-not(Get-PadLabFileSHA256 $setupPath).Equals($setupSHA,[StringComparison]::OrdinalIgnoreCase)){throw 'Promoted Setup hash mismatch.'}
if(-not(Get-PadLabFileSHA256 $sourceZipPath).Equals($sourceZipSHA,[StringComparison]::OrdinalIgnoreCase)){throw 'Promoted Source hash mismatch.'}

$pipelineResult=Join-Path $runRoot 'RELEASE_PIPELINE_RESULT.txt'
@(
    'PADLAB_RELEASE_PIPELINE=PASSED',
    ('PublicVersion=' + $PublicVersion),
    ('ReleaseBuildId=' + [string]$formal.ReleaseBuildId),
    ('PublishManifestSHA256=' + [string]$formal.PublishManifestSHA256),
    ('Setup=' + $SetupName),
    ('SetupSHA256=' + $setupSHA),
    ('Source=' + $SourceZipName),
    ('SourceSHA256=' + $sourceZipSHA),
    ('PayloadManifestSHA256=' + (Get-PadLabFileSHA256 $payloadManifestPath)),
    ('SourceManifestSHA256=' + (Get-PadLabFileSHA256 $sourceManifestPath)),
    'ReleaseSpecificInstallAcceptance=PENDING'
) | Set-Content -LiteralPath $pipelineResult -Encoding UTF8

Write-Host ('PADLAB_RELEASE_PIPELINE=PASSED; ReleaseBuildId=' + [string]$formal.ReleaseBuildId + '; assets=3') -ForegroundColor Green
Write-Host ('Release output: ' + $runRoot)
Write-Host ('SetupSHA256=' + $setupSHA)
Write-Host ('SourceSHA256=' + $sourceZipSHA)
Write-Host 'Release-specific install/uninstall acceptance remains PENDING until tested on the generated exact Setup.exe.'
