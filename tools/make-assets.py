"""Generate the Battery Bar app icon, tray icon and subtle grain texture."""
from pathlib import Path
import math
import random

from PIL import Image, ImageDraw, ImageFilter


ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src" / "wwwroot" / "assets"
RESOURCES = ROOT / "src" / "BatteryBar" / "Resources"
ASSETS.mkdir(parents=True, exist_ok=True)
RESOURCES.mkdir(parents=True, exist_ok=True)


def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(len(a)))


def make_icon(size=1024):
    """A warm glass tile with a half-filled battery + side rail mark."""
    s = size / 256.0
    aa = 3
    big = Image.new("RGBA", (size * aa, size * aa), (0, 0, 0, 0))
    d = ImageDraw.Draw(big)
    S = s * aa

    def sc(v):
        return int(round(v * S))

    # Rounded tile with a vertical dark-warm gradient.
    tile_mask = Image.new("L", big.size, 0)
    ImageDraw.Draw(tile_mask).rounded_rectangle(
        (sc(8), sc(8), sc(248), sc(248)), radius=sc(60), fill=255
    )
    grad = Image.new("RGBA", big.size)
    gp = grad.load()
    top = (48, 38, 25)
    bottom = (18, 14, 10)
    for y in range(big.size[1]):
        t = y / max(1, big.size[1] - 1)
        col = lerp(top, bottom, t)
        for x in range(big.size[0]):
            gp[x, y] = (*col, 255)
    # Warm top-right glow.
    glow = Image.new("RGBA", big.size, (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gd.ellipse((sc(100), sc(-70), sc(360), sc(190)), fill=(181, 135, 72, 70))
    glow = glow.filter(ImageFilter.GaussianBlur(sc(48)))
    grad = Image.alpha_composite(grad, glow)
    big.paste(grad, (0, 0), tile_mask)
    d = ImageDraw.Draw(big)
    # Inset rim.
    d.rounded_rectangle(
        (sc(10), sc(10), sc(246), sc(246)),
        radius=sc(58),
        outline=(255, 246, 228, 34),
        width=max(1, sc(2)),
    )

    cream = (245, 237, 223, 255)
    cream_soft = (245, 237, 223, 180)
    # Battery outline.
    d.rounded_rectangle(
        (sc(40), sc(77), sc(200), sc(181)),
        radius=sc(27),
        outline=cream,
        width=sc(10),
    )
    # Battery terminal.
    d.rounded_rectangle(
        (sc(207), sc(103), sc(224), sc(155)),
        radius=sc(8),
        fill=cream,
    )
    # Sidebar rail (the filled part) inside the battery.
    rail_box = (sc(53), sc(90), sc(105), sc(168))
    d.rounded_rectangle(rail_box, radius=sc(15), fill=cream)
    # Three tiny notch lines make the rail read as a sidebar, not just a bar.
    for yy in (115, 129, 143):
        d.rounded_rectangle(
            (sc(64), sc(yy), sc(95), sc(yy + 5)),
            radius=sc(2.5),
            fill=(36, 28, 19, 255),
        )
    # Two short cream "device" pills on the right, keyboard-like + mouse dot.
    d.rounded_rectangle(
        (sc(121), sc(105), sc(184), sc(120)),
        radius=sc(7.5),
        fill=cream_soft,
    )
    d.rounded_rectangle(
        (sc(121), sc(133), sc(161), sc(147)),
        radius=sc(7),
        fill=cream_soft,
    )
    d.ellipse((sc(170), sc(133), sc(184), sc(147)), fill=cream_soft)

    big = big.resize((size, size), Image.Resampling.LANCZOS)
    return big


def make_noise():
    """A tiny transparent grain texture, used behind the glass gradients."""
    random.seed(17)
    size = 128
    img = Image.new("RGBA", (size, size))
    px = img.load()
    for y in range(size):
        for x in range(size):
            v = random.random()
            # Sparse dark/light specks with low alpha.
            if v < 0.5:
                alpha = int((0.5 - v) * 26)
                px[x, y] = (0, 0, 0, alpha)
            else:
                alpha = int((v - 0.5) * 22)
                px[x, y] = (255, 242, 219, alpha)
    img.save(ASSETS / "grain.png", optimize=True)


def main():
    icon = make_icon()
    icon.save(ASSETS / "app-icon.png")
    icon.save(ROOT / "design" / "app-icon.png")
    ico_sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (20, 20), (16, 16)]
    icon.save(RESOURCES / "app.ico", format="ICO", sizes=ico_sizes)
    make_noise()
    print("assets written:", ASSETS, RESOURCES)


if __name__ == "__main__":
    main()
