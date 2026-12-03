# -*- coding: utf-8 -*-
"""Render the Simplified Chinese quad HUD and original hand illustrations.

Use Noto Sans SC (SIL OFL 1.1), available from the Noto CJK project. The game
ships the rendered textures, and the generator reads a single source of copy.
"""
import argparse
import json
import math
import re
import uuid
from pathlib import Path

from fontTools.ttLib import TTFont
from PIL import Image, ImageDraw, ImageFont


TOOLS = Path(__file__).resolve().parent
OUT = TOOLS.parent / "unity/PinchDropAR/Assets/PinchDrop/UI/Resources/Text"
COPY = TOOLS / "localization/zh-CN.json"
WINDOWS_FONT = Path("C:/Windows/Fonts/NotoSansSC-VF.ttf")


def render(text, font):
    draw = ImageDraw.Draw(Image.new("RGBA", (1, 1)))
    box = draw.multiline_textbbox((0, 0), text, font=font, spacing=7, align="center", stroke_width=3)
    frame = Image.new("RGBA", (math.ceil(box[2] - box[0]) + 20, math.ceil(box[3] - box[1]) + 20))
    ImageDraw.Draw(frame).multiline_text(
        (10 - box[0], 10 - box[1]), text, font=font, spacing=7, align="center",
        fill=(252, 254, 255, 255), stroke_width=3, stroke_fill=(16, 30, 45, 255),
    )
    return frame


def hand(pinched):
    frame = Image.new("RGBA", (192, 192))
    draw = ImageDraw.Draw(frame)
    palm = [(75, 149), (67, 126), (70, 102), (92, 87), (129, 94), (143, 115), (139, 147), (128, 167), (91, 166)]
    draw.polygon(palm, fill=(26, 104, 116, 90), outline=(197, 247, 237, 255), width=4)
    thumb = [(74, 119), (49, 104), (46, 87)] if not pinched else [(74, 119), (54, 94), (80, 67)]
    index = [(91, 88), (85, 59), (83, 33)] if not pinched else [(91, 88), (98, 66), (80, 67)]
    for finger in (thumb, index, [(108, 89), (110, 42), (114, 23)],
                   [(124, 93), (135, 52), (138, 39)], [(137, 104), (151, 75), (155, 64)]):
        draw.line(finger, fill=(197, 247, 237, 255), width=6, joint="curve")
    for x, y in (thumb[-1], index[-1]):
        draw.ellipse((x - 8, y - 8, x + 8, y + 8), fill=(255, 202, 121, 255))
    return frame


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--font", type=Path, default=WINDOWS_FONT)
    args = parser.parse_args()
    copy = json.loads(COPY.read_text(encoding="utf-8"))
    lines = copy["lines"]
    for scene, name in copy["scenes"].items():
        for count in range(4):
            lines[f"prog_{scene}_{count}"] = copy["progress"].format(name=name, count=count)

    with TTFont(args.font, fontNumber=0) as info:
        glyphs = info.getBestCmap()
        missing = sorted({ch for line in lines.values() for ch in line if not ch.isspace() and ord(ch) not in glyphs})
        if missing:
            raise ValueError(f"Missing CJK font glyphs: {''.join(missing)}")
    font = ImageFont.truetype(str(args.font), 54)
    try:
        font.set_variation_by_axes([650])
    except OSError:
        pass  # Static Noto Sans SC weights are supported too.
    template = "\n".join(line.rstrip() for line in (OUT / "tip_pickup.png.meta").read_text(encoding="utf-8").splitlines()) + "\n"
    images = {name: render(text, font) for name, text in lines.items()}
    images.update(hand_open=hand(False), hand_pinch=hand(True))
    for key, image in sorted(images.items()):
        if max(image.size) > 2048 or image.getbbox() is None:
            raise ValueError(f"Invalid UI texture geometry: {key}: {image.size}")
        image.save(OUT / f"{key}.png")
        meta = OUT / f"{key}.png.meta"
        if not meta.exists():
            guid = uuid.uuid5(uuid.NAMESPACE_URL, f"echobloom://hud/{key}").hex
            meta.write_text(re.sub(r"(?m)^guid: \w+$", f"guid: {guid}", template), encoding="utf-8")
    print(f"Generated {len(images)} complete alpha textures")


if __name__ == "__main__":
    main()
