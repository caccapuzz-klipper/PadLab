PadLab v0.4.2 — Release Engineering
===================================

RELEASE TARGET: 0.4.2 is the planned public release after acceptance. Keep existing 0.1.0, 0.2.5 and 0.4.0 public assets unchanged.

CURRENT PRODUCT AUTHORITY
The release pipeline consumes only the exact formal publish produced by Build_Current.ps1 from the accepted current product tree.
It verifies BUILD_PASS.txt, PUBLISH_SHA256.csv, current build-input lineage, control lineage, and Gate lineage before copying runtime bytes.
The release pipeline does not rebuild the product.

CURRENT RUNTIME
The formal publish and public runtime must contain all three current executables:
- D10MotionControl.exe
- D10MotionService.exe
- PadLab.V5.Standalone.exe

PUBLIC ASSETS
A successful official release run promotes exactly:
- PadLab-v0.4.2-Setup.exe
- PadLab-v0.4.2-Source.zip
- SHA256SUMS.txt

INSTALLER POLICY
- Installs PadLab under Program Files\PadLab.
- Requires Microsoft .NET 8 Desktop Runtime x64 to already be installed.
- Does not install/download .NET, ViGEmBus, or EasySMX software/firmware.
- Does not switch D10 drivers during install.
- Does not restore D10 drivers during uninstall.
- Does not intentionally delete PadLab user/device state.
- Installer AppMutex covers the current GUI, Service, Device Setup, and elevated Device Setup mutation owners that can conflict with replacing installed files.

PRESERVED STATE
Install/uninstall verification snapshots only current/legacy PadLab application state roots:
- %LocalAppData%\PadLab
- %LocalAppData%\D10MotionControl
- %AppData%\D10MotionControl

PUBLIC PAYLOAD
Runtime files come from the exact PUBLISH_SHA256.csv set, excluding PDBs and CURRENT_BUILD_INPUT_SHA256.csv.
The formal publish includes LICENSE.txt, COPYRIGHT.txt, THIRD_PARTY_NOTICES.txt and licenses/. The release adds the public README, release identity and payload manifest.
Retired FirstWin/Zadig/manual DriverTransition helpers are not reintroduced.
No src/tests/Gate/evidence/internal build material is installed.

SOURCE RELEASE
PadLab-v0.4.2-Source.zip is the corresponding source snapshot for the same ReleaseBuildId/publish identity.
It contains product source/configuration, the exact local Nefarius build input, the bounded-process helper required by source rebuild, and release source/material.
It is intentionally smaller than the internal engineering/disaster-recovery package.

SOURCE-SIDE SETUP REBUILD
The Source.zip includes release\Build_Setup_From_Source.ps1. It restores once, publishes Service + GUI + Device Setup to a common runtime payload, writes a payload manifest, and compiles the included Inno Setup source.
A source-rebuilt Setup is not required to be byte-identical to the official Setup asset.

THIRD-PARTY / PUBLICATION SIGNOFF
Nefarius.ViGEm.Client and Microsoft Fluent System Icons notices/licenses are included.
The three included controller PNGs belong to the original six-image set confirmed by the author as based on self-taken photos, AI-assisted line artwork with vendor logos removed; see THIRD_PARTY_SOURCE_PROVENANCE.txt.

CODE SIGNING
The current PadLab 0.4.2 release pipeline does not add a PadLab Authenticode signature. Do not fabricate signing infrastructure or credentials.

SPECIALIZED ACCEPTANCE
After the normal product chain passes, run the official Release pipeline, verify the exact three public assets, install/uninstall payload/state behavior, and rebuild Setup from a fresh Source.zip extraction.
This is release acceptance, not a new product Gate.

Copyright (C) 2026 Murphy605. Original PadLab project and original AME implementation (AI-assisted development). See COPYRIGHT.txt and LICENSE.txt; third-party rights remain unaffected. No GPLv3 Section 7 additional terms. Official releases are free; GPL-compliant commercial redistribution is permitted.
