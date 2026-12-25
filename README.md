# DeckPad

A small Windows app for setting up a VSD Stream Dock N3 (Mirabox N3 family, USB ID `5548:1001`)
without the vendor's 800 MB software. It is meant to be given away with the deck, so setup is a
double-click and everything is plain language.

- 6 screen keys, with as many pages as you like: a picture or symbol, a label and colours per key
- 3 buttons and 3 knobs (big knob on top, two small ones below): turn left, turn right, press
- Actions: open a program, folder or website, keyboard shortcut, type text, media and volume,
  microphone mute, scroll, switch page, deck brightness, run a command
- Knob turns: "Each click" sets how much one click does (volume %, brightness %, scroll notches,
  pages, tracks, shortcut repeats), separately for each direction
- Deck brightness from off to full; below the deck's dimmest level the key pictures are drawn darker
- Brightness on a button or knob press: brighter or dimmer by a set amount, or Toggle, either between
  two levels you pick or the screen off and back on
- Open a program: optionally a second press closes the window the first press opened
- Dark mode for the settings window and tray menu: same as Windows (the default), on or off
- Installs per user on first run (Start menu, Settings > Apps, start with Windows), no admin rights
- One small exe (about 150 KB), uses only what ships with Windows (.NET Framework 4.8)

Settings live in `%APPDATA%\DeckPad\` (`config.json`, a backup copy, `log.txt`, `icons\`).

## Layout

| Path | What it is |
|---|---|
| `app/src/` | The app: C#, Windows Forms, .NET Framework 4.8 |
| `app/assets/` | Icon, its generator script, a preview picture |
| `app/app.manifest` | DPI awareness and Windows compatibility |
| `app/build.sh` | Build script |
| `dist/DeckPad/Read me first.txt` | The note for people who get the deck |
| `deck.py`, `probe.py` | Python test tools: a minimal deck driver and an input-layout probe |

## Building

Needs Windows, Git Bash (for `sh`), and two NuGet packages unpacked into `tools/` (not in the repo,
about 174 MB). A `.nupkg` file is a zip file.

| Package | Version | Unpack into |
|---|---|---|
| [Microsoft.Net.Compilers.Toolset](https://www.nuget.org/packages/Microsoft.Net.Compilers.Toolset/5.12.0) | 5.12.0 | `tools/roslyn/` |
| [Microsoft.NETFramework.ReferenceAssemblies.net48](https://www.nuget.org/packages/Microsoft.NETFramework.ReferenceAssemblies.net48/1.0.3) | 1.0.3 | `tools/refs-net48/` |

Then:

```sh
sh app/build.sh        # makes app/bin/DeckPad.exe
```

Run it with `--no-install` to test without installing, or `--tray` to start in the notification area.

To make the gift package, copy `app/bin/DeckPad.exe` into `dist/DeckPad/` and zip that folder.

## Talking to the deck

The protocol comes from the open-source projects [mirajazz](https://github.com/4ndv/mirajazz) and
[opendeck-akp03](https://github.com/4ndv/opendeck-akp03). DeckPad only sends `DIS` (wake), `LIG`
(brightness), `CLE` (clear), `BAT` (key image), `STP` (show), `CONNECT` (keep-alive) and `HAN`
(sleep, on quit). It never writes the boot logo or any other setting the deck keeps: Mirabox warns
that bad boot-logo writes can brick the device.

The Python tools need `pip install hidapi pillow`. `python probe.py` numbers the keys and logs every
press and turn to `probe-log.txt`.
