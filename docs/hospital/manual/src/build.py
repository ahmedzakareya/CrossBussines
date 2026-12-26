"""Builds the hospital user manual's two editions from src/.

    python build.py [ar_artifact_dir en_artifact_dir]

Writes Hospital_User_Manual_AR.html and Hospital_User_Manual_EN.html next to src/. With the two artifact dirs, it also
writes each edition's published copy as the index.html of its own online artifact (2026-12-26: one artifact holds at
most 512 files, so the English edition left the Arabic one): no doctype/html/head/body, because the artifact host
wraps the page in its own skeleton. The language switch links the two artifacts (ONLINE).
Before writing anything it runs the owner-name guard (name_sweep.py) over every picture either edition shows, and stops
on a picture that may carry a protected name.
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

# the two online editions, each its own artifact: the switch goes to the other one's link
ONLINE = {'ar': 'https://claude.ai/artifact/URLhSZ9tuMyXx64g38DZNt', 'en': 'https://claude.ai/artifact/3Hh2UPQVzRTatkxWds3ugp'}

def bar(code, published):
    link = lambda c: ('' if c == code else ONLINE[c]) if published else EDITIONS[c]['file']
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
    # the online page's description for search (claude.ai): what the book is, never a person in it
    search = ('The hospital system\'s user manual in English: a paged book, chapter by chapter, with screenshots of each screen, '
              'from registering a patient to theatre, laboratory analysers and bedside devices. Read like a printed handbook; '
              'a switch at the top opens the Arabic edition.') if code == 'en' else \
             ('دليل مستخدم نظام المستشفى بالعربية: كتاب مقسَّم صفحات وفصولًا، بصور كل شاشة، من تسجيل المريض إلى العمليات '
              'ومحللات المختبر وأجهزة السرير. يُقرأ كدليل مطبوع، وفي أعلاه مفتاح يفتح النسخة الإنجليزية.')
    head = f'<title>{e["title"]}</title>\n' + (f'<meta name="claude:search" content="{search}">\n' if published else '') + style(code) + bar(code, published) + '<script src="lib/paged.polyfill.js"></script>\n'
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
    # the owner-name guard (name_sweep.py): nothing is written while a picture this book shows may carry a protected name
    sys.path.insert(0, HERE)   # python -I leaves the script's own folder off the path
    import re, name_sweep
    shown = sorted({os.path.join(ROOT, p) for code in EDITIONS for p in re.findall(r'src="(img/[^"]+)"', build(code, True))})
    try:
        hits = name_sweep.check(shown)
    except name_sweep.Refused as e:
        sys.exit('not built: the name guard cannot run: ' + str(e))
    if hits:
        sys.exit('not built: these pictures may show a protected name (retake or blank them; a false positive checked by eye goes in name-sweep-allow.txt):' + '\n'.join([''] + [f'  {sha}  {rel}  {s:.3f}' for rel, s, sha in hits]))
    for code, e in EDITIONS.items():
        with open(os.path.join(ROOT, e['file']), 'w', encoding='utf-8') as f:
            f.write(build(code, False))
    if len(sys.argv) > 2:
        # each edition its own artifact: its index.html, and the list of the files it serves (fonts, Paged.js and its own
        # pictures only), so the publisher uploads exactly those and removes the rest
        import re
        for code, out in (('ar', sys.argv[1]), ('en', sys.argv[2])):
            os.makedirs(out, exist_ok=True)
            page = build(code, True)
            with open(os.path.join(out, 'index.html'), 'w', encoding='utf-8') as f:
                f.write(page)
            pics = sorted(set(re.findall(r'src="(img/[^"]+)"', page)))
            assert all(p.startswith('img/en/') == (code == 'en') for p in pics), code + ': a picture of the other edition'
            libs = ['lib/paged.polyfill.js'] + sorted('fonts/' + n for n in os.listdir(os.path.join(ROOT, 'fonts')) if n.endswith('.woff2'))
            with open(os.path.join(out, 'files.txt'), 'w', encoding='utf-8') as f:
                f.write(''.join(p + '\n' for p in ['index.html'] + libs + pics))
            print(f'{code}: {1 + len(libs) + len(pics)} files ({len(pics)} pictures)')
    print('built')
