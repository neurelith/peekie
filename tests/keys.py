"""Presses real keys on a real File Explorer window.  python keys.py <Peekie.exe> <samples folder>
Stops at once if another window comes to the front, so it never types into something else."""
import os, subprocess, sys, time
from open_all import u, w, ctypes, until, windows

exe, folder = map(os.path.abspath, sys.argv[1:3])
u.keybd_event.argtypes = [ctypes.c_ubyte, ctypes.c_ubyte, w.DWORD, ctypes.c_void_p]
u.GetForegroundWindow.restype = u.FindWindowW.restype = w.HWND
SPACE, RIGHT, ESC, F2, CTRL = 0x20, 0x27, 0x1B, 0x71, 0x11
failed = 0


def preview():
    for h, (pid, title, cls, seen) in windows().items():
        if seen and title.endswith(" - Peekie") and cls.startswith("HwndWrapper[Peekie.exe"):
            return h, title[:-9]
    return None, None


def press(*keys, up=True, pause=0.4):
    front = u.GetForegroundWindow()
    if front not in (explorer, preview()[0]):
        sys.exit("another window is in front, stopping")
    for k in keys:
        u.keybd_event(k, 0, 0, None)
    if up:
        for k in reversed(keys):
            u.keybd_event(k, 0, 2, None)
    time.sleep(pause)


def check(name, ok):
    global failed
    failed += not ok
    print("ok    " if ok else "FAILED", name)


before = set(windows())
listener = subprocess.Popen([exe, "--quiet"], env=dict(os.environ, PEEKIE_SIDE_BY_SIDE="1"))  # leaves an installed Peekie alone
time.sleep(1)
subprocess.Popen('explorer /select,"%s"' % os.path.join(folder, "photo.jpg"))
explorer = until(lambda: next((h for h, (p, t, c, v) in windows().items() if c == "CabinetWClass" and h not in before and v), None), 8)
try:
    time.sleep(1.5)
    press(SPACE)
    check("space opens the selected file", preview()[1] == "photo.jpg")
    press(RIGHT)
    check("right arrow goes to the next file", preview()[1] not in (None, "photo.jpg"))
    press(SPACE)
    check("space closes it", preview()[0] is None)
    check("File Explorer has the keyboard again", u.GetForegroundWindow() == explorer)
    for _ in range(12):
        press(SPACE, up=False, pause=0.03)
    press(SPACE)
    check("holding space opens it once", preview()[0] is not None)
    press(ESC)
    check("esc closes it", preview()[0] is None)
    press(F2)
    press(0x41, pause=1)
    press(SPACE)
    check("space while renaming types a space", preview()[0] is None)
    press(ESC)
    press(0x42, pause=0.15)
    press(SPACE)
    check("space while typing a name does not open", preview()[0] is None)
    press(CTRL, 0x4C, pause=1)
    press(SPACE)
    check("space in the address bar", preview()[0] is None)
    press(ESC)
    press(ESC)
    press(CTRL, 0x45, pause=1.2)
    press(SPACE)
    check("space in the search box", preview()[0] is None)
    press(ESC)
finally:
    if explorer:
        u.PostMessageW(explorer, 0x10, 0, 0)
    u.PostMessageW(u.FindWindowW("PeekieListener", None), 0x10, 0, 0)
sys.exit("%d failed" % failed if failed else 0)
