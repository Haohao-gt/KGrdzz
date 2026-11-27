"""把 webapp/src/assets/logo.svg 光栅化成 Windows 图标。

以前 assets/app.ico 是 make_logo.py 画的旧卡牌图案（11/6），
而界面标题栏用的是新盾牌 SVG，两边对不上。这个脚本直接读 SVG，
按矢量路径重画，输出多尺寸 app.ico 与 logo.png，保证 exe / 任务栏 / 标题栏同源。

用法： python tools/make_app_icon.py
"""

import math
import os
import re
import struct

from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
SVG = os.path.join(ROOT, "webapp", "src", "assets", "logo.svg")
ICO = os.path.join(ROOT, "assets", "app.ico")
PNG = os.path.join(ROOT, "assets", "logo.png")

SUP = 8          # 超采样倍数
UNIT = 24.0      # viewBox 边长
ICO_SIZES = [256, 128, 96, 64, 48, 40, 32, 24, 20, 16]

# 小图标要“光学加粗”，否则 16px 下 1.45 单位的描边只有不到 1 个像素
STROKE_BOOST = {16: 1.45, 20: 1.4, 24: 1.3, 32: 1.18, 40: 1.1, 48: 1.05}


# ── 极简 SVG 路径采样：只处理 logo.svg 里出现的 M/L/V/C/z（大小写都支持）──

def _numbers(text):
    return [float(x) for x in re.findall(r"[-+]?\d*\.?\d+(?:e[-+]?\d+)?", text)]


def _cubic(p0, p1, p2, p3, n=48):
    out = []
    for i in range(1, n + 1):
        t = i / n
        u = 1 - t
        x = u * u * u * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t * t * t * p3[0]
        y = u * u * u * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t * t * t * p3[1]
        out.append((x, y))
    return out


def sample_path(d):
    """返回 (折线列表, 是否闭合) —— logo.svg 的路径之间互不连接，这里逐段返回。"""
    tokens = re.findall(r"[MmLlVvHhCcZz]|[-+]?\d*\.?\d+", d)
    polys = []
    pts = []
    cur = (0.0, 0.0)
    start = (0.0, 0.0)
    i = 0
    cmd = None

    def take(n):
        nonlocal i
        vals = [float(t) for t in tokens[i:i + n]]
        i += n
        return vals

    while i < len(tokens):
        tok = tokens[i]
        if re.match(r"[A-Za-z]", tok):
            cmd = tok
            i += 1
            if cmd in "Zz":
                if pts:
                    polys.append((pts + [start], True))
                pts = []
                cur = start
                continue
        if cmd in "Mm":
            x, y = take(2)
            if cmd == "m":
                x, y = cur[0] + x, cur[1] + y
            cur = start = (x, y)
            pts = [cur]
            cmd = "L" if cmd == "M" else "l"
        elif cmd in "Ll":
            x, y = take(2)
            if cmd == "l":
                x, y = cur[0] + x, cur[1] + y
            cur = (x, y)
            pts.append(cur)
        elif cmd in "Hh":
            (x,) = take(1)
            x = cur[0] + x if cmd == "h" else x
            cur = (x, cur[1])
            pts.append(cur)
        elif cmd in "Vv":
            (y,) = take(1)
            y = cur[1] + y if cmd == "v" else y
            cur = (cur[0], y)
            pts.append(cur)
        elif cmd in "Cc":
            v = take(6)
            p1 = (cur[0] + v[0], cur[1] + v[1]) if cmd == "c" else (v[0], v[1])
            p2 = (cur[0] + v[2], cur[1] + v[3]) if cmd == "c" else (v[2], v[3])
            p3 = (cur[0] + v[4], cur[1] + v[5]) if cmd == "c" else (v[4], v[5])
            pts.extend(_cubic(cur, p1, p2, p3))
            cur = p3
        else:
            i += 1
    if len(pts) > 1:
        polys.append((pts, False))
    return polys


def read_logo():
    with open(SVG, encoding="utf-8") as f:
        svg = f.read()
    paths = re.findall(r'<path\s+d="([^"]+)"[^>]*stroke-width="([\d.]+)"', svg)
    if not paths:  # d 与 stroke-width 可能换行排布
        ds = re.findall(r'<path\s+d="([^"]+)"', svg)
        widths = re.findall(r'stroke-width="([\d.]+)"', svg)
        paths = list(zip(ds, widths + ["1.45"] * len(ds)))
    stops = re.findall(r'stop-color="(#[0-9A-Fa-f]{6})"', svg)
    grad = re.search(
        r'linearGradient[^>]*x1="([\d.]+)"\s+y1="([\d.]+)"\s+x2="([\d.]+)"\s+y2="([\d.]+)"', svg
    )
    axis = tuple(float(v) for v in grad.groups()) if grad else (5, 3.2, 19, 21)
    colors = stops[:2] if len(stops) >= 2 else ["#86B7E9", "#3B76B4"]
    return [(sample_path(d), float(w)) for d, w in paths], colors, axis


def hex_rgb(h):
    h = h.lstrip("#")
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def lerp_gradient(size, c0, c1, axis):
    """沿 x1,y1 → x2,y2 的线性渐变，返回 size×size 的 RGB 图。"""
    x1, y1, x2, y2 = (v / UNIT * size for v in axis)
    dx, dy = x2 - x1, y2 - y1
    den = dx * dx + dy * dy or 1.0
    img = Image.new("RGB", (size, size))
    px = img.load()
    a, b = hex_rgb(c0), hex_rgb(c1)
    for y in range(size):
        for x in range(size):
            t = ((x - x1) * dx + (y - y1) * dy) / den
            t = 0.0 if t < 0 else (1.0 if t > 1 else t)
            px[x, y] = (
                int(a[0] + (b[0] - a[0]) * t),
                int(a[1] + (b[1] - a[1]) * t),
                int(a[2] + (b[2] - a[2]) * t),
            )
    return img


CACHE = {}


def master(polys, width_units, size, colors, axis, tag=0):
    """按目标像素尺寸（含超采样）画一张带透明通道的图。"""
    key = (tag, size, round(width_units, 3))
    if key in CACHE:
        return CACHE[key]
    ss = size * SUP
    k = ss / UNIT
    mask = Image.new("L", (ss, ss), 0)
    mdraw = ImageDraw.Draw(mask)
    w = max(1, int(round(width_units * k)))
    for pts, closed in polys:
        xy = [(x * k, y * k) for x, y in pts]
        mdraw.line(xy, fill=255, width=w, joint="curve")
        r = w / 2.0
        for cx, cy in xy:  # 圆头圆角
            mdraw.ellipse([cx - r, cy - r, cx + r, cy + r], fill=255)
    grad = lerp_gradient(ss, *colors, axis)
    out = Image.new("RGBA", (ss, ss), (0, 0, 0, 0))
    out.paste(grad, (0, 0), mask)
    out = out.resize((size, size), Image.LANCZOS)
    CACHE[key] = out
    return out


def frame(polys, base_w, size, colors, axis, tag=0):
    boost = STROKE_BOOST.get(size, 1.0)
    return master(polys, base_w * boost, size, colors, axis, tag)


def write_ico(frames, path):
    """自己拼 ICO 容器：每个尺寸一帧 PNG，尺寸内的描边可以单独加粗。"""
    frames = sorted(frames, key=lambda im: -im.width)
    blobs = []
    for im in frames:
        tmp = os.path.join(HERE, "_ico_tmp.png")
        im.save(tmp, format="PNG")
        with open(tmp, "rb") as f:
            blobs.append((im.width, f.read()))
    os.remove(tmp)

    head = struct.pack("<HHH", 0, 1, len(blobs))
    offset = len(head) + 16 * len(blobs)
    entries, data = b"", b""
    for size, blob in blobs:
        dim = 0 if size >= 256 else size
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
        data += blob
    with open(path, "wb") as f:
        f.write(head + entries + data)


def main():
    paths, colors, axis = read_logo()
    frames = []
    for size in ICO_SIZES:
        parts = []
        for idx, (polys, w) in enumerate(paths):
            parts.append(frame(polys, w, size, colors, axis, idx))
        canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        for p in parts:
            canvas = Image.alpha_composite(canvas, p)
        frames.append(canvas)
    write_ico(frames, ICO)
    big = master(paths[0][0], paths[0][1], 512, colors, axis, 0)
    for idx, (polys, w) in enumerate(paths[1:], start=1):
        big = Image.alpha_composite(big, master(polys, w, 512, colors, axis, idx))
    big.save(PNG, format="PNG")
    print(f"app.ico  {os.path.getsize(ICO)} bytes  sizes={ICO_SIZES}")
    print(f"logo.png {os.path.getsize(PNG)} bytes  512x512")


if __name__ == "__main__":
    main()
