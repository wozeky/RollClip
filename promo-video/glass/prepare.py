import json
import os
import re
import struct

import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy.ndimage import distance_transform_edt

from artwork import textures

os.makedirs("cache", exist_ok=True)


def pack(name, i):
    i = i.convert("RGBA")
    with open("cache/" + name, "wb") as fp:
        fp.write(struct.pack("<ii", *i.size))
        fp.write(i.tobytes())


ui = {
    n: Image.open("../../docs/screenshots/" + n + ".png")
    for n in ("home", "library", "editor", "settings")
}
for k, i in ui.items():
    pack(k, i)
for k, (src, crop) in dict(
    dock=("home", (368, 344, 615, 442)),
    length=("home", (245, 481, 738, 553)),
    trim=("editor", (16, 464, 844, 645)),
    hero=("home", (218, 243, 765, 560)),
    controls=("library", (233, 662, 747, 720)),
).items():
    pack(k, ui[src].crop(crop))
for img in ui.values():
    img.close()

for name, image in textures().items():
    pack(name, image)

with Image.open("assets/keycap.webp") as cap:
    pack("cap", cap)
with open("copy.json", encoding="utf-8") as fp:
    texts = json.load(fp)
expected = set(
    "brand release tag line last saved one fps hardware coding game sound librarytitle cut nvidia seconds capture trimtitle sharetitle".split()
)
if set(texts) != expected:
    raise ValueError("Keep the original copy.json keys")
for k, txt in texts.items():
    if (
        not isinstance(txt, str)
        or not re.fullmatch(r"[ -~]{1,48}", txt)
        or not txt.strip()
    ):
        raise ValueError("Use 1-48 printable Latin characters for " + k)
    if k in ("one", "seconds") and len(txt) > 5:
        raise ValueError("3D lettering limited to 5 characters")
    size = 840 if k in ["one", "seconds"] else 245 if len(txt) < 12 else 150
    font = ImageFont.truetype("assets/Inter-Bold.ttf", size)
    img = Image.new("L", (int(font.getlength(txt)) + size, size * 2))
    d = ImageDraw.Draw(img)
    x = size // 4
    for ch in txt:
        d.text(
            (x, 0),
            ch,
            font=font,
            fill=255,
            stroke_width=round(
                size * (0.016 if k in ["one", "seconds", "fps"] else 0.006)
            ),
        )
        if ch == " ":
            x += size * 0.056
        x += font.getlength(ch) - size * (0.046 if k != "one" else 0.053)
    img = img.crop(img.getbbox())
    a = Image.new("RGBA", img.size, "white")
    a.putalpha(img)
    pack(k, a)
    if k in ("one", "seconds"):
        m = np.pad(np.asarray(img) > 127, 150)
        dist = distance_transform_edt(m) - distance_transform_edt(~m)
        from scipy.ndimage import gaussian_filter

        with open("cache/" + k + ".sdf", "wb") as fp:
            fp.write(struct.pack("<ii", *m.shape[::-1]))
            fp.write(gaussian_filter(dist, 2).astype("f").tobytes())
