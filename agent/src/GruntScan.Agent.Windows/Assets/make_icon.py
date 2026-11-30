"""Build icon.ico from icon.svg; 16 and 20 px come from icon-16.svg / icon-20.svg.

    uv run --no-project --with cairosvg --with pillow python make_icon.py

The small sizes are drawn on the pixel grid by hand: scaled down, the 32 px strokes blur.
"""

import io
from pathlib import Path

import cairosvg
from PIL import Image

HERE = Path(__file__).parent
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def render(size: int) -> Image.Image:
    own = HERE / f"icon-{size}.svg"
    svg = (own if own.exists() else HERE / "icon.svg").read_bytes()
    png = cairosvg.svg2png(bytestring=svg, output_width=size, output_height=size)
    return Image.open(io.BytesIO(png)).convert("RGBA")


def main() -> None:
    images = [render(size) for size in SIZES]
    images[-1].save(
        HERE / "icon.ico",
        format="ICO",
        sizes=[(size, size) for size in SIZES],
        append_images=images[:-1],
    )


if __name__ == "__main__":
    main()
