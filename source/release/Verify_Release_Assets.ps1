# Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
# SPDX-License-Identifier: GPL-3.0-only
# See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

param(
    [Parameter(Mandatory)][string]$AssetDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$ReleaseDirectory=Split-Path -Parent $MyInvocation.MyCommand.Path
. (Join-Path $ReleaseDirectory 'Release_Package_Common.ps1')
$root=[IO.Path]::GetFullPath($AssetDirectory).TrimEnd([char[]]@('\','/'))
if(-not(Test-Path -LiteralPath $root -PathType Container)){throw "Release asset directory missing: $root"}
$setupName='PadLab-v0.4.2-Setup.exe'
$sourceName='PadLab-v0.4.2-Source.zip'
$sumName='SHA256SUMS.txt'
$expectedNames=@($setupName,$sourceName,$sumName)
$actualNames=@(Get-ChildItem -LiteralPath $root -File -Force|ForEach-Object{$_.Name}|Sort-Object)
if($actualNames.Count -ne 3 -or @($actualNames|Where-Object{$_ -notin $expectedNames}).Count -ne 0 -or @($expectedNames|Where-Object{$_ -notin $actualNames}).Count -ne 0){throw 'Public release asset set must be exactly Setup + Source + SHA256SUMS.'}
$sum=Join-Path $root $sumName
$lines=@(Get-Content -LiteralPath $sum -Encoding ASCII)
if($lines.Count -ne 2){throw 'SHA256SUMS.txt must contain exactly two public asset rows.'}
$seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($line in $lines){
    if($line -notmatch '^(?<sha>[0-9A-F]{64})  (?<name>[^\\/:]+)$'){throw "Malformed SHA256SUMS row: $line"}
    $name=[string]$Matches.name
    if($name -notin @($setupName,$sourceName)){throw "SHA256SUMS contains an unexpected public asset name: $name"}
    if(-not $seen.Add($name)){throw "SHA256SUMS contains a duplicate public asset row: $name"}
    $path=Join-Path $root $name
    if(-not(Get-PadLabFileSHA256 $path).Equals($Matches.sha,[StringComparison]::OrdinalIgnoreCase)){throw "Public asset SHA256 mismatch: $name"}
}
if(-not $seen.Contains($setupName) -or -not $seen.Contains($sourceName)){throw 'SHA256SUMS must contain exactly one Setup row and exactly one Source row.'}
Write-Host 'PADLAB_RELEASE_ASSETS=PASSED; exact asset set; Setup+Source SHA256 exact' -ForegroundColor Green
