# Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
# SPDX-License-Identifier: GPL-3.0-only
# See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Normalize-PadLabReleaseRelative([string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative)) { throw 'Empty release relative path.' }
    $r = $Relative.Replace('\','/').TrimStart('/')
    if ([string]::IsNullOrWhiteSpace($r) -or $r.StartsWith('/') -or $r -match '(^|/)\.\.(/|$)' -or $r -match '(^|/)\.(/|$)' -or $r -match '^[A-Za-z]:' -or $r.Contains(':')) {
        throw "Unsafe release relative path: $Relative"
    }
    return $r
}

function Assert-PadLabReleaseOrdinaryPathChain([string]$Path,[string]$Label) {
    $cursor = [IO.Path]::GetFullPath($Path)
    if (-not $cursor.Equals([IO.Path]::GetPathRoot($cursor),[StringComparison]::OrdinalIgnoreCase)) {
        $cursor = $cursor.TrimEnd([char[]]@('\','/'))
    }
    while (-not (Test-Path -LiteralPath $cursor)) {
        $parent = [IO.Path]::GetDirectoryName($cursor)
        if ([string]::IsNullOrWhiteSpace($parent) -or $parent -eq $cursor) { throw "$Label has no existing ordinary ancestor." }
        $cursor = if ($parent.Equals([IO.Path]::GetPathRoot($parent),[StringComparison]::OrdinalIgnoreCase)) { $parent } else { $parent.TrimEnd([char[]]@('\','/')) }
    }
    while (-not [string]::IsNullOrWhiteSpace($cursor)) {
        $item = Get-Item -LiteralPath $cursor -Force -ErrorAction Stop
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "$Label path chain contains a reparse point: $cursor" }
        $parent = [IO.Path]::GetDirectoryName($cursor)
        if ([string]::IsNullOrWhiteSpace($parent) -or $parent -eq $cursor) { break }
        $cursor = if ($parent.Equals([IO.Path]::GetPathRoot($parent),[StringComparison]::OrdinalIgnoreCase)) { $parent } else { $parent.TrimEnd([char[]]@('\','/')) }
    }
}

function Resolve-PadLabReleasePath([string]$Root,[string]$Relative) {
    $r = Normalize-PadLabReleaseRelative $Relative
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\','/'))
    $full = [IO.Path]::GetFullPath((Join-Path $rootFull ($r.Replace('/','\'))))
    if (-not $full.StartsWith(($rootFull + '\'),[StringComparison]::OrdinalIgnoreCase)) { throw "Release path escapes root: $Relative" }
    return $full
}

function Get-PadLabFileSHA256([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "File missing for SHA256: $Path" }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function New-PadLabByteMapRow([string]$RelativePath,[int64]$Size,[string]$SHA256) {
    $r = Normalize-PadLabReleaseRelative $RelativePath
    if ($Size -lt 0) { throw "Invalid size for $r" }
    if ($SHA256 -notmatch '^[0-9A-Fa-f]{64}$') { throw "Invalid SHA256 for $r" }
    return [pscustomobject][ordered]@{ RelativePath=$r; Size=[int64]$Size; SHA256=$SHA256.ToUpperInvariant() }
}

function Get-PadLabRootByteMap([string]$Root,[string[]]$ExcludeRelative=@()) {
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\','/'))
    if (-not (Test-Path -LiteralPath $rootFull -PathType Container)) { throw "Byte-map root missing: $rootFull" }
    Assert-PadLabReleaseOrdinaryPathChain $rootFull 'byte-map root'
    $exclude = @{}
    foreach ($rel0 in @($ExcludeRelative)) { $exclude[(Normalize-PadLabReleaseRelative $rel0)] = $true }
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($file in @(Get-ChildItem -LiteralPath $rootFull -File -Recurse -Force | Sort-Object FullName)) {
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse-point file forbidden: $($file.FullName)" }
        $rel = $file.FullName.Substring($rootFull.Length).TrimStart([char[]]@('\','/')).Replace('\','/')
        if ($exclude.ContainsKey($rel)) { continue }
        $rows.Add((New-PadLabByteMapRow $rel ([int64]$file.Length) (Get-PadLabFileSHA256 $file.FullName)))
    }
    return $rows.ToArray()
}

function Write-PadLabHashManifest([string]$Root,[string]$ManifestPath,[string[]]$ExcludeRelative=@()) {
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\','/'))
    $manifestFull = [IO.Path]::GetFullPath($ManifestPath)
    $manifestRel = $null
    if ($manifestFull.StartsWith(($rootFull + '\'),[StringComparison]::OrdinalIgnoreCase)) {
        $manifestRel = $manifestFull.Substring($rootFull.Length).TrimStart([char[]]@('\','/')).Replace('\','/')
    }
    $exclude = New-Object System.Collections.Generic.List[string]
    foreach ($x in @($ExcludeRelative)) { $exclude.Add($x) }
    if ($null -ne $manifestRel) { $exclude.Add($manifestRel) }
    $rows = @(Get-PadLabRootByteMap $rootFull $exclude.ToArray())
    $parent = Split-Path -Parent $manifestFull
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    $rows | Export-Csv -NoTypeInformation -Encoding UTF8 -LiteralPath $manifestFull
    return $rows
}

function Assert-PadLabExactByteMap([string]$Root,$ExpectedRows,[string]$Label,[string[]]$AllowedExtra=@()) {
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\','/'))
    if (-not (Test-Path -LiteralPath $rootFull -PathType Container)) { throw "$Label root missing: $rootFull" }
    Assert-PadLabReleaseOrdinaryPathChain $rootFull ($Label + ' root')
    $expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($row0 in @($ExpectedRows)) {
        $row = New-PadLabByteMapRow ([string]$row0.RelativePath) ([int64]$row0.Size) ([string]$row0.SHA256)
        if ($expected.ContainsKey([string]$row.RelativePath)) { throw "$Label duplicate expected path: $($row.RelativePath)" }
        $expected.Add([string]$row.RelativePath,$row)
    }
    $allowed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($x in @($AllowedExtra)) { $null = $allowed.Add((Normalize-PadLabReleaseRelative $x)) }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in @(Get-ChildItem -LiteralPath $rootFull -File -Recurse -Force)) {
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "$Label contains reparse-point file: $($file.FullName)" }
        $rel = $file.FullName.Substring($rootFull.Length).TrimStart([char[]]@('\','/')).Replace('\','/')
        if (-not $seen.Add($rel)) { throw "$Label duplicate/case-colliding file: $rel" }
        if ($allowed.Contains($rel)) { continue }
        if (-not $expected.ContainsKey($rel)) { throw "$Label contains unexpected file: $rel" }
        $want = $expected[$rel]
        if ([int64]$file.Length -ne [int64]$want.Size) { throw "$Label size mismatch: $rel" }
        $hash = Get-PadLabFileSHA256 $file.FullName
        if (-not $hash.Equals([string]$want.SHA256,[StringComparison]::OrdinalIgnoreCase)) { throw "$Label hash mismatch: $rel" }
    }
    foreach ($rel in $expected.Keys) { if (-not $seen.Contains($rel)) { throw "$Label missing expected file: $rel" } }
    $nonAllowedSeen = @($seen | Where-Object { -not $allowed.Contains($_) })
    if ($nonAllowedSeen.Count -ne $expected.Count) { throw "$Label exact file count mismatch actual=$($nonAllowedSeen.Count) expected=$($expected.Count)" }
    return $true
}

function Copy-PadLabLockedFile([string]$SourcePath,[string]$DestinationPath,[Nullable[int64]]$ExpectedSize=$null,[string]$ExpectedSHA256='') {
    $src = [IO.Path]::GetFullPath($SourcePath)
    $dst = [IO.Path]::GetFullPath($DestinationPath)
    Assert-PadLabReleaseOrdinaryPathChain $src 'release source'
    Assert-PadLabReleaseOrdinaryPathChain $dst 'release destination'
    if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "Release source file missing: $src" }
    $parent = Split-Path -Parent $dst
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    if (Test-Path -LiteralPath $dst) { throw "Release destination already exists: $dst" }
    $source = [IO.File]::Open($src,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            $sourceHash = ([BitConverter]::ToString($sha.ComputeHash($source))).Replace('-','')
        } finally { $sha.Dispose() }
        $sourceSize = [int64]$source.Length
        if ($null -ne $ExpectedSize -and $sourceSize -ne [int64]$ExpectedSize) { throw "Locked source size differs from expected: $src" }
        if (-not [string]::IsNullOrWhiteSpace($ExpectedSHA256) -and -not $sourceHash.Equals($ExpectedSHA256,[StringComparison]::OrdinalIgnoreCase)) { throw "Locked source hash differs from expected: $src" }
        $source.Position = 0
        $dest = [IO.File]::Open($dst,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        try {
            $source.CopyTo($dest)
            $dest.Flush($true)
            $dest.Position = 0
            $sha2 = [Security.Cryptography.SHA256]::Create()
            try { $destHash = ([BitConverter]::ToString($sha2.ComputeHash($dest))).Replace('-','') } finally { $sha2.Dispose() }
            if ([int64]$dest.Length -ne $sourceSize -or -not $destHash.Equals($sourceHash,[StringComparison]::OrdinalIgnoreCase)) { throw "Release copy verification failed: $dst" }
        } finally { $dest.Dispose() }
    } finally { $source.Dispose() }
    return [pscustomobject]@{ Size=$sourceSize; SHA256=$sourceHash.ToUpperInvariant(); Path=$dst }
}

function Read-PadLabStrictBuildCredential([string]$Path,$ManifestRows) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "BUILD_PASS missing: $Path" }
    $lines = @(Get-Content -LiteralPath $Path -Encoding UTF8)
    if ($lines.Count -lt 2 -or [string]$lines[0] -ne 'EasySMX D10 V16.1 BETA01 Batch13 current build PASS') { throw 'BUILD_PASS header is invalid.' }
    $required = @('Time','BuildCredentialAuthority','BuildSourceMode','ReleaseBuildId','ResolvedSdkVersion','BuildPreflight','CurrentBuildInputManifestSHA256','PublishManifestSHA256','ControlBundleSHA256','GateManifestSHA256','GateCount')
    $allowed = @{}; foreach ($key in $required) { $allowed[$key] = $true }
    foreach ($gate in @($ManifestRows)) { $allowed['Gate.'+[string]$gate.GateId+'.BundleSHA256'] = $true }
    $map = @{}
    for ($i=1; $i -lt $lines.Count; $i++) {
        $line = [string]$lines[$i]
        if ([string]::IsNullOrWhiteSpace($line)) { throw "BUILD_PASS contains blank line at $($i+1)." }
        $index = $line.IndexOf('='); if ($index -le 0) { throw "BUILD_PASS malformed line $($i+1): $line" }
        $key = $line.Substring(0,$index); $value = $line.Substring($index+1)
        if (-not $allowed.ContainsKey($key)) { throw "BUILD_PASS contains unknown key: $key" }
        if ($map.ContainsKey($key)) { throw "BUILD_PASS contains duplicate key: $key" }
        if ([string]::IsNullOrWhiteSpace($value)) { throw "BUILD_PASS contains empty value: $key" }
        $map[$key] = $value
    }
    foreach ($key in $allowed.Keys) { if (-not $map.ContainsKey($key)) { throw "BUILD_PASS missing required key: $key" } }
    foreach ($key in @('CurrentBuildInputManifestSHA256','PublishManifestSHA256','ControlBundleSHA256','GateManifestSHA256')) { if ([string]$map[$key] -notmatch '^[0-9A-Fa-f]{64}$') { throw "BUILD_PASS hash invalid: $key" } }
    foreach ($gate in @($ManifestRows)) { $key='Gate.'+[string]$gate.GateId+'.BundleSHA256'; if ([string]$map[$key] -notmatch '^[0-9A-Fa-f]{64}$') { throw "BUILD_PASS gate hash invalid: $key" } }
    return $map
}

function Assert-PadLabFormalPublishCurrent([string]$SourceRoot,[string]$PublishRoot) {
    $gateControl = Join-Path $SourceRoot 'tools\Current_GateControl.ps1'
    if (-not (Test-Path -LiteralPath $gateControl -PathType Leaf)) { throw "Current gate control missing: $gateControl" }
    . $gateControl
    $manifestRows = @(Get-CurrentGateManifest $SourceRoot -VerifyAssetExactSet)
    $null = Assert-CurrentGateInventory $SourceRoot $manifestRows
    $buildPass = Join-Path $PublishRoot 'BUILD_PASS.txt'
    $publishManifest = Join-Path $PublishRoot 'PUBLISH_SHA256.csv'
    $buildInputManifest = Join-Path $PublishRoot 'CURRENT_BUILD_INPUT_SHA256.csv'
    foreach ($required in @($buildPass,$publishManifest,$buildInputManifest)) { if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Formal publish authority file missing: $required" } }
    Assert-PadLabReleaseOrdinaryPathChain $PublishRoot 'formal publish'
    $credential = Read-PadLabStrictBuildCredential $buildPass $manifestRows
    if ([string]$credential['BuildCredentialAuthority'] -ne 'Build_Current.ps1') { throw 'Formal publish was not sealed by Build_Current.ps1.' }
    if ([string]$credential['BuildSourceMode'] -ne 'ExactAllowlistedTemporarySnapshot') { throw 'Formal publish is not exact-snapshot build mode.' }
    if ([string]$credential['ReleaseBuildId'] -notmatch '^(?:DEV_\d{8}T\d{9}Z_[0-9a-f]{8}|\d{8}T\d{9}Z_[0-9a-f]{8})$') { throw 'Formal publish ReleaseBuildId invalid.' }
    $gateCount = 0; if (-not [int]::TryParse([string]$credential['GateCount'],[ref]$gateCount) -or $gateCount -ne $manifestRows.Count) { throw 'Formal publish GateCount invalid.' }
    $buildInputHash = Get-PadLabFileSHA256 $buildInputManifest
    if (-not $buildInputHash.Equals([string]$credential['CurrentBuildInputManifestSHA256'],[StringComparison]::OrdinalIgnoreCase)) { throw 'Build-input manifest hash mismatch.' }
    $sourceRows = @(Assert-CurrentSourceLedger $SourceRoot)
    $expectedBuildInputs = @($sourceRows | ForEach-Object { Normalize-CurrentRelative ([string]$_.RelativePath) }) + @(Get-CurrentFixedBuildInputs $SourceRoot)
    Assert-CurrentHashManifestExactSetMatchesRoot $SourceRoot $buildInputManifest $expectedBuildInputs 'release current build-input lineage' | Out-Null
    $publishManifestHash = Get-PadLabFileSHA256 $publishManifest
    if (-not $publishManifestHash.Equals([string]$credential['PublishManifestSHA256'],[StringComparison]::OrdinalIgnoreCase)) { throw 'Publish manifest hash mismatch.' }
    $controlHash = Get-CurrentControlBundleHash $SourceRoot
    if (-not $controlHash.Equals([string]$credential['ControlBundleSHA256'],[StringComparison]::OrdinalIgnoreCase)) { throw 'Release current control bundle lineage mismatch.' }
    $gateManifestHash = Get-CurrentFileHash $SourceRoot (Get-CurrentGateManifestRelative)
    if (-not $gateManifestHash.Equals([string]$credential['GateManifestSHA256'],[StringComparison]::OrdinalIgnoreCase)) { throw 'Release current Gate manifest lineage mismatch.' }
    foreach ($gate in $manifestRows) {
        $key='Gate.'+[string]$gate.GateId+'.BundleSHA256'
        $actual=Get-CurrentGateBundleHash $SourceRoot $gate
        if (-not $actual.Equals([string]$credential[$key],[StringComparison]::OrdinalIgnoreCase)) { throw "Release current Gate bundle lineage mismatch: $($gate.GateId)" }
    }
    $rows = @(Import-Csv -LiteralPath $publishManifest)
    if ($rows.Count -lt 1) { throw 'PUBLISH_SHA256.csv is empty.' }
    $expected = @{}
    foreach ($row in $rows) {
        $rel = Normalize-PadLabReleaseRelative ([string]$row.RelativePath)
        if ($expected.ContainsKey($rel)) { throw "Duplicate publish path: $rel" }
        if ([string]$row.SHA256 -notmatch '^[0-9A-Fa-f]{64}$') { throw "Invalid publish SHA256: $rel" }
        $expected[$rel] = New-PadLabByteMapRow $rel ([int64]$row.Size) ([string]$row.SHA256)
    }
    Assert-PadLabExactByteMap $PublishRoot @($expected.Values) 'formal publish' @('PUBLISH_SHA256.csv','BUILD_PASS.txt') | Out-Null
    if (-not $expected.ContainsKey('D10MotionControl.exe') -or -not $expected.ContainsKey('D10MotionService.exe') -or -not $expected.ContainsKey('PadLab.V5.Standalone.exe')) { throw 'Formal publish lacks required GUI/Service/Device Setup executable.' }
    return [pscustomobject]@{
        Credential=$credential
        PublishRows=@($expected.Values)
        ReleaseBuildId=[string]$credential['ReleaseBuildId']
        PublishManifestSHA256=$publishManifestHash
        BuildInputManifestSHA256=$buildInputHash
    }
}

function New-PadLabZipFromRoot([string]$SourceRoot,[string]$ZipPath,[string]$ZipRootName) {
    if ([string]::IsNullOrWhiteSpace($ZipRootName) -or $ZipRootName.Contains('/') -or $ZipRootName.Contains('\')) { throw 'ZIP root name invalid.' }
    $src = [IO.Path]::GetFullPath($SourceRoot).TrimEnd([char[]]@('\','/'))
    $zip = [IO.Path]::GetFullPath($ZipPath)
    if (Test-Path -LiteralPath $zip) { throw "ZIP already exists: $zip" }
    $parent = Split-Path -Parent $zip
    if (-not (Test-Path -LiteralPath $parent -PathType Container)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stream = [IO.File]::Open($zip,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    try {
        $archive = New-Object IO.Compression.ZipArchive($stream,[IO.Compression.ZipArchiveMode]::Create,$true,[Text.Encoding]::UTF8)
        try {
            foreach ($file in @(Get-ChildItem -LiteralPath $src -File -Recurse -Force | Sort-Object FullName)) {
                if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "ZIP source contains reparse-point file: $($file.FullName)" }
                $rel = $file.FullName.Substring($src.Length).TrimStart([char[]]@('\','/')).Replace('\','/')
                $entryName = $ZipRootName + '/' + (Normalize-PadLabReleaseRelative $rel)
                $entry = $archive.CreateEntry($entryName,[IO.Compression.CompressionLevel]::Optimal)
                $entryStream = $entry.Open()
                $sourceStream = [IO.File]::Open($file.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
                try { $sourceStream.CopyTo($entryStream) } finally { $sourceStream.Dispose(); $entryStream.Dispose() }
            }
        } finally { $archive.Dispose() }
        $stream.Flush($true)
    } finally { $stream.Dispose() }
    return $zip
}

function Assert-PadLabZipExact([string]$ZipPath,[string]$ZipRootName,$ExpectedRows,[string]$Label) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($row0 in @($ExpectedRows)) {
        $row=New-PadLabByteMapRow ([string]$row0.RelativePath) ([int64]$row0.Size) ([string]$row0.SHA256)
        if($expected.ContainsKey([string]$row.RelativePath)){throw "$Label duplicate expected path: $($row.RelativePath)"}
        $expected.Add([string]$row.RelativePath,$row)
    }
    $archive=[IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($ZipPath))
    try {
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $prefix=$ZipRootName+'/'
        foreach($entry in $archive.Entries){
            $name=([string]$entry.FullName).Replace('\','/')
            if($name.EndsWith('/')){continue}
            if([string]::IsNullOrWhiteSpace($name) -or $name.StartsWith('/') -or $name.Contains(':') -or $name -match '(^|/)\.\.(/|$)' -or $name -match '(^|/)\.(/|$)'){throw "$Label unsafe ZIP entry: $name"}
            if(-not $name.StartsWith($prefix,[StringComparison]::Ordinal)){throw "$Label ZIP entry outside expected root: $name"}
            $rel=Normalize-PadLabReleaseRelative $name.Substring($prefix.Length)
            if(-not $seen.Add($rel)){throw "$Label duplicate/case-colliding ZIP entry: $rel"}
            if(-not $expected.ContainsKey($rel)){throw "$Label unexpected ZIP entry: $rel"}
            $want=$expected[$rel]
            if([int64]$entry.Length -ne [int64]$want.Size){throw "$Label ZIP size mismatch: $rel"}
            $es=$entry.Open();try{$sha=[Security.Cryptography.SHA256]::Create();try{$hash=([BitConverter]::ToString($sha.ComputeHash($es))).Replace('-','')}finally{$sha.Dispose()}}finally{$es.Dispose()}
            if(-not $hash.Equals([string]$want.SHA256,[StringComparison]::OrdinalIgnoreCase)){throw "$Label ZIP hash mismatch: $rel"}
        }
        foreach($rel in $expected.Keys){if(-not $seen.Contains($rel)){throw "$Label ZIP missing expected entry: $rel"}}
        if($seen.Count -ne $expected.Count){throw "$Label ZIP entry count mismatch actual=$($seen.Count) expected=$($expected.Count)"}
    } finally { $archive.Dispose() }
    return $true
}

function Get-PadLabInnoCompilerIdentity([string]$Path) {
    $full=[IO.Path]::GetFullPath($Path)
    if(-not(Test-Path -LiteralPath $full -PathType Leaf)){throw "Inno Setup compiler missing: $full"}
    Assert-PadLabReleaseOrdinaryPathChain $full 'Inno Setup compiler'
    if(-not([IO.Path]::GetFileName($full)).Equals('ISCC.exe',[StringComparison]::OrdinalIgnoreCase)){throw 'Inno Setup compiler path must point to ISCC.exe.'}
    $item=[IO.FileInfo](Get-Item -LiteralPath $full -Force)
    # ISCC.exe PE FileVersion is not a reliable compiler-version authority (official Inno Setup 7 builds can report 0.0.0.0).
    # Inno Setup 7.1+ provides --version; 7.0 is accepted and is enforced by the installer script's Ver/EncodeVer compile-time guard.
    $fileVersion=[string]$item.VersionInfo.FileVersion
    $engineVersion=''
    $probe=Invoke-D10BoundedProcess -Executable $full -Arguments @('--version') -WorkingDirectory (Split-Path -Parent $full) -TimeoutSeconds 30 -AllowedExitCodes @(0,1,2) -Label 'Inno Setup version probe'
    if([int]$probe.ExitCode -eq 0){
        $versionMatch=[regex]::Match([string]$probe.Output,'(?<!\d)(?<Version>\d+(?:\.\d+){1,3})(?!\d)')
        $parsed=[Version]::new()
        if(-not $versionMatch.Success -or -not[Version]::TryParse($versionMatch.Groups['Version'].Value,[ref]$parsed)){throw "Inno Setup --version returned an unparseable version: $($probe.Output)"}
        if($parsed.Major -lt 7){throw "Inno Setup 7 or newer is required; actual compiler engine version=$parsed"}
        $engineVersion=$parsed.ToString()
    } else {
        $engineVersion='UNAVAILABLE_FROM_COMMAND_LINE; compile-time Ver guard is authoritative for Inno Setup 7.0 compatibility'
    }
    $sig=Get-AuthenticodeSignature -FilePath $full
    return [pscustomobject]@{
        Path=$full
        EngineVersion=$engineVersion
        FileVersion=$fileVersion
        SHA256=Get-PadLabFileSHA256 $full
        SignatureStatus=[string]$sig.Status
        SignerSubject=if($null -ne $sig.SignerCertificate){[string]$sig.SignerCertificate.Subject}else{''}
    }
}
