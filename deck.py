"""Minimal driver for the VSD / Mirabox N3-family deck (USB ID 5548:1001).

Protocol taken from the open-source projects mirajazz (4ndv/mirajazz) and
opendeck-akp03 (4ndv/opendeck-akp03), which lists this exact ID as "TreasLin N3".

Only these commands are ever sent to the deck:
    DIS      wake the screen
    LIG      set brightness
    CLE      clear key images
    BAT      upload one key image (followed by the JPEG data)
    STP      refresh: show uploaded images
    CONNECT  keep-alive

Nothing here writes the boot logo or any other setting the deck stores
permanently. Mirabox warns that bad boot-logo writes can brick the device,
so that command is deliberately not implemented.
"""

import io

import hid
from PIL import Image

VID, PID = 0x5548, 0x1001
USAGE_PAGE = 0xFFA0       # the control interface (interface 0)
PACKET = 1024             # output report payload, from the report descriptor
INPUT_LEN = 512           # input report size, from the report descriptor
KEY_SIZE = 64             # key icons: 64x64 JPEG, rotated 90 degrees clockwise

# Raw input code -> (kind, number, direction). Labels follow opendeck-akp03;
# physical positions are confirmed by probe.py.
INPUTS = {
    0x01: ("key", 1, 0), 0x02: ("key", 2, 0), 0x03: ("key", 3, 0),
    0x04: ("key", 4, 0), 0x05: ("key", 5, 0), 0x06: ("key", 6, 0),
    0x25: ("button", 1, 0), 0x30: ("button", 2, 0), 0x31: ("button", 3, 0),
    0x33: ("knob_press", 1, 0), 0x35: ("knob_press", 2, 0), 0x34: ("knob_press", 3, 0),
    0x90: ("knob_turn", 1, -1), 0x91: ("knob_turn", 1, +1),
    0x50: ("knob_turn", 2, -1), 0x51: ("knob_turn", 2, +1),
    0x60: ("knob_turn", 3, -1), 0x61: ("knob_turn", 3, +1),
}


class Deck:
    def __init__(self):
        found = [d for d in hid.enumerate(VID, PID) if d["usage_page"] == USAGE_PAGE]
        if not found:
            raise RuntimeError("Deck not found (USB 5548:1001, usage page 0xFFA0)")
        info = found[0]
        self.serial = info["serial_number"]
        self.release = info["release_number"]
        self.dev = hid.device()
        self.dev.open_path(info["path"])

    # --- low level -------------------------------------------------------
    def _write(self, payload: bytes):
        buf = (b"\x00" + payload).ljust(PACKET + 1, b"\x00")  # report ID 0 + 1024 bytes
        if self.dev.write(buf) < 0:
            raise IOError(f"HID write failed: {self.dev.error()}")

    def _crt(self, body: bytes):
        self._write(b"CRT\x00\x00" + body)

    # --- commands --------------------------------------------------------
    def wake(self):
        self._crt(b"DIS")

    def set_brightness(self, percent: int):
        self._crt(b"LIG\x00\x00" + bytes([max(0, min(100, percent))]))

    def refresh(self):
        self._crt(b"STP")

    def keep_alive(self):
        self._crt(b"CONNECT")

    def clear_all(self):
        self._crt(b"CLE\x00\x00\x00\xff")
        self.refresh()

    def set_key_image(self, slot: int, image: Image.Image):
        """Upload an icon to screen key `slot` (1-6). Call refresh() afterwards."""
        img = image.convert("RGB").resize((KEY_SIZE, KEY_SIZE))
        img = img.transpose(Image.Transpose.ROTATE_270)  # 90 degrees clockwise
        out = io.BytesIO()
        img.save(out, "JPEG", quality=90)
        data = out.getvalue()
        self._crt(b"BAT\x00\x00" + len(data).to_bytes(2, "big") + bytes([slot]))
        for i in range(0, len(data), PACKET):
            self._write(data[i:i + PACKET])

    def read_event(self, timeout_ms: int = 500):
        """Return (code, state, label) for one input, ('raw', bytes) for an
        unrecognised packet, or None on timeout."""
        data = bytes(self.dev.read(INPUT_LEN + 1, timeout_ms))
        if not data:
            return None
        k = data.find(b"ACK")
        if k < 0 or len(data) < k + 11:
            return ("raw", data[:16])
        code, state = data[k + 9], data[k + 10]
        return (code, state, INPUTS.get(code))

    def close(self):
        self.dev.close()
