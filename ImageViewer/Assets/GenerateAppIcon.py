from pathlib import Path

from PIL import Image, ImageDraw

BLUE = (0x34, 0x98, 0xDB, 255)
WHITE = (255, 255, 255, 255)
ROOT = Path(__file__).resolve().parent
ICO_PATH = ROOT.parent / "Image.ico"
PNG_PATH = ROOT / "AppIcon.png"
TITLE_PNG_PATH = ROOT / "AppIcon-20.png"

BACKGROUND = (2.0, 2.0, 62.0, 62.0, 15.0)
BACK_CARD = (13.0, 12.0, 47.0, 40.0, 5.0)
BACK_CENTER = (30.0, 26.0)
BACK_ANGLE = 10.0
BACK_ALPHA = 0.45
FRONT_CARD = (17.0, 20.0, 53.0, 50.0, 5.0)
MOUNTAINS = [(21.0, 46.0), (30.0, 35.0), (36.0, 41.0), (41.0, 36.0), (49.0, 46.0)]
SUN = (45.0, 28.0, 3.5)

SMALL = {
    16: {"front": (4, 5, 14, 13, 1.5), "mountains": [(5.0, 12.0), (8.0, 8.5), (10.0, 10.5), (11.3, 9.3), (13.0, 12.0)], "sun": None, "back_alpha": 0.6},
    18: {"front": (5, 6, 16, 15, 1.75), "mountains": [(6.0, 14.0), (9.0, 10.3), (11.2, 12.5), (12.7, 11.0), (15.0, 14.0)], "sun": (13.0, 8.6, 1.0), "back_alpha": 0.55},
    20: {"front": (5, 6, 17, 16, 2.0), "mountains": [(6.0, 15.0), (9.4, 11.0), (11.7, 13.3), (13.4, 11.7), (16.0, 15.0)], "sun": (14.0, 9.0, 1.15), "back_alpha": 0.55},
    24: {"front": (6, 7, 20, 19, 2.25), "mountains": [(7.5, 17.5), (11.3, 13.2), (13.6, 15.5), (15.5, 13.6), (18.5, 17.5)], "sun": (16.8, 10.6, 1.35), "back_alpha": 0.5},
    32: {"front": (8, 10, 27, 25, 2.75), "mountains": [(10.0, 23.0), (15.0, 17.5), (18.0, 20.5), (20.5, 18.0), (24.5, 23.0)], "sun": (22.4, 14.0, 1.8), "back_alpha": 0.5},
}

def _render(size: int) -> Image.Image:
    small = SMALL.get(size)
    ss = max(8, 1024 // size)
    px = size * ss
    unit64 = px / 64.0
    unitpx = ss

    img = Image.new("RGBA", (px, px), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    def rr(d, box, radius, unit, fill):
        x0, y0, x1, y1 = box
        d.rounded_rectangle((round(x0 * unit), round(y0 * unit), round(x1 * unit) - 1, round(y1 * unit) - 1),
                            radius=round(radius * unit), fill=fill)

    bx0, by0, bx1, by1, br = BACKGROUND
    if small:
        bx0 = by0 = 1.0 * 64 / size
        bx1 = by1 = 64 - bx0
    rr(draw, (bx0, by0, bx1, by1), br, unit64, BLUE)

    alpha = small["back_alpha"] if small else BACK_ALPHA
    layer = Image.new("RGBA", (px, px), (0, 0, 0, 0))
    ld = ImageDraw.Draw(layer)
    x0, y0, x1, y1, r = BACK_CARD
    rr(ld, (x0, y0, x1, y1), r, unit64, (255, 255, 255, round(255 * alpha)))
    layer = layer.rotate(BACK_ANGLE, resample=Image.Resampling.BICUBIC,
                         center=(BACK_CENTER[0] * unit64, BACK_CENTER[1] * unit64))
    img = Image.alpha_composite(img, layer)
    draw = ImageDraw.Draw(img)

    if small:
        fx0, fy0, fx1, fy1, fr = small["front"]
        rr(draw, (fx0, fy0, fx1, fy1), fr, unitpx, WHITE)
        pts = small["mountains"]
        unit = unitpx
        sun = small["sun"]
    else:
        fx0, fy0, fx1, fy1, fr = FRONT_CARD
        rr(draw, (fx0, fy0, fx1, fy1), fr, unit64, WHITE)
        pts = MOUNTAINS
        unit = unit64
        sun = SUN

    draw.polygon([(round(x * unit), round(y * unit)) for x, y in pts], fill=BLUE)
    if sun:
        sx, sy, sr = sun
        draw.ellipse((round((sx - sr) * unit), round((sy - sr) * unit),
                      round((sx + sr) * unit), round((sy + sr) * unit)), fill=BLUE)

    method = Image.Resampling.BOX if small else Image.Resampling.LANCZOS
    return img.resize((size, size), method)

def main() -> None:
    sizes = (16, 18, 20, 24, 32, 40, 48, 64, 128, 256)
    frames = {size: _render(size) for size in sizes}

    frames[256].save(PNG_PATH, format="PNG", optimize=True)
    frames[20].save(TITLE_PNG_PATH, format="PNG", optimize=True)
    frames[256].save(
        ICO_PATH,
        format="ICO",
        append_images=[frames[size] for size in reversed(sizes[:-1])],
        sizes=[(size, size) for size in sizes],
    )

    print(f"Generated {PNG_PATH}")
    print(f"Generated {TITLE_PNG_PATH}")
    print(f"Generated {ICO_PATH}: {', '.join(f'{size}px' for size in sizes)}")

if __name__ == "__main__":
    main()
