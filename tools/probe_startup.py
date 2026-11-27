"""启动过程逐帧采样：确认从窗口出现到界面就绪全程没有白闪 / 蓝闪，
并且启动层的进度条在走（每帧画面都有微小变化）。

用法：python tools/probe_startup.py [exe路径] [采样秒数]
"""
import ctypes
import ctypes.wintypes as wt
import os
import subprocess
import sys
import time

from PIL import Image

user32 = ctypes.WinDLL("user32", use_last_error=True)
gdi32 = ctypes.WinDLL("gdi32", use_last_error=True)

try:
    user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
except Exception:
    pass

SRCCOPY = 0x00CC0020
DIB_RGB_COLORS = 0
BI_RGB = 0


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
        ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
        ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG),
        ("biYPelsPerMeter", wt.LONG), ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD),
    ]


class BITMAPINFO(ctypes.Structure):
    _fields_ = [("bmiHeader", BITMAPINFOHEADER), ("bmiColors", wt.DWORD * 3)]


def grab(x, y, w, h):
    hdc = user32.GetDC(0)
    mem = gdi32.CreateCompatibleDC(hdc)
    bmi = BITMAPINFO()
    bmi.bmiHeader.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bmi.bmiHeader.biWidth = w
    bmi.bmiHeader.biHeight = -h
    bmi.bmiHeader.biPlanes = 1
    bmi.bmiHeader.biBitCount = 32
    bmi.bmiHeader.biCompression = BI_RGB
    bits = ctypes.c_void_p()
    hbmp = gdi32.CreateDIBSection(hdc, ctypes.byref(bmi), DIB_RGB_COLORS,
                                  ctypes.byref(bits), None, 0)
    old = gdi32.SelectObject(mem, hbmp)
    gdi32.BitBlt(mem, 0, 0, w, h, hdc, x, y, SRCCOPY)
    buf = ctypes.string_at(bits, w * h * 4)
    gdi32.SelectObject(mem, old)
    gdi32.DeleteObject(hbmp)
    gdi32.DeleteDC(mem)
    user32.ReleaseDC(0, hdc)
    return Image.frombuffer("RGB", (w, h), buf, "raw", "BGRX", 0, 1)


def find_win(pid):
    found = []

    @ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
    def cb(hwnd, _):
        p = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(hwnd):
            r = wt.RECT()
            user32.GetWindowRect(hwnd, ctypes.byref(r))
            if r.right - r.left > 120 and r.bottom - r.top > 90:
                found.append((hwnd, r.left, r.top, r.right - r.left, r.bottom - r.top))
        return True

    user32.EnumWindows(cb, 0)
    return found[:1]


def stats(img):
    px = img.load()
    w, h = img.size
    step = max(1, min(w, h) // 200)
    n = white = near = blue = 0
    sr = sg = sb = 0
    colors = set()
    for y in range(0, h, step):
        for x in range(0, w, step):
            r, g, b = px[x, y]
            n += 1
            sr += r
            sg += g
            sb += b
            colors.add((r >> 3, g >> 3, b >> 3))
            if r >= 240 and g >= 240 and b >= 240:
                white += 1
            elif r >= 224 and g >= 224 and b >= 224:
                near += 1
            if b > r + 32 and b > 70:
                blue += 1
    return (sr / n, sg / n, sb / n, white / n, near / n, blue / n, len(colors))


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    exe = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
        root, "dist", "野蛮人BUFF", "WildsBuff.exe")
    dur = float(sys.argv[2]) if len(sys.argv) > 2 else 7.0
    outdir = os.path.join(root, "work", "03_screenshots", "startup_probe")
    os.makedirs(outdir, exist_ok=True)
    for f in os.listdir(outdir):
        if f.endswith(".png"):
            os.remove(os.path.join(outdir, f))

    subprocess.run(["taskkill", "/F", "/IM", "WildsBuff.exe"], capture_output=True)
    time.sleep(0.6)

    p = subprocess.Popen([exe], cwd=os.path.dirname(exe))
    t0 = time.perf_counter()

    rect = None
    while time.perf_counter() - t0 < dur and rect is None:
        w = find_win(p.pid)
        if w:
            _, x, y, ww, hh = w[0]
            rect = (x, y, ww, hh)
            tw = (time.perf_counter() - t0) * 1000
            print(f"[window shown at {tw:.0f}ms] {ww}x{hh} @ {x},{y}")
        time.sleep(0.002)

    if rect is None:
        print("window not found")
        try:
            p.kill()
        except Exception:
            pass
        return

    x, y, w, h = rect
    frames = []
    while time.perf_counter() - t0 < dur:
        t = (time.perf_counter() - t0) * 1000
        frames.append((t, grab(x, y, w, h)))
        time.sleep(0.003)

    print(f"共 {len(frames)} 帧\n")
    print(f"{'ms':>7} {'avg RGB':>17} {'white%':>7} {'near%':>6} {'blue%':>6} {'colors':>6}")
    bad = []
    rich = None
    for i, (t, img) in enumerate(frames):
        r, g, b, wr, nr, br, nc = stats(img)
        mark = ""
        if wr > 0.01 or nr > 0.03:
            mark = "  <<< 亮帧"
            bad.append(i)
        if br > 0.25:
            mark += "  <<< 蓝帧"
            bad.append(i)
        if rich is None and nc > 60:
            rich = t
            mark += "  <<< 界面出现"
        print(f"{t:7.0f} ({r:5.1f},{g:5.1f},{b:5.1f}) {wr*100:6.1f}% {nr*100:5.1f}% "
              f"{br*100:5.1f}% {nc:6d}{mark}")

    # 关键帧 + 中心裁剪（看清启动层的 logo 和进度条）
    picks = []
    if frames:
        for idx in (0, len(frames) // 8, len(frames) // 4, len(frames) // 2):
            picks.append(idx)
        # 固定时间点，用来拼"启动全过程"那张图
        for ms in (1200, 2200, 3100, 4200):
            picks.append(min(range(len(frames)), key=lambda k: abs(frames[k][0] - ms)))

        # 淡入段：colors 从接近 0 单调爬到稳定值的那些帧，整段都留，
        # 这是"没有闪光弹、是线性渐显"的直接证据
        series = [stats(img)[6] for _, img in frames]
        full = max(series) if series else 0
        ramp, best, cur = [], [], []
        for i, c in enumerate(series):
            if c < full * 0.9:
                cur.append(i)
            else:
                if len(cur) > len(best):
                    best = cur
                cur = []
        if len(cur) > len(best):
            best = cur
        ramp = [i for i in best if series[i] < full * 0.85][-24:]
        picks.extend(ramp)
        print(f"\n淡入段帧号：{ramp}")

    picks = sorted({max(0, min(len(frames) - 1, i)) for i in picks})

    for idx in picks:
        t, img = frames[idx]
        img.save(os.path.join(outdir, f"f{idx:03d}_{t:05.0f}ms.png"))
        cw, ch = int(w * 0.42), int(h * 0.30)
        cx, cy = (w - cw) // 2, (h - ch) // 2
        img.crop((cx, cy, cx + cw, cy + ch)).resize(
            (cw * 2, ch * 2), Image.LANCZOS).save(
            os.path.join(outdir, f"c{idx:03d}_{t:05.0f}ms.png"))

    if picks:
        tw_ = 260
        th_ = int(frames[0][1].height * tw_ / frames[0][1].width)
        sheet = Image.new("RGB", (tw_ * len(picks), th_), (24, 24, 24))
        for i, idx in enumerate(picks):
            sheet.paste(frames[idx][1].resize((tw_, th_), Image.LANCZOS), (i * tw_, 0))
        sheet.save(os.path.join(outdir, "timeline.png"))

    try:
        p.kill()
    except Exception:
        pass
    print(f"\n异常帧（白/蓝）：{len(bad)}")
    print(f"界面出现时刻：{rich if rich else '未出现'}")
    print("输出：", outdir)


if __name__ == "__main__":
    main()
