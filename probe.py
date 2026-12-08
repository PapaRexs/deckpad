"""Harmless layout test: number the six screen keys, then log every input.

Exits when all 18 expected inputs have been seen, or after --seconds.
Leaves the keys blank on exit. Log: probe-log.txt next to this file.
"""

import argparse
import datetime
import pathlib
import time

from PIL import Image, ImageDraw, ImageFont

from deck import INPUTS, Deck

HERE = pathlib.Path(__file__).parent
COLORS = ["#b3261e", "#1e6bb3", "#2e8b3a", "#8a3ab3", "#c27a00", "#00838f"]
KNOBS = {1: "left knob", 2: "middle/top knob", 3: "right knob"}


def test_icon(n: int, color: str) -> Image.Image:
    img = Image.new("RGB", (64, 64), color)
    d = ImageDraw.Draw(img)
    try:
        font = ImageFont.truetype("C:/Windows/Fonts/arialbd.ttf", 38)
    except OSError:
        font = ImageFont.load_default(38)
    d.text((32, 38), str(n), font=font, anchor="mm", fill="white")
    d.polygon([(32, 2), (25, 11), (39, 11)], fill="white")  # "this way up" marker
    return img


def describe(code, state, label):
    if label is None:
        return f"UNKNOWN input code 0x{code:02x}"
    kind, num, direction = label
    if kind == "key":
        return f"screen key code {num} " + ("pressed" if state else "released")
    if kind == "button":
        return f"plain button #{num} (code 0x{code:02x}) " + ("pressed" if state else "released")
    if kind == "knob_press":
        return f"{KNOBS[num]} " + ("pressed" if state else "released")
    return f"{KNOBS[num]} turned " + ("right/clockwise" if direction > 0 else "left/counter-clockwise")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--seconds", type=int, default=300)
    ap.add_argument("--knobs-only", action="store_true",
                    help="finish once all knob inputs are seen (keys/buttons still logged)")
    args = ap.parse_args()
    expected = {c for c, lab in INPUTS.items()
                if not args.knobs_only or lab[0].startswith("knob")}

    log_path = HERE / "probe-log.txt"
    log = log_path.open("w", encoding="utf-8")

    def out(msg):
        line = f"{datetime.datetime.now():%H:%M:%S.%f}"[:-3] + "  " + msg
        print(line, flush=True)
        log.write(line + "\n")
        log.flush()

    deck = Deck()
    out(f"Connected: serial {deck.serial}, USB release {deck.release}")
    try:
        deck.wake()
        deck.set_brightness(80)
        deck.clear_all()
        for n in range(1, 7):
            deck.set_key_image(n, test_icon(n, COLORS[n - 1]))
        deck.refresh()
        out("Test icons 1-6 sent. Waiting for input...")

        seen = set()
        deadline = time.time() + args.seconds
        last_ping = time.time()
        while time.time() < deadline and not expected <= seen:
            if time.time() - last_ping > 10:
                deck.keep_alive()
                last_ping = time.time()
            ev = deck.read_event(500)
            if ev is None:
                continue
            if ev[0] == "raw":
                out(f"unrecognised packet: {ev[1].hex(' ')}")
                continue
            code, state, label = ev
            out(f"code=0x{code:02x} state={state}  {describe(code, state, label)}")
            if label is not None:
                seen.add(code)
        missing = sorted(expected - seen)
        out(f"Done. Seen {len(expected & seen)}/{len(expected)} expected inputs."
            + (f" Never seen: {', '.join(f'0x{c:02x}' for c in missing)}" if missing else ""))
    finally:
        try:
            deck.clear_all()
        finally:
            deck.close()
            log.close()


if __name__ == "__main__":
    main()
