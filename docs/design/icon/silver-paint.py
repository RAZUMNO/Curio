"""Paints the Silver Palace theme's pictures: the night behind the pages, the sky of the header, the gold band and the
buttons' surface. Everything is computed here (noise combed along swirls, spirals, clouds, birds); nothing comes from the game.

    pip install numpy scipy pillow && python3 docs/design/icon/silver-paint.py
"""
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import gaussian_filter, map_coordinates

OUT = Path(__file__).parents[3] / "src/Curio.App/Assets/Themes"


def rgb(h):
    return np.array([int(h[k:k + 2], 16) for k in (0, 2, 4)], float)


def blend(a, b, t):
    return a + (b - a) * t[..., None]


def noise(rng, w, h, size, stretch=1.0):
    n = gaussian_filter(rng.standard_normal((h, w)), (size, size * stretch), mode="wrap")
    return (n - n.mean()) / n.std()


def curls(rng, w, h, count, size):
    """A field of directions: long waves with whirls in them."""
    y, x = np.mgrid[0:h, 0:w].astype(float)
    a = 0.55 * noise(rng, w, h, size, 1.6)
    u, v = np.cos(a), np.sin(a) * 0.8
    for _ in range(count):
        cx, cy, r = rng.uniform(0, w), rng.uniform(0, h), rng.uniform(0.5, 1.3) * size
        dx, dy = x - cx, y - cy
        d = np.hypot(dx, dy) + 1e-3
        k = np.exp(-(d / r) ** 2) * 2.4 * rng.choice([-1, 1])
        u += -dy / d * k
        v += dx / d * k
    n = np.hypot(u, v) + 1e-6
    return u / n, v / n


def combed(rng, field, grain, steps=22, stride=1.2):
    """Noise smeared along the field: strokes of a brush."""
    u, v = field
    h, w = u.shape
    src = noise(rng, w, h, grain)
    total = src.copy()
    y0, x0 = np.mgrid[0:h, 0:w].astype(float)
    for way in (1, -1):
        x, y = x0.copy(), y0.copy()
        for _ in range(steps):
            iy, ix = y.astype(int) % h, x.astype(int) % w
            x += way * stride * u[iy, ix]
            y += way * stride * v[iy, ix]
            total += src[y.astype(int) % h, x.astype(int) % w]
    return (total - total.mean()) / total.std()


class Pen:
    """Lines and shapes at three times the size, as a mask from 0 to 1."""

    def __init__(self, w, h, by=3):
        self.w, self.h, self.by = w, h, by
        self.image = Image.new("L", (w * by, h * by))
        self.draw = ImageDraw.Draw(self.image)

    def path(self, points, width):
        p = [(x * self.by, y * self.by) for x, y in points]
        self.draw.line(p, fill=255, width=max(1, round(width * self.by)), joint="curve")

    def shape(self, points, fill=255):
        self.draw.polygon([(x * self.by, y * self.by) for x, y in points], fill=fill)

    def spiral(self, x, y, r, turns, start, way, width):
        steps = int(60 * turns)
        at = []
        for k in range(steps + 1):
            t = k / steps
            a = start + way * t * turns * 2 * math.pi
            at.append((x + math.cos(a) * r * (1 - t) ** 0.8, y + math.sin(a) * r * (1 - t) ** 0.8))
        self.path(at, width)

    def mask(self, soft=0.0):
        m = np.asarray(self.image.resize((self.w, self.h), Image.LANCZOS), float) / 255
        return gaussian_filter(m, soft) if soft else m


def bezier(p, q, r, n=14):
    return [((1 - t) ** 2 * p[0] + 2 * t * (1 - t) * q[0] + t * t * r[0],
             (1 - t) ** 2 * p[1] + 2 * t * (1 - t) * q[1] + t * t * r[1]) for t in (k / n for k in range(n + 1))]


def bird(pen, x, y, size, turn, flap):
    """A swallow with long wings and a forked tail."""
    outline = (bezier((1, 0), (0.7, -0.16), (0.32, -0.13)) + bezier((0.32, -0.13), (0.15, -0.6 * flap), (-0.55, -1.15 * flap))
               + bezier((-0.55, -1.15 * flap), (-0.25, -0.5 * flap), (-0.18, -0.1)) + bezier((-0.18, -0.1), (-0.6, -0.1), (-1.15, -0.3))
               + bezier((-1.15, -0.3), (-0.8, -0.04), (-0.72, 0)) + bezier((-0.72, 0), (-0.8, 0.05), (-1.1, 0.2))
               + bezier((-1.1, 0.2), (-0.6, 0.12), (-0.15, 0.12)) + bezier((-0.15, 0.12), (-0.3, 0.5), (-0.15, 0.95))
               + bezier((-0.15, 0.95), (0.3, 0.55), (0.42, 0.1)) + bezier((0.42, 0.1), (0.75, 0.14), (1, 0)))
    c, s = math.cos(turn), math.sin(turn)
    pen.shape([(x + (px * c - py * s) * size, y + (px * s + py * c) * size) for px, py in outline])


def heads(rng, w, h, cx, cy, wide, r):
    """A bank of clouds: round heads close together, highest in the middle, on a long flat body. Depth under its edge, in pixels."""
    y, x = np.mgrid[0:h, 0:w].astype(float)
    body = 0.9 * r
    depth = body * (1 - np.sqrt(((x - cx) / (wide * 1.12)) ** 2 + ((y - cy - 0.35 * r) / body) ** 2))
    n = max(4, int(wide / r * 2.6))
    for k in range(n):
        t = (k + 0.5) / n * 2 - 1
        q = r * rng.uniform(0.7, 1.12) * (1.1 - 0.62 * t * t)
        px, py = cx + t * wide * 0.92 + rng.uniform(-0.15, 0.15) * r, cy - (1 - t * t) * r * rng.uniform(0.25, 0.95)
        depth = np.maximum(depth, q - np.hypot(x - px, (y - py) * 1.1))
    return depth


def painted(rng, w, h, stops, clumps, dry):
    """Flat banks of cloud over one another, each with a worn pale contour inside its edge."""
    y, x = np.mgrid[0:h, 0:w].astype(float)
    image = np.stack([np.interp(y / h, [s[0] for s in stops], [rgb(s[1])[c] for s in stops]) for c in range(3)], -1)
    rough, worn = noise(rng, w, h, 5) * 1.3 + noise(rng, w, h, 1.2) * 0.5, noise(rng, w, h, 15, 2)
    for cx, cy, wide, r, colour, line in clumps:
        depth = heads(rng, w, h, cx, cy, wide, r) + rough
        inside = np.clip(depth / 1.6, 0, 1)
        top = cy - 1.6 * r
        body = 0.8 - 0.72 * np.clip((y - top) / (r * 3), 0, 1) + 0.09 * dry
        image = blend(image, rgb(colour), inside * np.clip(body, 0, 1))
        at = r * 0.13
        rim = np.exp(-((depth - at) / 1.1) ** 2) + 0.5 * np.exp(-((depth - 2 * at) / 0.9) ** 2)
        image = blend(image, rgb(line), np.clip(rim * (0.16 + 0.24 * worn) * np.clip(1.25 - (y - top) / (r * 2.2), 0, 1), 0, 0.5))
    return image


def night(w=1680, h=1050):
    rng = np.random.default_rng(1883)
    y, x = np.mgrid[0:h, 0:w].astype(float)
    dry = combed(rng, curls(rng, w, h, 16, 120), 1.0, 16)
    broad = noise(rng, w, h, 36, 2)
    blues = ["0d2c68", "0f3780", "11316a", "0b2656", "163f7f"]
    dull = ["232c3c", "2d2f38", "1a2136", "332f30"]
    clumps = []
    for k in range(27):
        v = 0.05 + 0.78 * k / 26
        colour = dull[rng.integers(4)] if rng.random() < 0.34 else blues[rng.integers(5)]
        if v < 0.3: colour = ["0b1d42", "141a34", "10233f", "0c2657"][rng.integers(4)]
        clumps.append((((k * 0.382) % 1 + rng.uniform(-0.05, 0.05)) * w, (v + 0.07) * h, rng.uniform(190, 420), rng.uniform(48, 96),
                       colour, "c9a86a" if rng.random() < 0.22 else "8ea4c8"))
    stops = [(0, "060d1b"), (0.3, "08172f"), (0.6, "0b2450"), (0.86, "0e3274"), (1, "0e3274")]
    image = painted(rng, w, h, stops, clumps, dry)
    # Scrolls, birds and stars.
    lines, birds, stars = Pen(w, h, 2), Pen(w, h, 2), Pen(w, h, 2)
    for _ in range(26):
        cx, cy, r, way = rng.uniform(0, w), rng.uniform(0.02, 0.74) * h, rng.uniform(14, 34), rng.choice([-1, 1])
        lines.spiral(cx, cy, r, rng.uniform(1.5, 2.3), rng.uniform(0, 6.3), way, 1.4)
        lines.spiral(cx + r * 1.6, cy + r * 0.5, r * 0.6, 1.7, rng.uniform(0, 6.3), -way, 1.2)
    for k in range(14):
        bird(birds, 60 + k * 120 + rng.uniform(-24, 24), h * (0.3 + 0.08 * math.sin(k * 0.8)) + rng.uniform(-26, 26),
             rng.uniform(26, 46), -0.22 + rng.uniform(-0.25, 0.25), rng.uniform(0.7, 1.1))
    for _ in range(22):
        cx, cy, r, a = rng.uniform(0, w), rng.uniform(0.3, 0.8) * h, rng.uniform(4, 11), rng.uniform(-0.3, 0.3)
        points = [(cx + math.sin(a + k * math.pi / 4) * r * (0.26 if k % 2 else 1), cy - math.cos(a + k * math.pi / 4) * r * (0.26 if k % 2 else 1))
                  for k in range(9)]
        if r > 7: stars.path(points, 1.2)
        else: stars.shape(points)
    wear = np.clip(0.75 + 0.3 * dry, 0.15, 1)
    image = blend(image, rgb("7f98c4"), lines.mask() * 0.2 * wear)
    image = blend(image, rgb("93a0b6"), birds.mask() * 0.2 * wear)
    image = blend(image, rgb("d99a4e"), stars.mask() * 0.6 * wear)
    # The pale ground at the foot, with an evening's colours along its edge.
    depth = y - 0.915 * h - 9 * noise(rng, w, h, 26, 5)[:1] - 4 * noise(rng, w, h, 2, 9)
    ground = np.stack([np.interp(depth, [0, 26, 62, 120], [rgb(c)[k] for c in ("8e86a8", "cfaab4", "dcc3ac", "d6c9ca")]) for k in range(3)], -1)
    haze = np.clip((depth + 60) / 60, 0, 1) ** 2 * 0.45
    image = blend(image, rgb("6f83ad"), haze * np.clip(0.75 + 0.25 * broad, 0, 1))
    image = blend(image, ground, np.clip(depth / 16, 0, 1) * 0.96)
    grain = rng.standard_normal((h, w))
    return image * (1 + 0.034 * dry + 0.05 * broad + 0.028 * grain)[..., None] + (1.1 * grain)[..., None]


def sky(w=2880, h=150):
    """The header's upper row, darker at the top. Where it repeats it is mirrored."""
    rng = np.random.default_rng(1875)
    dry = combed(rng, curls(rng, w, h, 24, 60), 1.0, 14)
    broad = noise(rng, w, h, 22, 3)
    clumps = []
    for k in range(30):
        v = 0.4 + 0.85 * k / 29
        colour = ["0d2a60", "0f367e", "1a2238", "0b2250", "272c38", "133c80"][rng.integers(6)]
        clumps.append((((k * 0.382) % 1) * w, v * h, rng.uniform(120, 330), rng.uniform(22, 42), colour,
                       "c9a86a" if rng.random() < 0.25 else "8ea4c8"))
    image = painted(rng, w, h, [(0, "050b17"), (0.5, "08193a"), (1, "0e3274")], clumps, dry)
    lines, birds = Pen(w, h), Pen(w, h)
    for _ in range(34):
        lines.spiral(rng.uniform(0, w), rng.uniform(0, 0.7) * h, rng.uniform(10, 24), rng.uniform(1.5, 2.3), rng.uniform(0, 6.3),
                     rng.choice([-1, 1]), 1.5)
    for k in range(17):
        bird(birds, 90 + k * 168 + rng.uniform(-40, 40), h * rng.uniform(0.24, 0.55), rng.uniform(20, 34),
             -0.18 + rng.uniform(-0.25, 0.25), rng.uniform(0.7, 1.05))
    wear = np.clip(0.75 + 0.3 * dry, 0.15, 1)
    image = blend(image, rgb("7f98c4"), lines.mask() * 0.24 * wear)
    image = blend(image, rgb("93a0b6"), birds.mask() * 0.3 * wear)
    grain = rng.standard_normal((h, w))
    return image * (1 + 0.035 * dry + 0.05 * broad + 0.03 * grain)[..., None] + grain[..., None]


def gold(w=1800, h=200):
    """The band: old gold with scrolls, arches and a mosaic, worn. Mirrored where it repeats. What shows is its middle."""
    rng = np.random.default_rng(1908)
    y, x = np.mgrid[0:h, 0:w].astype(float)
    field = curls(rng, w, h, 34, 44)
    fine, broad = combed(rng, field, 0.9), combed(rng, field, 4, 26, 2)
    image = np.broadcast_to(rgb("96682c"), (h, w, 3)).copy()
    image = blend(image, rgb("6b431b"), np.clip(noise(rng, w, h, 46, 1.8) * 0.55, 0, 1) * 0.75)
    image = blend(image, rgb("c9973f"), np.clip(noise(rng, w, h, 38, 1.6) * 0.55, 0, 1) * 0.8)
    image = blend(image, rgb("7a3a20"), np.clip(noise(rng, w, h, 50, 1.4) * 0.5 - 0.35, 0, 1) * 0.6)
    # Mosaics of small stones.
    stone = 12
    tones = [rgb(c) for c in ("4e2c12", "7a4a1a", "a8742a", "d9ab4c", "ecc76d", "5b3b22")]
    for left, wide, high in ((250, 15, 5), (700, 11, 8), (1130, 17, 4), (1560, 12, 7)):
        for i in range(wide):
            for j in range(high):
                if rng.random() < 0.13 + 0.5 * (j / high) ** 2: continue
                a, b = left + i * stone, 24 + j * stone
                image[b:b + stone - 1, a:a + stone - 1] = image[b:b + stone - 1, a:a + stone - 1] * 0.35 + tones[rng.integers(6)] * 0.65
                image[b + stone - 1, a:a + stone] *= 0.6
    dark, bright = Pen(w, h), Pen(w, h)
    for _ in range(46):
        cx, cy, r, way = rng.uniform(0, w), rng.uniform(26, 176), rng.uniform(13, 36), rng.choice([-1, 1])
        a, turns = rng.uniform(0, 6.3), rng.uniform(1.6, 2.6)
        dark.spiral(cx, cy, r, turns, a, way, 2.6)
        bright.spiral(cx - 1.4, cy - 1.4, r, turns, a, way, 1.1)
    for cx in (110, 560, 960, 1040, 1420):
        for r in (64, 56, 40, 34):
            arc = [(cx + math.cos(k / 40 * math.pi) * r, 126 - math.sin(k / 40 * math.pi) * r * 1.05) for k in range(41)]
            arc = [(cx + r, 200)] + arc + [(cx - r, 200)]
            dark.path(arc, 2)
            bright.path([(px - 1.2, py - 1.2) for px, py in arc], 0.9)
    worn = np.clip(0.7 + 0.4 * fine, 0.1, 1)
    image = blend(image, rgb("45270f"), dark.mask() * 0.5 * worn)
    image = blend(image, rgb("ecc878"), bright.mask() * 0.55 * worn)
    return image * (1 + 0.05 * fine + 0.06 * broad + 0.03 * rng.standard_normal((h, w)))[..., None]


def plate(w=234, h=128):
    """What lies on a dark button: a cool tint at the upper left, and scratches. Light and dark on nothing."""
    rng = np.random.default_rng(134)
    y, x = np.mgrid[0:h, 0:w].astype(float)
    fine = combed(rng, curls(rng, w, h, 7, 34), 0.8)
    broad = noise(rng, w, h, 13)
    cool = np.clip(1 - (x / w + y / h) * 1.25 + 0.25 * broad, 0, 1)
    colour = blend(np.broadcast_to(rgb("8a6a3c"), (h, w, 3)), rgb("3c4a78"), cool)
    light = np.clip(0.10 * fine + 0.07 * broad + 0.10 * cool, 0, 0.32)
    shade = np.clip(-0.09 * fine - 0.07 * broad, 0, 0.3)
    alpha = np.maximum(light, shade)
    colour = np.where((light >= shade)[..., None], colour, 0.0)
    return np.dstack([colour, alpha * 255])


def save(image, name, **how):
    mode = "RGBA" if image.shape[2] == 4 else "RGB"
    Image.fromarray(np.clip(image, 0, 255).astype(np.uint8), mode).save(OUT / name, **how)
    print(name, (OUT / name).stat().st_size)


save(night(), "silver-night.jpg", quality=82, optimize=True)
save(sky(), "silver-sky.jpg", quality=84, optimize=True)
save(gold(), "silver-gold.jpg", quality=84, optimize=True)
save(plate(), "silver-plate.webp", quality=70, alpha_quality=60, method=6)
