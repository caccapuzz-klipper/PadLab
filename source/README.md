# PadLab v0.4.2 — Source Release

This archive is the PadLab v0.4.2 source-release snapshot corresponding to the same release identity as the Windows Setup.
It uses the public source archive format, not the internal engineering/disaster-recovery archive. This archive corresponds to the 0.4.2 release identity.

## Included

- `src/` current product source;
- solution and global build configuration;
- `CURRENT_PRODUCT_SOURCE_SHA256.csv`;
- exact local `lib/Nefarius.ViGEm.Client.dll` build input;
- `tools/D10_Bounded_Process_Common.ps1`, required by the source-side bounded build helper;
- `release/` installer/release source and legal material;
- GPL-3.0-only license, COPYRIGHT.txt and third-party notices/licenses;
- generated source identity and SHA-256 manifest.

Retired FirstWin/Zadig/manual DriverTransition runtime helpers are not part of the current product and are not recreated in this source release.

## Build prerequisites

- 64-bit Windows environment;
- .NET 8 SDK compatible with `global.json`;
- Microsoft .NET 8 Desktop Runtime x64 to run the framework-dependent result;
- Inno Setup 7 x64 to rebuild the Windows Setup.

## Build the product from source

Use the `ReleaseBuildId` from `SOURCE_RELEASE_IDENTITY.txt`. The following matches the release source-rebuild model and publishes all three current runtime owners into one output directory:

```powershell
$BuildId = '<ReleaseBuildId from SOURCE_RELEASE_IDENTITY.txt>'
$Props = (Resolve-Path .\Directory.Build.props).Path
$BuildIsolation = @(
  '/p:ImportDirectoryBuildTargets=false',
  "/p:DirectoryBuildPropsPath=$Props",
  "-p:ReleaseBuildId=$BuildId"
)

New-Item -ItemType Directory -Force .\publish | Out-Null

dotnet restore .\D10MotionControl.sln -r win-x64 --nologo @BuildIsolation

dotnet publish .\src\D10Motion.Service\D10Motion.Service.csproj `
  -c Release -r win-x64 --self-contained false --no-restore `
  -o .\publish --nologo @BuildIsolation

dotnet publish .\src\D10Motion.Control\D10Motion.Control.csproj `
  -c Release -r win-x64 --self-contained false --no-restore `
  -o .\publish --nologo @BuildIsolation

dotnet publish .\src\PadLab.V5.Standalone\PadLab.V5.Standalone.csproj `
  -c Release -r win-x64 --self-contained false --no-restore `
  -o .\publish --nologo @BuildIsolation
```

## Rebuild Windows Setup

The public source archive does not contain PadLab's internal Gate/control/build qualification credentials. Those credentials are not needed to build or modify the product.
Use the standalone source rebuild entry:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force
.\release\Build_Setup_From_Source.ps1 `
  -InnoCompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe' `
  -OutputDirectory '.\rebuilt-setup'
```

Relative `-OutputDirectory` values resolve against this extracted source root.
The script performs one restore, publishes Service + GUI + Device Setup, stages public runtime/legal material, writes `RELEASE_PAYLOAD_SHA256.csv`, and invokes `release\installer\PadLab.iss`.
A source-rebuilt Setup is not expected to be byte-identical to the official Setup because build/installer metadata and timestamps may differ.

The internal official `Invoke_Release_Pipeline.ps1` is intentionally stricter: it consumes only an exact tested formal publish and verifies internal build/Gate/control lineage before generating official public assets. Do not recreate those internal qualification authorities in order to build from source.

## Third-party material

PadLab original material that PadLab has the right to license is GPL-3.0-only. Third-party components/assets retain their own licenses.
See `LICENSE.txt`, `THIRD_PARTY_NOTICES.txt`, `release/THIRD_PARTY_SOURCE_PROVENANCE.txt`, and `licenses/`.

The three included controller PNGs are part of the original six-image set and are based on author-taken photographs, redrawn as AI-assisted line artwork with manufacturer logos removed (author confirmation, 2026-11-30). See the detailed provenance record; no claim is made to the controller industrial design.

Copyright (C) 2026 Murphy605. Original PadLab project and original AME implementation (AI-assisted development). See COPYRIGHT.txt and LICENSE.txt; third-party rights remain unaffected. No GPLv3 Section 7 additional terms. Official releases are free; GPL-compliant commercial redistribution is permitted.
