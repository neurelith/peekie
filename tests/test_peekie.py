"""Run with:  pytest tests
Opens real windows and presses real keys, so leave the mouse and keyboard alone for a minute."""
import os, shutil, subprocess, sys
import pytest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from open_all import Viewer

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


def test_keys_in_file_explorer(samples):
    r = subprocess.run([sys.executable, os.path.join(HERE, "keys.py"), EXE, samples], capture_output=True, text=True)
    assert r.returncode == 0, r.stdout + r.stderr
