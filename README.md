# DeckPad

A small Windows app for setting up a VSD Stream Dock N3 without the vendor's software. Click a key, button or knob in the picture of your deck and choose what it does.

## Get started

You'll need Windows 10 or 11 and a VSD Stream Dock N3 (USB ID `5548:1001`). Similar decks are untested.

1. Close **VSD Craft** if it's running.
2. **[Download DeckPad.exe](https://github.com/PapaRexs/deckpad/releases/latest/download/DeckPad.exe)**
3. Plug in the deck and double-click the file. DeckPad installs itself and opens. No admin rights needed.

If Windows says "Windows protected your PC", click **More info** > **Run anyway**. If your browser blocks the download, choose **Keep**.

DeckPad starts with Windows. You can also open it from the Start menu.

## Set up your deck

- Give each of the 6 screen keys a picture, label and colours. Add as many pages as you like.
- Set up the 3 buttons and 3 knobs. Each knob can do something different when turned left, turned right or pressed.
- Open programs, folders or websites, use shortcuts, type text, control music and volume, mute your microphone, scroll, switch pages, adjust brightness or run commands.

Tick **Descriptive names** for longer setting names with hints.

## Updates and help

**Updates** are offered in the app. Click **Update to …** to install. On version 1.2 or older, download and run DeckPad once more. Your setup is kept.

**Need help?** Use **Help > Copy report** to copy details you can share. The report leaves out your name, the deck's serial number and your key settings. Nothing is sent automatically.

**To remove DeckPad**, go to Settings > Apps > DeckPad > Uninstall.

Settings are stored in `%APPDATA%\DeckPad\`.

## Source

| Path | Contents |
|---|---|
| `app/src/` | C#, Windows Forms, .NET Framework 4.8 |
| `app/assets/` | Icon, generator and preview |
| `app/app.manifest` | DPI and Windows compatibility settings |
| `app/build.sh` | Build script |
| `dist/DeckPad/` | Files for distribution |
| `deck.py`, `probe.py` | Python driver and input probe |

## Building

On Windows, unpack these NuGet packages into the folders below. Open `.nupkg` files as ZIP archives.

| Package | Version | Unpack into |
|---|---|---|
| [Microsoft.Net.Compilers.Toolset](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset/5.12.0) | 5.12.0 | `tools/roslyn/` |
| [Microsoft.NETFramework.ReferenceAssemblies.net48](https://www.nuget.org/packages/Microsoft.NETFramework.ReferenceAssemblies.net48/1.0.3) | 1.0.3 | `tools/refs-net48/` |

Run `sh app/build.sh` in Git Bash to build `app/bin/DeckPad.exe`.

Use `--no-install` to test without installing or `--tray` to start in the notification area.

To include a setup, save it with **Export…** and put the `.deckpad` file next to the exe. DeckPad loads it on first start.

## Releasing

The updater requires the GitHub release tag (e.g. `v1.4`) to match `Program.Version` and both assembly versions in `Program.cs`. Name the attached file `DeckPad.exe`.

## Deck protocol

The protocol is based on [mirajazz](https://github.com/4ndv/mirajazz) and [opendeck-akp03](https://github.com/4ndv/opendeck-akp03).

DeckPad never writes the boot logo or any setting stored on the deck. A bad boot-logo write can brick the deck.

The Python tools need `pip install hidapi pillow`. Run `python probe.py` to number the keys and log presses and turns to `probe-log.txt`.

## Licence

[MIT](LICENSE)
