<p align="center">
  <img src="docs/header.svg" alt="Auto Brightness" width="100%">
</p>

<p align="center">
  <a href="../../releases/latest"><img src="https://img.shields.io/github/v/release/phoseinq/auto-brightness?style=flat-square&color=F0922F" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?style=flat-square&logo=windows&logoColor=white" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/sensor-VEML7700%20%2B%20ESP8266-2DB467?style=flat-square" alt="Sensor: VEML7700 + ESP8266">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/phoseinq/auto-brightness?style=flat-square&color=ffc400" alt="License"></a>
</p>

<p align="center">
  A Windows tray app that sets your monitor's brightness from a <b>real light sensor</b>,<br>
  learns the brightness you like for each light level, and makes movies look better.
</p>

<p align="center">
  <a href="../../releases/latest"><b>⬇️ Download</b></a> ·
  <a href="#-features">Features</a> ·
  <a href="#-hardware">Hardware</a> ·
  <a href="#-install">Install</a> ·
  <a href="#-troubleshooting">Troubleshooting</a>
</p>

<p align="center">
  <img src="docs/screenshots/app.png" alt="The main window and the settings" width="820">
</p>

## ✨ Features

- 💡 **Follows the room light:** a VEML7700 sensor on top of the monitor, read several times a second. The monitor follows smoothly over DDC/CI.
- 🧠 **Learns from you:** change the brightness and keep it for a few seconds, and that becomes a point on your curve. The first week learns faster.
- 🌓 **Contrast too:** learned the same way, if the monitor reports it.
- 🎬 **Movie mode:** for fullscreen apps, or the app in front playing sound. A bit brighter, blacks stay black, shadows lifted by the room light so night scenes show in daylight, and more vivid colors on NVIDIA cards. Everything goes back when it ends.
- 🌙 **Night colors:** a warmer white after sunset. Sunrise and sunset are worked out on your PC.
- 🔐 **Before you sign in:** a Windows service keeps it working on the sign-in screen.
- 🎚️ **Adjustable:** response speed, brightness range, night warmth, and each part of movie mode.
- 🌍 **Languages:** English and Persian (right to left).

## 📋 Requirements

- Windows 10 version 2004 or newer, x64.
- A monitor with DDC/CI turned on (most external monitors; it's in the monitor's own menu).
- The sensor: an ESP8266 board and a VEML7700 module, see [Hardware](#-hardware).
- Optional: an NVIDIA card, for more vivid colors in movies. The rest works on any card.

## 🛒 Hardware

| Part | What to buy |
| --- | --- |
| ESP8266 board | NodeMCU (v2 or v3) or Wemos D1 mini. Any USB chip works: CH340, CP2102 or FTDI. The D1 mini is smaller and easier to hide. |
| VEML7700 module | Adafruit VEML7700 (#4162), or a generic "VEML7700" / "CJMCU-7700" board. Not the VEML6070 or VEML6075: those are UV sensors. |
| 4 jumper wires | Female to female (Dupont), 10–20 cm. |
| USB cable | One that carries data, not a charge-only cable. Long enough to reach the top of the monitor. |
| Mounting | Double-sided tape or a small case. |

Both boards are cheap and sold in most electronics shops. If a board comes without pin headers, solder them on first (4 pins on the sensor are enough).

## 🔧 Build the sensor

**1. Wire it**, with the board unplugged:

| VEML7700 | ESP8266 |
| --- | --- |
| VIN | 3V3 |
| GND | GND |
| SDA | D2 (GPIO4) |
| SCL | D1 (GPIO5) |

Use the 3V3 pin, not 5V. Keep the wires short.

**2. Flash the firmware** once, with the Arduino IDE:

1. Boards Manager: install **esp8266** by ESP8266 Community.
2. Library Manager: install **Adafruit VEML7700**, with the libraries it asks for.
3. Open `sketches/veml7700_v2/veml7700_v2.ino`, choose **NodeMCU 1.0 (ESP-12E Module)** or **LOLIN(WEMOS) D1 mini**, choose the board's COM port, and upload.

**3. Check it:** open the Serial Monitor at 115200 baud. Lines starting with `$V1,` a few times a second mean it works. If not, upload `sketches/i2c_scanner`: the sensor should show up at `0x10`. If it doesn't, check SDA and SCL.

**4. Mount it** on top of the monitor, facing the room (the way you face), so it sees the light that reaches your eyes. Keep it out of the screen's own light and out of a lamp's direct beam.

**5. Close the Serial Monitor** (only one program can use the port) and leave the board plugged in.

The board sends checked frames over USB at 115200 baud ([PROTOCOL.md](PROTOCOL.md)). WiFi stays off and nothing is written to its flash. The app finds the board by itself.

## 📦 Install

1. Download `AutoBrightness-Setup-x.y.z.exe` from the [latest release](../../releases/latest).
2. Run it and pick your city for the night colors. Not in the list: type the latitude and longitude, or leave the first option to use your Windows time zone and region.
3. Plug in the sensor.

The installer includes .NET and a private Python for the engine. It adds the `AutoBrightness` service and starts the tray app when you sign in.

## 🧭 Usage

Click the tray icon to open the app. The switch at the top turns automatic mode on and off, the two sliders set brightness and contrast, and the curve shows what it has learned. **Teach** lets you add points on purpose; **Settings** has everything else, in folded sections.

The tray icon shows the brightness as a filled sun, with a small play badge while movie mode is on.

| Where | What |
| --- | --- |
| `%ProgramData%\AutoBrightness` | Learned points, settings and logs (`autobright.log`, `service.log`) |
| `%LocalAppData%\AutoBrightness\place.bin` | Your location: whole degrees only, encrypted for your Windows account |

Nothing is sent over the network.

To uninstall, remove the app from Windows **Installed apps**. Your learned points stay in `%ProgramData%\AutoBrightness` for a later install; delete that folder to remove them.

## 🩺 Troubleshooting

- **"Sensor not found":** use a USB cable that carries data, and check the firmware is on the board (step 3 above). The log lists the ports it tried.
- **The brightness doesn't change:** turn on DDC/CI in the monitor's menu. Close other brightness apps; they fight over it.
- **A change right after install or wake jumps back:** for 30 seconds after it starts, the engine ignores outside changes, because Windows restores its own value at sign-in and wake.

## 🧱 Build from source

```powershell
./installer/build.ps1    # installer\out\AutoBrightness-Setup-<version>.exe
python tools/autobright.py --selftest
```

Needs the .NET 10 SDK and Inno Setup 6. The build downloads the Python embeddable package and pyserial and checks them against pinned SHA-256 hashes.

| Folder | What's in it |
| --- | --- |
| `app` | Tray app and window (Avalonia), GPU colors, movie detection |
| `tools` | The engine: sensor, learning, DDC/CI |
| `service` | The Windows service that runs the engine |
| `sketches` | ESP8266 firmware |
| `installer` | Inno Setup script and build |

## 📄 License

[MIT](LICENSE)
