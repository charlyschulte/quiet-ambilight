#!/usr/bin/env python3
"""Create an unsigned settings WGT; signing remains device-specific."""
from pathlib import Path
import os
import secrets
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
UI = ROOT / "ambilight" / "settings-ui"
VERSION = ET.parse(UI / "config.xml").getroot().attrib["version"]
OUT = ROOT / ".local" / "artifacts" / f"quiet-ambilight-settings-{VERSION}-unsigned.wgt"
KEY = OUT.with_name("ambilight-settings.key")

os.umask(0o077)
OUT.parent.mkdir(parents=True, exist_ok=True)
try:
    with KEY.open("x", encoding="ascii") as key_file:
        key_file.write(secrets.token_hex(32))
except FileExistsError:
    pass
with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED) as archive:
    for name in ("config.xml", "index.html", "style.css", "app.js", "quiet-ambilight.png"):
        archive.write(UI / name, name)
print(OUT)
