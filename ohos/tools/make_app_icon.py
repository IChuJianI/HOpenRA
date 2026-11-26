#!/usr/bin/env python3
"""Render the HOpenRA layered app icon from the upstream RA mod icon.

Source: OpenRA-bleed/mods/ra/icon-3x.png (96x96, read-only upstream asset).
Plate:  AppScope/resources/base/media/background.png (committed dark plate,
        same charcoal/red-bloom palette as HRA20K; kept as an input asset).
Output: foreground.png (AppScope + entry), entry startIcon.png.

The 96px upstream icon is unsuitable for direct upscaling, so the mark is
rebuilt vector-style: the star silhouette comes from a 10-vertex polygon
traced off the source alpha contour, colors are clean scalar fields sampled
away from antialiased edges, and the gold/sickle outline is a distance-field
rim. Red/gold shadows are lifted (gamma 0.7 / 0.85) so the mark stays legible
on the dark plate.

Requires: pillow, numpy, opencv-python, scipy, shapely.
Run from the project root: python3 ohos/tools/make_app_icon.py
"""
import os
from PIL import Image, ImageDraw
import numpy as np
import cv2
from scipy.ndimage import distance_transform_edt, gaussian_filter1d, gaussian_filter
from shapely.geometry import Polygon

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC = os.path.join(ROOT, 'OpenRA-bleed/mods/ra/icon-3x.png')
PLATE = os.path.join(ROOT, 'AppScope/resources/base/media/background.png')
OUT = 1024
MARK = 881
SIG = 0.6
BORDER = 3.0
RIM = 1.6
RED_GAMMA = 0.7
GOLD_GAMMA = 0.85

im = Image.open(SRC).convert('RGBA')
a = np.array(im).astype(np.float32)
R, G, B, A = a[:, :, 0], a[:, :, 1], a[:, :, 2], a[:, :, 3]
alpha = A > 127
gold = alpha & (R > 120) & (G > 60) & (B < 90) & (G < R * 0.95)
red = alpha & (R > 80) & (G < 60) & (B < 60) & ~gold


def clean_field(vals, mask, erode=1, blur=1.2):
    m = mask.astype(np.uint8)
    if erode > 0:
        m = cv2.erode(m, np.ones((3, 3), np.uint8), iterations=erode) > 0
    ind = distance_transform_edt(~m, return_distances=False, return_indices=True)
    return gaussian_filter(vals[ind[0], ind[1]], blur)


def gamma_lift(f, g):
    return 255.0 * np.power(np.clip(f, 0, 255) / 255.0, g)


redR = gamma_lift(clean_field(R, red), RED_GAMMA)
goldR = gamma_lift(clean_field(R, gold), GOLD_GAMMA)
goldG = gamma_lift(clean_field(G, gold), GOLD_GAMMA)

# 10-vertex silhouette traced from the source alpha contour (keeps the
# hand-drawn asymmetry: stretched lower feet, tilted upper arms)
star = [(48, 3), (66, 37), (94, 38), (68, 61), (76, 92), (47.5, 74), (18, 93), (28, 58), (1, 37), (35, 37)]
outer = Polygon(star)
if not outer.is_valid:
    outer = outer.buffer(0)
inner = list(outer.buffer(-BORDER, join_style=2).exterior.coords)[:-1]

S = 24
H = 96 * S
k = H / 96.0


def draw_poly(pts):
    img = Image.new('L', (H, H), 0)
    ImageDraw.Draw(img).polygon([(x * k, y * k) for x, y in pts], fill=255)
    return np.array(img) > 127


outer_m = draw_poly(star)
inner_m = draw_poly(inner)


def smooth_mask(mask, sigma):
    cs, hier = cv2.findContours(mask.astype(np.uint8), cv2.RETR_CCOMP, cv2.CHAIN_APPROX_NONE)
    layer = Image.new('L', (H, H), 0)
    if hier is None:
        return np.zeros((H, H), bool)
    hier = hier[0]
    d = ImageDraw.Draw(layer)
    for i, c in enumerate(cs):
        if hier[i][3] != -1:
            continue
        pts = c[:, 0, :].astype(np.float32)
        for _ in range(2):
            pts = gaussian_filter1d(pts, sigma, axis=0, mode='wrap')
        d.polygon([(x * k, y * k) for x, y in pts], fill=255)
    for i, c in enumerate(cs):
        if hier[i][3] == -1:
            continue
        pts = c[:, 0, :].astype(np.float32)
        for _ in range(2):
            pts = gaussian_filter1d(pts, sigma, axis=0, mode='wrap')
        d.polygon([(x * k, y * k) for x, y in pts], fill=0)
    return np.array(layer) > 127


gold_m = smooth_mask(gold, SIG) & outer_m
dt_out = distance_transform_edt(~gold_m)
emblem_m = (~gold_m) & (dt_out <= RIM * k) & outer_m


def upf(f):
    return np.array(Image.fromarray(f.astype(np.float32), mode='F').resize((H, H), Image.BICUBIC))


red_f = upf(redR)
goldR_f = upf(goldR)
goldG_f = upf(goldG)
canvas = np.zeros((H, H, 4), np.uint8)
canvas[outer_m] = [0, 0, 0, 255]
pm = inner_m & outer_m
canvas[pm, 0] = np.clip(red_f[pm], 0, 255)
canvas[pm, 3] = 255
pm = emblem_m
canvas[pm] = [0, 0, 0, 255]
pm = gold_m
canvas[pm, 0] = np.clip(goldR_f[pm], 0, 255)
canvas[pm, 1] = np.clip(goldG_f[pm], 0, 255)
canvas[pm, 3] = 255
mark = Image.fromarray(canvas, 'RGBA').resize((MARK, MARK), Image.LANCZOS)
fg = Image.new('RGBA', (OUT, OUT), (0, 0, 0, 0))
fg.paste(mark, ((OUT - MARK) // 2,) * 2, mark)

plate = Image.open(PLATE).convert('RGB')

SZ = 144
RAD = 35
comp = plate.convert('RGBA').copy()
comp.paste(fg, (0, 0), fg)
comp = comp.resize((SZ, SZ), Image.LANCZOS)
ss = 8
mask_big = Image.new('L', (SZ * ss, SZ * ss), 0)
ImageDraw.Draw(mask_big).rounded_rectangle([0, 0, SZ * ss - 1, SZ * ss - 1], radius=RAD * ss, fill=255)
mask = mask_big.resize((SZ, SZ), Image.LANCZOS)
start = comp.copy()
start.putalpha(mask)

targets = [
    ('AppScope/resources/base/media/foreground.png', fg),
    ('entry/src/main/resources/base/media/foreground.png', fg),
    ('entry/src/main/resources/base/media/startIcon.png', start),
]
for rel, img in targets:
    p = os.path.join(ROOT, rel)
    img.save(p)
    print(rel, img.size, img.mode)