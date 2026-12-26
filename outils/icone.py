"""Génère src/PcOptimizer.App/Assets/app.ico (16 à 256 px) à partir du tracé du logo.

Même géométrie que Controls/Logo.cs : un disque vu en plan dont un quart est détaché.
Usage : python3 outils/icone.py   (nécessite Pillow)
"""
from pathlib import Path

from PIL import Image, ImageDraw

GRID = 32
SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
OVERSAMPLING = 16
BODY = (20, 130, 114, 255)
QUARTER = (95, 203, 182, 255)
OUTPUT = Path(__file__).resolve().parent.parent / "src" / "PcOptimizer.App" / "Assets" / "app.ico"


def draw(size: int) -> Image.Image:
    # Chaque taille est dessinée à part puis réduite : les petites restent nettes.
    pixels = size * OVERSAMPLING
    unit = pixels / GRID

    def layer(center: tuple[float, float], outer: float, inner: float, start: int, end: int, color: tuple) -> Image.Image:
        # L'anneau est découpé avec un masque, pour que le trou soit transparent.
        mask = Image.new("L", (pixels, pixels), 0)
        pen = ImageDraw.Draw(mask)

        def box(radius: float) -> list[float]:
            return [(center[0] - radius) * unit, (center[1] - radius) * unit, (center[0] + radius) * unit, (center[1] + radius) * unit]

        pen.pieslice(box(outer), start, end, fill=255)
        pen.ellipse(box(inner), fill=0)
        image = Image.new("RGBA", (pixels, pixels), color[:3] + (0,))
        image.paste(color, mask=mask)
        return image

    image = layer((14.5, 17.5), 13, 4.5, 0, 270, BODY)
    image.alpha_composite(layer((18, 14), 12.5, 4.4, 270, 360, QUARTER))
    return image.resize((size, size), Image.LANCZOS)


def main() -> None:
    images = [draw(size) for size in SIZES]
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    images[-1].save(OUTPUT, format="ICO", sizes=[(s, s) for s in SIZES], append_images=images[:-1])


if __name__ == "__main__":
    main()
