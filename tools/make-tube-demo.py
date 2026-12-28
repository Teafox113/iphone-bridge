"""Render the four transfer sprites for the README. Windows + Pillow, no app dependencies."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
UI = ImageFont.truetype("msjhbd.ttc", 19)
DIGITS = ImageFont.truetype("consolab.ttf", 24)
CAPTION = ImageFont.truetype("msjhbd.ttc", 16)
PALETTES = [
    ("清爽原生", "#f1f5fb", "#e9f0ff", "#24458b", "#f9fdff", "#3377ef", "#80d4ff", "#ffffff"),
    ("深色工作台", "#161f29", "#091a17", "#73cfbc", "#15392f", "#10aa8b", "#60f3ca", "#dbfff3"),
    ("暖白效率", "#fffdf7", "#f4eddb", "#415b3a", "#fffcef", "#da8937", "#ffca60", "#fff4c8"),
    ("GBA 像素", "#c2d1a9", "#203125", "#bfda94", "#2a432d", "#7fa45b", "#b3d577", "#e3f5ad"),
]


def render(frame):
    im = Image.new("RGB", (960, 322), "#ffffff")
    d = ImageDraw.Draw(im)
    percent = min(100, frame * 100 // 84)
    for i, (title, bg, field, ink, glass, water, surface, shine) in enumerate(PALETTES):
        left = i * 238 + 10
        cx = left + 113
        text = ink if i != 3 else "#233c27"
        d.rounded_rectangle((left, 8, left + 225, 312), 3 if i == 3 else 22, bg)
        d.text((cx, 37), f"0{i+1}   {title}", font=UI, anchor="mm", fill=text)
        d.rounded_rectangle((left + 14, 65, left + 211, 241), 2 if i == 3 else 16, field)

        def block(x, y, w, h, color):
            x, y = cx - 75 + x * 6, 78 + y * 6
            d.rectangle((x, y, x + w * 6 - 1, y + h * 6 - 1), color)

        for x, y, w, h in [(7, 5, 11, 3), (8, 7, 9, 14), (9, 21, 7, 1), (10, 22, 5, 1)]:
            block(x, y, w, h, ink)
        for x, y, w, h in [(8, 6, 9, 1), (9, 7, 7, 13), (10, 20, 5, 1), (11, 21, 3, 1)]:
            block(x, y, w, h, glass)
        level = 21 - percent * 14 // 100
        if percent:
            for y in range(level, 22):
                edge = 9 + max(0, y - 19)
                block(edge, y, 25 - edge * 2, 1, surface if y == level else water)
            if level < 17:
                block(13, 18, 1, 1, surface)
                block(11, 16, 1, 1, shine)
        block(10, 8, 1, 6, shine)
        for n in range(5):
            block(14+n % 2, 8+n*2, 2-n % 2, 1, ink)
        tick = frame % 14
        if percent == 100:
            block(17, 14, 6, 6, ink)
            for x, y in [(18, 16), (19, 17), (20, 16), (21, 15)]:
                block(x, y, 1, 1, glass)
            for x, y in [(5, 9), (19, 2)]:
                block(x-1, y, 3, 1, surface)
                block(x, y-1, 1, 3, surface)
        elif tick < 11:
            y = int((level - 4) * (tick / 10) ** 2)
            block(12, y, 1, 3, water)
            block(11, y+2, 3, 2, water)
            block(11, y+2, 1, 1, surface)
        else:
            block(11, level-1, 3, 1, surface)
            block(10, level-3, 1, 1, water)
            block(14, level-2, 1, 1, water)
        d.text((cx - 39, 275), "已儲存" if percent == 100 else "傳送中", font=CAPTION, anchor="mm", fill=text)
        d.text((cx + 38, 275), f"{percent}%", font=DIGITS, anchor="mm", fill=text)
    return im


if __name__ == "__main__":
    frames = [render(frame) for frame in range(85)]
    frames[0].save(ROOT / "docs" / "transfer-themes.gif", save_all=True, append_images=frames[1:],
                   loop=0, duration=[80] * 84 + [1600], optimize=True)
