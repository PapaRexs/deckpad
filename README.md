# DeckPad

A small Windows app for setting up a VSD Stream Dock N3 without the vendor's software. Click a key,
button or knob in the picture of your deck and choose what it does.

## Install

1. **[Download DeckPad.exe](https://github.com/PapaRexs/deckpad/releases/latest/download/DeckPad.exe)**
2. Plug in the deck and double-click the file. DeckPad installs itself and opens.

That's all. No admin rights, and nothing else to install. It starts with Windows, and you can open it
from the Start menu at any time.

**If Windows or your browser warns you:** DeckPad isn't signed with a paid certificate, so you may see
"Windows protected your PC". Click **More info**, then **Run anyway**. If the browser holds the download
back, choose **Keep**.

**Update:** DeckPad looks for a new version once a day and shows **Update to …** when there is one. One click installs it
and keeps your setup. To look right away, or to turn the daily check off, click **Help**. Version 1.2 and older can't do this
yet: download DeckPad again and double-click it.

**Remove:** Settings > Apps > DeckPad > Uninstall.

**Needs:** Windows 10 or 11 and a VSD Stream Dock N3 (USB ID `5548:1001`). Similar decks (Mirabox N3,
Ajazz AKP03 and others of that family) are recognised but untested. Close the "VSD Craft" software first
if you have it: only one program can run the deck.

**Something not working?** See [Read me first.txt](dist/DeckPad/Read%20me%20first.txt), or click **Help** in DeckPad.
**Copy report** there (and in the window that appears after an error) copies the technical details for whoever helps you.
It leaves out your name, the deck's serial number and what your keys are set to. DeckPad never sends it by itself.

## What it does

- 6 screen keys, with as many pages as you like: a picture or symbol, a label and colours per key
- 3 buttons and 3 knobs (big knob on top, two small ones below): turn left, turn right, press
- Actions: open a program, folder or website, keyboard shortcut, type text, media and volume,
  microphone mute, scroll, switch page, deck brightness, run a command
- Knob turns: "Step" sets how much one click does (volume %, brightness %, scroll notches,
  pages, tracks, shortcut repeats), separately for each direction
- Deck brightness from off to full; below the deck's dimmest level the key pictures are drawn darker
- Brightness on a button or knob press: brighter or dimmer by a set amount, or Toggle, either between
  two levels you pick or the screen off and back on
- Open a program: optionally a second press closes the window the first press opened
- Dark mode for the settings window and tray menu: same as Windows (the default), on or off
- Short, standard names without explanations; tick "Descriptive names" for longer ones, with hints
- One small exe (about 200 KB), uses only what ships with Windows (.NET Framework 4.8)

Settings live in `%APPDATA%\DeckPad\` (`config.json`, a backup copy, `log.txt`, `icons\`).

## Source layout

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

To hand it out with a deck, copy `app/bin/DeckPad.exe` into `dist/DeckPad/` and zip that folder. A setup saved with
"Export…" (`.deckpad`) placed next to the exe is loaded on the first start.

## Releasing

DeckPad updates itself from the latest GitHub release, so three things must match: the tag (`v1.4`), `Program.Version` with
both assembly versions in `Program.cs`, and the attached file, named `DeckPad.exe`. A release where they don't is refused.

## Talking to the deck

The protocol comes from the open-source projects [mirajazz](https://github.com/4ndv/mirajazz) and
[opendeck-akp03](https://github.com/4ndv/opendeck-akp03). DeckPad only sends `DIS` (wake), `LIG`
(brightness), `CLE` (clear), `BAT` (key image), `STP` (show), `CONNECT` (keep-alive) and `HAN`
(sleep, on quit). It never writes the boot logo or any other setting the deck keeps: Mirabox warns
that bad boot-logo writes can brick the device.

The Python tools need `pip install hidapi pillow`. `python probe.py` numbers the keys and logs every
press and turn to `probe-log.txt`.

## License

[MIT](LICENSE)
