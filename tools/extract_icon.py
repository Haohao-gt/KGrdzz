#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把任意 exe 里的完整多尺寸图标抠出来，存成 .ico（顺带出一张 256 PNG）。

Windows 自带的 ExtractIconEx 只能拿到 32x32，右键"属性→更改图标"也导不出原始多尺寸。
所以这里直接读 PE 的资源段：RT_GROUP_ICON(14) 给出每个尺寸的名字和元数据，
RT_ICON(3) 里是真正的图像数据（32 位 bpp 的条目本身就是 PNG 字节流）。

用法：
    python tools/extract_icon.py <源.exe> [输出.ico] [输出.png]
"""
import os
import struct
import sys


_rsrc_rva = 0
_BASE = 0


def _u16(b, o):
    return struct.unpack_from('<H', b, o)[0]


def _u32(b, o):
    return struct.unpack_from('<I', b, o)[0]


def resource_base(data):
    """返回 .rsrc 段在文件里的字节偏移。"""
    if data[:2] != b'MZ':
        raise ValueError('不是 PE 文件：缺少 MZ')
    pe = _u32(data, 0x3C)
    if data[pe:pe + 4] != b'PE\0\0':
        raise ValueError('不是 PE 文件：缺少 PE 签名')

    coff = pe + 4
    nsec = _u16(data, coff + 2)
    optsize = _u16(data, coff + 16)
    opt = coff + 20
    magic = _u16(data, opt)
    if magic == 0x10B:
        ddoff = opt + 96
    elif magic == 0x20B:
        ddoff = opt + 112
    else:
        raise ValueError('未知的 Optional Header magic 0x%X' % magic)

    rsrc_rva = _u32(data, ddoff + 2 * 8)
    if rsrc_rva == 0:
        raise ValueError('这个 exe 没有资源段')

    sec = opt + optsize
    for i in range(nsec):
        s = sec + i * 40
        vsize = _u32(data, s + 8)
        va = _u32(data, s + 12)
        rsize = _u32(data, s + 16)
        roff = _u32(data, s + 20)
        span = max(vsize, rsize)
        if va <= rsrc_rva < va + span:
            return roff + (rsrc_rva - va)
    raise ValueError('找不到 .rsrc 段')


def walk(root, off, level, want, out):
    """递归走资源目录树。off 是文件里的绝对偏移；目录内部记录的是相对 .rsrc 的偏移，
    所以要加上 _BASE 才能对上。"""
    named = _u16(root, off + 12)
    ids = _u16(root, off + 14)
    for i in range(named + ids):
        ent = off + 16 + i * 8
        name = _u32(root, ent)
        data_off = _u32(root, ent + 4)
        is_dir = bool(data_off & 0x80000000)
        sub = _BASE + (data_off & 0x7FFFFFFF)

        if level == 0:
            # type 层：只要图标组(14)和图标的编号(3)
            if name & 0x80000000:
                continue
            if name in (3, 14) and is_dir:
                walk(root, sub, 1, name, out)
        elif level == 1:
            # name 层：把 type 和资源 ID 一起带下去
            if is_dir:
                walk(root, sub, 2, (want, name), out)
        else:
            # lang 层：真正的数据条目
            if is_dir:
                continue
            rtype, resid = want
            rva = _u32(root, sub)
            size = _u32(root, sub + 4)
            out.setdefault(rtype, []).append((rva, size, resid))


def read_at(data, rsrc, rva, size):
    # rsrc 是 .rsrc 文件偏移；资源内的 rva 是相对镜像基址的，这里按段内偏移换算
    return data[rsrc + (rva - _rsrc_rva) : rsrc + (rva - _rsrc_rva) + size]


def extract(path, out_ico, out_png=None):
    global _rsrc_rva, _BASE

    data = open(path, 'rb').read()
    rsrc = resource_base(data)

    # 反推 .rsrc 的 RVA：段在文件里的偏移 = roff，RVA = va，两者差是常量
    pe = _u32(data, 0x3C)
    coff = pe + 4
    nsec = _u16(data, coff + 2)
    optsize = _u16(data, coff + 16)
    opt = coff + 20
    sec = opt + optsize
    rva_delta = 0
    for i in range(nsec):
        s = sec + i * 40
        va = _u32(data, s + 12)
        roff = _u32(data, s + 20)
        if roff == rsrc:
            rva_delta = va - rsrc
            break
    _rsrc_rva = rsrc + rva_delta
    _BASE = rsrc

    found = {}
    walk(data, rsrc, 0, None, found)

    groups = found.get(14) or []
    icons = found.get(3) or []
    if not groups:
        raise ValueError('exe 里没有 RT_GROUP_ICON')

    def fetch(kind, idx):
        rva, size, _ = found[kind][idx]
        off = rsrc + (rva - _rsrc_rva)
        return data[off:off + size]

    # 图标资源按 ID 建索引
    icon_by_id = {}
    for i, (rva, size, resid) in enumerate(icons):
        icon_by_id[resid] = fetch(3, i)

    # 取条目最多（尺寸最全）的那个图标组
    best = None
    for gi in range(len(groups)):
        grp = fetch(14, gi)
        count = _u16(grp, 4)
        if best is None or count > best[1]:
            best = (grp, count)
    grp, count = best
    print('DEBUG group bytes:', grp[:6].hex(), 'count=', count)
    print('DEBUG icon ids:', sorted(icon_by_id.keys()))

    entries = []
    for i in range(count):
        o = 6 + i * 14
        w = grp[o]
        h = grp[o + 1]
        colors = grp[o + 2]
        planes = _u16(grp, o + 4)
        bpp = _u16(grp, o + 6)
        bytes_in_res = _u32(grp, o + 8)
        nid = _u16(grp, o + 12)
        blob = icon_by_id.get(nid)
        if not blob:
            continue
        entries.append((w, h, colors, planes, bpp, blob))

    if not entries:
        raise ValueError('图标组里没有可用的图像数据')

    # 组 ICO：目录头 + 每张图的目录项 + 图像数据
    header = struct.pack('<HHH', 0, 1, len(entries))
    offset = 6 + 16 * len(entries)
    dirs, blobs = b'', b''
    for (w, h, colors, planes, bpp, blob) in entries:
        dirs += struct.pack('<BBBBHHII', w, h, colors, 0, planes or 1, bpp, len(blob), offset)
        blobs += blob
        offset += len(blob)

    os.makedirs(os.path.dirname(os.path.abspath(out_ico)) or '.', exist_ok=True)
    with open(out_ico, 'wb') as f:
        f.write(header + dirs + blobs)

    sizes = sorted({(e[0] or 256) for e in entries}, reverse=True)
    print('%s -> %s  (%d 张: %s)' % (
        os.path.basename(path), out_ico, len(entries),
        ', '.join('%dx%d' % (s, s) for s in sizes)))

    if out_png:
        try:
            from PIL import Image
            img = Image.open(out_ico)
            img = img.convert('RGBA')
            side = max(img.size)
            canvas = Image.new('RGBA', (side, side), (0, 0, 0, 0))
            canvas.paste(img, ((side - img.size[0]) // 2, (side - img.size[1]) // 2))
            canvas.save(out_png)
            print('  PNG: %s (%dx%d)' % (out_png, side, side))
        except ImportError:
            print('  （没装 Pillow，跳过 PNG）')
    return out_ico


def _init_globals():
    global _rsrc_rva, _BASE
    _rsrc_rva = 0
    _BASE = 0


if __name__ == '__main__':
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)
    src = sys.argv[1]
    ico = sys.argv[2] if len(sys.argv) > 2 else 'app.ico'
    png = sys.argv[3] if len(sys.argv) > 3 else None
    extract(src, ico, png)

