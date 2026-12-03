# PadLab — fork: EasySMX D10 11C0:5506, 2.4 GHz receivers, Switch mode (gyroscope), multi-controller

Unofficial fork of [Murphy605/PadLab](https://github.com/Murphy605/PadLab) v0.4.2.
It fixes problems with recent EasySMX D10 units and adds multi-controller support.
Everything else is unchanged from upstream.

🇮🇹 [Italiano](#italiano) · 🇬🇧 [English](#english)

---

<a name="italiano"></a>

## Italiano

### Cosa è stato fixato

**1. D10 con ID USB `11C0:5506` non rilevato**

Alcune unità D10 recenti non si presentano più come `045E:028E` (Xbox 360). Si
presentano invece come `11C0:5506`, un dispositivo USB composito gestito da
`usbccgp`. PadLab 0.4.2 aveva l'ID `045E:028E` scritto fisso nel codice, quindi
mostrava "No physical D10 detected".

- `11C0:5506` è aggiunto in rilevamento, Device Setup (passaggio a WinUSB e
  ripristino) e runtime.
- Il ripristino del driver usa `usb.inf` (composito) invece di `xusb22.inf`.
- I report EP83 di questa revisione (intestazione `04 11`) vengono accettati.
- **Limite:** in modalità USB/Xbox questa revisione **non invia il giroscopio**,
  perché EP83 non contiene dati IMU. Per il giroscopio usa la modalità Switch
  (punto 2).

**2. Giroscopio tramite modalità Switch (Pro Controller)**

Con il D10 in modalità Switch (si presenta come Nintendo Switch Pro Controller,
`057E:2009`), il controller invia giroscopio e accelerometro con il protocollo
standard del Pro Controller.

È stato aggiunto un nuovo backend HID:

- Legge pulsanti, stick (con la calibrazione di fabbrica) e IMU a circa 125 Hz.
- Funziona via USB e via Bluetooth.
- **Non serve cambiare driver né usare Device Setup.**
- I dati sono convertiti negli assi e nelle unità del D10. Calibrazione, sterzo,
  gyro→mouse e gyro→stick di PadLab funzionano senza modifiche.
- La vibrazione dei giochi passa all'HD rumble del controller.
- La finestra di PadLab ora riconosce il D10 in modalità Switch e avvia il
  servizio.

**3. Dongle 2.4 GHz `2345:E062` (senza giroscopio)**

Il dongle wireless di questa revisione è un dispositivo USB composito. La sua
interfaccia 0 (`MI_00`) è un controller Xbox 360. PadLab non lo conosceva.

- Device Setup ora riconosce il dongle e passa a WinUSB **solo l'interfaccia
  `MI_00`**. Il ripristino rimette `xusb22.inf`.
- PadLab legge pulsanti, stick e grilletti (EP81) e invia la vibrazione (EP02).
  Remapping, macro, profili e vibrazione funzionano.
- **Limite:** il dongle **non invia il giroscopio**. I comandi `C0/5A` e `C0/5C`
  del dongle originale vengono rifiutati, e EP81 contiene solo il report Xbox
  standard. Per il giroscopio usa la modalità Switch (punto 2).
- Dopo Device Setup **chiudi la finestra di setup** prima di aprire PadLab.
  Finché è aperta, PadLab non parte.

**4. Più controller insieme (multi-controller)**

PadLab ora gestisce più controller contemporaneamente, ognuno con il suo
controller Xbox virtuale, profilo, calibrazione e giroscopio.

- All'avvio si apre la schermata **Dispositivi**: una card per ogni controller
  collegato, con stato (Pronto / Serve Device Setup / Aperto), tipo di
  connessione e giroscopio sì/no.
- Clic su una card: si apre la finestra di quel controller. "← All devices"
  torna alla lista nello stesso punto, e la finestra del controller va nella
  tray senza fermarsi. Le due viste si scambiano come schede.
- Ogni controller ha il suo servizio in background e la sua cartella dati
  (`%LOCALAPPDATA%\PadLab\devices\<id>`). Al primo avvio parte da una copia
  delle impostazioni che avevi già.
- Device Setup lavora solo sul controller della card cliccata, senza toccare gli
  altri.
- I controller virtuali creati da PadLab (ViGEm) non vengono più scambiati per
  controller veri.
- I ricevitori 2.4 GHz che si presentano come `045E:028E` ma non hanno il
  giroscopio funzionano in modalità solo input, come il dongle `2345:E062`.
- Ogni icona nella tray porta il nome del suo controller.

**5. Batteria in modalità Switch**

In modalità Switch (USB o Bluetooth) il livello della batteria compare sulla card
e nella finestra del controller: 5 livelli mostrati come 5/25/50/75/100%, più
l'indicazione di ricarica. I ricevitori 2.4 GHz non comunicano la batteria.

Mappatura in modalità Switch:

- I pulsanti seguono la posizione (quello in basso = A Xbox).
- Capture = **M**, per le scorciatoie M + croce.
- Home = Guide.
- I grilletti sono digitali (0/255): è un limite del protocollo.

### Installazione

1. Installa prima **PadLab 0.4.2 ufficiale** dalla
   [release upstream](https://github.com/Murphy605/PadLab/releases/tag/v0.4.2).
2. Scarica lo zip `PadLab-0.4.2-d10fix.N.zip` più recente dalle
   [release di questo fork](../../releases) ed estrailo.
3. Tasto destro su `install-fork.ps1` → *Esegui con PowerShell*. Si apre la
   richiesta di amministratore, poi lo script copia i file in
   `C:\Program Files\PadLab`.
4. Collega il D10 in modalità Switch e apri PadLab. Nella sezione movimento fai
   prima la calibrazione hardware, poi quella statica, poi attiva il movimento.

Note:

- Chiudi **Steam**, oppure disattiva il supporto ai controller Switch, altrimenti
  i giochi ricevono ogni input due volte.
- Alcuni giochi vedono sia il Pro Controller fisico sia il controller Xbox
  virtuale di PadLab. Per nascondere quello fisico puoi usare
  [HidHide](https://github.com/nefarius/HidHide).

### Stato dei test

Provato su un D10 con ID `11C0:5506`, collegato via USB in modalità Switch:

- Handshake, IMU, report completi e vibrazione accettati dal controller.
- 125 report al secondo, nessuno invalido.
- Gravità letta sull'asse giusto.
- Direzione del giroscopio verificata con movimento reale su entrambi gli assi.
- PadLab riconosce il controller e avvia il servizio.

Dongle 2.4 GHz `2345:E062`: Device Setup completato, PadLab collegato e input EP81 attivo, controller Xbox virtuale visibile ai giochi.

Multi-controller: provato con due ricevitori 2.4 GHz collegati insieme. Due
servizi separati, due controller Xbox virtuali, schermata Dispositivi e
cambio scheda funzionanti.

Non ancora provato: Bluetooth, batteria (serve un controller in modalità Switch)
e uso prolungato nei giochi.

---

<a name="english"></a>

## English

### What was fixed

**1. D10 with USB ID `11C0:5506` not detected**

Some recent D10 units no longer enumerate as `045E:028E` (Xbox 360). They show up
as `11C0:5506` instead, a USB composite device handled by `usbccgp`. PadLab 0.4.2
hard-coded the `045E:028E` ID, so it reported "No physical D10 detected".

- `11C0:5506` is added to detection, Device Setup (switch to WinUSB and restore)
  and the runtime.
- Driver restore uses `usb.inf` (composite) instead of `xusb22.inf`.
- This revision's EP83 reports (header `04 11`) are accepted.
- **Limitation:** in USB/Xbox mode this revision **does not send gyroscope
  data**, because EP83 carries no IMU data. Use Switch mode (item 2) for the
  gyroscope.

**2. Gyroscope through Switch mode (Pro Controller)**

With the D10 in Switch mode (it enumerates as a Nintendo Switch Pro Controller,
`057E:2009`), the controller sends gyroscope and accelerometer data over the
standard Pro Controller protocol.

A new HID backend was added:

- It reads buttons, sticks (with the factory calibration) and the IMU at about
  125 Hz.
- It works over USB and over Bluetooth.
- **No driver change and no Device Setup are needed.**
- Samples are converted to the D10 axis frame and units, so PadLab's
  calibration, steering, gyro→mouse and gyro→stick work unchanged.
- Game rumble is forwarded to the controller's HD rumble.
- The PadLab window now detects a D10 in Switch mode and starts the service.

**3. 2.4 GHz receiver `2345:E062` (no gyroscope)**

This revision's wireless receiver is a USB composite device. Its interface 0
(`MI_00`) is an Xbox 360 controller. PadLab did not know it.

- Device Setup now detects the receiver and switches **only the `MI_00`
  interface** to WinUSB. Restore puts `xusb22.inf` back.
- PadLab reads buttons, sticks and triggers (EP81) and sends rumble (EP02).
  Remapping, macros, profiles and rumble work.
- **Limitation:** the receiver **sends no gyroscope data**. The original
  receiver's `C0/5A` and `C0/5C` requests are rejected, and EP81 carries only the
  standard Xbox report. Use Switch mode (item 2) for the gyroscope.
- After Device Setup, **close the setup window** before opening PadLab. While it
  is open, PadLab does not start.

**4. Several controllers at once (multi-controller)**

PadLab now handles several controllers at the same time, each with its own
virtual Xbox controller, profile, calibration and gyroscope.

- At startup the **Devices** screen opens: one card per connected controller,
  with its state (Ready / Needs Device Setup / Open), connection type and gyro
  yes/no.
- Clicking a card opens that controller's window. "← All devices" brings the
  list back in the same place, and the controller window goes to the tray
  without stopping. The two views swap like tabs.
- Each controller has its own background service and data folder
  (`%LOCALAPPDATA%\PadLab\devices\<id>`). On first start it begins from a copy
  of the settings you already had.
- Device Setup works only on the clicked controller and leaves the others
  alone.
- PadLab's own virtual controllers (ViGEm) are no longer mistaken for real
  ones.
- 2.4 GHz receivers that enumerate as `045E:028E` but have no gyroscope run
  input-only, like the `2345:E062` receiver.
- Each tray icon is named after its controller.

**5. Battery in Switch mode**

In Switch mode (USB or Bluetooth) the battery level shows on the card and in the
controller window: 5 steps shown as 5/25/50/75/100%, plus a charging flag. The
2.4 GHz receivers do not report the battery.

Mapping in Switch mode:

- Buttons follow position (bottom button = Xbox A).
- Capture = **M**, for the M + D-pad shortcuts.
- Home = Guide.
- Triggers are digital (0/255): this is a protocol limitation.

### Install

1. Install the **official PadLab 0.4.2** first, from the
   [upstream release](https://github.com/Murphy605/PadLab/releases/tag/v0.4.2).
2. Download the latest `PadLab-0.4.2-d10fix.N.zip` from
   [this fork's releases](../../releases) and extract it.
3. Right-click `install-fork.ps1` → *Run with PowerShell*. An administrator
   prompt appears, then the script copies the files into
   `C:\Program Files\PadLab`.
4. Connect the D10 in Switch mode and open PadLab. In the motion section, run
   the hardware calibration first, then the static one, then enable motion.

Notes:

- Close **Steam**, or disable its Switch controller support, otherwise games
  receive every input twice.
- Some games see both the physical Pro Controller and PadLab's virtual Xbox
  controller. You can hide the physical one with
  [HidHide](https://github.com/nefarius/HidHide).

### Test status

Tested on a D10 with ID `11C0:5506`, connected over USB in Switch mode:

- The controller accepts the handshake, IMU, full reports and rumble.
- 125 reports per second, none invalid.
- Gravity reads on the correct axis.
- Gyroscope direction confirmed with real movement on both axes.
- PadLab detects the controller and starts the service.

2.4 GHz receiver `2345:E062`: Device Setup completed, PadLab connected with EP81 input active, virtual Xbox controller visible to games.

Multi-controller: tested with two 2.4 GHz receivers connected together. Two
separate services, two virtual Xbox controllers, the Devices screen and tab
switching all work.

Not yet tested: Bluetooth, battery (needs a controller in Switch mode) and
extended in-game use.

---

## Source

- [`source/`](source/): full modified PadLab 0.4.2 source.
- [`patches/d10-11c0-and-switch-pro.patch`](patches/d10-11c0-and-switch-pro.patch):
  diff against the upstream 0.4.2 source.

Main new files:

- `source/src/D10Motion.Core/P0U/SwitchProHidTransport.cs`: HID connection,
  handshake and rumble.
- `source/src/D10Motion.Core/P0U/SwitchProReportParser.cs`: report parsing and
  axis/unit conversion.
- `source/src/D10Motion.Control/DevicePickerWindow.xaml(.cs)`: Devices screen.
- `source/src/D10Motion.Protocol/Ipc/D10DeviceScope.cs`: per-controller pipe,
  mutexes and data folder (`--device <InstanceId>`).
- `source/src/D10Motion.Protocol/Ipc/BatteryStatusStore.cs`: battery level
  shared between service and GUI.
- `source/src/PadLab.V5.Core/SwitchProPresence.cs`: Switch-mode detection for the
  GUI.

## License

GPL-3.0-only, the same as upstream (see [LICENSE](LICENSE) and
[COPYRIGHT.txt](COPYRIGHT.txt)). This is a modified version of PadLab. It is not
official EasySMX software and is not affiliated with the original author.
