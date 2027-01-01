# Changelog

Every notable change to NitroLite is recorded here, newest first. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

`.github/workflows/release.yml` reads the section for the tag it is publishing and uses it as the body of the
GitHub release, so this file *is* the release notes. A tag with no section here falls back to the commit log.
Releases before 1.2.6 are described on the [Releases](https://github.com/canerztk8/NitroLite/releases) page.

## [Unreleased]

## [1.4.26] - 2027-01-01

### Added

- Diagnostics for hardware changes that do not take (issue #31). When the Windows power mode does not change, the log now
  records what Windows itself reports, and reads it again after 1 and 5 seconds. Refused WMI commands are logged with the
  firmware's answer and counted, crashes are written to the log, and the hardware report has "Windows power mode" and
  "Worker refusals" sections. Nothing about how settings are written has changed.
- A fault nobody expected can be followed from the log and the report: exceptions that were caught and ignored, every
  hardware write with the answer it got and what was read back, which controls were offered or hidden and why, and the
  tabs, commands and settings used (names and numbers, no typed text or paths). Warnings and errors are also kept in
  their own file, so routine lines cannot rotate them away.
- A warning when NitroLite runs from a folder it is not installed in, such as the Desktop or Downloads, with an offer to
  install it into Program Files. From a folder other accounts can change (for example `D:\NitroLite`, issue #31) no
  install is offered; the warning says to copy the folder to the Desktop, exit NitroLite and open the copy. Scoop and WinGet installs are left alone.

### Fixed

- The GPU (MUX) switch had its two modes the wrong way round: choosing "discrete graphics" switched the laptop to hybrid
  and the other way about, and the current mode was shown reversed (issue #3). If you picked a GPU mode before this
  update, pick it again. A restart is still needed after a change.
- On laptops whose firmware has no Acer performance modes, such as the Nitro 5 AN515-56, the mode cards showed Acer
  modes that always failed (issue #31). They now change the Windows power mode and say so. The Nitro 5 AN515-45,
  AN515-53 (issue #24), AN515-55 and AN515-56 always use the Windows power mode, also while an Acer service is running.
  Acer laptops without Acer's gaming interface use it too once direct control is running; their mode cards used to stay
  disabled. Not yet confirmed on that hardware.
- The keyboard backlight could not be read on firmware whose backlight query takes no parameter (issue #31). A refused
  keyboard lighting change is now written to the log with its reason.
- The Update button in the window header now shows the download progress and says if the update failed (issue #3).
- The question about installing into Program Files had the buttons "Delete" and "Cancel".
- When no Acer service answers and direct WMI is switched off, the fan card now says which setting to turn on (issue
  #31).

## [1.4.25] - 2026-12-30

### Fixed

- On the Nitro V 16 ANV16-I31, when the Acer service did not answer, the main page had no button to start the elevated
  helper, so fan control, fan speed and the MUX switch stayed unavailable (issue #30). The fan card now offers it. Not
  yet confirmed on that hardware.
- The MUX row no longer says the machine has no MUX switch when its state could not be read.

## [1.4.24] - 2026-12-29

### Added

- The log's fault records now say how busy the processor and graphics card were, and when a lost reading returns, which
  commands went out just before it (#3).
- When NitroLite runs from a folder your account can change and you turn on automatic start without a UAC prompt, it
  offers to install itself into Program Files: one administrator approval copies it there, registers the sign-in task for
  that copy and adds a desktop shortcut, then NitroLite reopens from there. Settings are kept and the old folder is not
  deleted.

### Fixed

- Operating modes on the Nitro V 16 ANV16-I31 (BIOS 1.05), whose firmware refuses the WMI mode command, are now written
  to the embedded controller (issue #29). NitroLite asks the controller which modes it has, offers only those, and
  counts a change only when the controller reports the new mode back. Not yet confirmed on that hardware. The hardware
  report shows the controller's protocol version, mode capability and reported mode.
- After an in-app update NitroLite reopens by itself, and keeps administrator rights when it was running with them.
- Turning on automatic start without a UAC prompt while NitroLite runs as administrator no longer closes the app. The
  released package crashed while it registered the sign-in task.
- The settings page now says when "Start in the tray at Windows startup" is on but no automatic start option is: that
  switch alone never started NitroLite.
- Opening a page for the first time no longer freezes the window. The pages are prepared in the background once the
  window is up and nobody is using it, so the first visit is as quick as the later ones.
- Opening the lighting page no longer writes the settings file when nothing changed.
- A fan the hardware reads as stopped is shown as `0 RPM`. `-- RPM` now means only that nothing read the fan, and a
  speed worked out from a fan percentage is no longer shown as a reading (#3).

### Changed

- The on-screen display shows the GPU fan speed next to the CPU fan speed. Thanks to @vanes430 for the suggestion (#28).

### Documentation

- The fan fix of 1.4.23 is recorded as tried on a real AN515-58 (BIOS 2.21) by the reporter (#28).

## [1.4.23] - 2026-12-25

### Fixed

- On the AN16-61, 1.4.21 and 1.4.22 sent the wrong mode numbers to the laptop's embedded controller: Default switched it
  to Turbo (115 W GPU limit) and Turbo to Eco. Every mode now sends the number Acer's own service uses. The numbers
  match what a real AN16-61 reported; the corrected version has not yet been tried on one (#3).
- A custom fan speed and the fan curve now drive the fans on boards where the speed command alone leaves them in Auto
  or Max (AN515-58): both fans are put on manual control first, and a write is only reported as applied when the
  firmware also reports them there. If the speed is then refused, the fans are handed back to Auto (#28).
- The fan setting (a fixed speed, the curve or Max) is written again after the operating mode changes in the app, over
  MCP, or outside NitroLite when no game profile is active, because the change can put the fans back on Auto (#28).
- Choosing the Curve applies it at once, the sliders and the curve editor are no longer shown together, and after the
  fans are handed back the Curve can be picked again (#28).
- The fan bars are scaled to the model's own top speed. The AN515-58 has its own model record with the measured
  7700 / 8000 RPM (#28).

Thanks to @vanes430 for the measurements. The reporter measured the firmware behaviour on an AN515-58 by calling WMI
directly; this version of NitroLite has not yet been tried on a real AN515-58.

## [1.4.22] - 2026-12-24

### Added

- The log now records the moment something goes wrong, so one system report is enough to look into it. When a temperature,
  fan or telemetry reading that worked is lost, or a command is refused or reads back as something else, a "Fault record"
  holds the values before and after, the commands of the last minute, the firmware's raw answers, and the same answers 5, 30
  and 120 seconds later. It only reads, and the number of records per session is limited.
- On laptops whose mode goes through the keyboard controller (AN16-61), the log also shows the raw fan and temperature
  answers after each step of a mode change. Why both fans read 0 there after a switch to Turbo is still open; this is
  meant to help find it (#3).

### Fixed

- A fan speed of 0 is shown as `-- RPM` again. 1.4.21 showed `0 RPM`, which claims the fan has stopped; on the AN16-61 the
  firmware answers 0 for both fans after a switch to Turbo, and that is not proof of a stopped fan (#3).

## [1.4.21] - 2026-12-24

### Fixed

- **Windows, Nitro 16 AN16-61 (BIOS 1.53): the operating mode is now also written to the laptop's embedded controller**, the
  way NitroSense's own service does it. NitroLite changed the keyboard colour and told the Acer service, but the graphics
  power limit stayed at 85 W until the mode key was pressed. NitroLite reads the mode back afterwards, and the log and the
  system report say what the controller answered. Turbo and Performance are not written this way on battery. Not yet
  confirmed on a real AN16-61. Thanks to @di0x78-bit for the measurements (#3).
- A fan that was turning and then stops shows `0 RPM` instead of `-- RPM`. The dash is kept for a fan that nothing measured
  (#3).

## [1.4.20] - 2026-12-22

### Added

- **Portuguese now comes in two versions: Português (Brasil) and Português (Portugal).** The single Portuguese translation
  mixed both. 205 texts of the Brazilian version are corrected, and the European version is new. If you already use
  Portuguese, NitroLite picks the version that matches your Windows display language; you can change it in
  **Settings → Language**. The European text was drafted with AI help and has not been reviewed by someone from Portugal
  yet, so corrections are welcome. After going back to 1.4.19 or older, choose the language again, because those versions
  do not know the two new ones and open in Turkish. Thanks to @pmarcus93 for the report and the translations (#27).

### Fixed

- **Windows: the keyboard backlight timeout is recognised on laptops that report the brightness together with it**, such as
  the Nitro AN515-58. It was shown as unknown (`?`). The brightness is written back unchanged when the timeout is switched.
  Not yet confirmed on a real AN515-58. Thanks to @vanes430 for the report and the reference fix (#26).
- The charge limit in the charging light label is written the right way round (`80%`, not `%80`) in English, Spanish,
  Portuguese, Hindi and Indonesian, and no longer carries two percent signs in Russian.

## [1.4.19] - 2026-12-22

### Fixed

- **The window no longer freezes while a slow driver, WMI service or keyboard controller is answering.** Hardware commands
  started on the window's own thread, so a slow answer stopped the window from drawing; the next click then turned it white
  and Windows offered to close it. They now start in the background, in the same order. The hardware names on the
  Monitoring page and the automatic rescan after start-up no longer make the window wait either.
- When the window does stop answering for several seconds, the log now says so while it is happening and names the hardware
  commands that had not finished.
- **Windows: a mode changed outside NitroLite shows up in the window again.** With direct control allowed in Settings but
  not running, because the Acer service answers, the window never read the mode back. After the mode key or NitroSense
  changed it, the old mode card stayed marked as active.
- The heading of the temperature-reactive lighting card is now translated in the Turkish interface.

## [1.4.18] - 2026-12-22

### Fixed

- **Windows: temperatures and fan speeds no longer freeze for 2 to 4 seconds about every 30 seconds** on laptops where
  the Acer service is missing or, from Acer Agent 1.2.111 on, no longer answers other programs. NitroLite kept waiting
  for the service before it read the sensors another way. Once the service has said no, it is now asked again in the
  background, and fan, mode and battery changes made through direct control no longer wait for it either.
- **Windows: the 80% charge limit works again while the Acer service is running.** Since 1.2.9 the switch wrote nothing on
  a laptop with NitroSense's service installed and moved back to its old position. It now writes through Acer Care Center
  and checks the result; when Care Center does not answer, a direct control that is already running is used instead.
  The switch is also there, without an administrator prompt, when only the Acer service is silent and Care Center works.
- **Windows: the `BatteryControl` charge limit added in 1.4.17 is checked more strictly.** A firmware that says it has no
  health mode is no longer offered the switch, a write the firmware reports as refused is judged by what it reads back,
  a write that cannot be read back is shown as unverified instead of failed, and the raw answer is logged when it cannot
  be used.
- **Windows: Settings no longer waits for the serial number.** It was read on the window's own thread, so a hanging WMI
  service could freeze the window. An SNID label is now also removed from hardware snapshots.
- A click on a Windows mode card that is dropped because the Acer service has just come back now says so.
- Picking a Windows mode while the Acer service is silent no longer cancels the Acer mode that an interrupted game session
  still has to restore. The wait is logged once instead of every 30 seconds.
- **The in-game overlay comes back after something else closed it.** NitroLite kept the closed window and wrote an error
  to the log on every update until the overlay was switched off and on again (seen in the report of issue #25).
- **The signature link in the header opens the project page.** It pointed to a GitHub account that does not exist.
- The wiki said NitroLite sends nothing at all. The wiki and the README now say the same: no usage tracking, and a small
  report (which also carries the time) when the firmware ignores a write while the update check is on.

## [1.4.17] - 2026-12-21

### Fixed

- **Windows: 80% battery charge limit on Acer laptops that expose `BatteryControl`.** Newer Acer firmware registers
  the `WMID_GUID5` charge-limit interface under the `BatteryControl` WMI class (`GetBatteryHealthControlStatus` /
  `SetBatteryHealthControl`) rather than an `Acer*` class name. NitroLite now detects `BatteryControl` during hardware
  probing, reads and writes the 80% health limit through its named parameters with real read-back verification, and
  refreshes older cached capability probes automatically. (Thanks to @vanes430 for the `BatteryControl` WMI work.)

### Added

- **Windows: device Serial Number and Acer SNID in Settings.** The Device card now displays the BIOS serial number
  and the derived Acer SNID with one-click copy buttons, translated across all nine languages. Both values stay local
  to the window and are never written to logs or exported compatibility reports. (Thanks to @vanes430.)

## [1.4.16] - 2026-12-19

### Fixed

- **Windows: real Acer modes when the Acer service stops answering** ([#3](https://github.com/canerztk8/NitroLite/issues/3)).
  Newer Acer service versions (Agent 1.2.111 and later) no longer answer other programs. On every supported model,
  NitroLite now switches the Acer modes through direct control. This uses the same firmware command NitroSense's own
  service sends and needs administrator permission once. Without it, the three Windows power modes are offered,
  next to a button that starts direct control. The mode cards are no longer locked.
- **Nitro V 15 ANV15-52:** direct control can switch modes again. An earlier, untested model rule refused it.
- When the Acer service starts after NitroLite (for example at sign-in), NitroLite notices within about 15 seconds and
  returns to the service. Game profiles, school mode and crash recovery never write an Acer mode to the Windows
  slider.
- The fan curve could put a fixed speed back right after the fans were handed back to the firmware, when a curve or
  slider edit was waiting for the same write. The hand-back now closes that gap before it lets the next write in.

## [1.4.15] - 2026-12-19

### Fixed

- **Windows, Nitro V 15 ANV15-52** ([#3](https://github.com/canerztk8/NitroLite/issues/3#issuecomment-7871713944)). When the Acer service cannot switch modes, NitroLite now offers the three Windows power modes without an administrator prompt. The page labels them as Windows settings. They do not change Acer fan profiles or GPU power limits directly. If the service can control modes again, a hardware rescan or restart restores the Acer controls.
- The tray menu now disables mode changes when the mode cards are locked. A stale menu click no longer changes the selection or attempts a write.

## [1.4.14] - 2026-12-19

### Fixed

- Windows: when the Acer service stops answering, the "Mode switching is disabled" message on the Modes page now has
  a button that starts direct control (it asks for administrator permission once). Newer Acer service versions
  (Acer Agent 1.2.111 and later, installed with NitroSense 5.2.84) no longer answer other programs, so on an updated
  Acer stack this is how mode switching is turned back on. The same start button is still in Settings → Direct WMI.

## [1.4.13] - 2026-12-19

### Fixed

- Linux: `--fan max` and `--fan custom` work again through the root helper. The fan speed now stays as set after
  the command exits, as it does on Windows. If an older helper is still running, the command still refuses the
  setting and asks you to update NitroLite. The app window and an AI-assistant (MCP) session still hand the fans
  back to automatic when they close or crash.

## [1.4.12] - 2026-12-19

### Fixed

- Starting NitroLite without administrator rights on a laptop that has no Acer service no longer shows an
  administrator prompt by itself at startup, which could leave the desktop dimmed and the app frozen. The prompt
  now appears only when you change a hardware setting or press Start control (issue #24).
- Linux: the Nitro key works again. Its listener no longer waits forever on start-up, so pressing the key switches
  the operating mode as intended.
- Linux: `--fan max` and `--fan custom` now say they were not applied when the fans can only be written through the
  root helper (which would return them to automatic as soon as the command exits), instead of reporting success and
  silently undoing the change. Use the app window or the fan curve for a fixed speed.
- Linux: rescanning the hardware no longer risks handing a manual or full-speed fan back to automatic when the root
  helper is slow to answer.
- The battery wear history is no longer overwritten with a single reading when the file is briefly locked (for
  example by a backup or antivirus scan) the first time it is read.
- The MCP server: a message that repeats a key (such as two `id` fields) is now answered with an error instead of
  ending the agent's session, and the local listener no longer stops accepting connections after one.
- The MCP `status` result no longer offers a fan setting that `restore` would refuse when the fans are on a fixed
  speed set by NitroLite's window; restore now puts the mode back and leaves those fans alone.
- The MCP fan curve now still hands the fans back to automatic when it is turned off or the session ends while a
  fan write is stuck in the hardware, instead of leaving a fixed speed that nothing owns.
- Starting an MCP session while NitroLite's window is open no longer hands the fans back to automatic or removes the
  window's crash-recovery note, which interrupted the window's own fan curve.
- On battery, the refresh-rate switch no longer re-reads the display settings every second once the panel has been
  lowered.
- An operating mode picked from the tray or a mode card is now remembered, so the next start no longer brings back
  the mode from before the click.
- CPU Boost picked from the tray is written once instead of twice.
- When NitroLite closes or crashes while a hardware change is still being written, the fans are now reliably
  handed back to automatic instead of sometimes staying at a fixed speed.
- The same now holds when the crash or sign-out happens while school mode, the keyboard lighting or the start-up
  checks are still busy: the fans are handed back to automatic instead of waiting for them.
- Windows: when the administrator helper had to be replaced because it stopped answering, the old helper could
  switch the fans back to automatic as it exited; your manual fan speed is now restored once it is gone. A helper
  that does not answer while being reconnected is no longer reported as connected.

## [1.4.11] - 2026-12-17

### Fixed

- Acer models that do not match the profile table exactly (for example the Nitro 5 AN515-53) now show the
  temperatures and fan speeds the firmware reports, once a live check confirms them. The fan curve and the
  temperature floors work with those values (issues #24, #21).
- On models like the AN16-61, the check that measures which way turns Turbo on could leave a wrong "does not
  work" record when the mode service already said Turbo. It now saves nothing in that case, and the records
  already saved this way are cleared once so the check runs again (issue #3).
- The log no longer counts the Acer service's earlier "Turbo" answer as proof that a Turbo request worked; when
  the service already reported the mode before the write, the line says the read-back proves nothing (issue #3).

### Added

- When a Turbo or Extreme request does not start the mode route check, the log says why (once per reason), and
  the hardware report now shows the mode route and which HID reports the Acer and ENE keyboard controllers
  declare. Nothing is written to the keyboard controllers for this (issue #3).
- On laptops whose firmware has no Acer performance mode at all (for example the Nitro 5 AN515-53), the mode
  cards work again: they switch the Windows power mode (Best power efficiency, Balanced, Best performance), and
  the page, the tray menu, the game-profile form and the MCP answers say so instead of showing Acer mode names.
  Nothing is sent to the firmware for it, so the repeated "not implemented" errors in the log stop, and the
  one-shot `--mode` command takes the same route. The saved mode is not written back over the Windows setting at
  start-up, and a refused change says why (issue #24).

## [1.4.10] - 2026-12-17

### Fixed

- On Windows, fans set to Max could stay at Max until a restart on laptops whose firmware lacks some of Acer's
  WMI methods (for example the Nitro 5 AN515-53). Setting the fans back to Auto, and every automatic hand-back
  to the firmware, now always reaches the firmware, even after a fan control was switched off for the session
  (issue #24).
- A setting the firmware cannot report back no longer switches fan or mode control off for the session, and it
  no longer counts toward switching the control off permanently. The change is shown as "not confirmed"
  instead. A fixed fan speed that cannot be confirmed is still handed back to the firmware, as before.
- Fan and mode failure counts left behind by this problem are cleared once, the first time 1.4.10 starts.
- The operating mode cards are no longer offered through WMI on firmware that has no operating-mode setting.
- One missing WMI reading no longer makes NitroLite treat the whole device state as unreadable. The fan mode,
  fan speed and other settings that the firmware does report are still read.

## [1.4.9] - 2026-12-17

### Fixed

- On Windows, when NitroLite runs from a folder your account can change (for example the Desktop), the
  administrator autostart through Task Scheduler is still refused, as before. The settings page now offers
  the ordinary "start with Windows" option instead, and the refusal message points to it. That option does
  not start NitroLite with administrator rights; hardware control asks for approval as usual. It is not
  offered from a folder that other accounts can write to (issue #25).
- When NitroLite removes an earlier administrator autostart entry because its target could not be trusted,
  the settings page now says so instead of turning the switch off silently.
- Turning on the ordinary autostart option no longer shows an administrator prompt to remove a scheduled
  task that does not exist.

## [1.4.8] - 2026-12-15

### Fixed

- On Windows, an NVIDIA driver reset could close NitroLite during a GPU power reading. A separate process now
  handles NVIDIA sensor reads. If it stops responding or exits, NitroLite continues using available Windows
  and firmware sensors and retries later. GPU readings may briefly be unavailable.
- When Acer telemetry is unavailable, NitroLite now processes the fallback sample once. A GPU usage reading
  cached before the window went into the tray no longer counts as evidence that the GPU is awake.
- Opening NitroLite while the tray instance is still starting now brings the window forward even if the
  request arrives before the instance starts listening.
- The Windows startup switch now shows off when the scheduled task or its sign-in trigger is disabled,
  the trigger is missing, or the executable has moved away from its registered path.

## [1.4.7] - 2026-12-12

### Changed

- **One Markdown file for a hardware report.** Settings → Report a bug → Hardware issue now always saves a single
  `system-report-<model>-<date>.md` in the `Reports` folder of the data directory, opens that folder, copies the report
  and opens the GitHub compatibility form, where the file is dropped in. Two reports taken in the same minute no longer
  overwrite each other. A status message shows while the report is being prepared, because the live Windows reads take
  a few seconds.
- The **diagnostics bundle (.zip)** button and the **Release notes** button in the top bar were removed. The single
  report file replaces the bundle; Settings → Diagnostic tools → Save system report (.md) keeps a local copy.

### Added

- The system report now carries, in one file: the hardware report, live telemetry (the last 120 samples with the raw WMI
  status and value before filtering, and suspend/resume readings on Windows), the hardware command history (each
  request, the device's answer, its timing and the next real reading after it, so an accepted command that changed
  nothing is visible), the Acer WMI method schemas with parameter types and order, ACPI hardware IDs and bound drivers,
  Acer driver packages and service binary versions, USB HID report sizes and input/output/feature counts, every Windows
  power plan setting for AC and battery, NitroLite application errors and hangs from the last 14 days, a log summary
  with the latest warnings and errors, and the application log.
- Serial numbers, the user name, the machine name, profile paths and device instance IDs are removed from the file.
  Review it before attaching it to a public issue: it contains the application log.

### Fixed

- A hardware read that keeps failing (for example with no Acer service or WMI helper) is logged when it starts failing
  and when it answers again, not once a minute, so it no longer turns the log over or crowds the warning summary.

## [1.4.6] - 2026-12-11

### Fixed

- **Windows startup crash during HID detection** (issue #3, updated build, 2026-12-12). The operating-mode
  probe now allocates the full Windows record size and checks the report capacity before sending a mode change.
  If you downloaded the original 1.4.6 Windows build, download the ZIP again and replace the old copy.
  The Turbo power limit on the AN16-61 still needs confirmation.

- **A hardware report that did not fit the issue link arrived cut** (issues #19 and #21). The note that said so sat at
  the end of the report, where nobody reads it, and the cut could fall in the middle of a table row. When the report
  is too long, the issue body now opens with a note that names a file, then a short summary of what a maintainer reads
  first (which profile matched, the backend state, what is unsupported or unknown, the sensor verification result
  and the controls that did not answer; the model, board and BIOS already open the report), then as much of the report as fits, cut on a whole line.
  NitroLite saves that file next to the log and opens the folder, so it can be attached to the issue: the whole report
  plus the last 400 lines of the application log, with profile folders, the machine name, serial numbers and GUIDs
  removed. A report that fits the link is sent as before, with no file.

## [1.4.5] - 2026-12-09

### Added

- **An MCP server for agents** (issue #20): `--mcp` serves NitroLite over standard input, so an agent on this machine
  can read the power mode, the fan mode and what the model actually controls, then set a mode, a fixed fan speed or a
  fan curve for the length of a build and restore what was there. Every write takes the same path as the app's own
  controls — the manual thermal floor, the profile's unsupported-method gate and the keyboard-controller mode route —
  and a session's fixed speed or curve is handed back to the firmware when it ends, including when it dies. The loopback
  listener is opt-in (*Settings → Allow MCP access over the network*, off by default), binds `127.0.0.1` only, serves
  one client at a time, and refuses a handshake that does not carry the token from `mcp-token.txt`.
  Wire it into a client with `NitroLite.Desktop.exe --mcp`; the README shows a client entry that works as it stands in
  Claude Code and Antigravity.
  Tried on a Nitro AN16-41: a mode round trip, a fixed 50 % speed, a curve written while the window was closed, and the
  hand-back after the process was killed.

### Security

- **The elevated repair scripts take their roots from Windows, not from the environment** (audit SEC-29, SEC-33). The
  drive-store root is read through the known-folder API in the unelevated process and passed to the script as a
  literal, and a service's image path is written only after the signed-image check and in quotes, so `HKCU\Environment`
  can no longer point a SYSTEM service at a folder the user writes to.
- **Folder trust is an allowlist and reads every parent folder** (audit SEC-35). Only the signed-in user, SYSTEM,
  Administrators and TrustedInstaller may hold write rights; an ACL that cannot be read is untrusted, and a path under
  the profile is no longer trusted by its name alone.
- **The elevated autostart task is refused for a folder the signed-in user can write at medium integrity** (audit
  SEC-30, a deliberate behaviour change). That task runs a file any process of the same user could replace without a
  prompt, so the app now says why and the start falls back to the worker that asks for consent; an existing task that
  points at such a folder is reported and, while the app is elevated, removed.
- **The single-instance decision comes from evidence** — the pipe owner, the process list and an abandoned name — and
  no longer from the existence of a mutex name (audit SEC-34), and a refused connection is logged without the account
  names (audit SEC-36).
- **A remote or user profile keeps `verified` only while it repeats the embedded record**: its model codes, its match
  rules and its measured fan ceilings (audit SEC-32).
- **The hardware diagnostic report follows the app's one network switch**, names its endpoint in the log and in the
  README (old SEC-06); the three entries of the diagnostics archive are scrubbed (old DATA-20); the log file is created
  with a descriptor that names only the user, SYSTEM and Administrators (audit SEC-37).
- **The Linux helper keeps at most two unverified connections per caller, stops asking polkit after three refusals in
  ten seconds, and its unit carries five hardening options** (audit SEC-40, SEC-41).

### Fixed

- **The fans are handed back after a crash or a kill** (audit HW-28, RACE-18): a note beside the settings records a
  fixed speed before it is written, and the next start writes Automatic once before the card is read.
- **A fixed speed re-checks the write gate inside it** (HW-29), a parked fan is not recorded as "no sensors" (HW-30),
  the Linux fan readings carry a measured flag per fan (HW-31), and a rejected hand-back retries slowly with a single
  warning (HW-32).
- **A `--cli` command that changes the settings is refused while a window is open**, and its save is decided at the
  moment of the write (DATA-21); a save or a log that cannot be written is shown instead of swallowed (DATA-22).
- **Files an elevated run created carry a Medium label** and the files already there are relabelled once, so the next
  normal run can still save (DATA-22); start-up sweeps the leftovers of a hard stop (DATA-23); the log counts the lines
  it could not write and says so when it can write again (DATA-24).
- **A restore no longer brings back the old machine's runtime state**, including the capabilities it had switched off
  (BUG-04); a backup that only holds the launcher task can be restored (BUG-06); a preset that cannot be written does
  not stay in the list (BUG-07) and a null element does not hide the others (BUG-08).
- **An update download gives up after a minute without bytes and after an hour in total**, and a cancelled install says
  so instead of looking like a failure (SEC-39).
- **The Acer service channel is verified against the owning process** (image path, session, parent service) and the
  check is repeated after a minute, up to six times, so a temporary answer does not keep the curve off for the session
  (old SEC-05); an unverified channel is never used for a fan decision.
- **The snapshot vendor list is derived from the lighting table** (BUG-09), the profile catalogue accepts the
  battery-health control (BUG-10), and a short OpenRGB read-back is compared over the frames it did see (BUG-11).
- **A game profile added by hand survives the keyword filter** (BUG-05); the battery card is refreshed after the read
  it missed (RACE-19); the battery watchdog's dead game branch is gone (POLL-15).
- **The polling paths cache what they already know**: the process name of a window, the running game's pid before the
  whole process table, one process enumeration per sweep, the GPU engine counters over the buffer, a failed
  design-capacity probe, the Linux key listener's wait and the NVIDIA query's interval (POLL-09…16).
- **The window placement is saved on every close** (BUG-12); the close gate, the exit path and the Linux signal path are
  testable by behaviour (TEST-15).
- **The package definitions, the issue template and the developer scripts** (BUILD-04, SEC-42, SEC-43, LEAK-13,
  BUG-13…BUG-22); the machine name is redacted on a word boundary, so `C:\Program Files\Acer` survives (old BUG-14
  family).

### Changed

- The package definitions describe the last published release; they may lag the project by one unpublished release and
  never run ahead of it.
- The Linux NVIDIA query asks every eight seconds instead of every two, and starts no process while the card is away or
  asleep.

### Known limits (from the 2026-12-08 audit)

- The handed-back fan state is recorded per user and by the window only: a one-shot `--cli` command that sets a fixed
  speed does not record it, and a machine with the Acer service has no watchdog while the process is gone (HW-28).
- A single-file package extracts its native libraries into the user's temp folder, which the folder trust cannot cover;
  the fix is a packaging or installer change (SEC-31). Signing the release is a decision of its own (SEC-38), as is the
  personal inventory in `scripts/research` (SEC-44).
- A program that holds the single-instance name can still delay a start; forcing the name would risk two fan loops
  (SEC-34).
- The Linux NVIDIA reader still starts a process instead of calling NVML (POLL-16), and the Linux helper compares
  callers by rate rather than against logind's active session (SEC-40).

## [1.4.4] - 2026-12-09

> Not tried on the Nitro AN16-61 (issue #3) yet. On that machine, pick **Turbo** on the charger and attach
> `nitrolite.log`: the log line `OPMODE frame carriers` names the collections that took the frame.

### Fixed

- **The operating mode goes to the controller that actually carries it** (issue #3, Nitro AN16-61). On that board the
  keyboard flashed the right colour for every mode and the GPU power limit stayed at 85 W, while NitroSense and the mode
  key took it to 115 W. Acer's own lighting service does not write one hardcoded controller: it builds the mode report
  (feature report `0xA4`) and sends it to **every** lighting device it enumerated, padded to the length that device
  offers. NitroLite wrote only the ENE KB5130, whose eleven-byte write is what flashes the keyboard — which is exactly
  what the log showed. The mode report now also goes to each recognised Acer controller whose report descriptor declares
  report `0xA4` (`HidOperatingModeCarriers`), padded to the length it offers; nothing is sent to a collection that does
  not declare it, or to a keyboard's own input collection. Colour frames still go only to the documented ENE controller.
- **A mode-route check no longer writes a Windows power mode that is already set** (issue #3). Route 2 wrote the value
  that was already in effect and counted as a route that had been tried, so the log said two routes had failed when one
  of them had not been tried at all. The state it would set is already part of what route 1 measured, so it is not
  written again and the answer is saved without writing or restoring anything.
- **The external mode observer no longer spends its one block on a few watts of drift** (issue #3). Its smallest
  counted change was 0.5 W, so the enforced limit drifting from 85 W to 79.4 W and 74.6 W with the mode unchanged was
  reported as an outside mode change, and the 60-second block gap then demoted the real 85 W → 115 W change to a line
  without a snapshot. A change now has to be at least 10 W, which is a third of a real mode boundary on these boards.

## [1.4.3] - 2026-12-08

> Not tried on the ANV16-42 (issue #17) or the Nitro 5 AN515-58 (issue #19) yet. On the ANV16-42, please run
> `NitroLite.exe --mode balanced` once from a normal terminal and attach the log from that session.

**Languages**

- **Simplified Chinese (简体中文) is the ninth language** (issue #18): the whole interface. Pick it in
  **Settings → Language**. On first launch NitroLite follows a Windows display language set to Chinese, Traditional
  included: there is no Traditional catalogue, so zh-TW and zh-HK open in Simplified Chinese. The translation was
  written without a native speaker's review. If a word reads wrong, please
  [open a translation issue](https://github.com/canerztk8/NitroLite/issues/new?title=Translation%20correction&labels=translation).
- Chinese text is drawn in a Chinese font. None of the bundled typefaces carries Chinese ideographs, so every typeface,
  and the face that draws the recorded figures and the OSD lines, now names Microsoft YaHei and the Noto Sans CJK faces
  as fallbacks. Without them the glyphs came from whatever Windows picked for the display language, which could draw
  them in Japanese forms.
- In Chinese the Turbo and Eco modes are named 极速 and 节能, so they read like the other modes on the Modes page, in
  the game profiles and in the tray menu. The other languages keep the words Turbo and Eco.

**Fixes**
- Nitro V 16 ANV16-42 with BIOS 1.09 (issue #17): `NitroLite.exe --mode …` from a terminal that is not run as
  administrator printed nothing and exited with `0` although the mode did not change, because Acer's service accepts
  the request and the firmware ignores it. The command now writes nothing in that case, says that the mode on this
  model needs the elevated helper, and exits with `1`. From an administrator terminal it works as before.
- On the same model the firmware can answer a mode write with an error status and switch the mode anyway. NitroLite
  now reads the mode back after such an answer and counts the write as applied when the firmware reports it. Before,
  the first such write of a session made every later mode write of that session fail without being sent, and counted
  toward switching the mode off for good. If an earlier version had already switched the mode off for good on this
  model, it stays off until you press **Rescan** on the Settings page once after updating.
- The log now keeps the status the firmware answered to a refused write, and the hardware report names the mode that
  was asked for in its "Unconfirmed controls this session" list (it used to say "wrote ?").
- The hardware report lists the read-back policy and the unconfirmed controls before the tables that describe the
  machine (issue #19). The link that opens a new GitHub issue cuts a long report at the end, and on a Nitro 5
  AN515-58 it cut right before these two sections, so the parts that say what is broken never reached the issue.
- In the same report, the `mux.switch` line now says what the firmware answered about the MUX switch instead of
  `Unknown` when that answer arrived after the check at launch.

## [1.4.2] - 2026-12-05

> Not tried on the AN16-61 yet. On that laptop, please pick Turbo once in NitroLite with the charger plugged in,
> then switch to Turbo and back in NitroSense, and attach the log.

**Windows**
- Nitro 16 AN16-61 with BIOS 1.53 (issue #3): v1.4.1's keyboard-controller frame pulses the keyboard like NitroSense
  but does not raise the GPU power limit. NitroLite now measures instead of guessing: the first time you pick Turbo
  or Performance on AC with the NVIDIA GPU awake, it tries the frame plus Acer's service, then adds the matching
  Windows power mode, reading the GPU power limit after each step (two readings must agree). The route that raises
  the limit is remembered and used from then on; if none does, the Windows power mode is put back and the frame
  stays. `NitroLite.exe --cli retry-mode-route` (with NitroLite closed) forgets the result.
- On the same model, when the GPU power limit changes without NitroLite (NitroSense or the mode key), the log records
  what changed at that moment: Windows power mode and plan, the firmware's mode value, Acer's service settings
  (values with secret-looking names are withheld) and NitroSense's chosen mode. At most one full entry a minute and
  ten a session. Nothing is written to the hardware for this.

## [1.4.1] - 2026-12-05

> The AN16-61 mode change below has not been tried on that laptop yet. If modes behave differently after
> updating, please open an issue with the hardware report and the log.

**Windows**
- Nitro 16 AN16-61 with BIOS 1.53 (issue #3): operating modes are now sent the way NitroSense sends them on this
  model, as one frame to the ENE KB5130 keyboard controller, because the firmware ignores the usual WMI mode
  write. All five modes are offered, Quiet included. The firmware cannot report the mode back, so NitroLite says
  "sent" rather than "applied", shows no card as active until a mode was sent, puts your chosen mode back once
  per Windows session, and logs the GPU power limit after a change (Turbo should read 115 W) as evidence.
  `--mode` prints "sent, not confirmed by the firmware".

**Fixes**
- ATK mouse lighting: an event handle could leak when setting up the report failed.
- Nitro key: raw-input reports shorter than a keyboard record are ignored instead of being read past their end.
- Acer service client: awaits no longer resume on the UI thread.
- Hardware diagnostic upload: HTTP redirects are no longer followed.

## [1.4.0] - 2026-12-04

> None of these changes has been tried on the affected laptops yet. If a fan or mode control behaves differently
> after updating, please open an issue with the hardware report.

**New**
- The operating mode you chose is put back once at the start of each Windows session. Acer firmware starts every boot in
  Balanced, so a Quiet picked before a restart (or a shut-down with Fast Startup) used to come back as Balanced. A
  relaunch of NitroLite, an update or a crash in the same session never overwrites a mode you changed in between.
  Nothing is written on battery for Turbo/Performance, while school mode or a game profile owns the mode, or while
  NitroSense or PredatorSense is running. Setting: `restore_mode_at_startup` (on by default). Windows only.

**Windows**
- Nitro V 16 ANV16-42 with BIOS 1.09 (issue #17): operating modes and fan/GPU telemetry now come from the direct WMI
  helper, because Acer's service answers there but has no modes and no fan readings. Fan settings stay on the service.
  This was verified by the owner on that BIOS; other BIOS versions keep the old path.
- Nitro Lite NL16-71G (issue #15): no fan write is sent any more (fan cards, curve, exit, school mode, game profiles,
  command line), because the firmware refuses them. `--fan` says so and returns an error code.
- Acer service fan control follows the fan list the service reports, including a second GPU fan (`GPU2`) on
  NitroSense 5.2.84 machines, with each fan kept inside its own range. A fan the app does not know is left on
  automatic. When the service reports no list, Auto and Max still go out as before, so handing the fans back to
  automatic on exit always works; a custom speed then needs the list.
- Nitro 16 AN16-61 with BIOS 1.53: Quiet is offered on the Acer service mode path, and the match covers its sales
  variants (`AN16-61-xxxx`).
- The command-line `--mode` reports success when the machine is already in the requested mode or reads it back.
- The log is shared safely between NitroLite and its helper process; a line that has to wait for the other process is
  queued briefly instead of blocking the window, and nothing queued is lost on exit.

**Under the hood**
- Model profiles accept fields a newer release adds, with a warning, so a future profile table cannot stop older
  releases from updating. Model-specific routes live in a separate file that only ships with the app.
- More reverse-engineering notes and a model inventory from Acer's published packages under `docs/`.

## [1.3.9] - 2026-11-30

**Windows and Linux**
- The operating mode list comes up right the first time. Eco is a battery mode and Turbo/Performance are charger
  modes, but the first list was drawn before the charger state had been read, so it showed every mode and then
  removed the ones that did not fit a moment later ("Eco disappears", issue #3).

**Under the hood**
- Two tests that failed now and then on a busy build machine were fixed at their cause (a setting saved after a
  debounce, and a shared key-repeat guard), so a release build no longer stops on them.

## [1.3.8] - 2026-11-30

A diagnostics release for the operating mode on the AN16-61 with BIOS 1.53 (issue #3).

**Windows**
- On that BIOS the operating mode is switched through Acer's own hardware service, and that path wrote nothing to
  the log, so a mode that did not stick left no trace. Every mode change on it now logs one line: which route it took
  (the Acer agent or the service pipe), the mode before, the service's answer to the write, each read-back after it,
  and whether the mode was applied. A mode read that keeps failing is logged once, and again only when the failure
  changes. The behaviour of the write itself is unchanged.

## [1.3.7] - 2026-11-30

Fixes from the Nitro Lite NL16-71G report (issue #15), and the Linux fixes that were waiting for a release.

**Windows**
- On a model whose profile marks the keyboard lighting methods as unsupported (the NL16-71G), no lighting write is
  sent any more: not from the lighting page, not when the colour is put back at start-up or after sleep, not from school
  mode and not from the `fix-lighting` command. The firmware refused them, and each refusal disabled the control for
  the session. The lighting page now says the keyboard lighting is not reachable on that machine.
- The keyboard lighting read-back note names the effect and colour it wrote instead of "wrote ?".
- Switching school mode off no longer reports the keyboard light as restored when nothing was written.

**Hardware report**
- The list of Acer WMI methods and their signatures moved to the end of the report. The GitHub link is limited in
  length, and the list in the middle used it up, so the sensor, fallback and read-back sections were cut off.
- `wmi.gamingFunction` no longer reads "Failed" on firmware whose Acer WMI class only answers through its instance;
  the class-level call is expected to fail there, and the report says so.

**Linux**
- The `predator_v4` button (and its undo) now applies at once: `acer_wmi` is reloaded with the option, so fan RPM and
  the Acer modes appear without a restart. If the module is in use, the file waits for the next boot as before; if the
  reload fails, the option file is removed and the driver is loaded back as it was. The page rescans afterwards.
- The system temperature falls back to the ACPI thermal zone (`acpitz`) when the `acer` hwmon device is missing.
- The .deb/.rpm post-install also triggers the `input` subsystem, so the Nitro key's udev rule applies without a
  reboot.
- `install.sh` warns when the package is already installed and asks before adding a per-user copy.
- The release notes now point Linux users at the .deb/.rpm first, with the tar.gz as the fallback.

## [1.3.6] - 2026-11-26

NitroLite now asks Acer's own service what the machine has, the way NitroSense does, so models the table does not
know are handled from the machine's answer. 27 more models, and the verified findings of a third-party security
audit.

**Compatibility**
- On machines with Acer's service (AASSvc), the MUX switch, the operating modes and the fan controls follow the
  service's own capability answers (the questions NitroSense asks at start-up). Models without the service keep the
  WMI path.
- 27 more Nitro and Predator models have their own profile, from the list NitroSense ships, Acer's current service
  package and the acer-wmi-linuwu supported-models table (59 profiles in all). Four-zone keyboard hints follow that
  table; the PH3D15-71 model code is read correctly.
- Sunrex and Darfon keyboard controllers (from Acer's RGBDevice.ini) are named in the hardware report; nothing is
  written to them.
- `--agent-capabilities` prints what the Acer service says the machine has, for bug reports.
- The settings page's rescan now really rescans: the saved capability scan and the service answers are dropped and
  the machine is asked again.
- When Acer's service encrypts its channel (SupportAES), NitroLite says so in the report and uses WMI at once
  instead of waiting for answers it cannot read.

**Fans**
- A custom fan speed sent through Acer's service stays inside the range the service reports for that fan.
- The WMI fan write also reads back the GPU fan. A GPU-only mismatch is reported and the fans go back to Auto, but
  it never switches fan control off for good.
- "Keep the saved speed" uses the saved custom speeds on both the WMI and the service path (it used 50 %).
- A sensor layout marked verified in a downloaded or user profile counts only when it matches a verified built-in
  profile.

**School mode**
- If a step fails when school mode is switched off, only the steps still owed are kept and retried at the next
  start; a deleted power plan is not retried; retries stop after three starts or seven days; settings changed in
  the meantime are never overwritten.

**Background work**
- Game detection runs every five seconds also while the window is in the tray (it was every 25 s), and the battery
  health read keeps its five-minute period.
- Switching the Nitro key off stops its listener; switching it on starts it again.
- The temperature-reactive lighting no longer writes the same colour twice when the mode is switched on while the
  slider is still settling.

**Reliability and privacy**
- The update check reads at most 1 MB of metadata and gives up after 30 s; the update marker, the wake file and
  the udev rule are written atomically.
- The log keeps working when the elevated helper holds it open across a rotation; a corrupt battery-wear history is
  set aside instead of overwritten; the Windows account name is removed from logs.
- Linux: hardware writes no longer block the window and keep their order; shutting down during a write no longer
  throws.

**Game profiles**
- A game's CPU boost setting is applied when the game starts and when it is edited during play, and the previous
  boost is put back when the game closes or after a crash. The setting was stored and shown, and nothing applied it.
  School mode's battery value is left alone, and turning school mode on during a game hands the battery value back
  first.
- Game rules that still carry the unchosen "boost off" default from the old hand-add path are set once to the
  recommendation for that game. Rules where the recommendation is "off" are unchanged; any rule can be set to off
  again afterwards and stays that way.
- Games added by hand get the same recommended CPU boost as scanned games.
- On battery the mode card shows the mode that was actually applied (Balanced instead of Turbo, for example), and
  the status line says when a game profile was only partly applied.
- Editing a game's fan curve, or copying the desktop curve into it, takes effect at once while that game is running.
- A game rule with a fixed Custom fan speed uses the fan sliders instead of the backend's default speed.
- The crash-recovery record is written before the game's first setting, not after it.

**Fans**
- A temperature reading that stops updating for 30 seconds (telemetry stuck or failing) hands the fans back to the
  firmware with a status line; a fixed speed used to follow the last good value indefinitely. A Custom mode that never
  gets a reading is handed back after a short grace period.
- The fan decision uses the hotter of CPU and GPU when the GPU reading is a real one (a sleeping GPU, sentinels and
  values above 110 °C are ignored), so a GPU-heavy game reaches the 85/90/95 °C floor on both fans.
- With the curve armed on a sensor layout that is not confirmed yet, the fixed-speed floor still runs.
- After resume the fan speed is written again, keyboard lighting is re-applied and the mode is read again.
- A fan speed the hardware refuses three times in a row moves the card to Auto with one status line instead of
  logging every 1.5 s.
- If the window is killed, crashes or runs out of memory with a fixed speed set, the elevated helper hands the fans
  back to the firmware before it exits, also when NitroLite runs elevated from the sign-in task. The one-shot
  `--fan <percent>` keeps its documented behaviour and leaves its speed in place.
- Exit only hands back what NitroLite set: fans the user left on Max are left alone.
- Linux: the helper hands back only fans it took out of automatic, also when it is stopped by systemd, and counts
  full speed as manual. A rescan no longer returns Max fans to automatic.

**Start-up, exit and recovery**
- The fan loop and telemetry start before the slow battery/storage/service reads instead of after them, and the
  heavy start-up reads no longer run on the UI thread before the window exists.
- An interrupted game session is undone after the backend is connected; a part that could not be written is kept
  and tried again in the same session and at the next start, instead of being reported as restored and dropped.
- The mode card follows a mode changed outside the app (NitroSense, the mode key, the firmware on unplug).
- A second NitroLite in another Windows session runs read-only instead of writing the same hardware; a second launch
  beside an elevated instance brings the first window forward instead of starting a second copy.
- After an update the previous build is kept until the new one has stayed up for ten seconds; a build that fails to
  stay up twice is rolled back on the third start. A failed update check says so instead of "up to date".
- Restoring a backup restores game profiles into the settings file that is actually read, reloads the RGB presets,
  and blocks settings saves before the restore starts.

**Lighting**
- WAVE up and down play in that direction on service and WMI keyboards (they were clamped to left/right).
- The hex box on the lighting page only takes a complete #RRGGBB; a half-typed colour is no longer written.
- Automatic lighting writes (temperature colour, charging colour, school mode) can no longer raise a UAC prompt.
- School mode keeps the keys dark across a restart and a restore from the tray; a blackout set during school mode
  survives switching school mode off. A colour write in flight no longer undoes the blackout button.
- A preset the keyboard refused is not stored or announced as applied.

**Power and school mode**
- School mode is saved the moment it is switched, restores into the power plan it changed, backs up the pre-game
  state when switched on during a game, and reports an unreadable undo record instead of claiming success.
- The refresh rate replaced on battery is saved, so a panel lowered to 60 Hz is put back after an exit or a crash;
  a rate the user picked meanwhile is left alone; "no internal panel" is no longer retried every second.
- Turbo and Performance are refused from the cards and the top bar as well as the tray when the battery rule
  forbids them, and the top-bar mode menu is disabled on machines without mode control.
- A game that closes while school mode is still switching on no longer puts the pre-game mode back over
  school mode's Eco.
- The CPU-boost picker no longer overwrites school mode's battery value.
- The "battery power mode" picker is removed: nothing acted on it since the move from WPF.

**Windows tools and command line**
- The game library scan lists every game in a Steam/Epic library instead of one per library.
- `--cli uninstall-cleanup` undoes PC Optimize, Debloat, the launcher block, school mode and the sign-in entries,
  and works without the Acer backend; `--cli undo-repair` undoes the last service repair; `restore-mux` asks for
  `--yes`; unknown commands and flags are reported; `--cli` tasks save the settings they change.
- PC Optimize keeps the original graphics-scheduling state across repeated runs; Debloat restore skips services
  that no longer exist; the NitroSense launcher can be blocked and unblocked again after Acer reinstalls it.
- WinMemoryCleaner is launched from an administrator-only copy; the NitroSense dialog rule no longer closes
  Explorer or file dialogs that mention NitroSense; storage queries have timeouts.
- The release script signs the renamed executable and never removes a certificate that was already installed.

**Privacy**
- Profile names with non-ASCII letters (written as \uXXXX in JSON) are removed from the diagnostics archive, on
  Windows and Linux; the compatibility report is scrubbed before it reaches the clipboard or the issue link.
- Remote model profiles are fetched only when automatic update checks are on, without following redirects off
  GitHub, and a cached table older than the running build is ignored.

**Linux**
- Rescan probes the hardware again, so a driver installed or access granted after start is picked up without a
  restart; the permission card says whether the udev rule, the helper's authorisation or the helper itself is
  missing; start-up waits at most two seconds for the helper.
- The Nitro key is opened through a rule for that one device; the grant no longer adds the user to `input`.
- `install.sh --system` refuses a prefix a user could replace; `uninstall.sh` cleans up without the app folder;
  the `predator_v4` option can be switched back off.
- Screen brightness picks the backlight device that drives the panel on hybrid machines; OpenRGB colours follow the
  brightness level and effects are offered only where the path can play them.

**Removed**
- Code nothing reached: the WPF-era power automation, the reconciliation path, unused formatters and labels, and
  878 translation keys per language that no screen used. Personal and machine-specific scripts under `tools/` and
  unreferenced research probes under `scripts/` are gone from the repository.
- LCD overdrive control (Windows and Linux).

**Support**
- The support card has a GitHub Sponsors button next to Ko-fi; the line that said the programme was pending is gone.

## [1.3.5] - 2026-11-25

A full audit of the code base, and the reports in #3 and #13.

**Fixes**
- The blackout button now puts the page, the backlight-off flag and both automatic colours down *before* the "off"
  write leaves, not after it answers. A temperature colour that had queued behind that write passed the "is the
  keyboard dark" check and painted the keys a moment after "off", so the page said the lights were off while the
  keyboard stayed lit; pressing the button a second time worked only because the first press had suspended the mode by
  then. A blackout the keyboard refuses now puts the page and both switches back instead of leaving them dark over a
  lit keyboard.

**Fans (full-project audit)**
- Game profiles that use a fan curve now follow it during the game, including the 85/90/95 °C safety floor. The loop
  used to stop for every running game, so the fans stayed at the slider's fixed speed for the whole session.
- When a game with a fan curve closes, the fans return to the pre-game mode; a curve step still in flight can no
  longer write over it.
- When the CPU temperature can only be read from a Windows thermal-zone stand-in, the fans are handed back to the
  firmware instead of following it. A lost reading is retried until the hand-back succeeds.
- `--fan <percent>` and `--fan custom` apply the thermal floor and refuse a fixed speed when no CPU temperature is
  available.
- Restarting the curve quickly can no longer run two fan updates at once; a clean exit no longer waits indefinitely
  for a closing game session, and that session can no longer write after the exit hand-back.
- Picking Custom again after the fans were handed back for a lost temperature reading hands them back again. The
  first hand-back used to be remembered as done, so the second Custom stayed at a fixed speed with no floor.
- The fixed-speed safety floor (85/90/95 °C) runs on a sensor layout that is not confirmed yet. Only the curve waits
  for confirmation; the floor can only raise the speed.
- The custom fan curve can be enabled while the dedicated GPU sleeps in iGPU/hybrid mode (its 0 °C reading no longer
  blocks sensor verification).

**Windows**
- Opening NitroLite no longer raises a UAC prompt to read CoolBoost, LCD overdrive or the backlight timeout, and a
  timed-out read no longer starts a new helper. A helper that failed to start is not relaunched on every call; only
  "Start direct WMI" retries it. Every worker command times out after 10 s instead of freezing later calls.
- The MUX switch is offered only where the write it needs is possible, and a "not supported" answer no longer
  disables a control permanently.
- "Turn off lighting" really turns off keyboards driven over the vendor HID controller, and the HID controller is
  found again after resume or a late start instead of once per process. On HID keyboards WAVE offers left and right only.
- A CPU temperature from the thermal-zone fallback is no longer marked as measured; battery watts refresh immediately
  on plug/unplug; a half-applied CPU boost change is rolled back on both AC and DC.
- Vendor reports from Logitech, Razer and other peripherals no longer trigger the Nitro key; NitroSense dialogs that
  get their title late are recognised.
- NitroLite no longer holds up sign-out or shutdown by hiding to the tray; a tray session no longer exits after a
  handful of unrelated UI errors spread over days; the colour picker's hex box no longer rewrites itself while typing;
  a restored backup is no longer overwritten when the window closes.

**Reported on the AN16-61 ([#3](https://github.com/canerztk8/NitroLite/issues/3))**
- GPU usage shows on machines without the Acer service. It is read from the Windows GPU engine counters Task Manager
  uses, and it is on the overlay's GPU line as well. A busy dedicated GPU now counts as awake, so its temperature,
  VRAM and power come back too; one that is asleep is still left asleep.
- The overlay no longer hangs off the right or bottom edge of the screen (seen at 2560x1600, 150 %): it is placed
  again as soon as its frame changes size, and never outside the display's working area.
- Drive temperatures are read straight from the disk (a read-only query that needs no administrator rights) when
  Windows' reliability counter reports nothing, as many NVMe drivers leave it. Battery temperature stays blank where
  the firmware does not publish it: Windows offers no other documented source.
- The capability list says why a row is unknown (no connection to the hardware, or the firmware gave no answer), and
  reads the capabilities again once direct WMI has started. Where the backlight timeout cannot be read, its raw
  answers go to the log so the selector this board uses can be identified; the switch is not offered on a guess.

**Security**
- The elevated helper and autostart refuse an install when any folder above it can be renamed, deleted or
  re-permissioned by another local account, and the log names the folder.
- Updates are hashed and unpacked from one open file, only the package's own files are installed, and each is checked
  again as it is copied.
- WinMemoryCleaner is held open from its hash check until it starts; PC Optimize writes its undo record before asking
  for elevation, and the elevated step no longer writes into the data folder. Enabled CEIP tasks are recognised again.
- Repairs and optimisations are no longer killed half-way after 35 s; every service start/stop inside them gives up
  after 20 s.
- Elevated scripts escape the curly apostrophes PowerShell treats as quotes; logs hide profile names with spaces and
  JSON-escaped paths; restoring a backup also keeps a dated copy of the current game profiles.

**Linux**
- The one-click access setup installs the udev rule only after root verifies it against the digest of the rule built
  into NitroLite.
- The udev rule and the access setup leave the operating-mode and CPU-boost nodes readable (0664, not 0660). A user
  outside the nitrolite group could write through the helper and not read the result back, which disabled the
  control after a few "failed" writes.
- The privileged helper authorises off its accept loop and drops idle connections; the client retries instead of
  staying "absent" for the session.
- A failed kernel fan write returns the fan to automatic; Custom 100 %/100 % no longer disables fan control; battery
  time-to-empty is correct (the kernel reports seconds); the self-test no longer writes the MUX node; CPU boost no
  longer switches the amd_pstate driver mode; the Nitro key listener stops cleanly.
- OpenRGB lighting speaks the documented SDK protocol and no longer times out waiting for replies OpenRGB never sends.
- The ENE KB5130 keyboard controller is found when it sits on I2C-HID instead of USB (Nitro V 16 ANV16-I31): its
  report descriptor is read to its real end rather than to the 4096 bytes sysfs advertises, and the udev rule matches
  the I2C device as well as the USB one. The rule now also applies the seat ACL at once instead of at the next session
  change. ([#13](https://github.com/canerztk8/NitroLite/issues/13))

**Tests**
- The test suite no longer writes to, or deletes, the real battery wear history in AppData.

## [1.3.4] - 2026-11-24

- On the AN16-61, Capture A/B now reads the GPU driving the internal display through Windows. The firmware selector sweep that triggered unexpected restarts has been removed. A completed baseline survives the reboot required for a MUX change.
- On the AN16-61 with BIOS 1.53, operating mode selections use Acer services. Confirmation on the affected laptop is still pending.
- Windows diagnostics record capture progress, results and baseline recovery. The diagnostics ZIP includes installed display driver versions and the previous log when available.

## [1.3.3] - 2026-11-23

Fixes from the second round of reports, and the diagnostic a machine that answers its own mode command and then ignores
it needs. 2 commits since 1.3.2.

**Games**
- Turning "Apply this profile when the game starts" on while a game is running starts the session immediately instead
  of on the next poll (5 s, 25 s minimised).
- Turning it off while a game is running ends the session and puts the pre-game mode and fan back; the session used to
  stay alive until the game closed, so Performance stayed on.
- The rail's MOUSE row follows a config switched for the running game, and is re-read every ten ticks, so a change made
  in ATK Hub or anywhere else cannot leave it showing an old one.

**Diagnostics**
- The hardware snapshot now carries a read-only selector sweep — `probe.plan`, `probe.misc`, `probe.profile`,
  `probe.apge`. It reads every `GetGamingMiscSetting` and `GetGamingProfile` index and the `APGeAction` getters, so two
  captures taken either side of a mode change in NitroSense name the selector that actually moved.
- `scripts/probe-mode-selectors.ps1` runs the same sweep on its own, needs no install, and prints exactly which
  selectors changed between two runs. It only calls getters; nothing on the machine is written.

**Known, not yet fixed**
- Nitro 16 AN16-61: operating-mode switching stays disabled in this build. The firmware offers every mode in
  `GetGamingMiscSetting(0x0A)` and accepts `SetGamingMiscSetting(0x0B)` with status 0, then reports Balanced whatever
  was asked for. Writing a different selector on a guess would replace "nothing happens" with a silent lie, so the
  sweep above is how the real one gets measured. See ACER_COMPATIBILITY.md §6.

## [1.3.2] - 2026-11-22

Game profiles that follow the game you are playing, and fixes from the first reports on new models. 11 commits since
1.3.1.

**Game profiles and mouse**
- The running game's profile opens in the editor, and changes to it apply to the game straight away.
- The game's ATK mouse config is applied when the game starts, retried if the mouse does not answer, and the default
  config comes back when the game closes. Changing the default during a game no longer overrides the game.

**Fixes**
- A mode card click is never swallowed, and a mode that did not apply shows the real one.
- Keyboard lighting no longer switches off for the whole session after one missed write.
- An update no longer gets stuck on "file already exists".
- Nitro 16 AN16-61: keyboard colour goes to its ENE controller. Nitro Lite 16: unsupported controls are hidden and
  modes use the Windows power mode.
- Clearer messages when the install folder blocks the hardware helper or autostart.

## [1.3.1] - 2026-11-21

Linux installs like any other app, and a round of safety and accuracy fixes. 24 commits since 1.3.0.

**Linux**
- `.deb` and `.rpm` packages: double-click to install, nothing else to set up.
- A small helper service makes the hardware changes, so no groups and no logging out.
- Fan control through the kernel on the models it supports; fans go back to automatic if NitroLite closes or crashes.
- 80 % charge limit through the kernel (Linux 7.3) on supported models, and acer-wmi-linuwu support with the
  Windows key lock.
- In-app updates for package installs, start with the session, and a one-command self-test.
- On desktops without a tray, closing the window no longer hides the app for good.

**All platforms**
- The keyboard colour comes back at start-up without a UAC prompt.
- Controls a model is known not to support are switched off instead of failing.
- The Windows backend checks more of its writes and recovers when the hardware interface stops responding.

## [1.3.0] - 2026-11-21

Linux goes from "experimental" to usable on a stock install, and the lighting page is rebuilt around a real off switch.
23 commits since 1.2.9.

**Linux**
- Operating modes work with nothing installed, through the desktop's own power-profile service.
- NVIDIA GPU temperature, load, clock, power and VRAM, without waking a sleeping GPU.
- One *Enable* button in Settings sets up every permission behind a single password prompt.
- Keyboard colour on the 2024+ boards (ENE KB5130) without a kernel module.
- School mode can dim the screen and cap the processor.
- A missing udev rule no longer switches the operating mode off for good.
- Controls the machine has no path to are covered with the reason instead of failing on every press.
- Diagnostics name the distribution and no longer contain the machine or user name.

**Lighting**
- The off switch darkens the keyboard and the page together and stops the automatic colours.
- A charging colour, a temperature colour per CPU/GPU half, and typed ramp stops.
- The four-zone split and every slider write once and land reliably.
- Turning the lights off right after moving a slider no longer lets that slider's colour light them again.

**Everywhere**
- Pages, scans and log lines cost nothing until they are used; the overlay opens before it asks about the displays.

<details>
<summary>Full list of changes</summary>

### Added

- **Linux works out of the box on a stock install.** Measured against an AN16-41 on Ubuntu with kernel 7.0, where
  almost every control used to fail:
  - The operating mode goes through power-profiles-daemon (or tuned-ppd) over `busctl` when `platform_profile` is not
    writable, so mode switching needs no udev rule, no root and nothing installed. A writable attribute is still
    preferred, because the kernel's list is finer than the daemon's three profiles.
  - The NVIDIA GPU is read through `nvidia-smi`: name, temperature, load, clock, power and VRAM. A GPU in runtime
    suspend is left asleep rather than woken once a second.
  - The ENE KB5130 keyboard controller of the 2024-and-later boards is written through `/dev/hidrawN` with the same
    eleven-byte feature report the Windows build sends, with no kernel module.
  - A **Linux setup** card on the Settings page: one *Enable* button installs the udev rule, creates the `nitrolite`
    group and adds the user to it and to `input`, behind a single `pkexec` password prompt. The copyable command stays
    underneath for a desktop without `pkexec`, and now includes the group steps it was missing.
  - When the loaded `acer-wmi` has the `predator_v4` switch and it is off, the card offers to turn it on (fan
    tachometers and the Acer modes on models the driver does not list yet), and points at Linuwu-Sense for fan speed,
    keyboard RGB and the charge limit.

- **A charging colour.** A second automatic colour, directly under Temp-Reactive Lighting: the four zones paint a chosen
  colour while the adapter is in and go back to the user's own lighting the moment it comes out. The colour is picked
  from the page's own eight swatches, the colour picker or a hex box, and is stored in `charging_color` behind
  `charging_color_enabled`. It is transition-driven rather than tick-driven — one write when the plug goes in, one when
  it comes out — never touches `KeyboardLighting`, takes the page's speed and direction and a brightness level of its
  own, and stays armed without painting while the lights are off. The card's state line says which of the two the keys
  are showing.
- **The temperature colour follows whichever chips you pick.** Two chips under Temp-Reactive Lighting — `CPU 58 °C` and
  `GPU 51 °C`, each carrying its own reading — switch the sensors on and off. One of them on paints the whole keyboard
  from that sensor; both on splits it down the middle, zones 1–2 from the processor and zones 3–4 from the graphics
  chip, written as a zone pattern so the firmware addresses each half. With both off the mode is armed and paints
  nothing, and the card says so; switching the mode on with neither selected turns the processor back on. A sensor that
  answers zero or `NaN` falls back to the other one rather than to the ramp's cold end, because a missing reading is not
  a cold machine. The pair is stored in `reactive_lighting_use_cpu` (default on) and `reactive_lighting_use_gpu`, and the
  card shows a second swatch while the halves disagree.
- **A brightness slider for each automatic colour.** The temperature ramp and the charging colour each paint at a level
  of their own, 1–9, six by default, stored in `reactive_lighting_brightness` and `charging_color_brightness`. The page's
  own slider is left alone: it belongs to the colour the user chose, and a mode that borrowed it would dim and brighten
  with a control that is not its own. Zero is not offered — it is the firmware's "stay dark" — and a level moved while
  the colour is on the keys repaints at once rather than at the next temperature bucket or the next plug.
- **A ramp per half.** With both sensors on, the processor's half and the graphics half can follow different ramps —
  a warm built-in for one, a cool one for the other, or each its own edited stops — so the split reads as two sensors
  rather than as one colour in two shades. The ramp card carries a CPU/GPU target beside its caption and shows that
  half's chips, preview and editor; the processor keeps `reactive_lighting_profile` and
  `reactive_lighting_custom_stops`, and the graphics half adds `reactive_lighting_profile_gpu` and
  `reactive_lighting_custom_stops_gpu`, both null by default, which means "the same ramp as the processor" and keeps a
  settings file from before the split painting exactly what it painted.
- **A solid colour for each half.** Beside the ramps the picker now offers "Sabit renk": that half paints one colour
  whatever the temperature is, so a split keyboard can say "processor" and "graphics" rather than "61 °C" and "58 °C".
  The colour comes from the page's own eight swatches, the picker or the hex box, is stored per half in
  `reactive_lighting_solid_cpu` and `reactive_lighting_solid_gpu`, and is rendered as a flat two-stop ramp — so
  evaluation, interpolation, the throttle and the four-zone write are the ones a ramp already takes, with no second
  code path to keep in step.
- **The split can be a gradient instead of two blocks.** With both sensors on, two chips choose the shape: "Yarı
  yarıya" keeps the two blocks the split has always painted, and "Geçişli" paints one gradient across the deck —
  zone 1 exactly the processor's colour, zone 4 exactly the graphics chip's, the two middle zones mixed evenly between
  them — so the keyboard reads as one deck crossing from one sensor to the other. `reactive_lighting_blend` stores the
  choice, and changing it repaints at once: the pair of colours is unchanged, so a write that waited for a new
  temperature would leave the keys in the old shape.
- **Two more ramps.** "Orman (Yeşil → Turuncu)" and "Buzul (Lacivert → Beyaz)" join the three shipped ramps: the first
  runs from green through lime and amber to orange, the second from navy through blue and pale sky to white, four stops
  each between 45 and 90 °C. Both are appended rather than prepended, so the ramp a fresh settings file lands on is the
  one it always was and a settings file written before them keeps painting what it painted.
- **Stop temperatures can be typed.** Every row of a custom ramp's editor is a slider *and* a box: type `73`, `73.5` or
  `73,5`, press Enter or leave the box, and the stop takes it, clamped to the ramp's 20–110 °C and rewritten to the value
  it actually holds so a clamped number cannot look accepted. A ramp preview above the rows shows the gradient as it is
  edited, from the same stops the evaluator walks.

### Changed

- **The lighting page goes dark with the keyboard.** `IsLightingBlackedOut` is a page state separate from a brightness
  of zero: the body is disabled and covered by a scrim with the way back in the middle, so no control is left promising
  a write the firmware will not make. The top-right button becomes the page's way in and out — "Aydınlatmayı Kapat"
  turns into "Aydınlatmayı Aç" — and the state survives a restart, read from `IsBacklightOff` plus an `OFF` effect
  rather than from a new setting. A slider at zero stays a dark keyboard with a working page.
- **A blackout switches both automatic colours off, and brings them back by itself.** Their preferences in the settings
  file are left alone; the switches go off with the page because a mode that stays "on" over a dark keyboard is the
  behaviour this change exists to remove. Any successful lit write — the restore button, the brightness slider, a
  swatch, a profile — ends the blackout and revives whichever mode was running, so the off-and-on toggle the
  temperature ramp used to need is gone. The two automatic colours are also mutually exclusive: switching one on
  switches the other off, because they paint the same four zones.
- **Choosing a colour ends both automatic colours as it starts.** Picking an RGB profile, a swatch, an effect or a
  brightness is the user asking for that colour, so both modes switch off — visibly, at once — instead of keeping a
  switch on over keys they no longer own and forcing an off-and-on toggle before they could be used again. The cards
  stay open: switching a mode off is not switching the page off.
- **A dark keyboard closes both automatic colours.** OFF in the effect list is the keyboard taking no colour, so the
  temperature ramp and the charging colour switch off with it and their two cards close — a switch left on over dark
  keys promises a write the firmware will not make. Both preferences stay in the settings file, and the next lit effect
  reopens the cards and puts the mode back on the keys. A brightness of zero is left alone: that is the slider's own
  dark, and the page around it still works.
- **The temperature tiles are the sensor switches.** The pair of segmented chips that sat above the readings —
  "CPU 58 °C" and "GPU 51 °C" — is gone: the readings are the control, so the widget already showing the number is the
  one that turns that sensor on. The tile that is off is dimmed to 45 %, loses its accent frame and its reading greys
  out, and the one that is on keeps full strength with the accent frame every selected control on the page wears, so the
  keyboard has one visible source at a glance. Both on still splits the keyboard down the middle.
- **The tiles are how the ramp card is pointed at a half.** The CPU/GPU chips beside "Sıcaklık rampaları" are gone: the
  half whose tile was switched on last is the half the chips, the preview and the stop rows edit, and the caption names
  it — "Sıcaklık rampaları · GPU" — so the card says what it is pointed at where the user is already reading. Switching
  a half off hands the card to the half that is still painting, so it never edits a ramp nothing follows; with both
  halves on, tapping a tile off and on is how the card changes hands.
- **The temperature ramp steps in one degree rather than three.** The colour was quantised in 3 °C buckets, so 45 °C and
  47 °C were the same colour and the ramp jumped from ice blue to mint instead of sliding through the greens between
  them. The grid is a degree now, which reads as a gradient and still refuses to chase sensor noise. Nothing extra is
  sent to the keyboard: the colour is evaluated once per telemetry sample and the existing throttle — unchanged colour
  never written twice, no write within three seconds of the last one — decides whether it is worth a write at all.
- **Temp-Reactive Lighting sits below the effect card**, in the place the extras card occupied, with the charging
  colour directly beneath it: the two automatic colours are together at the end of the page, after the controls that
  hold a colour of the user's own.
- **The 30-second backlight timeout moved into the page header**, left of the blackout button. It is a keyboard switch
  like the blackout, and its explanation is now the tooltip instead of a line that pushed the page title around.

### Removed

- **The lighting page's Extras card.** Its place is taken by the two automatic colours, and the 30-second timeout that
  was its standing row is in the header. The CoolBoost, LCD Overdrive and Windows-key lock switches that shared the card
  were not on any other page and have no home in the app now; their view-model properties and tests are untouched, so a
  page that wants them back needs only the markup.

### Fixed

- **Linux: school mode can dim the screen and cap the processor on a stock install.** The backlight is set through
  `systemd-logind` (`Session.SetBrightness`) when the attribute is root-owned, which is how the desktop itself does it,
  and the udev rule and the *Enable* step hand `cpufreq/boost` (or `intel_pstate/no_turbo`) to the `nitrolite` group.
- **Linux: a missing udev rule no longer switches the operating mode off for good.** A write refused for lack of
  permission was counted as a firmware failure, retried three times and, after three launches, recorded as permanently
  disabled, so installing the rule afterwards changed nothing. It is now treated as "nothing reached the hardware": no
  retry, no session count, one log line per node.
- **Linux: the lighting page no longer offers controls with no path behind them.** When the probe finds no keyboard
  node, no KB5130 and no OpenRGB, the page is covered with the reason instead, and the temperature and charging colours
  send nothing. The fan loop likewise stays quiet on a machine with no fan node.
- **Linux report and diagnostics.** The hardware report printed the path of `platform_profile_choices` instead of its
  contents, and named `acer-wmi` for a profile that `amd-pmf` may have registered; it now prints the choices, whether
  `acer-wmi` is loaded, the `predator_v4` state and which path carries the mode. `system.txt` reads the distribution
  from `/etc/os-release` instead of printing `Unix 7.0.0.44`, and no longer contains the machine name or the home
  folder; the bundled log is scrubbed the same way, and the hardware report is now actually included in the bundle.
- **Linux: the Nitro key log line names the real cause** — not in the `input` group, `acer-wmi` not loaded, or no key
  event on this model — instead of guessing between the first two.
- Read-back log lines say "hardware capability" and "the write was refused" instead of naming WMI and a worker
  process, which do not exist on Linux.

- **The four-zone split can no longer leave a zone on the previous colour.** The write used to be four
  `SetGamingRgbKb` calls, one per zone, masks `0x01`, `0x02`, `0x04`, `0x08`; a call that lands while the firmware is
  still applying the one before it is dropped, and the zone it addressed keeps whatever colour it had — the report of
  zones 1, 2 and 4 in the processor's colour with only zone 3 following the graphics chip. The mask is a zone bitmap, so
  neighbouring zones that share a colour now go out in a single call: `0x03` for the left half, `0x0C` for the right,
  and one `0x0F` when the whole keyboard agrees. The split is two writes instead of four, the leftmost zones are still
  written first, and the worker's answer carries `zoneWrites` so a report can say which of the two it sent. A firmware
  that refuses a combined mask answers non-zero, and that run falls back to one call per zone — the sequence this
  replaces — so the fix cannot leave the keyboard on its previous colour.
- **A colour the user cancelled cannot land afterwards.** Every lighting write now asks, once it holds the write gate,
  whether it is still wanted; a temperature colour queued behind a slow write is abandoned when the mode's switch goes
  down or the page blacks out, instead of flashing onto the keyboard after the colour the user asked for. The charging
  colour obeys the same rule, and the write helper reports "written", "refused" and "abandoned" as three different
  things so nothing logs a refusal that never happened.
- **Two ramp rows can no longer share a temperature.** The ramp keeps one stop per degree, so two rows on the same
  number collapsed into one and a two-row editor fell back to the built-in colours while it still showed the user's
  own — a silent failure. A temperature typed into a row another row already holds now lands on the nearest free
  degree, hotter first, and the box is rewritten to what it took. A row removed while its box held the caret is
  ignored rather than written into.
- **A setting changed just before closing the window is saved.** The debounced settings writes are flushed on
  shutdown instead of being cancelled with their timers, so a temperature typed into a ramp half a second before the
  app closes is the value the next launch reads. Hardware writes are left alone: the write gate can be held by a
  telemetry step, and blocking the close on the embedded controller would be worse than the lost colour.
- **The charging switch leaves the blackout the way the temperature switch does.** Switching it on is asking to see the
  colour, so the page leaves blackout and the suspension is over rather than leaving a lit keyboard behind a dark page.
- **The graphics fan answers its own slider.** A custom-speed write handed the processor's percentage to both fans, so
  the GPU slider moved nothing while the CPU slider moved both — the bug reported as "the GPU slider has no effect".
  The write now sends each fan its own number; the binding, the command routing and both backends were already correct.
- **A pack parked at the 80 % charge limit still shows the adapter colour.** The charging colour is keyed on the AC line
  status, and that is now modelled explicitly in `ChargingLighting.AdapterState` instead of being inferred from the
  percentage: with the limit armed the firmware reports "plugged in, not charging" at 80 %, which a rule written as
  "the battery is rising" would read as "no adapter". The keys keep the charging colour at the cap, unplugging still
  hands them back, and the card's state line says "adaptörde · %80 şarj sınırı" rather than claiming a charge that
  stopped on purpose. A pack that has reached 100 % with no limit armed counts as full for the same reason: neither
  state is a charge in progress, and the colour follows the plug rather than the charge flag in both of them.
- **The first launch is drawn in Quicksand because the settings say so.** `ui_font` now defaults to the bundled face
  instead of null, so a clean settings file names the typeface it is in rather than depending on a fallback; a file from
  an older build with no key at all still resolves to the same face, and a face this build no longer ships still falls
  back instead of leaving the window in a missing font.
- **The two mode figures and the temperature card's live line follow a language change**, instead of keeping the old
  language until the next restart: they are sentences built from the catalogue, so they are re-raised with the rest.

</details>

## [1.2.9] - 2026-11-20

Every control NitroLite writes can now be read back and checked, and a machine that refuses a write says so instead of
reporting success — the AN16-61's MUX toggle, charge limit and Windows-key lock were three faces of one defect. Beside
that: a read-only two-step diff that compares NitroSense against NitroLite on the same machine, a compatibility report
built in one click, a fan curve that can be earned on hardware the profile table has never measured, a keyboard
backlight that survives a WMI method lying about its answer, and a pass over the places where an elevated helper
trusted a path or a reply it should not have. 25 commits since 1.2.8.

### Added

- **Every control is read back, and the ones that cannot be are named.** `ControlVerdict` and `SessionVerification`
  keep one ledger per session of what was confirmed, what was contradicted and what this machine has no getter for,
  and the dashboard carries a hint naming the unconfirmed controls with the one-click report beside it. A write is no
  longer called applied because the call returned: the first read waits `ReadBackPolicy.SettleDelay` (320 ms), because
  a staged MUX word and Care Center's own agent both answer the previous value for longer than a register poke does. A
  control with no getter at all is written, reported as unverified and left enabled, rather than being declared applied
  or failed. A missing transport — the Acer service not running, the worker not elevated — is no longer counted as a
  mismatch against the firmware; the charge-limit switch moves to the mode the machine reports after a refused or
  mismatched write; and the Windows-key lock and both MUX refusal paths now record why they refused. The report prints
  an `Unconfirmed controls this session` list.

- **A read-only two-step diff against NitroSense.** The compatibility reports keep saying the same thing — a setting
  works in NitroSense and does nothing here — and the hardware report can describe what a machine has but not what
  moved when its owner used Acer's own tool. **Settings → Diagnostics** now carries two buttons: the first captures a
  snapshot, the second captures another and copies the report with the diff underneath. The snapshot reads the raw
  device state the worker already answers (MUX, profile, fan behaviour and speed, the battery register, dGPU
  capability, `0x09`/`0x0A`, `APGeAction` `0x207`, overdrive, backlight timeout, GPU mode and the lighting
  configuration) plus one `HidD_GetFeature` report per eligible lighting interface — ITE `0x048D`, Sonix `0x0C45`,
  Chicony `0x04F2`, pages `0xFF00`–`0xFF05` — opened with read access only. Usage page `0x01` and the LED page `0x07`
  are refused by name, and no HID string descriptor is ever read. Nothing is written and no new worker command was
  added; the worker half is skipped unless the worker is already connected, so a capture cannot raise a UAC prompt. The
  diff prints only what moved, sorted, with `~`/`+`/`-` lines and the changed byte offsets when a report keeps its
  length, cut at 3 200 characters with a note. Serial numbers, UUIDs, user names, GUIDs and the profile folder in a path
  are stripped, twice, before anything reaches the clipboard.

- **Runtime sensor verification, so a fan curve is earned rather than inherited.** `SensorLayout.Verified` answers "did
  anyone measure these sensor ids on this model?", and on every model but the reference unit the answer is no — a Nitro
  answering a real die temperature every second still had its custom curve locked. The write gate is now
  `profile.Verified || session.RuntimeVerified`, where a session verifies itself from two consecutive samples at least
  1.5 s apart, both die temperatures inside 15–115 °C, both fans inside 0–10 000 RPM, no documented sentinel, and the
  ids anchored by a measured profile or the live probe. Promotion is one-way per session and logged once; the
  85/90/95 °C floors and the dead-sensor hand-back still read the live value. `--hardware-report` prints
  `runtime-verified (n samples)`, or the reason it is not.

- **The compatibility report is built in one click, and it now lists the HID collections.** One button copies the
  sanitised report and opens the prefilled new-issue form, with a `[Compatibility] <model> (<board>)` title taken from
  public SMBIOS strings and the body cut to a 7 000-character URL — never splitting a surrogate pair — with a note
  saying the full report is on the clipboard. The report itself now lists the HID collections the machine exposes (VID,
  PID, usage page, usage), so an issue can say which controller a backlight is wired to when no Acer class admits to
  driving it. The inventory is read-only by construction: `GENERIC_READ` handles, no IOCTL, no report written, no
  product or serial string requested.

- **A keyboard colour that survives a WMI method which lies.** The 2025 Nitro and Predator boards moved the backlight
  onto a separate ENE controller. `SetGamingRgbKb` and `SetGamingKBBacklight` still answer status 0 on those machines
  and the LEDs do not move, which is why the AN16-61 issue reports a lighting tab saying "Write failed" while
  NitroSense sets the same colours. WMI is still tried first, because it is the correct path on every older model; when
  it does not take the write, the vendor HID controller is asked once with the documented eleven-byte feature report,
  and whichever path answered is remembered per `Model|BIOS`. A controller with no published frame — ITE, Sonix,
  Chicony — is named in the report and never written to, no standard HID page is ever opened (in particular not the
  keyboard's own input collection on `0x01`), and the hostile mode identifiers the protocol also defines are absent
  from the mapping rather than filtered out later.

- **A model can be supported without a new binary.** The profile table published with the project is fetched once at
  startup, validated against the embedded table's own rules plus a fan-ceiling and sensor-id window, and written
  atomically. The catalogue reads the user file, then the download, then the embedded table, in that order, so the
  person at the keyboard still overrules both.

- **A 2026 sleeping-cat logo, in every place the app shows a face.** One `app.ico` now feeds the executable, the window
  and the tray, so the project no longer carries a second, sharper-but-invisible tray drawing; the kit's transparent
  tray icon is deliberately not used, because a black cat with no ground disappears on a dark taskbar. The Linux menu
  carries the same symbol art under the file name the installer and the workflows already expect, and the README shows
  the lockup in a theme-aware picture above the badges.

### Changed

- **The header prints the lockup instead of the product name.** The top-left corner set "NitroLite" in 13 px SemiBold;
  it now prints the horizontal lockup, so the window and the page carry the same mark. The two images are flat PNGs
  copied straight from the kit rather than redrawn — the ink mark for the paper palettes, the white mark for Dark,
  Midnight OLED and the rest of the dark set — sharing one cell with only one visible, flipped in code from the theme
  variant the theme manager already derives. No SVG renderer was added for a wordmark that never scales.

- **The empty solution stub and the dead thermal-trend code are gone.** Nothing referenced either, and a solution file
  that builds nothing is a file somebody will try to build.

### Fixed

- **A Nitro AN16-61 showed "-- GHz" all session and claimed its MUX could not be read while running elevated.**
  `CpuFrequencyMHz` had exactly one writer, the `CPU_FREQUENCY` field of an AcerAgentService reply, so on a machine with
  no Acer service it stayed 0 for the whole session while fans and modes worked over direct WMI — and the power
  estimate had been falling back to a frequency ratio of 1.0 whenever the clock was missing. The clock now comes from
  `CallNtPowerInformation(ProcessorInformation)` and is filled before the estimate reads it. The report said "not read
  (needs elevation)" on a session that was already elevated, because `CapabilityProbe` always passed a null MUX signal
  and nothing carried the worker's `wmiMuxSwitch` back; the answer now travels in
  `HardwareCapabilities.MuxSwitchOverWmi` and the report prefers it, with "needs elevation" reserved for a report
  carrying no capabilities at all. A refused MUX write also left no trace: it now logs why.

- **The published profile table was rejected by the rule meant for the hand-edited one.** The project's own document
  carries a catch-all for every Acer machine, so validating a download against the user-file rule rejected every real
  download and the feature could never have worked. The downloaded document is now held to the shipped rule and the
  hand-edited user file keeps the stricter one, because a catch-all written by hand would replace the table for models
  its author does not own.

- **The elevated auto-start accepted any path that was not temp or Downloads.** That is a name test, not an access
  test: `C:\WinTools` is neither, yet the drive root grants `Authenticated Users: Modify` to everything beneath it, so
  another local account could replace the executable and have it run at logon with an administrator token. The task now
  goes through `DirectoryTrust.IsExecutableTrusted`, the same predicate the elevated WMI helper already launches behind.

- **The elevated error log could be made to follow a planted link.** The elevated PowerShell wrote its error message to
  a path inside `%TEMP%` that also sat in a base64 command line, and a command line is readable by every process on the
  machine: a same-user process could learn the path, create an NTFS hardlink there pointing at a file it wanted
  overwritten, and `Out-File` would write through that link with administrator rights. The path being unguessable did
  not help, because it was not guessed, it was read. The write now opens with `FileMode.CreateNew`, so a hardlink —
  which means the path already exists — fails the open and nothing is written.

- **The first telemetry tick could raise a UAC prompt on a machine with no Acer service.** `GetTelemetryAsync` exists
  to keep the poll from starting the elevated worker and had no call sites; the poll called `GetMonitorDataAsync`,
  which resolves through `ResolveAsync` and starts the worker. The method is on `IHardwareController` now, so a caller
  cannot reach the wrong one by accident.

- **The worker pipe answered two callers at once.** `WmiWorkerClient.SendAsync` wrote a frame and read a frame with no
  mutual exclusion, and the fan curve steps on its own thread while the telemetry timer ticks on the UI thread, so
  reader A could take the header and reader B take A's payload as its own header, decoding an arbitrary length. One
  exchange at a time now, gated inside the client.

- **A fixed fan speed could outlive the loop that owned it.** `RestoreFansToAutoAsync` called `_curveLoop.Stop()`,
  which signals but does not wait, so a step already past the mode check could reach the write gate after the hand-back
  wrote Auto and put a fixed speed back over the firmware's own control with no loop left to correct it. The hand-back
  now sets a `_handingBackFans` flag before the stop, waits with `StopAndWait(1 s)`, and `WriteFanPercentAsync`
  re-checks the flag inside the gate. `SetFanModeAsync(Custom)` also confirmed a write by reading the mode back and
  comparing it to Custom; on firmware that accepts the mode and ignores the speed, a refused speed looked applied, so
  it now reads the fan percentage back and confirms on the value.

- **A dead temperature sensor left the fans at the last speed the curve wrote.** Nothing was left to change them. The
  loop hands them back to the firmware once, and only after a reading has actually been seen — a machine that has just
  started has no reading yet, and handing back then would take the fans out of the mode the user picked.

- **One failed WMI moment disabled the battery limit and CoolBoost for the rest of the session.** `EnsureBattery` and
  `EnsureApge` set their "lookup done" flag before the lookup, so a throw from `scope.Connect()` left the flag set and
  every later call returned null. The flag is now set only after an enumeration finishes, which is the only thing that
  is an answer, and the catch blocks dispose the cached COM instance they clear.

- **Lifetimes that were never closed.** `CpuPowerService` and `WindowsHardwareMonitor` are `IDisposable` and were never
  disposed, and the first one's `Dispose` is what kills a `powercfg.exe` that did not exit inside its timeout — without
  it the child outlived the app and every later boost write stayed blocked behind it. The NitroSense watcher was never
  disposed, and `App.DisposeHost` nested that teardown inside the key-listener branch, so a machine whose listener was
  null left a 400 ms foreground poll running with no owner. `MainWindow` subscribed to `OsdChanged` with an anonymous
  lambda and never unsubscribed, keeping the whole visual tree reachable after the window closed; the signature link
  leaked a `Process` handle per click; `Dispatcher.UIThread.UnhandledException` was never unsubscribed, pinning `App`
  for the life of the process; and the tray icon was disposed but left in the collection that still held it. The Nitro
  key listener dropped its `ManagementEventWatcher` when `Start()` threw, skipped `Dispose()` when `Stop()` threw, and
  never disposed `e.NewEvent` — a per-event leak, at 400 ms. An `AcerWmiProbe` abandoned on timeout was also left
  unobserved, so a provider that failed afterwards surfaced as an unobserved task exception.

- **The diagnostics bundle carried the Windows user name into a public issue.** The scrubbing ran on one line and the
  same path was written unscrubbed on the next. The archive is scrubbed as a whole now.

- **A power cut during an update could leave an executable of the right length and zeroed content.** The updater copied
  the new binary with `File.Copy`, which returns as soon as the copy is queued in the write cache, then renamed it over
  the live `NitroLite.exe`; a cut between the two leaves a file that cannot start, so the repair pass that would
  restore the `.old` copy never runs. The copy goes through `AtomicFile.CopyDurable` now — write-through plus
  `Flush(flushToDisk: true)` before the rename, the same discipline `AtomicFile.WriteAllText` already used.

- **The safety copies overwrote each other.** The pre-restore copy used a fixed `.pre-restore` name, so the second
  restore — the ordinary reaction to a first one the user regretted — destroyed the settings they actually had; the
  name carries a UTC stamp now. The RGB presets were replaced by a restore with no safety copy at all, so a restore
  taken on another machine destroyed every custom preset, and the RGB quarantine moved a corrupt file to a fixed `.bad`
  name with `overwrite: true`, so the second quarantine destroyed the first — and by then only — copy. Both are
  stamped. The debloat baseline was written before the completeness check that can abort the operation, which left an
  incomplete file that the next attempt accepted as a valid backup and never revisited; the check runs before the
  write. A diagnostics export that failed mid-write left a truncated zip with a plausible name for the user to attach to
  a bug report, and is deleted on failure now — but only when this call created it, because `FileMode.CreateNew` throws
  when the name is taken and deleting then would destroy the archive `CreateNew` exists to protect.
  `AppLog.RotateIfNeeded` documented "returns true when the rotation failed" and returned false on every path, so the
  caller's guard was dead code and a log that could not be rotated grew without bound.

- **A failed log write could dispose the writer another thread was inside.** `AppLog.Write` called `DropWriter()`
  outside the lock, and the catch runs after the lock block unwinds, so this cannot deadlock. `ReadStateAsync` held
  `_suppressWrite` across eight awaits, so a click that landed during them was discarded by the setters and then
  reverted by a value the read had already fetched — the card moved back under the user's finger; every read happens
  first now and the values are applied afterwards with no await between them. `Dispose` disposed `_writeGate` after a
  bounded `StopAndWait`, so a step stuck in a WMI call could still be inside the gate and its `Release` would throw
  `ObjectDisposedException` out of a `finally` on a background thread; the gate is no longer disposed, which a
  `SemaphoreSlim` only needs when `AvailableWaitHandle` was used.

- **A failed publish took the last good package with it.** `publish-release.ps1` cleared every `NitroLite*` entry in
  `artifacts/` before it started building, so a publish that failed — as it does on a host without the pinned runtime
  the ILLink task itself needs — left the folder with nothing. The up-front delete clears only the staging directories
  now, and the previous zip is removed just before `Compress-Archive`, once everything that can fail has succeeded.

## [1.2.8] - 2026-11-19

An AN16-61 that detected nothing — three refusals stacked in front of its hardware, and a warning every second
that hid the reason. The refusals are gone, and the one that remains now says which it is. Beside that: a
keyboard that follows the processor with ramps the user can shape, a fan curve that applies as it is drawn, and
log lines that read in English whatever the window is showing. 14 commits since 1.2.7.

### Added

- **The keyboard can follow the CPU temperature, and the ramp is yours to shape.** Renamed from "Colour follows
  temperature" to **Temp-Reactive Lighting** and moved next to the saved profiles, the card offers three ready-made
  ramps — **Aurora** (ice blue → mint → amber → red), **Inferno** (amber → orange → red) and **Nebula** (cyan → blue →
  violet → magenta), each painted on its chip so the choice is a look rather than a name — and **Custom**, which opens
  an editor with one row per stop: a temperature slider, a live swatch, a hex box and a delete button. One more button
  adds a stop in the widest gap, coloured as the ramp already is there, so the button changes nothing until the user
  moves it. A first visit to Custom copies the ramp that was active; from then on the ramp belongs to the user, and
  switching between the built-in ramps never overwrites it. A settings file written before the rename keeps its ramp:
  the old names are recognised and rewritten as the new ids, so upgrading does not move anyone to the first ramp. Two
  stops are the minimum, eight the maximum, and the coldest and hottest stops hold their colours past their ends
  instead of going dark or inventing a colour. The mode is an overlay rather than a saved colour: it writes straight
  to the hardware and never touches the stored lighting, so switching it off puts the user's own colour back, and
  picking a colour by hand switches it off. The reading is rounded to 3 °C and a colour is written at most once every
  three seconds, so the embedded controller sees a handful of writes an hour instead of one per telemetry tick. The
  card is not gated on the keyboard capability probe: that
  probe opens a WMI instance which needs elevation and answers "no keyboard" without it, which hid the card on the
  machine it was written for. A keyboard the user has switched off stays off. Eight languages.

### Changed

- **The fan curve applies as it is drawn.** The card had an Apply button, so the shape on screen and the speed on the
  fans could disagree until it was pressed. Moving an anchor now stores the curve and writes it to the embedded
  controller when the drag ends — one file write and one firmware write per gesture rather than one per pixel — and
  the preset chips go through the same path. The button is gone, a hint under the editor says the curve applies
  itself, and a game's own fan rule still owns the fans while it runs: nothing is written behind it.

- **The OSD switch lost its dot and kept its contrast.** The small filled dot beside the label was meant to repeat
  the on state, but at 11 px it read as a bullet in the text, so the accent fill is the only signal now. Hovering a
  switch that is on used to lift the fill towards white, which left the dark label on a washed-out ground; the
  hover now draws an outline in the contrast colour and leaves the fill and the type exactly as legible as they
  were.

- **Changing the language restarts NitroLite.** The catalogues are read through a static and the tray menu, the
  window title and the overlay are built once at startup, so swapping the labels in place left half the shell in the
  old language. The app now starts a replacement copy with `--restart` — which waits for the single-instance slot
  instead of treating the wait as a duplicate launch — and then leaves through the same clean exit the tray uses, so
  the fans are handed back exactly once. If the replacement cannot be started, the app stays open and says so.
- **The mouse wheel no longer edits a closed picker.** Avalonia's `ComboBox` steps its selection on the wheel even
  when the drop-down is shut, so scrolling the settings page past the language or font picker silently changed the
  setting. One tunnel handler on the window now takes the wheel before the control sees it and gives the delta to the
  page, so the page scrolls and the value stays put. An open drop-down keeps the wheel.
- **The support card wears Ko-fi's own button.** The plain framed button is now the blue `Support me on Ko-fi` pill
  people already recognise, with the cup drawn as a `Path` so nothing is fetched at runtime. It keeps the brand blue
  in every theme, which is the one place in the app that ignores the palette on purpose.
- **The support sentence invites instead of instructing.** "If it's useful to you you can buy me a coffee" read like
  an order dressed as a favour. It now says what the project cost, that it stays free and MIT-licensed either way,
  and that a coffee is one way to say thanks while a star or a bug report counts just as much. Rewritten in all
  eight languages.

### Fixed

- **A Nitro AN16-61 with NitroSense working detected nothing.** Three refusals stacked up and each hid the next.
  NitroLite was installed under `C:\WinTools`, where the drive root's inherited `Authenticated Users: Modify` makes
  the executable replaceable by any local account, so the elevated helper was refused as an untrusted location — and
  it was refused *before* the elevation question, which is why restarting the app as administrator changed nothing.
  Acer's service accepted the connection and answered the `VERSION` greeting with nothing at all, which the client
  read as "there is no service" although NitroSense on the same machine talks to it, and NitroSense never sends that
  greeting either. With both backends gone every page stayed empty, and the settings row still said the Acer service
  was in use.

  The folder check now guards only the launch that would *raise* a privilege: an executable started by an
  already-elevated NitroLite inherits a token the process already holds, so refusing it protected nothing and took
  away the one recovery the user had. An unelevated launch from the same folder is refused exactly as before. The
  greeting is a hint rather than a gate: when `VERSION` is not answered the client asks the question it actually
  depends on — one read-only `GET_MONITOR_DATA` — and keeps that answer for the telemetry poll that was going to ask
  it a moment later, so a service that skips the greeting is used and a genuinely silent one is still reported
  unhealthy and backed off. The row that used to say "the Acer service is in use" now names the refusal instead
  (untrusted folder, permission declined, did not start), in the user's language. And the reason a report carries is
  now in the log: the replies to both handshake packets, on one line, once per failure streak.

  The streak itself was broken, which is why the log had a warning every second rather than one: a failed request
  cleared the failure counter on its way out, so every attempt looked like the first and the delay never grew past a
  second. A dropped socket now only clears the *wait* — the counter keeps counting — so a service that accepts and
  says nothing is retried after 1, 2, 4, 8, 16 and then 30 seconds, and it gets one line in the log instead of sixty.
  The hardware report gained a **Backend** row for the same reason: which path answers, and why the other one does
  not, is now part of what a user pastes into an issue instead of something a maintainer reconstructs from a log.

- **A hand-picked colour no longer comes back as "Lights Off (Blackout)".** Changing a colour by hand left the stored
  preset name in the settings file, and the next rebuild of the profile list matched that name and put the preset in
  the box — so the page claimed the keyboard was running a profile it no longer was, sometimes a blackout. A hand
  edit now clears the stored name, selecting the custom entry clears it too, and a rebuild falls back to the preset
  whose colours actually match the file, or to Custom when none does.

- **The factory profiles cannot be deleted.** The app's own profiles and the custom entry are the list's fixed
  points; the delete button is disabled for them rather than firing into a refusal the list would have to explain,
  and only a profile the user saved can be removed.

- **A launch no longer writes a mode the user did not choose.** `BuildReactiveProfileChoices` ended its write guard
  by clearing the flag instead of restoring it, and it runs from the constructor, so the whole window started with
  writes switched on: rebuilding the operating-mode list then wrote its first entry — Quiet — to the embedded
  controller on every launch, and the fan mode and a stray status line followed. The guard is restored now, a
  selection made by a rebuild goes through it, and the fifteen tests that had been failing on those writes pass.

- **The log is English, whatever language the window is in.** A bug report arrived with an English title and a
  Turkish detail under it: the title went through the catalogue, so it followed the window, and the detail was a
  literal written in Turkish. Every log line is now English at the call site — the titles that were `Loc.T` keys are
  the English text, and the details that were Turkish are translated — so a report from a Turkish user reads the
  same as one from an English user. A label that is already a catalogue key (the name of the control a write failed
  on, the title of the dialog that had no owner) goes through the new `Loc.English`, which resolves the English row
  whatever the window is showing, and numbers in a log line are formatted with a dot so the same line reads the same
  in Istanbul and in Berlin. `LogLanguageTests` fails the build if a new `AppLog` call is localized or carries
  Turkish text.

- **One catalogue row was half-translated.** `Nitro key WMI olay izleyicisi connected` had kept a Turkish word in
  the middle of its English text, and the same value sat in all seven files; each now reads in its own language.

- **The temperature card is on the page.** It was written behind the keyboard-lighting capability flag, and that flag
  comes from a WMI probe that opens an instance of `AcerGamingFunction` and needs elevation — without it the probe
  answers "no keyboard" on a machine whose keyboard the write path paints perfectly. On the reference AN16-41 the
  feature existed and could not be found. The card is not gated on the flag any more, and it now sits with the saved
  profiles rather than at the top of the page: it answers the same question they do, and a saved profile is what the
  keyboard falls back to when the mode is switched off.

## [1.2.7] - 2026-11-19

A settings page rebuilt around what people actually change, eight more palettes, seven more typefaces, and a
release that finally ships the trimmed build. 44 commits since 1.2.6.

### Settings, rebuilt

The page had grown a card per feature and a paragraph per card. It now opens with three collapsed sections and
only the controls, and the prose that was worth keeping moved into a `?` next to the heading.

- **Services & Tools** is one card instead of three. The subtitle is gone, the short service name under every
  Acer service is gone, and **System and hardware repair tools** is merged into it rather than sitting beside it
  under its own heading. The card is collapsed by default, so the page no longer opens on a wall of switches.
- **Start-up and integration** is collapsed by default too, and every description under it is gone. The one
  exception is the elevated logon task, which keeps a `(recommended)` note. **Run at Windows startup** is no
  longer a separate row on Windows — **Start in the tray at startup** covers it, and turning the elevated task on
  now turns tray start on with it, so the two can no longer disagree.
- **The Nitro key** moved into the same card. Its three paragraphs are behind the `?`; the row itself shows only
  the launcher state, Enabled or Disabled.
- **Update, diagnostics and backup** is grouped under two captions — *Diagnostics and reports* and *Backup* —
  instead of eight buttons in a row.
- **The Notes card is gone.** It was a scratch pad nobody used. In its place is a **Support** card with a Ko-fi
  button, a GitHub button, and a line saying what the project has cost. Translated into all eight languages.
- **The font picker sits beside the language picker**, and every description under both is deleted. Each font
  name in the list is drawn in its own face, and so is the closed box, so the difference is visible before you
  pick.
- **The window can be resized by dragging.** A grip in the bottom-right corner calls `BeginResizeDrag`, and it
  hides itself when the window is maximised. No layout code changed, so nothing about the footprint moved.

### Palettes

Eight new ones, for fourteen in total. Each is held to the same six contrast floors as the rest, and a test fails
if one ships unreadable.

- **Clean White** — neutral white with a cool grey rule, for a reader who finds Warm Cream too warm.
- **Forest** — deep green ground, moss accent.
- **Neon Street** — near-black with a magenta accent.
- **High Contrast** — black ground, white ink, a 3:1 rule.
- **Neon Sunset** — violet-black, hot-pink accent.
- **Chrome City** — near-black, signal-yellow accent.
- **Dusty Rose** — muted rose paper with a plum accent, the third light palette.
- **Navy** — deep navy with a steel-blue accent.

**Neon Sunset** and **Chrome City** are a nod to two aesthetics rather than to two products: the Miami sunset the
*Vice City* games are drawn in, and the yellow-on-black chrome of the cyberpunk genre. Neither palette is taken
from a game — the colours are NitroLite's own — and NitroLite is not affiliated with Rockstar Games or CD Projekt
Red. The theme card is now a strip of five swatches rather than a large preview, which fits two more palettes on
the page.

### Typefaces

Seven new faces, for eight bundled in total, all SIL OFL 1.1 and all subset to the ranges the eight catalogues
can put on screen:

- **Exo 2** — technical geometric, slightly squared. Latin and Cyrillic.
- **Oxanium** — squared and HUD-like, the lightest file of the set.
- **Rubik** — rounded, low contrast. Latin and Cyrillic.
- **JetBrains Mono** — monospace, drawn for code. Latin and Cyrillic.
- **Rajdhani** — condensed, drawn for a HUD. Latin and Devanagari.
- **Space Grotesk** — retro-futuristic grotesque.
- **Chakra Petch** — squared techno with cut corners.

**Rajdhani is offered to Hindi readers only.** It is the one face in the set drawn for Devanagari, and a reader
who does not have Hindi on screen gains nothing from a condensed HUD face. It appears when the interface language
is Hindi *or* when the Windows display language is Hindi, so a Hindi reader who set the interface to English still
sees it. A reader who has already selected it keeps it in the list after switching away, because a picker whose
selected item is not among its items draws blank.

Every stack still ends in the Devanagari fallbacks and a generic family, so a face without Devanagari falls
through to Nirmala UI for Hindi rather than drawing empty boxes.

### Performance

- **The capability probe runs off the UI thread.** The window opens while SMBIOS, the WMI schema and the model
  profile are still being read; the hardware controls stay in a "scanning" state until it finishes, so nothing can
  be pressed against a half-loaded capability set. `WhenReadyAsync()` gives the tests a deterministic hook instead
  of a `Task.Delay`.
- **The release is trimmed.** `PublishTrimmed=true` with `TrimMode=partial`: the framework is trimmed, while
  Avalonia, `System.Management` and the NitroLite assemblies are copied whole, because the XAML loader and the WMI
  COM interop resolve members by name. That is what takes the exe from 43 MB to 24 MB, and the download from
  44.6 MB to 19.7 MB. The published 1.2.6 asset predated this change; 1.2.7 is the first release that ships it.
- **Linux telemetry reads the sensor again.** `LinuxHwmon` was replaying the values the probe had cached, so a
  temperature that moved after startup never reached the window. It now reads `temp1_input` and the fan node on
  every tick, under the same lock the writer takes.
- **The Linux tick stopped allocating.** The `OrderBy().Select().ToArray()` chain per device and per file is gone,
  and the 64 KB `File.ReadAllBytes` buffer is rented from `ArrayPool<byte>.Shared` at 256 bytes instead.
- **The WMI worker protocol frames through one pooled buffer** instead of three arrays per packet.
- **Telemetry the sample never used is no longer read.** `GetGamingMiscSetting` and `GetGamingFanBehavior` were
  called every tick and thrown away; `AppendFanSpeed` now runs only when there is no tachometer.
- **The NitroSense watcher stops when its switches are off**, instead of polling a process that cannot appear.
- **Brushes are cached.** `HexToBrushConverter` no longer builds a `SolidColorBrush` per colour per binding.
- **The English catalogue is not re-read** on every `SetLanguage`, and the rows that were never translated are
  translated.

### Fixes

- **The fan floor clamps its own output.** A nonsense target — `NaN`, `Infinity`, a negative number — could reach
  the firmware through `ManualFanFloor`; it is now clamped to the `30–100 %` PWM bounds before it leaves.
- **Two startup races closed.** A probe that finished after the window had already been closed, and a second
  probe started while the first was still running, both left state behind.
- **CoolBoost and LCD overdrive are gone from the capability list.** Neither is a feature NitroLite has, and the
  first-run walkthrough was claiming to check for them.
- **The font licence stays out of the package.** `OFL.txt` was being copied into the zip root by the publish
  script; it now travels with the faces it belongs to.
- **The diagnostics libraries a loose publish ships are dropped** — `mscordaccore.dll`, `mscordbi.dll` and
  `Microsoft.DiaSymReader.Native.amd64.dll` were in the package and never loaded.

### Tests

**2652 tests, 2648 of which run by default** (four that change the real system stay opt-in behind
`NITROLITE_ENABLE_LIVE_HARDWARE_TESTS`). New this release:

- **`HardwareMatrixAndChaosTests`** drives five chassis profiles — a fully equipped AN16-41, a Predator
  Helios/Triton, an old Nitro 5 with a single lighting zone and no MUX, a Nitro V 15 with restricted WMI, and an
  unsupported device — through every page and command, and asserts no unhandled exception and a `--` fallback for
  every sensor that is missing.
- **A fake `sysfs` tree** builds `hwmon` (`acer`, `k10temp`, `coretemp`) and `platform_profile` in a temporary
  folder, then covers a missing node, a corrupt sensor file and a read-only `platform_profile`.
- **`ChaosHardwareDecorator`** injects `false`, `TimeoutException`, `0 °C`, `127 °C` and `NaN` through 100
  consecutive telemetry and setting cycles, and the settings, `FanCurve` and `ManualFanFloor` are fed `NaN`,
  `Infinity`, `-100` and `500` to prove they clamp instead of propagating.
- **Suspend and resume**, hundreds of concurrent mode, fan-curve and RGB commands against a live telemetry loop,
  a corrupt `profiles.json`, and a `/sys` tree whose `hwmon` directories renumber while the app is running.
- **`SettingsPageReworkTests`** pins the page this release rebuilt: the collapsed defaults, the merged cards, the
  removed rows, the tooltip that replaced the Nitro key prose, and the support card in all eight catalogues.

### Docs

`README.md` was rewritten for the person who just wants to install it: the download, the demo and the
compatibility table are at the top, a GIF of the app runs under them, and everything technical — the backends,
the elevation prompt, the command line, the architecture, the build, the tests — moved into an **Advanced**
section at the end. `DESIGN.md` records the two new palettes and the new counts.

### Upgrading

Extract the new zip over the folder you already have, or let the in-app updater do it. Settings, game profiles,
RGB profiles, thermal history and battery wear history live in `%LOCALAPPDATA%\NitroLite` and are not touched.
A theme or typeface you had selected keeps working; the two new light palettes and the seven new faces appear in
the pickers on the next launch.

## [1.2.6] - 2026-11-18

The largest release the project has had. The Windows front end was rewritten on Avalonia, the
platform-independent half of the app was extracted into `NitroLite.Core`, a Linux build was added, and the
hardware layer learned to describe laptops it has never seen. All of it is in the download.

### The window is a new window

- **Rewritten on Avalonia.** The WPF front end is retired. One UI code base now runs on Windows and Linux,
  which is what made the Linux build possible at all. The executable is still `NitroLite.exe`, so an existing
  1.2.x install updates in place instead of ending up with two copies.
- **A real theme engine.** `ThemeCatalog` drives every colour from one key set: two light palettes — the
  warm-cream paper theme and **Clean White** — and ten dark ones: `Dark`, **Midnight OLED** (true black),
  **Slate Steel** (cold anthracite), **Amber Console** (warm amber), **Nord Frost** (glacier turquoise),
  **Forest** (deep green, moss accent), **Neon Street** (near-black, magenta accent), **High Contrast**
  (black ground, white ink, a 3:1 rule), **Neon Sunset** (violet-black, hot-pink accent) and **Chrome City**
  (near-black, signal-yellow accent). Settings shows a preview card per theme instead of a list of names.
- **A layout that holds its shape.** Cards, a max-width content column, a navigation rail you can resize, ink
  sliders you can drag by the track, segmented selection controls, and single-click mode cards.
- **Live charts.** The telemetry graph draws as samples arrive, with mode changes marked on the timeline, so a
  temperature spike can be read against the fan curve that caused it.
- **Eight bundled typefaces.** The interface ships its own font stack, so a machine with an unusual default
  font no longer changes the layout. Quicksand is the default; Exo 2, Oxanium, Rubik, JetBrains Mono, Rajdhani,
  Space Grotesk and Chakra Petch travel beside it, and five system faces stay as the escape hatch.
- **Tray parity.** The tray menu carries the same modes, fan presets and lighting shortcuts as the window.
  Returning from the tray no longer rebuilds the window.
- **First-run walkthrough.** Three steps: what the probe found on this machine, which of it is supported, and
  the optional elevated auto-start. Skippable, and it does not come back once finished.
- **Capability-driven UI.** A control the firmware does not support is hidden, or disabled with the reason
  next to it, instead of failing when pressed.
- **Actionable toasts.** A failure says what to do next, and a long message stays on screen long enough to
  read.
- **Diagnostics bundle.** One button collects the log, the settings and the hardware report into a folder to
  attach to an issue.
- **Game Profiles page.** Per-game operating mode, CPU boost and fan curve, applied the moment the game
  starts, with a scan for installed games and a manual `.exe` picker.

### Typefaces and palettes

- **Seven new faces, all SIL OFL 1.1 and all inside the executable.** **Exo 2** (technical geometric,
  Cyrillic), **Oxanium** (squared, the lightest file of the set), **Rubik** (rounded, Cyrillic),
  **JetBrains Mono** (monospace, Cyrillic), **Rajdhani** (condensed HUD, Devanagari), **Space Grotesk**
  (retro-futuristic grotesque) and **Chakra Petch** (squared techno, cut corners). Each ships as three static
  instances — Regular, SemiBold, Bold — because Avalonia 11 exposes no variation axis and would otherwise draw
  every weight at the file's default.
- **Rajdhani is offered to Hindi readers only.** It is the one face drawn for Devanagari, and a reader without
  Hindi on screen gains nothing from a condensed HUD face. It appears when the interface language is Hindi *or*
  when the display language is Hindi, so a Hindi reader who set the interface to English still sees it. A reader
  who has already selected it keeps it in the list after switching away, because a picker whose selected item is
  not among its items draws blank.
- **Nothing renders as tofu.** Every stack ends in the Devanagari fallbacks and a generic family, so a face
  without Devanagari falls through to Nirmala UI for Hindi instead of drawing empty boxes. Verified by rendering
  the Hindi interface in each face.
- **The files were subset, not shipped whole.** Each face was cut to the ranges the eight catalogues can put on
  screen — Latin, Latin Extended, Cyrillic, Devanagari, punctuation, currency, arrows, geometric shapes and
  the emoji presentation selectors — and instanced at three weights. The eight faces together add 2.1 MB to the
  source tree and **926 KB to the published exe**, because single-file compression absorbs most of it.
- **No Reserved Font Name.** Each upstream `OFL.txt` was checked before subsetting, so the cut files legally
  keep their family names. The per-face copyright line and the exact change are in `third-party/<face>/NOTICE.md`.
- **Six new palettes.** **Clean White** (neutral white, cool grey rule), **Forest** (deep green ground, moss
  accent), **Neon Street** (near-black, magenta accent), **High Contrast** (black ground, white ink, a 3:1 rule
  and a saturated accent), **Neon Sunset** (violet-black ground, hot-pink accent) and **Chrome City**
  (near-black ground, signal-yellow accent). Twelve palettes now, two light and ten dark.
- **A nod, not a tie-in.** Neon Sunset and Chrome City are drawn after two aesthetics rather than two products:
  the Miami sunset the *Vice City* games are painted in, and the yellow-on-black chrome of the cyberpunk genre.
  Neither palette is sampled from a game, neither typeface is a game's logo face, and NitroLite is not
  affiliated with Rockstar Games or CD Projekt Red. The colours are the project's own and the fonts are SIL
  OFL 1.1, so nothing here is redistributed under someone else's terms.
- **Every palette is held to the same six contrast floors** — body ink on a card at 4.5:1, a card rule against
  the page at 1.45:1, muted ink at 3:1, the accent against the page at 3:1, and a strong rule stronger than a
  weak one — so a palette cannot ship unreadable. High Contrast clears every floor by a wide margin, and a test
  asserts that too.

### The hardware layer

- **31 model profiles.** Nitro 5, 16 and 17, Nitro V 15 and 16, Predator Helios 300/16/18/Neo, Predator
  Triton — Intel and AMD — each with its sensor byte offsets, reference RPM ceilings and known-broken method
  signatures. `profiles.user.json` adds a model without a new release.
- **Dynamic capability discovery.** A model that is not in the table is probed instead of assumed: the WMI
  schema, the method list and the registry decide what the window offers.
- **Full 4-zone WMI RGB.** The complete firmware sequence, per-zone colour writes, brightness scaling and the
  dynamic effects, routed through the one path that actually holds the colours.
- **MUX polarity corrected.** The GPU-mode value is read the way the firmware means it, and the row is honest
  about the third mode and the restart it needs.
- **CoolBoost, LCD Overdrive and WinKey lock** are exposed where the firmware reports them.
- **Battery charge limit detection through Acer Care Center**, for machines whose firmware has no
  `WMID_GUID5`.
- **Fan behaviour decoding and the GPU fan bitmap**, so a fan that reports `0` is reported as missing rather
  than as stopped.
- **Privacy-safe hardware report.** Model, BIOS, service states and capabilities only — no serial number, user
  name, file path or log content. Every line goes through the shared redactor, and the same report is
  available from `--hardware-report`.

### The Nitro key

- The laptop's own Nitro key now opens and focuses NitroLite.
- Raw Input is the fallback when the ACPI event class says nothing, and the APGE WMI class is discovered on
  the AN16-41 specifically.
- The ACPI event class is polled, and the key is answered through NitroSense when that is the only path the
  firmware offers.
- NitroSense is swept for a few seconds after the key, and the real NitroSense processes are closed rather
  than left half-started behind the window.
- The key no longer opens NitroSense while NitroLite is closed.

### Keyboard lighting

- Every lighting change is applied, and the change is no longer announced with a toast.
- The backlight-off state is remembered across restarts, and the zones are drawn black while the lights are
  off instead of showing the last colour.
- A colour set by hand marks the profile as **Custom** instead of pretending a preset is selected.
- The shipped reds read as red on the keyboard, and a keyboard left on the old red is migrated to `#FF0000`
  once.

### Fans and power

- The manual fan sliders are held to the thermal floor, and the fans are handed back to the firmware before
  the app exits.
- A hidden window is no longer polled, and the reads that remain are hardened against a device that answers
  late.
- A null power scheme during early boot no longer crashes the app.

### Security

- The WMI worker is authenticated by process id, and its task definition is kept off the disk.
- The worker pipe's integrity label was lowered so the unelevated window can connect to it.
- The elevated auto-start is offered after the first zone colour write, not at launch.

### Data

- Every save is durable: a settings write is flushed before the app reports success.
- The tray return no longer rebuilds the window, so nothing is re-read from disk on the way back.

### Translations

- Every Turkish string that reached the log or the interface is wrapped in `Loc.T()` and carried by all eight
  catalogues.
- 162 catalogue entries that still held Turkish were translated, and the machine-translated ones were
  corrected.
- `BackupService` interpolation became `string.Format`, so a translated template with a placeholder no longer
  prints the placeholder.
- The RGB preset picker shows the translated name of a built-in preset instead of its Turkish identity.

### Linux (experimental)

- **`NitroLite.Linux`** talks to the kernel's own `acer-wmi` driver and to Linuwu-Sense. Nothing is
  reverse-engineered and nothing runs as root.
- Temperatures, fan RPM and the fan curve from `hwmon`; operating modes from
  `/sys/firmware/acpi/platform_profile`; fan speed, CoolBoost, LCD overdrive, backlight timeout and 4-zone RGB
  from Linuwu-Sense; the 80 % charge limit from `charge_control_end_threshold`.
- Keyboard lighting through the OpenRGB SDK on `127.0.0.1:6742` when the kernel exposes no RGB node.
- Tray background mode, game detection from `/proc`, MUX, School Mode, RGB profiles and the hardware report.
- `install.sh` / `uninstall.sh`, a desktop entry, a udev rule that grants the seat user an ACL on exactly the
  Acer attributes, and a `ubuntu-latest` CI job that builds the tarball.

### Performance

Measured on the AN16-41 with the published single-file build, before and after this pass.

- **The Linux telemetry tick stopped allocating.** `LinuxHwmon` reads the `hwmon` tree through spans and a
  reused device list instead of `OrderBy().Select().ToArray()` per tick, and `RealSysfsFileSystem` opens its
  files with a one-byte buffer. A tick against a real `/sys` went from **19,232 to 6,656 bytes allocated**.
- **Switching language stopped re-reading the catalogue.** `Loc` caches each parsed catalogue, so a language
  change costs **88 bytes instead of 657,804**.
- **The WMI worker frames through one pooled buffer.** The length prefix, the payload and the read buffer are
  rented from `ArrayPool` rather than allocated per message: a write went from **432 to 168 bytes**, a read
  from **896 to 704**. The wire format is unchanged.
- **The lighting page stopped rebuilding brushes.** `HexToBrushConverter` keeps a bounded cache of 256
  brushes, so a colour that has been drawn once is not parsed and allocated again.
- **The capability probe runs off the window's critical path.** The window opens while the WMI/SMBIOS probe is
  still running, and the hardware controls stay in a "scanning" state until it lands. `WhenReadyAsync()`
  exposes the probe to tests, so none of them need a `Task.Delay`.
- **The fan floor clamps its own output.** `ManualFanFloor.EffectivePercent` now returns a value in `0..100`
  even when the caller hands it a nonsense target, so nothing out of range can reach the firmware.

### Tests

- **2628 tests**, up from 1826.
- A five-chassis matrix — AN16-41, Predator Helios/Triton, an old Nitro 5, a Nitro V 15 with restricted WMI,
  and an unsupported device — drives every page and command and asserts no unhandled exception and a `--`
  fallback for every missing sensor.
- A fake `sysfs`/`hwmon` tree in a temporary folder covers the Linux reader and writer, including a missing
  node, a corrupt sensor file and a read-only `platform_profile`.
- A chaos backend injects `false`, `TimeoutException`, `0 °C`, `127 °C` and `NaN` through 100 consecutive
  telemetry and setting cycles.
- `AppSettings.Normalize()`, `FanCurve` and `ManualFanFloor` are fed `NaN`, `Infinity`, `-100` and `500` and
  must clamp to a safe range.
- URL opening is injectable, so a test no longer launches a browser.
- A probe stress suite covers a slow WMI answer, a missing sensor and a window opened and closed mid-probe.
- Allocation tests pin the Linux telemetry tick, the language switch and the WMI worker framing to their
  measured budgets, so a regression shows up as a failing test rather than as a slower app.
- A completeness test asserts that all eight catalogues hold the same 1664 keys and that no English row still
  carries Turkish letters.
- A chaos suite covers suspend and resume, 254 concurrent commands against a live telemetry loop, a corrupt
  `profiles.user.json`, an atomic write that leaves no `.tmp` behind, and a `/sys` tree whose `hwmon` indices
  are renumbered underneath the reader.
- The typeface catalogue is pinned: thirteen faces, the Devanagari face offered only to a Hindi reader
  (interface language or display language), the face in effect staying in the list after the reader leaves its
  script, and every bundled face's three files present on disk.
- The palette suite runs every contrast floor against all twelve palettes, asserts that no two palettes are
  visually identical, and asserts that High Contrast clears each floor by a wide margin.

### Packaging

- The Scoop manifest is rewritten from the package on every release, and the WinGet manifest for this version is
  in `packaging/winget/manifests/c/canerztk8/NitroLite/1.2.6/` with the published SHA-256.
- `scripts/screenshot.ps1` captures the Avalonia pages, and it no longer needs the user's own NitroLite to be
  closed: it asks for a copy that owns no single-instance slot and runs it against a throwaway data folder.

### Upgrading

Extract the new zip over the folder you already have, or let the in-app updater do it. Settings, game
profiles, RGB profiles, thermal history and battery wear history live in `%LOCALAPPDATA%\NitroLite` and are
not touched. The WPF build's files next to the exe are copied there on first launch.
