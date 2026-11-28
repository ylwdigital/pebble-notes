"""Draws the Pebble Notes icon (the glass orb with a little canary note on it, as on the desktop)
and saves it as assets/pebble.ico (16-256 px) and assets/pebble.png (512 px, for the README).

    python assets/make_icon.py
"""
import math
import os
from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
N = 2048  # drawn large, then scaled down for each size


def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


def radial(size, origin, stops):
    """A radial gradient like WPF's OrbFill: distance from the origin, measured to the circle's edge."""
    img = Image.new("RGBA", (size, size))
    px = img.load()
    cx = cy = size / 2
    r = size / 2
    ox, oy = origin[0] * size, origin[1] * size
    for y in range(size):
        for x in range(size):
            dx, dy = x + 0.5 - ox, y + 0.5 - oy
            # how far along the ray from the origin to the rim this pixel is
            d = math.hypot(dx, dy)
            if d == 0:
                t = 0
            else:
                ux, uy = dx / d, dy / d
                # solve |o + s*u - c| = r for s > 0
                fx, fy = ox - cx, oy - cy
                b = fx * ux + fy * uy
                c = fx * fx + fy * fy - r * r
                s = -b + math.sqrt(max(0, b * b - c))
                t = min(1, d / s) if s > 0 else 1
            for i in range(len(stops) - 1):
                (o0, c0), (o1, c1) = stops[i], stops[i + 1]
                if t <= o1:
                    px[x, y] = lerp(c0, c1, (t - o0) / (o1 - o0) if o1 > o0 else 0)
                    break
            else:
                px[x, y] = stops[-1][1]
    return img


def hexa(s):  # "#AARRGGBB"
    s = s.lstrip("#")
    a, r, g, b = (int(s[i:i + 2], 16) for i in (0, 2, 4, 6))
    return (r, g, b, a)


def draw():
    small = 512  # gradients are computed here, then scaled up smoothly
    orb_fill = radial(small, (0.38, 0.3), [
        (0, hexa("#FF6E57C6")), (0.6, hexa("#FF3A2C72")), (0.9, hexa("#FF1C1440")), (1, hexa("#FF31266A")),
    ]).resize((N, N), Image.BICUBIC)
    mask = Image.new("L", (N, N), 0)
    pad = int(N * 0.04)
    ImageDraw.Draw(mask).ellipse((pad, pad, N - pad, N - pad), fill=255)
    canvas = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    canvas.paste(orb_fill, (0, 0), mask)

    # soft light on the top of the orb
    sheen = radial(small, (0.5, 0.3), [(0, (255, 255, 255, 70)), (0.55, (255, 255, 255, 26)), (1, (255, 255, 255, 0))])
    sw, sh = int(N * 0.76), int(N * 0.46)
    sheen = sheen.resize((sw, sh), Image.BICUBIC)
    layer = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    layer.paste(sheen, (int(N * 0.12), int(N * 0.08)))
    canvas = Image.alpha_composite(canvas, Image.composite(layer, Image.new("RGBA", (N, N)), mask))

    # the note: canary paper, lit from the top left, three lines of writing, tilted -7 degrees
    note = int(N * 0.50)
    paper = Image.new("RGBA", (note, note))
    pp = paper.load()
    light, mid, dark = (0xFF, 0xF4, 0xBE), (0xFF, 0xEE, 0x94), (0xF7, 0xE3, 0x8A)
    for y in range(note):
        for x in range(note):
            t = (x + y) / (2 * note)
            c = lerp(light, mid, t / 0.55) if t < 0.55 else lerp(mid, dark, (t - 0.55) / 0.45)
            pp[x, y] = c + (255,)
    # a slightly deeper band at the top, where the sheet was glued into the pad (fading downwards)
    band = Image.new("RGBA", (note, note), (0, 0, 0, 0))
    bp = band.load()
    bh = int(note * 0.16)
    for y in range(bh):
        for x in range(note):
            bp[x, y] = (0xEA, 0xD5, 0x78, round(150 * (1 - y / bh)))
    paper = Image.alpha_composite(paper, band)
    d = ImageDraw.Draw(paper)
    ink = (0x23, 0x22, 0x33, 140)
    lw = max(2, int(note * 0.045))
    for i, w in enumerate((0.62, 0.48, 0.57)):
        y = int(note * (0.38 + i * 0.17))
        x0 = int(note * 0.19)
        d.rounded_rectangle((x0, y, x0 + int(note * w), y + lw), radius=lw // 2, fill=ink)
    paper = paper.rotate(7, resample=Image.BICUBIC, expand=True)

    # its shadow on the glass
    shadow = Image.new("RGBA", paper.size, (0, 0, 0, 0))
    shadow.putalpha(paper.getchannel("A").point(lambda a: a * 0.55))
    shadow = shadow.filter(ImageFilter.GaussianBlur(N * 0.02))
    at = ((N - paper.size[0]) // 2, (N - paper.size[1]) // 2 + int(N * 0.01))
    canvas.alpha_composite(shadow, (at[0] + int(N * 0.01), at[1] + int(N * 0.03)))
    canvas.alpha_composite(paper, at)
    return canvas


def main():
    big = draw()
    big.resize((512, 512), Image.LANCZOS).save(os.path.join(HERE, "pebble.png"))
    sizes = [256, 128, 64, 48, 40, 32, 24, 20, 16]
    big.resize((256, 256), Image.LANCZOS).save(os.path.join(HERE, "pebble.ico"), sizes=[(s, s) for s in sizes])
    print("saved pebble.ico and pebble.png")


if __name__ == "__main__":
    main()
