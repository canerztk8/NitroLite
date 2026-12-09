# Linux capture

Record a Linux laptop once, then work on NitroLite's Linux build from any machine — Windows included.

## 1. On the Linux laptop (once)

```bash
sh nitrolite-capture.sh
```

It writes `nitrolite-capture-<date>.txt` in the current folder. If that file cannot be written, the script says so and
exits with a non-zero code instead of reporting success. The script is read-only: it writes nothing to `/sys`, needs
no root and installs nothing. It records every `/sys` and `/proc` file the Linux backend reads, which of them the
user may write, and the output of `busctl`, `powerprofilesctl` and `nvidia-smi` exactly as the app calls them. It does
not record serial numbers, the machine UUID, MAC addresses, the host name, the user name or the home folder. The DMI
serial and UUID files are never read; the input device list leaves out its `Uniq=` and `Phys=` lines; and the name of
a USB or Bluetooth device, which a user can rename, is written as `<USB device, name left out>` or `<Bluetooth device,
name left out>` in the `HID_NAME=` line of the device's uevent and in the `N: Name=` line of the input device list
(`i8042` and I2C devices keep their names). NitroLite's own capture (Settings, Send Linux info) writes the same
placeholders. The finished file has the home folder written as `/home/<user>` and a host or user name replaced where
it stands as a word of its own in an output. Nothing else is rewritten: a user called `acer` does not change
`/sys/module/acer_wmi`, and a machine called `ubuntu` leaves `ID=ubuntu` as it is.

## 2. Anywhere else

Open the Linux window, driven by the recorded machine:

```bash
dotnet run --project NitroLite.Desktop -f net10.0 -- --linux-capture path/to/nitrolite-capture.txt
```

The window gets its own data folder (`<capture>.data` next to the file), so it never touches the settings of an
installed NitroLite, and it runs beside one. Writes go to the in-memory copy: switching the mode changes the replayed
power-profile daemon, and nothing reaches the machine you are on.

Or use it in a test:

```csharp
var capture = LinuxCapture.LoadFile(path);
var caps = new LinuxCapabilityProbe(capture.FileSystem, catalog, capture.PowerProfiles, capture.ReadBytes).Probe();
```

`samples/an16-41-ubuntu-26.04.txt` is a real capture of an AN16-41 on Ubuntu 26.04.1, kernel 7.0.0-44, taken with
`nitrolite-capture.sh`. Its note says what was removed from it by hand afterwards: the `HID_UNIQ`, `HID_PHYS`,
`MODALIAS` and `P: Phys=` lines. It was recorded before the script started leaving out the names of USB and Bluetooth
devices, so its `N: Name=` lines still carry the product names of the owner's own USB peripherals. That is the owner's
data and it stays as it is: the published sample is not rewritten after the fact. Captures taken with the current
script carry a placeholder in those lines instead — `N: Name="<USB device, name left out>"` or
`N: Name="<Bluetooth device, name left out>"` — and a capture that leaves the machine has to be in that shape.
