"""Run with:  pytest tests
Opens real windows and presses real keys, so leave the mouse and keyboard alone for a minute."""
import ctypes, ctypes.wintypes as w, os, shutil, subprocess, sys, time
import pytest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from open_all import Viewer, until

EXE = os.path.join(HERE, "..", "src", "bin", "Release", "net48", "Peekie.exe")
NAMES = """photo.jpg picture.png picture.webp picture.tiff picture.bmp see-through.png phone-sideways.jpg moving.gif logo.svg design.psd print.psd
pages.pdf notes.md script.py squeezed.json page.html long.log utf16.txt old-windows.txt no-ending lab.ipynb orders.csv big.xlsx letter.docx bundle.zip
mystery.bin empty.txt empty.png broken.jpg broken.docx broken.pdf broken.zip broken.psd broken.svg""".split()


@pytest.fixture(scope="session")
def samples(tmp_path_factory):
    folder = str(tmp_path_factory.mktemp("samples"))
    subprocess.run([sys.executable, os.path.join(HERE, "samples.py"), folder], check=True)
    return folder


@pytest.fixture(scope="module")
def viewer():
    v = Viewer(EXE)
    yield v
    assert v.quit() == 0


@pytest.mark.parametrize("name", NAMES)
def test_opens_and_does_not_lock(viewer, samples, tmp_path, name):
    path = shutil.copy(os.path.join(samples, name), tmp_path)
    viewer.open(path)
    os.rename(path, path + ".moved")  # fails if Peekie holds on to the file
    os.remove(path + ".moved")
    viewer.hide()
    assert viewer.p.poll() is None


def test_footer_buttons_work(viewer, samples):
    u = ctypes.windll.user32
    viewer.open(os.path.join(samples, "photo.jpg"))
    time.sleep(0.4)

    def title():
        buf = ctypes.create_unicode_buffer(300)
        u.GetWindowTextW(viewer.h, buf, 300)
        return buf.value

    def click(dx, dy):
        r = w.RECT()
        ctypes.windll.dwmapi.DwmGetWindowAttribute(viewer.h, 9, ctypes.byref(r), 16)
        scale = (u.GetDpiForWindow(viewer.h) / 96.0) if hasattr(u, "GetDpiForWindow") else 1.0
        u.SetCursorPos(int(r.left + dx * (scale or 1.0)), int(r.bottom - dy * (scale or 1.0)))
        time.sleep(0.05)
        u.mouse_event(0x0002, 0, 0, 0, 0)
        u.mouse_event(0x0004, 0, 0, 0, 0)
        time.sleep(0.2)

    assert title() == "photo.jpg - Peekie"
    click(210, 19)  # [->] next
    assert until(lambda: title() != "photo.jpg - Peekie" and title().endswith(" - Peekie"), 2)
    click(144, 19)  # [<-] prev
    assert until(lambda: title() == "photo.jpg - Peekie", 2)
    click(55, 19)   # [space] close
    assert until(lambda: not u.IsWindowVisible(viewer.h), 2)


def test_keys_in_file_explorer(samples):
    r = subprocess.run([sys.executable, os.path.join(HERE, "keys.py"), EXE, samples], capture_output=True, text=True)
    assert r.returncode == 0, r.stdout + r.stderr
