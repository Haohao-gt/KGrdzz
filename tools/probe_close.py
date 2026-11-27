"""关闭过程逐帧采样：确认窗口不会在销毁时闪到屏幕左上角。

做法：启动 → 等界面就绪 → 从外部发 WM_CLOSE → 高频跟踪窗口矩形 + 抓帧。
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
WM_CLOSE = 0x0010


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
                ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
                ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG),
                ("biYPelsPerMeter", wt.LONG), ("biClrUsed", wt.DWORD),
                ("biClrImportant", wt.DWORD)]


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
    bmi.bmiHeader.biCompression = 0
    bits = ctypes.c_void_p()
    hbmp = gdi32.CreateDIBSection(hdc, ctypes.byref(bmi), 0, ctypes.byref(bits), None, 0)
    old = gdi32.SelectObject(mem, hbmp)
    gdi32.BitBlt(mem, 0, 0, w, h, hdc, x, y, SRCCOPY)
    buf = ctypes.string_at(bits, w * h * 4)
    gdi32.SelectObject(mem, old)
    gdi32.DeleteObject(hbmp)
    gdi32.DeleteDC(mem)
    user32.ReleaseDC(0, hdc)
    return Image.frombuffer("RGB", (w, h), buf, "raw", "BGRX", 0, 1)


def find_wins(pid):
    out = []

    @ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
    def cb(hwnd, _):
        p = wt.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid:
            r = wt.RECT()
            user32.GetWindowRect(hwnd, ctypes.byref(r))
            w, h = r.right - r.left, r.bottom - r.top
            if w > 120 and h > 90:
                out.append((hwnd, r.left, r.top, w, h, bool(user32.IsWindowVisible(hwnd))))
        return True

    user32.EnumWindows(cb, 0)
    return out


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    exe = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
        root, "dist", "野蛮人BUFF", "WildsBuff.exe")
    outdir = os.path.join(root, "work", "03_screenshots", "close_probe")
    os.makedirs(outdir, exist_ok=True)
    for f in os.listdir(outdir):
        if f.endswith(".png"):
            os.remove(os.path.join(outdir, f))

    subprocess.run(["taskkill", "/F", "/IM", "WildsBuff.exe"], capture_output=True)
    time.sleep(0.6)
    p = subprocess.Popen([exe], cwd=os.path.dirname(exe))

    t0 = time.perf_counter()
    win = None
    while time.perf_counter() - t0 < 20:
        ws = [w for w in find_wins(p.pid) if w[5]]
        if ws:
            win = ws[0]
            break
        time.sleep(0.05)

    if not win:
        print("window not found")
        p.kill()
        return

    hwnd, x, y, w, h, _ = win
    print(f"window {w}x{h} @ {x},{y}")
    time.sleep(6.5)     # 等启动层交棒、界面出来
    print("界面应已就绪，发 WM_CLOSE")

    rec = []
    tc = time.perf_counter()
    user32.PostMessageW(hwnd, WM_CLOSE, 0, 0)
    frames = []
    while time.perf_counter() - tc < 1.6:
        alive = find_wins(p.pid)
        live = [a for a in alive if a[5]]
        rect = (live[0][1], live[0][2], live[0][3], live[0][4]) if live else None
        rec.append(((time.perf_counter() - tc) * 1000, rect))
        if rect and len(frames) < 40:
            frames.append(((time.perf_counter() - tc) * 1000,
                           grab(rect[0], rect[1], rect[2], rect[3])))
        time.sleep(0.004)

    moved = [r for r in rec if r[1] and (r[1][0], r[1][1]) != (x, y)]
    print(f"采样 {len(rec)} 次，窗口位置/尺寸发生变化的次数：{len(moved)}")
    for t, r in moved[:5]:
        print(f"  {t:.0f}ms -> {r}")
    print(f"进程退出：{p.poll() is not None}")

    for i, (t, img) in enumerate(frames[-6:]):
        img.save(os.path.join(outdir, f"last{i}_{t:04.0f}ms.png"))
    if frames:
        tw = 300
        th = int(frames[0][1].height * tw / frames[0][1].width)
        sel = frames[-6:]
        sheet = Image.new("RGB", (tw * len(sel), th), (24, 24, 24))
        for i, (t, img) in enumerate(sel):
            sheet.paste(img.resize((tw, th), Image.LANCZOS), (i * tw, 0))
        sheet.save(os.path.join(outdir, "close_timeline.png"))

    try:
        p.kill()
    except Exception:
        pass
    print("输出：", outdir)


if __name__ == "__main__":
    main()
