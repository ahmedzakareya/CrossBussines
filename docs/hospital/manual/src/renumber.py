"""Renumbers both editions from document order: python renumber.py

Chapters are numbered by their place in the body, not by their id, so a chapter can move (the dental chapter, id
"dental", stays after the clinic cases) without hand edits. It rewrites, in ar.body.html and en.body.html:
  - each chapter opener's number (<div class="num">) and the prefix of its running head (data-running);
  - the contents list: its chapter lines are put in the body's order, each with its new number;
  - every figure number (<span class="fn">), counted in order through the whole book;
  - every cross reference <span class="xref" data-ref="chNN">...</span> to the chapter it names
    (Arabic in the genitive, as it follows a preposition: «في الفصل الحادي والعشرين»).
Running it twice changes nothing.
"""
import os, re
HERE = os.path.dirname(os.path.abspath(__file__))

UNITS = ['', 'الأول', 'الثاني', 'الثالث', 'الرابع', 'الخامس', 'السادس', 'السابع', 'الثامن', 'التاسع']
TENS = {2: ('العشرون', 'العشرين'), 3: ('الثلاثون', 'الثلاثين'), 4: ('الأربعون', 'الأربعين'), 5: ('الخمسون', 'الخمسين')}


def ar(n, genitive=False):
    if n < 10:
        return UNITS[n]
    if n == 10:
        return 'العاشر'
    if n < 20:
        return ('الحادي' if n == 11 else UNITS[n - 10]) + ' عشر'
    t, u = divmod(n, 10)
    tens = TENS[t][1 if genitive else 0]
    return tens if u == 0 else ('الحادي' if u == 1 else UNITS[u]) + ' و' + tens


EN_ONES = 'ZERO ONE TWO THREE FOUR FIVE SIX SEVEN EIGHT NINE TEN ELEVEN TWELVE THIRTEEN FOURTEEN FIFTEEN SIXTEEN SEVENTEEN EIGHTEEN NINETEEN'.split()
EN_TENS = {2: 'TWENTY', 3: 'THIRTY', 4: 'FORTY', 5: 'FIFTY'}


def en(n):
    if n < 20:
        return EN_ONES[n]
    t, u = divmod(n, 10)
    return EN_TENS[t] + ('' if u == 0 else '-' + EN_ONES[u])


LANG = {
    'ar': dict(file='ar.body.html', num=lambda n: 'الفصل ' + ar(n), run=lambda n: 'الفصل ' + ar(n),
               toc=lambda n: 'الفصل ' + ar(n), xref=lambda n: 'الفصل ' + ar(n, True), fig=lambda n: f'الشكل {n}'),
    'en': dict(file='en.body.html', num=lambda n: 'CHAPTER ' + en(n), run=lambda n: f'Chapter {n}',
               toc=lambda n: f'Chapter {n}', xref=lambda n: f'Chapter {n}', fig=lambda n: f'Figure {n}.'),
}
OPENER = re.compile(r'(<section class="chapter" id="([\w-]+)">\s*<div class="opener" data-running=")([^"·]*?)( · [^"]*"><div class="num">)([^<]*)(</div>)')


def renumber(lang):
    L = LANG[lang]
    p = os.path.join(HERE, L['file'])
    s = open(p, encoding='utf-8').read()
    prefix = 'الفصل' if lang == 'ar' else 'Chapter'
    order = [m.group(2) for m in OPENER.finditer(s) if m.group(3).startswith(prefix)]
    no = {cid: i + 1 for i, cid in enumerate(order)}

    def opener(m):
        if m.group(2) not in no:
            return m.group(0)
        n = no[m.group(2)]
        return m.group(1) + L['run'](n) + m.group(4) + L['num'](n) + m.group(6)
    s = OPENER.sub(opener, s)

    # the contents list: one line per chapter, put back in body order with its new number
    li = re.compile(r'    <li><span class="n">[^<]*</span>(<span class="t">.*?</span><span class="dots"></span><span class="p"><a href="#([\w-]+)"></a></span></li>\n)')
    lines = {m.group(2): m.group(1) for m in li.finditer(s) if m.group(2) in no}
    assert set(lines) == set(no), (lang, sorted(set(no) ^ set(lines)))
    first = min(m.start() for m in li.finditer(s) if m.group(2) in no)
    s = li.sub(lambda m: '' if m.group(2) in no else m.group(0), s)
    s = s[:first] + ''.join(f'    <li><span class="n">{L["toc"](no[c])}</span>' + lines[c] for c in order) + s[first:]

    counter = iter(range(1, 10000))
    s = re.sub(r'(<span class="fn">)[^<]*(</span>)', lambda m: m.group(1) + L['fig'](next(counter)) + m.group(2), s)

    def xref(m):
        assert m.group(2) in no, (lang, 'cross reference to a missing chapter', m.group(2))
        return m.group(1) + L['xref'](no[m.group(2)]) + m.group(3)
    s = re.sub(r'(<span class="xref" data-ref="([\w-]+)">)[^<]*(</span>)', xref, s)
    open(p, 'w', encoding='utf-8').write(s)
    return len(order)


if __name__ == '__main__':
    print('chapters', renumber('ar'), renumber('en'))
