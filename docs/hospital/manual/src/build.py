"""Builds the hospital user manual's two editions from src/.

    python build.py [artifact_dir]

Writes Hospital_User_Manual_AR.html and Hospital_User_Manual_EN.html next to src/. With artifact_dir, it also writes
the published copies there (index.html for Arabic, en.html for English): no doctype/html/head/body, because the
artifact host wraps the page in its own skeleton.
Each edition is one HTML file. Its CSS is inline, because Paged.js reads inline styles; a linked sheet would need a
fetch that a file:// page refuses. The fonts and Paged.js are files stored beside the book, never a CDN.
"""
import os, sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)

def read(name):
    with open(os.path.join(HERE, name), encoding='utf-8') as f:
        return f.read()

def fonts_css():
    with open(os.path.join(ROOT, 'fonts', 'fonts.css'), encoding='utf-8') as f:
        return f.read()

EDITIONS = {
    'ar': dict(lang='ar', dir='rtl', title='دليل مستخدم المستشفى', body='ar.body.html', file='Hospital_User_Manual_AR.html', page='index.html',
               vars='--body-font: "Amiri", "Traditional Arabic", serif; --body-size: 11.4pt; --body-lead: 1.95; --caption-style: normal;'),
    'en': dict(lang='en', dir='ltr', title='Hospital User Manual', body='en.body.html', file='Hospital_User_Manual_EN.html', page='en.html',
               vars='--body-font: "EB Garamond", "Times New Roman", serif; --body-size: 11.8pt; --body-lead: 1.42; --caption-style: italic;'),
}

def bar(code, published):
    other = 'en' if code == 'ar' else 'ar'
    link = lambda c: EDITIONS[c]['page' if published else 'file']
    # the language switch is added after Paged.js has laid out the pages, so it never becomes part of a page
    return ("<script>window.PagedConfig = { auto: true, after: function () {"
            " var b = document.createElement('div'); b.className = 'book-bar';"
            f" b.innerHTML = '<a href=\"{link('ar')}\" class=\"{'' if code == 'ar' else 'off'}\">العربية</a><a href=\"{link('en')}\" class=\"{'' if code == 'en' else 'off'}\">English</a>';"
            " document.body.appendChild(b); document.documentElement.setAttribute('data-paged', 'done'); } };</script>\n")

def style(code):
    e = EDITIONS[code]
    # the screen sheet is kept out of Paged.js (data-pagedjs-ignore): it styles the desk and the pages, not the text
    return ('<style>\n' + fonts_css() + '\n:root { ' + e['vars'] + ' }\n' + read('book.css') + '</style>\n'
            + '<style data-pagedjs-ignore>\n' + read('screen.css') + '</style>\n')

def sized(body):
    # Paged.js lays the pages out before the images arrive: without its size an image counts as 0 px tall, and the page
    # that holds it clips it. Each figure carries its PNG's own width and height, so its box is right from the start.
    import re, struct
    def size(src):
        with open(os.path.join(ROOT, src), 'rb') as f:
            head = f.read(24)
        return struct.unpack('>II', head[16:24])
    return re.sub(r'<img src="([^"]+)"', lambda m: '<img src="{0}" width="{1}" height="{2}"'.format(m.group(1), *size(m.group(1))), body)

def build(code, published):
    e = EDITIONS[code]
    head = f'<title>{e["title"]}</title>\n' + style(code) + bar(code, published) + '<script src="lib/paged.polyfill.js"></script>\n'
    body = sized(read(e['body']))
    # Paged.js loses the overflow of a right-to-left ROOT (the text past a page's end never reaches the next page), so the
    # frame stays left-to-right and only the book's content is right-to-left; the Arabic spreads are reversed in screen.css
    root_cls = 'rtl-book' if e['dir'] == 'rtl' else 'ltr-book'
    content = f'<div dir="{e["dir"]}" lang="{e["lang"]}">\n' + body + '</div>\n'
    if published:
        return (f'<script>document.documentElement.dir = "ltr"; document.documentElement.lang = "{e["lang"]}"; document.documentElement.classList.add("{root_cls}");</script>\n'
                + head + content)
    return (f'<!doctype html>\n<html lang="{e["lang"]}" dir="ltr" class="{root_cls}">\n<head>\n<meta charset="utf-8">\n'
            '<meta name="viewport" content="width=device-width, initial-scale=1">\n' + head + '</head>\n<body>\n' + content + '</body>\n</html>\n')

if __name__ == '__main__':
    for code, e in EDITIONS.items():
        with open(os.path.join(ROOT, e['file']), 'w', encoding='utf-8') as f:
            f.write(build(code, False))
    if len(sys.argv) > 1:
        out = sys.argv[1]
        os.makedirs(out, exist_ok=True)
        for code, e in EDITIONS.items():
            with open(os.path.join(out, e['page']), 'w', encoding='utf-8') as f:
                if e['page'] == 'index.html':
                    f.write(build(code, True))
                else:
                    # a second page of the artifact is served as it is (no host skeleton): a whole document, with the
                    # published names in its language switch
                    # the artifact holds at most 512 files: an English picture identical to the Arabic one is served from img/,
                    # and its img/en/ copy is not uploaded (the names are printed so the publisher leaves them out)
                    page = build(code, False).replace(EDITIONS['ar']['file'], 'index.html').replace(EDITIONS['en']['file'], 'en.html')
                    same = []
                    for n in sorted(os.listdir(os.path.join(ROOT, 'img', 'en'))):
                        a, b = os.path.join(ROOT, 'img', n), os.path.join(ROOT, 'img', 'en', n)
                        if os.path.isfile(a) and f'src="img/en/{n}"' in page and open(a, 'rb').read() == open(b, 'rb').read():
                            page = page.replace(f'src="img/en/{n}"', f'src="img/{n}"'); same.append(n)
                    f.write(page)
                    with open(os.path.join(out, 'shared-images.txt'), 'w', encoding='utf-8') as s:
                        s.write(''.join(f'img/en/{n}\n' for n in same))
                    print(f'{len(same)} English pictures are served from img/ (listed in shared-images.txt; do not upload img/en/ for them)')
    print('built')
