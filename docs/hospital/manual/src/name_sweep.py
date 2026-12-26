"""The owner-name guard of the book's pictures: build.py calls check() on every picture it publishes, and refuses to build
when one may show a protected name.

    python name_sweep.py [png ...]      (no argument: every picture under img/ and img/en/)

The pictures of the name are NOT in this repository (it is public): they live in a local guard folder, BOOK_NAME_GUARD or
~/.crossbuy-book-guard, as templates/*.png (the rendered name, cut from a real screenshot) and controls/*.png (screenshots
that show it). Each picture is matched against every template by normalised cross-correlation at the template's own pixel
size; a best score above LIMIT stops the build. Windows OCR, even at twice the size, does not read the small grey Arabic
name under a table row, so the guard matches the picture of the name rather than reading text (2026-12-26).

- Fails closed: no guard folder, no template, or a control that no longer matches, and nothing is built.
- name-sweep-allow.txt lists pictures checked by eye and found to be something else (a table of lab tests, a room name):
  one sha256 per line with the file, its score and what it really shows. An allowed picture that changes is checked again.
- Scores are cached by sha256 in the guard folder, so a build scans only new or changed pictures.
"""
import os, sys, glob, hashlib

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
LIMIT = 0.8
GUARD = os.environ.get('BOOK_NAME_GUARD') or os.path.join(os.path.expanduser('~'), '.crossbuy-book-guard')


class Refused(Exception):
    pass


def _sha(path):
    with open(path, 'rb') as f:
        return hashlib.sha256(f.read()).hexdigest()


def _templates():
    import numpy as np
    from PIL import Image
    names = sorted(glob.glob(os.path.join(GUARD, 'templates', '*.png')))
    if not names:
        raise Refused(f'no name templates in {GUARD}/templates: the guard cannot check the pictures')
    return [np.asarray(Image.open(n).convert('L'), dtype=np.float64) for n in names]


def score(path, temps):
    """The best normalised cross-correlation of any template anywhere in the picture."""
    import numpy as np
    from PIL import Image
    I = np.asarray(Image.open(path).convert('L'), dtype=np.float64)
    H, W = I.shape
    F = np.fft.rfft2(I)
    ii = np.pad(I, ((1, 0), (1, 0))).cumsum(0).cumsum(1)
    i2 = np.pad(I ** 2, ((1, 0), (1, 0))).cumsum(0).cumsum(1)
    best = 0.0
    for T in temps:
        th, tw = T.shape
        if th > H or tw > W:
            continue
        T0 = T - T.mean()
        tn = np.sqrt((T0 ** 2).sum())
        c = np.fft.irfft2(F * np.fft.rfft2(T0[::-1, ::-1], s=I.shape), s=I.shape)[th - 1:H, tw - 1:W]
        S = ii[th:, tw:] - ii[:-th, tw:] - ii[th:, :-tw] + ii[:-th, :-tw]
        S2 = i2[th:, tw:] - i2[:-th, tw:] - i2[th:, :-tw] + i2[:-th, :-tw]
        var = S2 - S * S / (th * tw)
        r = c / (np.sqrt(np.maximum(var, 1e-6)) * tn)
        r[var < 100] = 0
        best = max(best, float(r.max()))
    return best


def _allowed():
    path = os.path.join(HERE, 'name-sweep-allow.txt')
    if not os.path.exists(path):
        return set()
    with open(path, encoding='utf-8') as f:
        return {l.split()[0] for l in f if l.strip() and not l.startswith('#')}


def _cache():
    path = os.path.join(GUARD, 'scores.tsv')
    out = {}
    if os.path.exists(path):
        with open(path, encoding='utf-8') as f:
            for l in f:
                p = l.rstrip('\n').split('\t')
                if len(p) == 2:
                    out[p[0]] = float(p[1])
    return out


def _one(args):
    path, = args
    return path, score(path, _templates())


def check(paths):
    """Returns the pictures that may show the name: (relative path, score), allowed ones left out. Raises Refused when
    the guard itself cannot run."""
    temps = _templates()
    for c in sorted(glob.glob(os.path.join(GUARD, 'controls', '*.png'))) or [None]:
        if c is None:
            raise Refused(f'no control pictures in {GUARD}/controls: the guard cannot prove it still matches')
        if score(c, temps) < 0.99:
            raise Refused(f'the control {os.path.basename(c)} no longer matches a template: the guard is broken')
    cache, allow = _cache(), _allowed()
    shas = {p: _sha(p) for p in paths}
    todo = sorted({p for p in paths if shas[p] not in cache}, key=lambda p: shas[p])
    if todo:
        print(f'name guard: scanning {len(todo)} new or changed pictures', flush=True)
        from concurrent.futures import ProcessPoolExecutor
        with ProcessPoolExecutor(max_workers=3) as ex:
            for p, s in ex.map(_one, [(p,) for p in todo], chunksize=8):
                cache[shas[p]] = s
        with open(os.path.join(GUARD, 'scores.tsv'), 'w', encoding='utf-8') as f:
            f.write(''.join(f'{k}\t{v:.4f}\n' for k, v in sorted(cache.items())))
    return [(os.path.relpath(p, ROOT).replace('\\', '/'), cache[shas[p]], shas[p])
            for p in sorted(paths) if cache[shas[p]] > LIMIT and shas[p] not in allow]


if __name__ == '__main__':
    files = sys.argv[1:] or sorted(glob.glob(os.path.join(ROOT, 'img', '*.png')) + glob.glob(os.path.join(ROOT, 'img', 'en', '*.png')))
    try:
        hits = check([os.path.abspath(f) for f in files])
    except Refused as e:
        print('name guard: ' + str(e)); sys.exit(2)
    for rel, s, sha in hits:
        print(f'{sha}  {rel}  {s:.3f}')
    print(f'name guard: {len(files)} pictures, {len(hits)} to look at')
    sys.exit(1 if hits else 0)
