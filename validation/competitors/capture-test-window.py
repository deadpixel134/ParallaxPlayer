"""Capture only the client area of a window owned by the supplied test PID."""

import argparse
import ctypes
from pathlib import Path

from PIL import Image
import win32gui
import win32process
import win32ui


def capture(pid, hwnd, output):
    ctypes.windll.user32.SetProcessDPIAware()
    if not win32gui.IsWindow(hwnd) or win32process.GetWindowThreadProcessId(hwnd)[1] != pid:
        raise ValueError("window no longer belongs to the test PID")
    _, _, width, height = win32gui.GetClientRect(hwnd)
    if width <= 0 or height <= 0:
        raise ValueError("window has no client area")
    window_dc = win32gui.GetDC(hwnd)
    source = win32ui.CreateDCFromHandle(window_dc)
    destination = source.CreateCompatibleDC()
    bitmap = win32ui.CreateBitmap()
    bitmap.CreateCompatibleBitmap(source, width, height)
    destination.SelectObject(bitmap)
    try:
        if not ctypes.windll.user32.PrintWindow(hwnd, destination.GetSafeHdc(), 3):
            raise OSError("PrintWindow failed")
        if win32process.GetWindowThreadProcessId(hwnd)[1] != pid:
            raise ValueError("window ownership changed during capture")
        pixels = bitmap.GetBitmapBits(True)
        Image.frombuffer("RGB", (width, height), pixels, "raw", "BGRX", 0, 1).save(output)
    finally:
        destination.DeleteDC()
        win32gui.DeleteObject(bitmap.GetHandle())
        win32gui.ReleaseDC(hwnd, window_dc)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pid", type=int)
    parser.add_argument("hwnd", type=int)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    capture(args.pid, args.hwnd, args.output)


if __name__ == "__main__":
    main()
