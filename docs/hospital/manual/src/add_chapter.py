"""Adds one chapter to both editions: python add_chapter.py <chapter-file.py>

The chapter file defines ID, AR, EN (the <section> bodies, without the opener), AR_TOC, EN_TOC, AR_NUM, EN_NUM,
AR_TITLE, EN_TITLE, AR_RUN, EN_RUN, AR_PATH, EN_PATH, and optionally NOTE = ((ar_old, ar_new), (en_old, en_new))
for the contents note. Re-running is harmless: a chapter whose id is already in a body is skipped.
A new chapter goes in before the dental chapter (id "dental"), which stays last; then renumber.py numbers the
chapters, the contents and the figures from document order, so the NUM, RUN and figure numbers written in a
chapter file are only provisional.
"""
import os, sys, runpy
import renumber
HERE = os.path.dirname(os.path.abspath(__file__))
RULE = {
    'ar': '<svg class="rule" viewBox="0 0 60 12" aria-hidden="true"><polyline points="60,6 40,6 36,1 31,11 27,4 24,6 0,6" fill="none" stroke="#3A5795" stroke-width="1.4"/></svg>',
    'en': '<svg class="rule" viewBox="0 0 60 12" aria-hidden="true"><polyline points="0,6 20,6 24,1 29,11 33,4 36,6 60,6" fill="none" stroke="#3A5795" stroke-width="1.4"/></svg>',
}
c = runpy.run_path(sys.argv[1])
for lang, body_file in (('ar', 'ar.body.html'), ('en', 'en.body.html')):
    U = lambda k: c[lang.upper() + '_' + k]
    p = os.path.join(HERE, body_file)
    s = open(p, encoding='utf-8').read()
    if f'id="{c["ID"]}"' in s:
        continue
    section = (f'\n<section class="chapter" id="{c["ID"]}">\n  <div class="opener" data-running="{U("RUN")}"><div class="num">{U("NUM")}</div>{RULE[lang]}<h2>{U("TITLE")}</h2>\n'
               f'    <div class="path">{U("PATH")}</div></div>\n' + c[lang.upper()].strip('\n') + '\n</section>\n')
    last = '\n<section class="chapter" id="dental">'
    s = s.replace(last, section + last, 1) if last in s else s.rstrip() + '\n' + section
    toc = f'    <li><span class="n">{U("NUM_TOC") if (lang.upper() + "_NUM_TOC") in c else U("NUM")}</span><span class="t">{U("TOC")}</span><span class="dots"></span><span class="p"><a href="#{c["ID"]}"></a></span></li>\n'
    i = s.find('<a href="#dental">')
    if i >= 0:
        i = s.rfind('    <li>', 0, i)
        s = s[:i] + toc + s[i:]
    else:
        s = s.replace('  </ol>\n  <p class="toc-note">', toc + '  </ol>\n  <p class="toc-note">', 1)
    if 'NOTE' in c:
        old, new = c['NOTE'][0 if lang == 'ar' else 1]
        assert old in s, (lang, old)
        s = s.replace(old, new)
    open(p, 'w', encoding='utf-8').write(s)
renumber.renumber('ar'); renumber.renumber('en')
print('ok')
