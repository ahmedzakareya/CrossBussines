"""Pack the online edition's pictures into a few sheets, so the artifact stays far under its 512-file cap.

    python -I pack.py <edition_dir>        (after: python -I build.py <ar_dir> <en_dir>)

Every <img src="img/..."> of <edition_dir>/index.html becomes a 1x1 placeholder (img/p.png) whose background is its
part of a sheet (atlas/NN.png, lossless PNG): box-sizing content-box, the picture's aspect ratio, width calc(X - 2px),
print-color-adjust exact, and the caption as alt and aria-label. The pictures are placed in reading order on shelves
with a 2 px gap. Writes atlas/, img/p.png, copies fonts/ and lib/ from the manual, and lists the files to serve in
files.txt (the unpacked img/ pictures are not served any more).
"""
import html
import os
import re
import shutil
import sys

from PIL import Image

MANUAL = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MAX_W, MAX_H, GAP = 4000, 3600, 2

FIG = re.compile(r'<img src="(img/[^"]+\.png)"([^>]*)>(.*?</figcaption>)', re.S)


def caption(after):
    m = re.search(r'<figcaption>(.*?)</figcaption>', after, re.S)
    text = re.sub(r'<span class="fn">.*?</span>', '', m.group(1), flags=re.S) if m else ''
    return html.unescape(re.sub(r'<[^>]+>', '', text)).strip()


def main(out):
    page = open(os.path.join(out, 'index.html'), encoding='utf-8').read()
    figs = list(FIG.finditer(page))
    # shelves: left to right, a new shelf when the row is full, a new sheet when the shelf would not fit
    sheets, place = [], {}
    x = y = shelf_h = 0
    cur = []
    for m in figs:
        src = m.group(1)
        if src in place:
            continue
        w, h = Image.open(os.path.join(MANUAL, src)).size
        if x and x + w > MAX_W:
            x, y, shelf_h = 0, y + shelf_h + GAP, 0
        if cur and y + h > MAX_H:
            sheets.append(cur); cur = []; x = y = shelf_h = 0
        cur.append((src, x, y, w, h)); place[src] = (len(sheets), x, y, w, h)
        x += w + GAP; shelf_h = max(shelf_h, h)
    if cur:
        sheets.append(cur)

    shutil.rmtree(os.path.join(out, 'atlas'), ignore_errors=True)
    os.makedirs(os.path.join(out, 'atlas')); os.makedirs(os.path.join(out, 'img'), exist_ok=True)
    size = []
    for i, items in enumerate(sheets):
        sw = max(x + w for _, x, _, w, _ in items); sh = max(y + h for _, _, y, _, h in items)
        sheet = Image.new('RGBA', (sw, sh), (255, 255, 255, 0))
        for src, x, y, w, h in items:
            sheet.paste(Image.open(os.path.join(MANUAL, src)).convert('RGBA'), (x, y))
        sheet.save(os.path.join(out, 'atlas', f'{i + 1:02d}.png'), optimize=True)
        size.append((sw, sh))
    Image.new('RGBA', (1, 1), (255, 255, 255, 0)).save(os.path.join(out, 'img', 'p.png'))

    def pct(v, whole, part):
        return 0 if whole == part else v / (whole - part) * 100

    def swap(m):
        src, rest, after = m.group(1), m.group(2), m.group(3)
        s, x, y, w, h = place[src]
        sw, sh = size[s]
        st = re.search(r'style="([^"]*)"', rest)
        style = st.group(1) if st else ''
        wm = re.search(r'width:([^;]+)', style)
        # a picture with no width of its own: book.css gives 62% in a figure.tall, and the whole column elsewhere
        tall = m.string[:m.start()].endswith('<figure class="tall">')
        width = wm.group(1).strip() if wm else '62%' if tall else '100%'
        others = ';'.join(p for p in style.split(';') if p.strip() and not p.strip().startswith('width:'))
        cap = html.escape(caption(after), quote=True)
        bg = f'url(atlas/{s + 1:02d}.png) {pct(x, sw, w):g}% {pct(y, sh, h):g}%/{sw / w * 100:g}% {sh / h * 100:g}% no-repeat'
        return (f'<img src="img/p.png" data-a="{s},{x},{y},{w},{h}" role="img" alt="{cap}" aria-label="{cap}" '
                f'style="box-sizing:content-box;aspect-ratio:{w}/{h};width:calc({width} - 2px);background:{bg};'
                f'print-color-adjust:exact;-webkit-print-color-adjust:exact;{others}" width="{w}" height="{h}">{after}')

    page = FIG.sub(swap, page)
    assert not re.search(r'src="img/(?!p\.png)', page), 'a picture was not packed'
    with open(os.path.join(out, 'index.html'), 'w', encoding='utf-8', newline='\n') as f:
        f.write(page)
    for d in ('fonts', 'lib'):
        shutil.copytree(os.path.join(MANUAL, d), os.path.join(out, d), dirs_exist_ok=True)
    libs = ['lib/paged.polyfill.js'] + sorted('fonts/' + n for n in os.listdir(os.path.join(MANUAL, 'fonts')) if n.endswith('.woff2'))
    files = ['index.html', 'img/p.png'] + libs + [f'atlas/{i + 1:02d}.png' for i in range(len(sheets))]
    with open(os.path.join(out, 'files.txt'), 'w', encoding='utf-8') as f:
        f.write(''.join(p + '\n' for p in files))
    print(f'{out}: {len(place)} pictures in {len(sheets)} sheets, {len(files)} files')


if __name__ == '__main__':
    main(sys.argv[1])
