"""Opens every file in a folder in a real Peekie window and times it.  python open_all.py <Peekie.exe> <folder> [folder for pictures]"""
import ctypes, ctypes.wintypes as w, os, subprocess, sys, time
from PIL import ImageGrab

ctypes.windll.shcore.SetProcessDpiAwareness(2)
u = ctypes.windll.user32
u.SendMessageTimeoutW.argtypes = [w.HWND, w.UINT, w.WPARAM, ctypes.c_void_p, w.UINT, w.UINT, ctypes.c_void_p]
u.PostMessageW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
HIDE, QUIT, COPYDATA = 0x8006, 0x8007, 0x4A


class Data(ctypes.Structure):
    _fields_ = [("id", ctypes.c_void_p), ("bytes", w.DWORD), ("text", ctypes.c_wchar_p)]


def windows():
    """hwnd -> (process id, title, class, visible)"""
    found = {}

    @ctypes.WINFUNCTYPE(ctypes.c_bool, w.HWND, w.LPARAM)
    def each(h, _):
        pid, title, cls = w.DWORD(), ctypes.create_unicode_buffer(300), ctypes.create_unicode_buffer(100)
        u.GetWindowThreadProcessId(h, ctypes.byref(pid))
        u.GetWindowTextW(h, title, 300)
        u.GetClassNameW(h, cls, 100)
        found[h] = (pid.value, title.value, cls.value, bool(u.IsWindowVisible(h)))
        return True

    u.EnumWindows(each, 0)
    return found


def until(test, seconds=5):
    end = time.perf_counter() + seconds
    while time.perf_counter() < end:
        r = test()
        if r:
            return r
        time.sleep(0.001)
    return None


class Viewer:
    def __init__(self, exe):
        self.p = subprocess.Popen([os.path.abspath(exe), "--view"])
        self.h = until(lambda: next((h for h, (pid, t, c, v) in windows().items() if pid == self.p.pid and t.endswith("Peekie")), None))
        time.sleep(1)

    def open(self, path):
        path = os.path.abspath(path)
        d, t = Data(0, len(path) * 2, path), time.perf_counter()
        u.SendMessageTimeoutW(self.h, COPYDATA, 0, ctypes.byref(d), 2, 3000, None)
        if not until(lambda: u.IsWindowVisible(self.h)):
            sys.exit("no window for " + path)
        return (time.perf_counter() - t) * 1000

    def picture(self):
        r = w.RECT()
        ctypes.windll.dwmapi.DwmGetWindowAttribute(self.h, 9, ctypes.byref(r), 16)
        return ImageGrab.grab((r.left, r.top, r.right, r.bottom), all_screens=True)

    def hide(self):
        u.PostMessageW(self.h, HIDE, 0, 0)
        until(lambda: not u.IsWindowVisible(self.h))

    def quit(self):
        u.PostMessageW(self.h, QUIT, 0, 0)
        return self.p.wait(5)


if __name__ == "__main__":
    exe, folder = sys.argv[1:3]
    save = sys.argv[3] if len(sys.argv) > 3 else None
    v = Viewer(exe)
    names = sorted(os.listdir(folder))
    for name in names:
        ms = v.open(os.path.join(folder, name))
        time.sleep(0.5 if save else 0.1)
        if save:
            os.makedirs(save, exist_ok=True)
            v.picture().save(os.path.join(save, name + ".png"))
        v.hide()
        if v.p.poll() is not None:
            sys.exit("Peekie stopped at " + name)
        print(f"{name:22}{ms:7.0f} ms")
    print(len(names), "files opened, exit code", v.quit())
