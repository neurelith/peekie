"""Makes one small file of every kind, including broken and empty ones.  python samples.py <folder>"""
import csv, json, os, struct, sys, zipfile
from PIL import Image, ImageDraw

out = sys.argv[1]
os.makedirs(out, exist_ok=True)
os.chdir(out)


def text(name, s, enc="utf-8"):
    with open(name, "w", encoding=enc, newline="\n") as f:
        f.write(s)


def raw(name, b):
    with open(name, "wb") as f:
        f.write(b)


# pictures
art = Image.new("RGB", (900, 1100), (13, 13, 17))
d = ImageDraw.Draw(art)
for i in range(18):
    d.rectangle((i * 50, 60 * i % 900, i * 50 + 120, 60 * i % 900 + 200), fill=(198 - i * 6, 244 - i * 11, 50 + i * 11))
art.resize((3600, 4400)).save("photo.jpg", quality=92)
for kind in ("png", "webp", "tiff", "bmp"):
    art.save("picture." + kind)
clear = Image.new("RGBA", (700, 500), (0, 0, 0, 0))
ImageDraw.Draw(clear).ellipse((100, 50, 600, 450), fill=(255, 90, 140, 200))
clear.save("see-through.png")
up = Image.new("RGB", (1200, 1600), (255, 122, 38))
ImageDraw.Draw(up).rectangle((0, 0, 1200, 300), fill=(198, 244, 50))  # the green end belongs on top
exif = Image.Exif()
exif[0x112] = 6
up.rotate(90, expand=True).save("phone-sideways.jpg", exif=exif)
frames = []
for i in range(12):
    f = Image.new("RGB", (480, 270), (13, 13, 17))
    ImageDraw.Draw(f).rectangle((i * 36, 100, i * 36 + 60, 160), fill=(198, 244, 50))
    frames.append(f)
frames[0].save("moving.gif", save_all=True, append_images=frames[1:], duration=80, loop=0)
text("logo.svg", """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 200"><defs><linearGradient id="g"><stop offset="0" stop-color="#FF7A26"/><stop offset="1" stop-color="#FF5C9A"/></linearGradient><path id="star" d="M0-20 6-6 20-6 9 3 13 18 0 9-13 18-9 3-20-6-6-6z"/></defs>
<rect width="400" height="200" fill="#ECE6DC"/><rect x="20" y="20" width="120" height="90" rx="14" fill="url(#g)"/><path d="M160 80c30-40 60 40 90 0s60 40 90 0" fill="none" stroke="#111" stroke-width="6"/><use href="#star" x="60" y="150"/><text x="380" y="170" font-size="30" text-anchor="end">peek</text></svg>""")


def psd(name, im, mode):
    w, h = im.size
    bands = im.split()
    raw(name, b"8BPS" + struct.pack(">H6xHIIHH", 1, len(bands), h, w, 8, mode) + struct.pack(">III", 0, 0, 0) + struct.pack(">H", 0) + b"".join(b.tobytes() for b in bands))


psd("design.psd", art, 3)
psd("print.psd", art.convert("CMYK").point(lambda v: 255 - v), 4)
art.save("pages.pdf", save_all=True, append_images=[up.resize((900, 1200))] * 5)

# text and code
text("notes.md", "# Title\n\nWords with **bold**, *slant* and `code`.\n\n- [x] done\n- [ ] not done\n\n```python\ndef hello(name):  # comment\n    return f\"hi {name}\"\n```\n\n| month | rain |\n|---|---|\n| June | 280 |\n\nআমার সোনার বাংলা। नमस्ते।\n")
text("script.py", '"""long\nstring"""\n\nclass Peek:\n    # comment\n    def run(self, n=10):\n        return [str(i) for i in range(n)]\n')
text("squeezed.json", json.dumps({"files": [{"id": i, "ok": True, "tags": ["a", "b"]} for i in range(40)]}))
text("page.html", "<!doctype html>\n<!-- a note\n over two lines -->\n<body class=\"a\">\n  <h1>Hello</h1>\n</body>\n")
text("long.log", "\n".join(f"line {i} took {i * 7 % 90} ms" for i in range(120000)))
text("utf16.txt", "hello in utf 16", "utf-16")
raw("old-windows.txt", "café naïve".encode("latin-1"))
text("no-ending", "just words\n")
json.dump({"cells": [{"cell_type": "markdown", "source": ["# Notebook"]}, {"cell_type": "code", "source": ["print(1)"], "outputs": [{"text": ["1\n"]}]}]}, open("lab.ipynb", "w"))

# tables
with open("orders.csv", "w", newline="") as f:
    c = csv.writer(f)
    c.writerow(["order", "item", "price"])
    c.writerows([i, 'said "hello", left' if i % 9 == 0 else "pencil", i * 3.5] for i in range(5000))
NS = 'xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"'
with zipfile.ZipFile("big.xlsx", "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("xl/workbook.xml", f'<workbook {NS} xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Rain" sheetId="1" r:id="r1"/></sheets></workbook>')
    z.writestr("xl/_rels/workbook.xml.rels", '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Target="worksheets/sheet1.xml"/></Relationships>')
    z.writestr("xl/styles.xml", f'<styleSheet {NS}><cellXfs><xf numFmtId="0"/><xf numFmtId="14"/></cellXfs></styleSheet>')
    z.writestr("xl/sharedStrings.xml", f"<sst {NS}>" + "".join(f"<si><t>place {i}</t></si>" for i in range(50000)) + "</sst>")
    z.writestr("xl/worksheets/sheet1.xml", f"<worksheet {NS}><sheetData>" + "".join(f'<row r="{i + 1}"><c r="A{i + 1}" t="s"><v>{i}</v></c><c r="B{i + 1}" s="1"><v>{46000 + i % 300}</v></c></row>' for i in range(50000)) + "</sheetData></worksheet>")
W = 'xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"'
with zipfile.ZipFile("letter.docx", "w") as z:
    z.writestr("word/document.xml", f'<w:document {W}><w:body><w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>A heading</w:t></w:r></w:p><w:p><w:r><w:t xml:space="preserve">Plain and </w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>bold</w:t></w:r></w:p></w:body></w:document>')
with zipfile.ZipFile("bundle.zip", "w") as z:
    z.write("notes.md")
    z.write("script.py")

# files that should fail politely
raw("mystery.bin", bytes(range(256)) * 40)
for name in ("empty.txt", "empty.png"):
    raw(name, b"")
for name in ("broken.jpg", "broken.docx", "broken.pdf", "broken.zip", "broken.psd", "broken.svg"):
    raw(name, b"this is not what the ending says" * 4)
print(len(os.listdir(".")), "files")
