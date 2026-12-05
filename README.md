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
  Your monitor's brightness follows the light in your room, read by a small sensor on top of the screen.<br>
  It learns what you like, and makes movies easier to watch.
</p>

<p align="center">
  <a href="../../releases/latest"><b>⬇️ Download</b></a> ·
  <a href="#-features">Features</a> ·
  <a href="#-what-you-need">What you need</a> ·
  <a href="#-build-the-sensor">Build the sensor</a> ·
  <a href="#-install">Install</a> ·
  <a href="#-troubleshooting">Troubleshooting</a>
</p>

<p align="center">
  <img src="docs/screenshots/app.png" alt="The main window and the settings" width="820">
</p>

## ✨ Features

- 💡 **Follows the room:** when the room gets darker or brighter, the screen does too, smoothly.
- 🧠 **Learns from you:** set the brightness you want and leave it for a few seconds. Next time the room has that light, you get that brightness.
- 🌓 **Contrast too:** learned the same way, if your monitor allows it.
- 🎬 **Movie mode:** while a video plays, the picture gets a little brighter, dark scenes are easier to see in a bright room, and colors are more vivid. It goes back to normal when you stop.
- 🌙 **Night colors:** warmer, softer colors after sunset.
- 🔐 **From the start:** it already works on the Windows sign-in screen.
- 🎚️ **Adjustable:** how fast it reacts, the brightness range, and each part of movie mode and night colors.
- 🌍 **Languages:** English and Persian.

## 📋 Requirements

- Windows 10 (version 2004 or newer) or Windows 11, 64-bit.
- A monitor with **DDC/CI** turned on. Most external monitors have it; look for it in the monitor's own menu.
- The light sensor, which you build from two small boards. See below.
- Optional: an NVIDIA graphics card, for the more vivid colors in movie mode. Everything else works on any card.

## 🛒 What you need

| Part | Notes |
| --- | --- |
| **ESP8266 board** | A NodeMCU (v2 or v3) or a Wemos D1 mini. The D1 mini is smaller and easier to hide. |
| **VEML7700 light sensor** | A small module: Adafruit VEML7700, or a generic "VEML7700" or "CJMCU-7700" board. Not the VEML6070 or VEML6075, which are UV sensors. |
| **4 jumper wires** | Female to female, 10 to 20 cm. |
| **USB cable** | It must carry data, not only charge. Micro-USB or USB-C, whichever your board has, long enough to reach the top of the monitor. |
| **Tape or a small case** | To hold the sensor on the monitor. |

Both boards are cheap and easy to find in electronics shops. You also need a PC with the free [Arduino IDE](https://www.arduino.cc/en/software), once, to put the firmware on the board.

## 🔧 Build the sensor

### 1. Solder the pins

If the boards came with loose pin headers, solder them on first. On the sensor, the four pins VIN, GND, SDA and SCL are enough.

### 2. Connect the wires

Do this with the board unplugged.

| Sensor pin | ESP8266 pin |
| --- | --- |
| VIN | 3V3 (on some boards: 3V) |
| GND | GND (G on the D1 mini) |
| SDA | D2 |
| SCL | D1 |

Use the 3.3 V pin, not 5V: some generic sensor modules only take 3.3 V. Short wires work best.

### 3. Set up the Arduino IDE

1. Install the [Arduino IDE](https://www.arduino.cc/en/software) and open it.
2. Open **File → Preferences**. In **Additional boards manager URLs**, paste:
   ```
   https://arduino.esp8266.com/stable/package_esp8266com_index.json
   ```
3. Open **Tools → Board → Boards Manager**, search for **esp8266**, and install **esp8266 by ESP8266 Community**.
4. Open **Tools → Manage Libraries**, search for **Adafruit VEML7700**, and install it. When it asks about the other libraries it needs, choose **Install all**.

### 4. Plug in the board

Connect the board to the PC. In **Device Manager → Ports (COM & LPT)** a new port should appear, for example `USB-SERIAL CH340 (COM5)` or `Silicon Labs CP210x (COM5)`.

- Nothing appears: try another cable. Many cables only charge.
- It shows up as an unknown device: install the driver for the USB chip on your board, from the chip maker (CH340: WCH; CP2102: Silicon Labs).

### 5. Upload the firmware

1. Download this project: the green **Code** button → **Download ZIP**, then unzip it.
2. In the Arduino IDE, open `sketches/veml7700_v2/veml7700_v2.ino`.
3. **Tools → Board → esp8266**: choose **NodeMCU 1.0 (ESP-12E Module)**, or **LOLIN(WEMOS) D1 R2 & mini** for a D1 mini.
4. **Tools → Port**: choose the board's COM port.
5. Click **Upload** (the arrow button) and wait for "Done uploading".

If the upload stops at "Connecting...", hold the board's **FLASH** button until it starts writing.

### 6. Test it

Open **Tools → Serial Monitor** and set the speed to **115200 baud**. You should see a few lines per second starting with `$V1,`. Cover the sensor with your finger and the numbers drop.

If there are no lines, or the sensor isn't found:

1. Unplug the board and check the four wires, especially SDA and SCL.
2. Upload `sketches/i2c_scanner/i2c_scanner.ino` the same way. In the Serial Monitor it should print `Device found at 0x10`. If it finds nothing, the wiring is wrong.
3. Upload `veml7700_v2` again when the scanner finds the sensor.

**Close the Serial Monitor when you're done.** Only one program can use the port at a time.

### 7. Mount it

Put the sensor on top of the monitor, facing the room, the same way you face. It should see the light that reaches your eyes.

- Keep it out of the light coming from the screen itself.
- Keep it out of a lamp's direct beam.
- Run the cable behind the monitor and leave the board plugged into the PC.

The board needs no settings. WiFi is off, and nothing is saved on it. It sends checked readings over USB; the format is in [PROTOCOL.md](PROTOCOL.md).

## 📦 Install

1. Download `AutoBrightness-Setup-x.y.z.exe` from the [latest release](../../releases/latest).
2. Run it. Pick your city for the night colors. If it's not in the list, type its latitude and longitude, or keep the first option to use your Windows time zone.
3. Make sure the sensor is plugged in.

Open the app from the tray icon. If the sensor works, you'll see the room's light in lux at the top of the window, and **Settings → Sensor** says **Connected**.

The installer has everything it needs, including .NET and Python. It adds a Windows service called `AutoBrightness` and starts the app when you sign in.

## 🧭 Usage

- **Tray icon:** click it to open the window. The sun in the icon fills up with the brightness. A small play badge means movie mode is on.
- **Top switch:** automatic on or off.
- **Sliders:** set brightness and contrast yourself. Keep a change for a few seconds and it's learned.
- **Brightness keys:** each press moves the monitor 2% (change it in **Settings → Response**), and Windows' own brightness bar follows.
- **Your curve:** what it has learned so far.
- **Teach:** add points on purpose.
- **Settings:** everything else, in folded sections.

The light readings can be off a little from sensor to sensor. If you have a light meter, match it with **Settings → Sensor → Lux correction**.

Your data stays on your PC. Nothing is sent over the network.

| Where | What |
| --- | --- |
| `%ProgramData%\AutoBrightness` | Learned points, settings and logs |
| `%LocalAppData%\AutoBrightness\place.bin` | Your location, rounded to whole degrees and encrypted for your Windows account |

To uninstall, remove **Auto Brightness** in Windows **Installed apps**. Your learned points stay in `%ProgramData%\AutoBrightness` in case you install it again; delete that folder if you don't want them.

### Updating the firmware later

The app keeps the sensor's port open. To upload new firmware, ask it to let go of the port for two minutes, then upload as in step 5:

```powershell
Add-Content "$env:ProgramData\AutoBrightness\cmd\cmd.txt" "release 120"
```

## 🩺 Troubleshooting

- **"Sensor not found":** check the cable carries data and the firmware is on the board (step 6). Close the Arduino Serial Monitor if it's open. The log at `%ProgramData%\AutoBrightness\autobright.log` lists the ports it tried.
- **The brightness doesn't change:** turn on DDC/CI in the monitor's menu. Close other brightness apps; they fight over the monitor.
- **A change jumps back right after install, sign-in or wake:** for the first 30 seconds the app ignores outside changes, because Windows puts back its own value then. Try again after that.

## 🧱 Build from source

```powershell
./installer/build.ps1    # makes installer\out\AutoBrightness-Setup-<version>.exe
python tools/autobright.py --selftest
```

You need the .NET 10 SDK and Inno Setup 6. The build downloads Python (embeddable package) and pyserial and checks them against fixed SHA-256 hashes.

| Folder | What's in it |
| --- | --- |
| `app` | The tray app and window |
| `tools` | The engine: sensor, learning, monitor control |
| `service` | The Windows service that runs the engine |
| `sketches` | The ESP8266 firmware |
| `installer` | The installer |

## 📄 License

[MIT](LICENSE)
