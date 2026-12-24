"""Generate the application icon (assets/app.ico + assets/app.png)."""
from PIL import Image, ImageDraw, ImageFilter
import os

SIZE = 1024
OUT_DIR = os.path.join(os.path.dirname(__file__), "..", "src", "TaskbarLyricsLite", "Assets")
os.makedirs(OUT_DIR, exist_ok=True)

# Gradient base: #4C8DFF -> #7B5CFF (diagonal)
base = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
grad = Image.new("RGBA", (SIZE, SIZE))
px = grad.load()
c1 = (76, 141, 255)
c2 = (123, 92, 255)
for y in range(SIZE):
    for x in range(SIZE):
        t = (x + y) / (2 * SIZE - 2)
        px[x, y] = (
            int(c1[0] + (c2[0] - c1[0]) * t),
            int(c1[1] + (c2[1] - c1[1]) * t),
            int(c1[2] + (c2[2] - c1[2]) * t),
            255,
        )

mask = Image.new("L", (SIZE, SIZE), 0)
d = ImageDraw.Draw(mask)
d.rounded_rectangle((40, 40, SIZE - 40, SIZE - 40), radius=232, fill=255)
base.paste(grad, (0, 0), mask)

# Soft inner highlight at the top
hl = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
dh = ImageDraw.Draw(hl)
dh.ellipse((120, -420, SIZE - 120, 520), fill=(255, 255, 255, 34))
hl.putalpha(Image.composite(hl.getchannel("A"), Image.new("L", (SIZE, SIZE), 0), mask))
base = Image.alpha_composite(base, hl)

# Two lyric lines (rounded bars): long top line, shorter bottom line
draw = ImageDraw.Draw(base)
draw.rounded_rectangle((212, 356, 812, 452), radius=48, fill=(255, 255, 255, 255))
draw.rounded_rectangle((212, 512, 652, 608), radius=48, fill=(255, 255, 255, 196))
# small "singing" dot accent after the second line
draw.ellipse((700, 512, 796, 608), fill=(255, 226, 130, 255))

# Subtle shadow under bars for depth
shadow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
ds = ImageDraw.Draw(shadow)
ds.rounded_rectangle((212, 372, 812, 468), radius=48, fill=(20, 30, 80, 90))
ds.rounded_rectangle((212, 528, 652, 624), radius=48, fill=(20, 30, 80, 70))
shadow = shadow.filter(ImageFilter.GaussianBlur(18))
shadow.putalpha(Image.composite(shadow.getchannel("A"), Image.new("L", (SIZE, SIZE), 0), mask))
# put shadow underneath bars: rebuild
final = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
final = Image.alpha_composite(final, base.copy().crop((0, 0, 0, 0)).resize((SIZE, SIZE))) if False else base
# simpler: composite shadow before bars
layers = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
layers = Image.alpha_composite(layers, shadow)
bars = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
db = ImageDraw.Draw(bars)
db.rounded_rectangle((212, 356, 812, 452), radius=48, fill=(255, 255, 255, 255))
db.rounded_rectangle((212, 512, 652, 608), radius=48, fill=(255, 255, 255, 205))
db.ellipse((700, 512, 796, 608), fill=(255, 226, 130, 255))
img = Image.alpha_composite(Image.alpha_composite(layers, base), bars)

# Crop the transparent margin slightly so the icon reads larger at 16px
img = img.crop((40, 40, SIZE - 40, SIZE - 40)).resize((SIZE, SIZE), Image.LANCZOS)

png_path = os.path.join(OUT_DIR, "app.png")
img.resize((256, 256), Image.LANCZOS).save(png_path)

ico_sizes = [256, 128, 64, 48, 40, 32, 24, 20, 16]
ico_path = os.path.join(OUT_DIR, "app.ico")
img.save(ico_path, format="ICO", sizes=[(s, s) for s in ico_sizes])
print("written", png_path, ico_path)
