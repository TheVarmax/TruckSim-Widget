<p align="center"><img src="assets/icon.png" width="72" alt="TruckSim Widget logo"></p>

<h1 align="center">TruckSim Widget</h1>

<p align="center"><strong>Know if TrucksBook is still recording before you finish the delivery.</strong></p>
<p align="center">A Windows telemetry overlay for Euro Truck Simulator 2 and American Truck Simulator.</p>

<p align="center">
  <a href="https://github.com/TheVarmax/TruckSim-Widget/releases/latest"><img alt="Download for Windows" src="assets/download-en.svg"></a><a href="https://trucksim.uk/demo"><img alt="Try the browser demo" src="assets/demo-en.svg"></a><br>
  <a href="https://trucksim.uk/"><img alt="Website" src="assets/website-en.svg"></a><a href="README.ua-UA.md"><img alt="Українська" src="assets/language-uk.svg"></a>
</p>

<p align="center"><a href="https://trucksim.uk/demo"><img src="assets/widget-preview.png" width="610" alt="Full mode screenshot showing recording status, route, distance, and speed"></a></p>
<p align="center"><sub>Full layout illustration with example trip data.</sub></p>

## What it does

- **Catch recording issues mid-trip.** See TrucksBook status and get alerts when recording, telemetry, sync, or uploads need attention. TrucksBook still handles the actual recording.
- **See the essentials without switching windows.** Check your cargo, route, distance and speed. Use Full or Minimal mode, or let the widget hide when everything is fine.
- **Keep a trip history.** Review your last five trips for free. Supporter adds unlimited history, deeper stats, CSV/JSON export, HUD Mode, themes, Cloud Sync, and Speed Limiter.

[See all features](#features) · [Compare Free and Supporter](#free-vs-supporter) · [Installation](#getting-started)

## Features

### 📊 TrucksBook monitoring and smart alerts

Know at a glance whether TrucksBook is online and your delivery is being tracked correctly. If the client, telemetry, recording, synchronization, or upload needs attention, the widget makes it visible while the trip is still in progress.

### 📦 Delivery tracking

Keep cargo status, route, distance, and current delivery progress visible in one compact overlay. Active delivery progress is preserved across widget or game restarts when possible.

#### What do REAL and RACE mean?

TrucksBook uses your highest speed on the delivery to set its category.

- **REAL:** Up to 100 km/h (ETS2) or 80 mph (ATS).
- **RACE:** Over 100 and up to 180 km/h (ETS2), or over 80 and up to 112 mph (ATS).

### 🚛 Live telemetry

See essential driving and delivery information at a glance without cluttering your screen:
- Current speed and speed limit
- TrucksBook status and telemetry connection
- Route, distance, and delivery progress
- Cargo and destination details

### 🫥 Auto-hide

Automatically hides or reduces the interface when TrucksBook status is normal and brings it back when attention is needed. Expands smoothly on mouse hover.

### 🎛️ Flexible interface

Choose between **Full** and **Minimal** layouts, adjust opacity and scale, and pin the widget above the game when needed.

### ⚠️ Speed warnings

Set a custom speed warning threshold and receive clear visual indications and optional looping audio alerts when you reach it. With **Auto** on, the warning only runs on an active job with loaded freight.

### 📖 Trip Logbook

Automatically saves completed deliveries locally and lets you review your driving history at any time.

- **Trip details:** Route, cargo, distance, duration, start and completion time, game, and play mode (Singleplayer, Convoy, TruckersMP).
- **Export (Supporter):** Export your trip logbook to CSV and JSON files.
- **Free tier:** Access your 5 most recent trips with essential trip details.
- **Supporter tier:** Unlimited history, extended statistics (speed, fuel consumption, vehicle damage), fines, and data export.

### 🖥️ HUD Mode *(Supporter)*

A sleek, focused overlay mode designed to show only the most essential telemetry data without cluttering the screen.
- Displays core driving metrics without text labels to maximize screen real estate.
- Smooth value animations and dynamic color synchronization with alerts.

### 🎨 Interface customization *(Supporter)*

Personalize the widget to match your setup:
- Four built-in themes: **Classic**, **Midnight**, **Carbon**, and **OLED Black**.
- **Custom UI Mode** to choose which widget sections are displayed.
- Custom accent colors and individual tile color settings.
- Adjustable opacity and interface scale.

### ☁️ Cloud Sync *(Supporter)*

Synchronize supported widget settings between your computers via TruckSim Cloud, with automatic sync, manual upload/download, and conflict resolution.

### 🛡️ Speed Limiter *(Supporter)*

The Speed Limiter applies the brakes when you reach the configured speed threshold (default: **98 km/h in ETS2** and **78 mph in ATS**). Set the widget’s brake key to the same key you use in the game. With the limiter’s own **Auto** switch on, it only works on an active job with loaded freight.

### 🔄 Automatic updates

TruckSim Widget automatically checks for new releases on startup. When an update is available, confirming it installs the new version automatically, safely preserves your settings and Trip Logbook, and restarts the widget.

### 🌍 English and Ukrainian

The interface supports English and Ukrainian, including optional translation of in-game city names.

---

## Free vs Supporter

TruckSim Widget is **free forever**. All core features required to monitor TrucksBook and track deliveries are available to everyone.

Supporter status unlocks additional customization, convenience tools, and extended statistics while directly funding further development.

<p><a href="https://trucksim.uk/donate"><img src="assets/supporter-en.svg" alt="Become a Supporter"></a></p>

| Feature | Free | Supporter |
| --- | :---: | :---: |
| TrucksBook monitoring & alerts | ✅ | ✅ |
| Live telemetry & delivery tracking | ✅ | ✅ |
| Active delivery recovery | ✅ | ✅ |
| Auto-hide | ✅ | ✅ |
| Speed warnings | ✅ | ✅ |
| Automatic updates | ✅ | ✅ |
| English & Ukrainian | ✅ | ✅ |
| Essential trip details | ✅ | ✅ |
| Trip Logbook | Last 5 trips | Unlimited |
| Extended trip statistics | ❌ | ✅ |
| Trip Logbook export (CSV & JSON) | ❌ | ✅ |
| Speed Limiter | ❌ | ✅ |
| HUD Mode | ❌ | ✅ |
| Custom UI Mode & themes | ❌ | ✅ |
| Cloud Sync | ❌ | ✅ |

<details>
<summary>What the Trip Logbook records</summary>

| Available trip data | Free | Supporter |
| --- | :---: | :---: |
| Route | ✅ | ✅ |
| Cargo | ✅ | ✅ |
| Distance | ✅ | ✅ |
| Duration | ✅ | ✅ |
| Started & Completed time | ✅ | ✅ |
| Game & Play Mode (Singleplayer / Convoy / TruckersMP) | ✅ | ✅ |
| Income | ❌ | ✅ |
| Average & Maximum Speed | ❌ | ✅ |
| Fuel Consumed & Average Consumption | ❌ | ✅ |
| Truck, Trailer & Cargo Damage | ❌ | ✅ |
| Truck (Brand & Model) | ❌ | ✅ |
| Fines (Total & Breakdown) | ❌ | ✅ |
| Export to CSV & JSON | ❌ | ✅ |

</details>

---

## Unsupported DLC

TruckSim Widget does not support:

- **Euro Truck Simulator 2:** The **Coaches** DLC.
- **American Truck Simulator:** All **Road Trip** DLC packs, including **Road Trip: Ford**.

---

## Getting Started

> [!NOTE]
> **System Requirement:** [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) is required to run the installer and the widget.

### Installation

> [!NOTE]
> With default settings, Windows may show a warning or block the installer from running because it has no digital signature.

1. **Download:** Get `TruckSimWidgetSetup-<version>.exe` from the [latest release](https://github.com/TheVarmax/TruckSim-Widget/releases/latest).
2. **Run setup:** Launch the installer. It automatically detects Euro Truck Simulator 2 and American Truck Simulator. If a game is not detected automatically, you can select its folder manually.
3. **Configure telemetry:** The installer sets up the required `scs-telemetry.dll` for your selected games and safely handles existing telemetry plugins.
4. **Start driving:**
   - Launch **TrucksBook Client** and make sure you are signed in.
   - Start **ETS2** or **ATS**.
   - Launch **TruckSim Widget** and verify that TrucksBook and telemetry show active. Drive!

### Existing Installation / Maintenance

If TruckSim Widget is already installed, running the installer again provides three options:
- **Update:** Upgrades to a newer version while safely preserving all settings, Trip Logbook history, and license state.
- **Reinstall:** Reinstalls or repairs the current version without touching your user data.
- **Uninstall:** Removes the widget, allowing you to choose whether to keep or delete your user data.

### Need help or found an issue?

- Report bugs or request features: [GitHub Issues](https://github.com/TheVarmax/TruckSim-Widget/issues)
- Website contact form: [trucksim.uk](https://trucksim.uk)
- Telegram: [@thevarmax](https://t.me/thevarmax)
- Email: `support@trucksim.uk`

---

## When the widget shows a warning

Every warning is designed to help you fix a problem before it costs your delivery.

| What you see | What to check first |
| --- | --- |
| **TrucksBook offline** | Start TrucksBook Client and sign in. |
| **Telemetry issue** | Check that `scs-telemetry.dll` is in the correct game's `plugins` folder. |
| **Recording or sync warning** | Keep TrucksBook open and check its current status before continuing the delivery. |
| **Upload-related warning** | Let TrucksBook stay open until the completed delivery is processed. |

If something behaves unexpectedly, use the project website or the Telegram link above to report it with the relevant logs.

---

## Notes

> [!TIP]
> If license validation or Cloud Sync stops working on an older build, install the [latest stable release](https://github.com/TheVarmax/TruckSim-Widget/releases/latest).

### Custom truck and trailer mods

When using custom truck or trailer mods, you might occasionally see false telemetry errors in the widget. This happens because some custom mods send incorrect or incomplete data to the telemetry plugin. If you encounter unexpected widget warnings while driving a modded vehicle, it is likely caused by the mod itself. If you experience these problems, please contact support at support@trucksim.uk and attach your TrucksBook logs and the widget's log file located at `%LocalAppData%\TruckSimWidget\app_log.txt`.

### Compatibility

TruckSim Widget is an independent project. It is not affiliated with, endorsed by, or associated with SCS Software, Euro Truck Simulator 2, American Truck Simulator, or TrucksBook.

---

## Support

TruckSim Widget is free to use. If it helps you keep your deliveries tracked and you would like to support development, you can do so here:

<p align="center">
  <a href="https://buymeacoffee.com/thevarmax"><img src="assets/support-coffee.svg" alt="Buy Me a Coffee"></a>
  <a href="https://send.monobank.ua/8Q2FKkJr3B"><img src="assets/support-monobank.svg" alt="Monobank"></a>
</p>

---

## Third-Party Assets

**Truck icon** by Magnific from Flaticon.  
Used under the Flaticon license with attribution.  
Source: [https://www.flaticon.com/free-icon/truck_2554978](https://www.flaticon.com/free-icon/truck_2554978)

---

## License

TruckSim Widget is licensed under the Mozilla Public License 2.0 (MPL-2.0).

You are free to use, modify, and distribute this software, including for commercial purposes, provided that modifications to MPL-covered files remain available under the same license when distributed.

The MPL-2.0 license does not grant rights to use the TruckSim Widget name, logo, branding, or other project trademarks.

For full license details, see [LICENSE](LICENSE).

---

<p align="center">
  Built with ❤️ for the Truck Simulator community
</p>

<p align="center">
  <a href="https://trucksim.uk">trucksim.uk</a>
</p>
