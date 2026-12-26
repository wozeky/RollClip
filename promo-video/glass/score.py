"""48 kHz stereo stem generator. Time arguments in seconds, pitches in MIDI notes."""

import numpy as np
from scipy.signal import resample_poly, butter, sosfilt, fftconvolve
from scipy.io import wavfile

S = 48000
rng = np.random.default_rng(883)
N = S * 22
t = np.arange(N) / S
fx = np.zeros((N, 2))
song = np.zeros_like(fx)
space = np.zeros_like(fx)


def time(d):
    return np.arange(int(S * d)) / S


def freq(p):
    return 440 * 2 ** ((p - 69) / 12)


def osc(p):
    return np.sin(2 * np.pi * p)


def noise(x, low, high):
    y = sosfilt(
        butter(2, [low, high], btype="bandpass", fs=S, output="sos"),
        rng.normal(size=len(x)),
    )
    return y / (y.std() + 1e-6)


def put(bus, pos, y, pan=0):
    a = int(pos * S)
    start = max(a, 0)
    end = min(N, a + len(y))
    if end <= start:
        return
    bus[start:end] += y[start - a : end - a, None] * np.sqrt([1 - pan, 1 + pan])


def bell(pos, p, vol, bus=fx, pan=0):
    x = time(0.8)
    f = freq(p)
    y = sum(
        amp * osc(f * x * ratio) * np.exp(-x * rate)
        for amp, ratio, rate in [
            (1, 1, 8),
            (0.55, 2.003, 12),
            (0.35, 3.81, 19),
            (0.12, 5.71, 33),
        ]
    )
    y *= vol * np.minimum(x * 600, 1)
    put(bus, pos, y, pan)
    put(space, pos, y * 0.4, -pan)


def click(pos, vol, tone=1, bus=fx):
    x = time(0.13)
    y = vol * (
        noise(x, 1610, 9530) * np.exp(-x * 390) * 0.63
        + osc(1100 * tone * x) * np.exp(-x * 121)
        + osc(280 * tone * x) * np.exp(-x * 75)
    )
    put(bus, pos, y)
    put(space, pos, y * 0.22, 0.5)


def sweep(end, vol, d, p):
    x = time(d * 1.47)
    u = x / d
    y = (
        noise(x, 400, 5200) * 0.25
        + noise(x, 105, 850) * 0.71
        + osc(90 * x + 124 * x * u)
    )
    y *= np.exp(-(((u - 0.85) / 0.27) ** 2)) * vol
    put(fx, end - d, y, p)
    put(fx, end - 0.981 * d, 0.66 * y, -p)


for i, end in enumerate(
    [
        0.8,
        1.47,
        2.13,
        2.77,
        4.13,
        4.8,
        5.5,
        6.17,
        6.83,
        8.83,
        9.5,
        10.87,
        11.53,
        12.2,
        13.53,
        14.87,
        16.23,
        17.57,
        18.23,
        18.9,
        20.23,
    ]
):
    sweep(
        end,
        0.071 if i in [3, 4, 8, 12, 19, 20] else 0.036,
        0.37 if i % 2 else 0.26,
        (-1) ** i * 0.75,
    )
for pos in [
    2.91,
    3.24,
    3.7,
    7.86,
    9.52,
    10.22,
    11.52,
    13.8,
    14.04,
    15.22,
    19.04,
    19.22,
    19.47,
]:
    click(pos, 0.095, 1 if pos < 7.8 else 0.7)
for pos, n in [
    (3.29, 78),
    (4.13, 71),
    (6.83, 83),
    (8.275, 83),
    (11.53, 71),
    (17.57, 83),
    (20.24, 78),
    (20.41, 83),
    (20.59, 90),
]:
    bell(pos, n, 0.078 if 8 < pos < 9 else 0.053, pan=0.28 * (-1) ** n)
x = time(2.08)
put(
    fx,
    6.8,
    0.023
    * np.sin(np.pi * x / 2.08) ** 0.62
    * (
        osc(x * 102 + 25 * x * x)
        + 0.5 * osc(x * 203 + 49 * x * x)
        + 0.24 * noise(x, 85, 500)
    ),
)
# Original second mix. Half-time electronic groove, ~90 BPM.
beat = 0.67035


def kick(pos, v):
    x = time(0.66)
    ph = 48 * x + 2.6 * (1 - np.exp(-x * 37)) + 0.19 * (1 - np.exp(-x * 250))
    put(
        song,
        pos,
        v
        * (
            np.tanh(1.7 * osc(ph)) * np.exp(-x * 7.7)
            + 0.27 * noise(x, 1400, 8500) * np.exp(-x * 302)
        ),
    )


def clap(pos, v):
    x = time(0.235)
    y = v * (
        noise(x, 1100, 10500) * (0.34 * np.exp(-x * 23) + 0.48 * np.exp(-x * 270))
        + osc(184 * x) * np.exp(-x * 36)
    )
    for i in range(3):
        put(song, pos + 0.011 * i, y * (1 - i * 0.2), (-1) ** i * 0.33)
    put(space, pos, y * 0.45)


def bass(pos, n, d):
    x = time(d)
    f = freq(n)
    y = (
        0.36
        * (osc(f * x) + 0.23 * osc(2 * f * x) + 0.109 * osc(3 * f * x))
        * np.minimum(x * 18, 1)
        * np.minimum((d - x) * 23, 1)
        * np.exp(-x * 1.8)
    )
    put(song, pos, y)


def pluck(pos, n, v, pan):
    x = time(0.74)
    f = freq(n)
    y = (
        v
        * osc(x * f + 0.13 * osc(2 * f * x) * np.exp(-10 * x))
        * np.exp(-x * 6.4)
        * np.minimum(300 * x, 1)
    )
    put(song, pos, y, pan)
    put(space, pos, y * 0.61, -pan)
    put(song, pos + 0.75 * beat, y * 0.21, -pan)


for b in range(31):
    pos = 0.104 + b * beat
    chord = [[42, 49, 52, 56], [38, 45, 49, 54], [45, 52, 56, 59], [40, 47, 54, 56]][
        (b // 2) % 4
    ]
    if b in [4, 5, 6, 7, 14, 15, 16, 17, 29]:
        continue
    if b % 2 == 0:
        kick(pos, 0.67)
        bass(pos, chord[0] - 12 if chord[0] >= 40 else chord[0], beat * 1.42)
        if b in [2, 10, 18, 24, 26]:
            kick(pos + beat * 0.75, 0.43)
        x = time(beat * 1.94)
        for i, n in enumerate(chord):
            f = freq(n)
            y = (
                0.061
                * (osc(x * f) + 0.5 * osc(x * f * 2.003) + 0.2 * osc(x * f * 3.008))
                * np.sin(np.pi * x / (beat * 1.94)) ** 0.76
            )
            put(song, pos, y, [-0.46, 0.33, -0.6, 0.58][i])
    else:
        clap(pos, 0.315)
        if b % 4 == 3:
            kick(pos + 0.5 * beat, 0.48)
            bass(pos + 0.5 * beat, 35, beat * 0.43)
    for i in range(4):
        x = time(0.16)
        p = pos + beat * i / 4 + 0.012 * (i % 2)
        put(
            song,
            p,
            noise(x, 6200, 16900)
            * np.exp(-x * (30 if i == 2 else 85))
            * [0.056, 0.026, 0.063, 0.022][i],
            0.32 * (-1) ** i,
        )
    if b % 2 == 0:
        pluck(pos, chord[-1] + 12, 0.133, -0.22)
        pluck(pos + beat * 0.75, chord[-2] + 12, 0.087, 0.42)
    else:
        pluck(pos + 0.5 * beat, chord[1] + 12, 0.115, 0.13)
for pos, n in [
    (2.77, 59),
    (3.04, 71),
    (3.28, 74),
    (3.7, 78),
    (4.11, 71),
    (9.54, 71),
    (10.21, 74),
    (10.87, 78),
    (11.58, 81),
    (20.24, 59),
    (20.48, 66),
    (20.62, 71),
]:
    bell(pos, n, 0.11, song)
for pos in [4.13, 5.49, 9.51, 12.19, 20.23]:
    kick(pos, 0.63)
for i in range(2):
    x = time(1.3)
    ir = noise(x, 350, 8100) * np.exp(-x * 5.7) * np.minimum(x * 48, 1)
    ir /= np.linalg.norm(ir)
    space[:, i] = fftconvolve(space[:, i], ir)[:N] * 0.39


def write(name, y):
    y = np.tanh(y) * 0.916
    y *= np.minimum(1, (22 - t[:, None]) / 0.146) * np.minimum(1, t[:, None] * 118)
    wavfile.write("cache/" + name + ".wav", S, (y * 32767).astype("int16"))


# Syncopated glass arpeggio, tied to the cut grid.
for j, note in enumerate([78, 80, 85, 88, 83, 81, 80, 76]):
    for start in (0.10, 6.81, 12.18, 17.55):
        if j in (2, 5):
            continue
        pluck(
            start + beat * j / 2, note, 0.068 if j % 2 == 0 else 0.046, 0.56 * (-1) ** j
        )


# Kenney Interface Sounds 1.0 (CC0). Align to the audible attack, trimming
# leading silence before placing the sample on the edit timeline.
def cue(name, volume, *hits):
    rate, data = wavfile.read(f"assets/kenney/{name}.wav")
    data = data.astype(float)
    if data.ndim == 2:
        data = data.mean(axis=1)
    data = resample_poly(data, S, rate)
    data /= np.max(np.abs(data))
    data = data[np.argmax(np.abs(data) > 0.04) :]
    for pos, pan in hits:
        put(fx, pos, data * volume, pan)


cue("open_001", 0.19, (0.8, -0.17), (5.5, 0.24), (18.9, -0.25))
cue("glass_003", 0.20, (3.06, 0.18), (11.5, -0.28), (20.36, 0.12))
cue("switch_002", 0.43, (7.78, 0))
cue("confirmation_001", 0.27, (8.16, 0))
cue("scroll_002", 0.18, (8.86, -0.31), (9.25, 0.31), (10.87, 0.09))
for at in [1.47, 4.13, 13.53, 17.57]:
    click(at, 0.119, 1.25)
bell(20.66, 85, 0.058, song)
duck = np.interp(t, [7.62, 7.75, 8.31, 8.55], [1, 0.50, 0.50, 1])
write("music", song * 1.07 * duck[:, None] + fx * 1.22 + space * 0.86)
