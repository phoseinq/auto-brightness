# Auto Brightness

Windows tray app that sets your monitor's brightness from a real light sensor: a VEML7700 on an ESP8266 board, plugged in over USB. It learns the brightness you like for each light level, and in movies it makes the picture brighter, deeper and more vivid.

<p align="center">
  <img src="docs/screenshots/en-home.png" width="300" alt="Main window">
  <img src="docs/screenshots/en-settings-open.png" width="300" alt="Settings, Movies & colors">
</p>

## ✨ Features

- 💡 **Follows the room light:** the sensor reads the light several times a second and the monitor follows smoothly over DDC/CI. No webcam, no guessing from the clock.
- 🧠 **Learns from you:** change the brightness (slider, Fn keys, Windows slider) and keep it for a few seconds, and that becomes a point on your curve. The first week learns faster.
- 🌓 **Contrast too:** learned the same way, if the monitor reports it.
- 🔐 **Before you sign in:** a Windows service runs it on the sign-in screen as well.
- 🎬 **Movie mode:** a fullscreen app, or the app in front playing sound, counts as a movie. Then the brightness goes up a little, shadows get lifted by the room light (so night scenes show in daylight) while blacks stay black, highlights get some punch, and NVIDIA Digital Vibrance goes up. Everything goes back when it ends.
- 🌙 **Night colors:** warmer white after sunset, worked out on your PC from your location.
- ⚙️ **Everything adjustable:** response speed, brightness range, night warmth, and each part of movie mode.
- 🌍 **Languages:** English and Persian (right to left).

## 📋 Requirements

- Windows 10 version 2004 or newer, x64.
- A monitor with DDC/CI turned on (most external monitors; check the monitor's own menu).
- The sensor: an ESP8266 board and a VEML7700 module, about four wires; see [Hardware](#-hardware).
- Optional: an NVIDIA card for Digital Vibrance in movies. Night colors and the movie curve work on any card.

## 🛒 Hardware

| Part | What to look for |
| --- | --- |
| ESP8266 board | NodeMCU (v2 or v3) or Wemos D1 mini. Any USB chip works: CH340, CP2102 or FTDI. The D1 mini is smaller and easier to hide on a monitor. |
| VEML7700 light sensor | A breakout module: Adafruit VEML7700 (#4162), or the generic "VEML7700" / "CJMCU-7700" boards. Not the VEML6070 or VEML6075: those are UV sensors. |
| 4 jumper wires | Female to female (Dupont), 10–20 cm, if both boards have pin headers. |
| USB cable | One that carries data (not charge-only), long enough to reach the top of the monitor. Micro-USB or USB-C, whichever the board has. |
| Something to mount it | Double-sided tape, or a small case. |

Both boards are cheap and sold by most electronics shops. If a board comes without pin headers, they have to be soldered on (4 pins on the sensor are enough).

## 🔧 Build the sensor

1. **Wire it** (power off):

   | VEML7700 | ESP8266 |
   | --- | --- |
   | VIN | 3V3 |
   | GND | GND |
   | SDA | D2 (GPIO4) |
   | SCL | D1 (GPIO5) |

   Use 3V3, not 5V/VIN on the ESP side. Keep the wires short.

2. **Flash the firmware** once, with the Arduino IDE:
   1. Boards Manager: install `esp8266` by ESP8266 Community.
   2. Library Manager: install `Adafruit VEML7700` (and the dependencies it asks for).
   3. Open `sketches/veml7700_v2/veml7700_v2.ino`, pick **NodeMCU 1.0 (ESP-12E Module)** (or **LOLIN(WEMOS) D1 mini**) and the board's COM port, and upload.

3. **Check it:** open the Serial Monitor at 115200 baud. Lines like `$V1,3F2A,12,2400,...` a few times a second mean it works. Nothing, or only error flags: upload `sketches/i2c_scanner` and check the sensor shows up at `0x10`; if not, recheck SDA/SCL.

4. **Mount it** on top of the monitor, facing the room (the same way you face), so it sees the light that reaches your eyes. Keep it out of the screen's own light and out of a lamp's direct beam.

5. **Close the Serial Monitor** (only one program can use the port) and leave the board plugged into the PC.

The board sends checked frames over USB serial at 115200 baud ([PROTOCOL.md](PROTOCOL.md)); WiFi stays off and nothing is written to its flash. The app finds it on its own: it uses the first USB-serial port that sends sensor frames.

## 📦 Install

1. Download `AutoBrightness-Setup-x.y.z.exe` from the [latest release](../../releases/latest).
2. Run it. It asks for your city, for the night colors (or type the latitude and longitude; leave it on the first option to use your Windows time zone and region).
3. Plug in the sensor.

The installer includes everything it needs (.NET and a private Python for the engine). It adds the `AutoBrightness` service and starts the tray app when you sign in.

## 🛠️ Usage

Click the tray icon to open the app. The switch at the top turns automatic mode on and off; the two sliders set brightness and contrast, and the curve shows what it has learned. **Teach** lets you set points on purpose; **Settings** has everything else, in folded sections.

The tray icon shows the brightness as a filled sun, with a ▶ badge while movie mode is on.

| Where | What |
| --- | --- |
| `%ProgramData%\AutoBrightness` | learned points, settings, logs (`autobright.log`, `service.log`) |
| `%LocalAppData%\AutoBrightness\place.bin` | your location, rounded to whole degrees and encrypted for your Windows account |

Nothing is sent over the network.

To uninstall, open Windows **Installed apps** and remove the app. Your learned points stay in `%ProgramData%\AutoBrightness` in case you install it again; delete the folder to remove them.

## 🩺 Troubleshooting

- **"Sensor not found":** check the USB cable carries data and the firmware is on the board; the log says which ports were tried.
- **Brightness doesn't change:** turn on DDC/CI in the monitor's menu. Other brightness apps can fight it, so close them.
- **A brightness change right after an install snaps back:** for 30 s after it starts, the engine ignores outside changes (Windows restores its own value after sign-in or wake).

## 🧱 Build

```powershell
./installer/build.ps1            # installer\out\AutoBrightness-Setup-<version>.exe
python tools/autobright.py --selftest
```

Needs the .NET 10 SDK and Inno Setup 6. The build downloads the Python embeddable package and pyserial and checks them against pinned SHA-256 hashes.

| Folder | What |
| --- | --- |
| `app` | tray app and window (Avalonia), GPU colors, movie detection |
| `tools/autobright.py` | the engine: sensor, learning, DDC/CI |
| `service` | Windows service that runs the engine in the console session |
| `sketches` | ESP8266 firmware |
| `installer` | Inno Setup script and build |

## License

[MIT](LICENSE)
