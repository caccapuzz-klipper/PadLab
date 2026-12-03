PadLab v0.4.2
===============

PadLab is an independent Windows control/configuration tool for EasySMX D10.

SYSTEM REQUIREMENTS
- 64-bit Windows.
- Microsoft .NET 8 Desktop Runtime x64 is required.
- ViGEmBus is required for virtual Xbox 360 controller output.
- PadLab does not silently download or install these prerequisites.

INSTALL
Run PadLab-v0.4.2-Setup.exe and install to the default Program Files location.
The installer installs PadLab only. It does not change the D10 driver mode.

FIRST DEVICE SETUP
Open PadLab, go to Settings -> Device Mode Settings, then open Device Setup.
For a device that has not been verified before:
1. Connect the wired D10 or 2.4G receiver you want to configure.
2. Start first-time setup.
3. Unplug only that target device and let the candidate list show the device disappearing.
4. Reconnect the same device and confirm the candidate returns.
5. Choose Switch to PadLab mode. Windows may request administrator permission for the driver change.
6. Device Setup verifies the live PadLab protocol before saving the device as verified.

After the first successful verification, the same device does not require the unplug/replug confirmation again.

DEVICE MODES
- PadLab mode: WinUSB / PadLab runtime path.
- Windows official mode: the normal Windows xusb22 path.
Use Settings -> Device Mode Settings for normal switching between the two modes.
If Windows requires a restart during a driver operation, reopen Device Setup after the restart; the pending operation continues without repeating the first-time unplug/replug confirmation.

UNINSTALL
Uninstall removes PadLab program files and installer-owned shortcuts only.
It does not intentionally delete PadLab settings, profiles, calibration/verified-device state, or change the D10 driver mode.
If you want a D10 back in Windows official mode, do that in Device Mode Settings before or after uninstall as appropriate.

THIRD-PARTY COMPONENTS
See THIRD_PARTY_NOTICES.txt and licenses/ in the installed directory.
PadLab does not redistribute the ViGEmBus driver installer or EasySMX firmware/updater software.

SOURCE
The corresponding source archive is PadLab-v0.4.2-Source.zip.
Project: https://github.com/Murphy605/PadLab
Issues:  https://github.com/Murphy605/PadLab/issues

PadLab is an independent community project and is not affiliated with or endorsed by EasySMX.

Copyright (C) 2026 Murphy605. Original PadLab project and original AME implementation (AI-assisted development). See COPYRIGHT.txt and LICENSE.txt; third-party rights remain unaffected. No GPLv3 Section 7 additional terms. Official releases are free; GPL-compliant commercial redistribution is permitted.
