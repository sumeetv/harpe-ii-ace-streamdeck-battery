# ASUS ROG Harpe II Ace — Stream Deck Battery Tracker (Windows 11)

A lightweight, native **C# / .NET 8** Elgato Stream Deck plugin for Windows 11 that displays the battery level and charging status of your **ASUS ROG Harpe II Ace** mouse on Stream Deck LCD keys — no Armoury Crate required.

## Features
- **2.4 GHz SpeedNova 8K Dongle (`0B05:1AD0`) & Wired USB-C (`0B05:1C69`)** support via direct Windows HID.
- **Sleep-friendly & low-overhead:**
  - Defaults to **5-minute polling** (configurable to `5`, `10`, `15`, or `30` minutes in Stream Deck).
  - **Automatically pauses completely while Windows is sleeping** (`WM_POWERBROADCAST` suspend/resume + Stream Deck `systemDidWakeUp`) — zero background polling or battery drain during PC sleep.
  - Opens the HID device only for the ~5ms read and closes it immediately, staying compatible with mouse sleep, USB selective suspend, and ASUS GearLink.
- **Instant updates when it matters:** Automatically refreshes on **USB cable/dongle plug or unplug** (`WM_DEVICECHANGE`), **Windows wake**, or **pressing the Stream Deck key**.
- **3 crisp SVG LCD key styles:** Circular Ring (default), Battery Icon, or Large Number, with green/amber/red thresholds, charging lightning badge, and a dimmed `SLEEP` state that preserves the last known `%` instead of flashing `0%`.

---

## Installation on Windows 11

### Option 1: One-Click Install from GitHub Releases (No .NET SDK Needed)
1. Open the **[Releases](../../releases)** page (or the latest successful run under **Actions → Build & Package Windows Stream Deck Plugin → `HarpeBattery-win-x64`**).
2. Download **`HarpeBattery.streamDeckPlugin`**.
3. Double-click **`HarpeBattery.streamDeckPlugin`** — Elgato Stream Deck installs it automatically.
4. In the Stream Deck app, find the **ROG Harpe II Ace** category in the right sidebar and drag **Mouse Battery** onto any LCD key.
5. Click the key in the Stream Deck app to configure your **Poll Interval** (`5 / 10 / 15 / 30 min`), **Key Style**, and **Low Warning (%)**.

### Option 2: Build & Install from Source
Prerequisites on Windows 11:
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`winget install Microsoft.DotNet.SDK.8`)
- Elgato Stream Deck software (v6.0+)

```powershell
git clone https://github.com/sumeetv/harpe-ii-ace-streamdeck-battery.git
cd harpe-ii-ace-streamdeck-battery
powershell -ExecutionPolicy Bypass -File .\scripts\install-local.ps1
```

The installer builds a self-contained single-file `HarpeBatteryPlugin.exe`, installs it to `%APPDATA%\Elgato\StreamDeck\Plugins\com.sumeetv.harpebattery.sdPlugin\`, and relaunches Stream Deck.

---

## Diagnostics & Firmware Protocol Tuning (If Needed)

The plugin ships with the standard ASUS ROG HID battery read command (`12 07`, battery at byte `5`, charging flag at byte `10`) and logs diagnostics to:

```text
%LOCALAPPDATA%\HarpeBatteryPlugin\plugin.log
```

If a future Harpe II Ace firmware revision shifts a byte index or uses a different command:

1. Run the included **`HarpeBattery.Probe.exe`** (or `dotnet run --project src/HarpeBattery.Probe -- --watch 5`) while checking the real percentage in ASUS GearLink:
   ```powershell
   .\HarpeBattery.Probe.exe --watch 5
   ```
2. Create an optional override file at **`%LOCALAPPDATA%\HarpeBatteryPlugin\protocol.json`** (no rebuild required):
   ```json
   {
     "VendorId": 2821,
     "DongleProductId": 6864,
     "WiredProductId": 7273,
     "CommandBytes": [18, 7],
     "BatteryByteIndex": 5,
     "ChargingByteIndex": 10,
     "TimeoutMs": 500
   }
   ```
3. Restart Stream Deck to apply the custom offsets.

*(If `12 07` times out on a new firmware, open ASUS GearLink in Chrome/Edge, press `F12` → Console, and hook `HIDDevice.prototype.sendReport` to see the exact command bytes; test them with `HarpeBattery.Probe.exe --raw "<hex bytes>"`.)*
