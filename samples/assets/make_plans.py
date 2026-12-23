"""Обезличенный демонстрационный план: здание 40 x 24 м, лист A3, масштаб 1:100. Нужны reportlab и Pillow."""
import os
from reportlab.pdfgen import canvas
from reportlab.lib.units import mm
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
FONT = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
W, H = 42.0, 29.7          # лист в метрах при масштабе 1:100
OX, OY = 1.0, 2.5          # левый верхний угол здания на листе
WALLS = [((0, 0), (40, 0)), ((40, 0), (40, 24)), ((40, 24), (0, 24)), ((0, 24), (0, 0)),
         ((0, 10), (40, 10)), ((0, 14), (40, 14)), ((10, 0), (10, 10)), ((20, 0), (20, 10)), ((30, 0), (30, 10)),
         ((13, 14), (13, 24)), ((27, 14), (27, 24))]
ROOMS = {1: [("Склад", 5, 3), ("Кабинет 101", 15, 3), ("Кабинет 102", 25, 2), ("Кабинет 103", 35, 3), ("Коридор", 15, 11),
             ("Серверная", 6, 19), ("Торговый зал", 20, 19), ("Приёмка", 33, 22)],
         2: [("Архив", 5, 3), ("Кабинет 201", 15, 3), ("Кабинет 202", 25, 3), ("Кабинет 203", 35, 3), ("Коридор", 15, 11),
             ("Переговорная", 6, 19), ("Офис", 20, 19), ("Бухгалтерия", 33, 22)]}

pdfmetrics.registerFont(TTFont("DejaVu", FONT))
c = canvas.Canvas(os.path.join(HERE, "plan.pdf"), pagesize=(420 * mm, 297 * mm), invariant=1)
c.setTitle("Демонстрационный план")
for page in (1, 2):
    pt = lambda x, y: ((x + OX) * 10 * mm, (H - y - OY) * 10 * mm)
    c.setLineWidth(2)
    for a, b in WALLS:
        c.line(*pt(*a), *pt(*b))
    c.setFont("DejaVu", 9)
    for name, x, y in ROOMS[page]:
        c.drawCentredString(*pt(x, y), name)
    c.setLineWidth(0.5)
    for a, b, label in (((0, -1), (40, -1), "40 000"), ((0, 25), (10, 25), "10 000")):
        c.line(*pt(*a), *pt(*b))
        for p in (a, b):
            x, y = pt(*p)
            c.line(x, y - 8, x, y + 8)
        x, y = pt((a[0] + b[0]) / 2, a[1])
        c.drawCentredString(x, y + 4, label)
    c.setFont("DejaVu", 11)
    c.drawString(*pt(14, 25.7), f"План {page} этажа. Масштаб 1:100. Размеры в мм")
    c.showPage()
c.save()

S = 40                     # пикселей на метр
img = Image.new("RGB", (int(W * S), int(H * S)), "white")
d = ImageDraw.Draw(img)
px = lambda x, y: (round((x + OX) * S), round((y + OY) * S))
for a, b in WALLS:
    d.line([px(*a), px(*b)], fill="black", width=5)
font = ImageFont.truetype(FONT, 20)
for name, x, y in ROOMS[1]:
    d.text(px(x, y), name, fill="black", font=font, anchor="mm")
d.line([px(0, -1), px(40, -1)], fill="black", width=1)
for x in (0, 40):
    d.line([px(x, -1.2), px(x, -0.8)], fill="black", width=1)
d.text(px(20, -1.4), "40 000", fill="black", font=font, anchor="mm")
img.save(os.path.join(HERE, "plan.png"), optimize=True)
img.save(os.path.join(HERE, "plan.jpg"), quality=85)
