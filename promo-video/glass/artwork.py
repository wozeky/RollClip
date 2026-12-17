"""Resolution-independent artwork for the Aurora promo, baked before rendering."""

from functools import lru_cache

import numpy as np
from PIL import Image, ImageDraw, ImageFont

INDIGO = "#181634"
AQUA = "#76ffef"


@lru_cache(None)
def font(size):
    return ImageFont.truetype("assets/Inter-Bold.ttf", size)


def label(draw, xy, text, size, color="white", anchor="mm"):
    draw.text(xy, text, fill=color, font=font(size), anchor=anchor)


def gradient(size, top, bottom):
    strip = Image.new("RGB", (1, 2))
    strip.putpixel((0, 0), top)
    strip.putpixel((0, 1), bottom)
    return strip.resize(size, Image.Resampling.BILINEAR)


def mark():
    img = Image.new("RGBA", (512, 512))
    d = ImageDraw.Draw(img)
    # A broken replay ring that resolves into a playhead.
    d.arc((55, 55, 457, 457), 34, 303, "white", 47)
    for angle, r, color in [
        (34, 23, "white"),
        (303, 23, "white"),
        (327, 20, AQUA),
        (349, 15, AQUA),
        (7, 10, AQUA),
    ]:
        a = np.deg2rad(angle)
        x, y = 256 + 178 * np.cos(a), 256 + 178 * np.sin(a)
        d.ellipse((x - r, y - r, x + r, y + r), color)
    points = [(217, 174), (217, 338), (350, 256)]
    d.polygon(points, "white")
    d.line(points + points[:2], "white", 32, joint="curve")
    return img


def badge(index):
    colors = [
        ((255, 114, 138), (230, 28, 88)),
        ((121, 230, 255), (52, 94, 255)),
        ((255, 202, 92), (255, 98, 40)),
        ((211, 137, 255), (114, 62, 255)),
        ((46, 231, 196), (0, 164, 155)),
        ((95, 140, 255), (45, 38, 164)),
        ((255, 151, 207), (228, 48, 172)),
        ((138, 161, 197), (61, 64, 94)),
        ((55, 220, 255), (0, 120, 230)),
    ]
    img = gradient((200, 200), *colors[index])
    d = ImageDraw.Draw(img)
    if index == 0:
        d.ellipse((36, 36, 164, 164), outline="white", width=11)
        d.ellipse((58, 58, 142, 142), "white")
    elif index == 1:
        for x in [44, 63, 82]:
            d.rounded_rectangle((x, 42, x + 65, 157), 9, "white", "#4582ff", 5)
        d.polygon([(106, 79), (106, 120), (132, 100)], "#4582ff")
    elif index == 2:
        for y in (67, 133):
            d.ellipse((33, y - 23, 79, y + 23), outline="white", width=12)
            d.line((74, y, 163, 200 - y), "white", 14)
    elif index == 3:
        for i, h in enumerate([18, 41, 65, 29, 48, 17]):
            x = 34 + 23 * i
            d.rounded_rectangle((x, 100 - h, x + 15, 100 + h), 8, "white")
    elif index == 4:
        d.rounded_rectangle((44, 88, 156, 159), 14, outline="white", width=12)
        d.line((100, 120, 100, 38), "white", 13)
        d.line([(64, 73), (100, 38), (136, 73)], "white", 14, joint="curve")
    elif index == 5:
        glyph = mark().resize(img.size)
        img.paste(glyph, mask=glyph)
    elif index == 6:
        d.rounded_rectangle((75, 31, 125, 111), 25, "white")
        d.arc((56, 42, 144, 132), 0, 180, "white", 11)
        d.line((100, 128, 100, 162), "white", 11)
        d.line((69, 162, 131, 162), "white", 11)
    elif index == 7:
        for x, y in [(55, 72), (100, 128), (145, 91)]:
            d.line((x, 39, x, 161), "white", 10)
            d.ellipse((x - 15, y - 15, x + 15, y + 15), "white")
    else:
        d.rounded_rectangle((25, 50, 175, 150), 19, outline="white", width=11)
        d.polygon([(85, 73), (85, 127), (128, 100)], "white")
    mask = Image.new("L", img.size)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, 199, 199), 54, 255)
    img.putalpha(mask)
    return img


def panels():
    launcher = Image.new("RGB", (1000, 1320), INDIGO)
    bar = Image.new("RGB", (1200, 220), INDIGO)
    d = ImageDraw.Draw(launcher)
    d.rounded_rectangle((65, 65, 935, 194), 62, "#423e63")
    d.ellipse((114, 105, 154, 145), outline="white", width=7)
    d.line((149, 140, 166, 157), "white", 7)
    label(d, (204, 128), "Search RollClip", 43, "#e7def8", "lm")
    for i, name in enumerate(
        [
            "Capture",
            "Library",
            "Trim",
            "Audio",
            "Share",
            "Replay",
            "Mic",
            "Settings",
            "Video",
        ]
    ):
        icon = badge(i)
        x, y = 208 + 292 * (i % 3), 374 + 349 * (i // 3)
        launcher.paste(icon, (x - 100, y - 100), icon)
        label(d, (x, y + 151), name, 39)
        if i < 5:
            small = icon.resize((152, 152), Image.Resampling.LANCZOS)
            bar.paste(small, (46 + i * 184, 34), small)
    d = ImageDraw.Draw(bar)
    d.line((966, 51, 966, 169), "#777493", 4)
    for i, h in enumerate([20, 38, 56, 74]):
        x = 1018 + i * 32
        d.rounded_rectangle((x, 145 - h, x + 20, 145), 9, AQUA)
    return launcher, bar


def poster(index):
    # Graphic cover art for the three rotating highlights.
    palettes = [
        ((255, 123, 161), (70, 18, 156), "#ffed95", "#3d135c"),
        ((43, 238, 224), (29, 41, 160), "#daffef", "#071459"),
        ((255, 199, 98), (246, 43, 84), "#fffed2", "#4b1048"),
    ]
    top, bottom, sun, ink = palettes[index]
    img = gradient((600, 840), top, bottom)
    d = ImageDraw.Draw(img)
    x = [355, 295, 225][index]
    d.ellipse((x - 157, 150, x + 157, 464), sun)
    for i in range(7):
        points = [
            (j, 367 + i * 48 + 68 * np.sin(j / 139 + index * 3 + i * 0.47))
            for j in range(0, 601, 3)
        ]
        d.polygon(points + [(600, 840), (0, 840)], ink)
        d.line(points, sun, 5)
    label(d, (49, 72), "REPLAY    /    0" + str(index + 1), 28, "white", "lm")
    label(d, (48, 694), ["Sundown", "Slipstream", "Apex"][index], 72, "white", "lm")
    label(d, (50, 777), "01:00   /   1080p60", 29, sun, "lm")
    return img


def control(title, value, icon_index):
    panel = Image.new("RGB", (630, 396), INDIGO)
    icon = badge(icon_index).resize((126, 126), Image.Resampling.LANCZOS)
    panel.paste(icon, (54, 49), icon)
    d = ImageDraw.Draw(panel)
    label(d, (54, 240), title, 59, "white", "lm")
    label(d, (54, 315), value, 50, "#c5c4e7", "lm")
    return panel


def textures():
    launcher, bar = panels()
    mixer = Image.new("RGB", (1000, 360), INDIGO)
    d = ImageDraw.Draw(mixer)
    for i, title in enumerate(["Game", "Mic"]):
        y = 94 + i * 166
        label(d, (75, y), title, 51, "white", "lm")
        d.rounded_rectangle(
            (826, y - 36, 938, y + 36), 36, AQUA if not i else "#676282"
        )
        x = 898 if not i else 864
        d.ellipse((x - 27, y - 27, x + 27, y + 27), "white")
    return {
        "icon": mark(),
        "launcher": launcher,
        "tools": bar,
        "mixer": mixer,
        "replay": control("Replay", "60 seconds", 5),
        "hotkeytile": control("Save clip", "F8", 0),
        "qualitytile": control("Quality", "1080p60", 8),
        **{f"card{i}": poster(i) for i in range(3)},
    }
