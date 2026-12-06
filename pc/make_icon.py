"""Genera bobcam.ico (cámara blanca sobre baldosa turquesa) para el EXE."""
from PIL import Image, ImageDraw

SIZE = 1024
image = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
draw = ImageDraw.Draw(image)

margin = int(SIZE * 0.035)
radius = int(SIZE * 0.22)
teal = (0, 168, 143, 255)
white = (255, 255, 255, 255)

draw.rounded_rectangle(
    [margin, margin, SIZE - margin, SIZE - margin],
    radius=radius,
    fill=teal,
)


def x(value):
    return margin + value / 108.0 * (SIZE - 2 * margin)


def y(value):
    return margin + value / 108.0 * (SIZE - 2 * margin)


def r(value):
    return value / 108.0 * (SIZE - 2 * margin)


# Cuerpo y joroba superior de la cámara
draw.rounded_rectangle([x(26), y(40), x(82), y(82)], radius=r(6), fill=white)
draw.rounded_rectangle([x(45), y(29), x(63), y(45)], radius=r(4), fill=white)

# Objetivo (agujero turquesa), destello y flash
cx, cy = x(54), y(61)
rr = r(15)
draw.ellipse([cx - rr, cy - rr, cx + rr, cy + rr], fill=teal)
gx, gy, gr = x(48), y(57), r(3)
draw.ellipse([gx - gr, gy - gr, gx + gr, gy + gr], fill=white)
fx, fy, fr = x(74), y(47), r(2.5)
draw.ellipse([fx - fr, fy - fr, fx + fr, fy + fr], fill=teal)

base = image.resize((256, 256), Image.LANCZOS)
base.save("bobcam_icon_preview.png")
base.save("bobcam.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("bobcam.ico generado")
