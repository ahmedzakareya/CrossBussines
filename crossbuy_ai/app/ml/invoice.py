"""Reading a photographed supplier invoice: the picture's words (Windows' own OCR, on this machine), then the local
model puts them in fields, then arithmetic checks every line against the figures the picture actually holds.

Nothing leaves the machine: tools/ocr.ps1 calls Windows.Media.Ocr (built into Windows, no package), and the fields
come from the same local engine as the summaries (calls._engine). The result is a DRAFT for a person to review —
the service saves nothing and never sees the company's records.
"""
from __future__ import annotations

import base64
import json
import logging
import os
import re
import subprocess
import tempfile
import time
from pathlib import Path

log = logging.getLogger(__name__)

_OCR = Path(__file__).resolve().parents[2] / "tools" / "ocr.ps1"
_ARABIC = re.compile(r"[؀-ۿ]")
_LATIN_RUN = re.compile(r"^[A-Za-z0-9.,:/#()\-]+$")
MAX_BYTES = 6_000_000

# The model reads the HEADER only. Figures it cannot be trusted with (a 4B model turned «50.000» into 50000 and
# shifted the columns), so the lines and the total come from the page by arithmetic (_table), never from the model.
SCHEMA = {
    "type": "object",
    "properties": {
        "supplier": {"type": "string"},
        "invoiceNo": {"type": "string"},
        "date": {"type": "string"},
        "currency": {"type": "string"},
    },
    "required": ["supplier", "invoiceNo", "date", "currency"],
}
_TOTAL_WORDS = re.compile(r"الإجمالي|الاجمالي|المجموع|الصافي|المستحق|total|amount due|net", re.I)


def available() -> bool:
    return os.name == "nt" and _OCR.exists()


_PDF = Path(__file__).resolve().parents[2] / "tools" / "pdf2png.ps1"


def _pdf_to_png(pdf: bytes, width: int = 2000) -> bytes:
    """The PDF's first pages as one PNG; b"" when it cannot be rendered."""
    d = tempfile.mkdtemp()
    src, out = os.path.join(d, "in.pdf"), os.path.join(d, "out.png")
    try:
        with open(src, "wb") as f:
            f.write(pdf)
        subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(_PDF), "-Path", src, "-Out", out, "-Width", str(width)],
                       capture_output=True, timeout=120)
        if not os.path.isfile(out):
            return b""
        with open(out, "rb") as f:
            return f.read()
    except Exception:
        return b""
    finally:
        for x in (src, out):
            try: os.remove(x)
            except OSError: pass
        try: os.rmdir(d)
        except OSError: pass


_ROTATE = Path(__file__).resolve().parents[2] / "tools" / "rotate.ps1"


def _straighten(path: str, angle: float) -> str | None:
    """A copy of the picture turned back by the slant the OCR reported; None when it cannot be made."""
    out = path + ".straight.png"
    try:
        subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(_ROTATE), "-Path", path, "-Out", out,
                        "-Angle", str(angle)], capture_output=True, timeout=60)
        return out if os.path.isfile(out) else None
    except Exception:
        return None


def _pdftotext() -> str | None:
    """Poppler's pdftotext, when this machine has it (CROSSBUY_PDFTOTEXT, the PATH, or Git for Windows' copy)."""
    import shutil
    for c in (os.environ.get("CROSSBUY_PDFTOTEXT"), shutil.which("pdftotext"),
              r"C:\Program Files\Git\mingw64\bin\pdftotext.exe"):
        if c and os.path.isfile(c):
            return c
    return None


_BIDI_MARKS = re.compile("[\u200e\u200f\u202a-\u202e\u2066-\u2069]")


def _pdf_text_rows(pdf: bytes) -> list[str]:
    """THE TEXT A PDF CARRIES INSIDE IT. A PDF made by the supplier's program holds its words as text, not as a
    picture: taken as written, nothing is misread. Each printed line becomes a row, its cells being the runs
    separated by wide gaps, in the same « | » shape the OCR rows have. Empty for a scanned PDF (it holds only a
    picture) or when no pdftotext is on this machine - the picture is then read as before."""
    exe = _pdftotext()
    if not exe:
        return []
    d = tempfile.mkdtemp()
    src = os.path.join(d, "in.pdf")
    try:
        with open(src, "wb") as f:
            f.write(pdf)
        out = subprocess.run([exe, "-table", "-enc", "UTF-8", "-l", "3", src, "-"], capture_output=True, timeout=60)
        text = _BIDI_MARKS.sub("", out.stdout.decode("utf-8", errors="replace"))
    except Exception:
        return []
    finally:
        try: os.remove(src)
        except OSError: pass
        try: os.rmdir(d)
        except OSError: pass
    if len(re.sub(r"\s", "", text)) < 20:
        return []
    split = [[c.strip() for c in re.split(r"\s{2,}", line.strip()) if c.strip()] for line in text.splitlines()]
    split = [c for c in split if c]
    # AN ARABIC PAGE IS LAID OUT RIGHT TO LEFT, every row of it - a row of figures too, whose one Arabic cell would
    # not outvote them: so the PAGE decides, by how many of its words are Arabic, and every row is turned alike.
    words = [w for cells in split for c in cells for w in c.split()]
    rtl = bool(words) and sum(1 for w in words if _ARABIC.search(w)) * 3 >= len(words)
    return [" | ".join(reversed(cells) if rtl else cells) for cells in split]


# THE SELLER'S TAX NUMBER: written beside its label, or in Saudi Arabia's own shape (15 digits, 3 first and last).
_TAX_NO_LABEL = re.compile(r"(?i)الرقم\s*الضريب[يى]|رقم\s*التسجيل\s*الضريب[يى]|الرقم\s*الضريب[يى]\s*للمورد|التسجيل\s*الضريب[يى]|"
                           r"البطاقة\s*الضريبية|السجل\s*الضريب[يى]|رقم\s*ضريب[يى]|vat\s*(?:reg(?:istration)?\.?\s*)?(?:no|number|#|id)?|"
                           r"\btrn\b|tax\s*(?:reg(?:istration)?\.?\s*)?(?:no|number|id|#)")


def _tax_numbers(text: str) -> list[str]:
    """Every tax number on the page, as its digits (a page can show the seller's and the buyer's): beside a tax
    label, before or after it, or a Saudi VAT number anywhere."""
    found: list[str] = []
    def add(digits: str):
        d = re.sub(r"\D", "", digits)
        if 8 <= len(d) <= 15 and d not in found:
            found.append(d)
    for line in text.splitlines():
        m = _TAX_NO_LABEL.search(line)
        if m:
            after = re.search(r"\d[\d\- ]{6,20}\d", line[m.end():])
            before = re.findall(r"\d[\d\- ]{6,20}\d", line[:m.start()])
            if after:
                add(after.group())
            elif before:
                add(before[-1])
    for m in re.finditer(r"(?<!\d)3\d{13}3(?!\d)", text):
        add(m.group())
    return found[:4]


_DISCOUNT_WORD = re.compile(r"(?i)خصم|الخصم|تخفيض|\bdiscount\b|\bdisc\.?\b")
_SHIPPING_WORD = re.compile(r"(?i)شحن|الشحن|توصيل|التوصيل|نقل|النقل|\bshipping\b|\bdelivery\b|\bfreight\b|\bcarriage\b")


def _charges(rows: list[str]) -> tuple[list[float], list[float], list[float]]:
    """The figures written on a discount row and on a shipping row - candidates only. A figure followed by % is a
    rate, not an amount. Which of them is the real discount and charge is settled by the arithmetic of the total.
    Third: a figure standing ALONE on its row - its label lost by the OCR («خصم» read as nothing) - offered as a
    discount only when nothing labelled is, and only the arithmetic can take it."""
    disc, ship, bare = [], [], []
    for r in rows:
        cells = [c.strip() for c in r.split(" | ") if c.strip()]
        if len(cells) == 1 and _num(cells[0]) is not None and _num(cells[0]) > 0:
            bare.append(_num(cells[0]))
        is_d, is_s = bool(_DISCOUNT_WORD.search(r)), bool(_SHIPPING_WORD.search(r))
        if not (is_d or is_s) or (is_d and is_s):
            continue
        cells = [c.strip() for c in r.split(" | ")]
        for i, c in enumerate(cells):
            v = _num(c)
            nxt = cells[i + 1] if i + 1 < len(cells) else ""
            if v is None or v <= 0 or c.endswith("%") or nxt.startswith("%"):
                continue
            (disc if is_d else ship).append(v)
        # a figure glued to its words inside one cell («خصم 20.000»)
        for m in re.finditer(r"(?<![\d.,])(\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)(?!\s*%)(?![\d.,])", " ".join(c for c in cells if _num(c) is None)):
            v = _num(m.group(1))
            if v and v > 0:
                (disc if is_d else ship).append(v)
    return sorted(set(disc)), sorted(set(ship)), sorted(set(bare) - set(disc) - set(ship))


def _ocr(path: str, language: str, scale: float = 1.0) -> dict:
    """scale 1 = the picture as sent; 0 = enlarged automatically (for a small screenshot's thin text)."""
    out = subprocess.run(
        ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(_OCR), "-Path", path, "-Language", language,
         "-Scale", str(scale)],
        capture_output=True, timeout=90)
    text = out.stdout.decode("utf-8", errors="replace").strip()
    try:
        return json.loads(text)
    except json.JSONDecodeError:
        return {"error": "bad_output", "detail": text[:200]}


def _latin_rows(page: dict) -> list[str]:
    """The English pass reads Arabic as symbol soup; it is good at codes and figures only: keep those cells."""
    out = []
    for r in (_rows(page, rtl=False) if not page.get("error") else []):
        cells = [c for c in r.split(" | ") if re.search(r"\d", c) and re.fullmatch(r"[A-Za-z0-9.,:/#\- ]+", c)]
        if cells:
            out.append(" | ".join(cells))
    return out


def _reading_order(text: str) -> str:
    """Windows gives an Arabic line's words left to right as they sit on the page; put them back in reading order,
    keeping a run of Latin words/figures (a code, an English name) in its own order."""
    if not _ARABIC.search(text):
        return text
    words = text.split()
    runs: list[list[str]] = []
    for w in words:
        latin = bool(_LATIN_RUN.match(w)) and not _ARABIC.search(w)
        if runs and latin and runs[-1] and _LATIN_RUN.match(runs[-1][-1]) and not _ARABIC.search(runs[-1][-1]):
            runs[-1].append(w)
        else:
            runs.append([w])
    return " ".join(" ".join(r) for r in reversed(runs))


def _rows(page: dict, rtl: bool) -> list[str]:
    """The page as rows: lines that share a height are one row, its cells in reading order, split by « | »."""
    lines = sorted(page.get("lines", []), key=lambda l: l["y"])
    rows: list[list[dict]] = []
    for l in lines:
        if rows and abs(rows[-1][0]["y"] - l["y"]) <= max(8, l["h"] * 0.6):
            rows[-1].append(l)
        else:
            rows.append([l])
    out = []
    for r in rows:
        r.sort(key=lambda l: l["x"], reverse=rtl)
        out.append(" | ".join(_reading_order(c["text"]) if rtl else c["text"] for c in r))
    return out


def _numbers(text: str) -> set[float]:
    found = set()
    # a figure with thousands separators («11,520.000») counts as itself, as the table reads it
    for m in re.findall(r"\d{1,3}(?:,\d{3})+(?:\.\d+)?", text):
        v = _num(m)
        if v is not None:
            found.add(round(v, 3))
    for m in re.findall(r"\d+(?:[.,]\d+)?", text):
        try:
            found.add(round(float(m.replace(",", ".")), 3))
        except ValueError:
            pass
    return found


def _num(cell: str) -> float | None:
    c = cell.strip()
    if not re.fullmatch(r"\d{1,3}(,\d{3})+(\.\d+)?|\d+([.,]\d+)?", c):
        return None
    if "," in c and "." in c:
        c = c.replace(",", "")
    elif re.fullmatch(r"\d{1,3}(,\d{3})+", c):
        c = c.replace(",", "")
    return float(c.replace(",", "."))


_LABELS = re.compile(r"(?i)\b(?:qty|quantity|price|unit price|total|amount)\b|(?:ال)?(?:كمية|كميه|سعر|إجمالي|اجمالي|مبلغ)", re.I)
_QTY_HEAD = re.compile(r"الكمي|كمية|\bqty\b|quantity", re.I)
_PRICE_HEAD = re.compile(r"السعر|سعر|\bprice\b|unit", re.I)


def _qty_first(rows: list[str]) -> bool | None:
    """From the table's heading row: does the quantity column come before the price column in reading order?
    That settles 12 x 30 against 30 x 12, which arithmetic alone cannot."""
    for r in rows:
        cells = r.split(" | ")
        q = next((i for i, c in enumerate(cells) if _QTY_HEAD.search(c)), None)
        p = next((i for i, c in enumerate(cells) if _PRICE_HEAD.search(c) and not _QTY_HEAD.search(c)), None)
        if q is not None and p is not None and q != p:
            return q < p
    return None


_CODE = re.compile(r"\b[A-Z]{1,6}-\d{2,4}(?:-\d{1,8})+\b")
# No closing \b: the OCR glues a stray mark to the day («2026/11/240», «2026/11/246») - the first two digits are the day.
_DATE = re.compile(r"(?<!\d)(\d{4})[/\-.](\d{1,2})[/\-.](\d{2}|\d(?![\dA-Za-z]))|(?<!\d)(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{4})(?!\d)")


def _well_formed_code(text: str) -> str:
    """A document number as the system prints it (PI-2026-06061): the one seen most often across the passes."""
    found = _CODE.findall(text.replace("—", "-").replace("–", "-"))
    return max(set(found), key=found.count) if found else ""


def _well_formed_date(text: str) -> str:
    """A real calendar date on the page, the one seen most often across the passes, as yyyy-MM-dd."""
    import datetime
    seen = []
    # a letter O between digits is a zero («2O26»)
    text = re.sub(r"(?<=\d)[OoÖöÜü](?=\d)|(?<=\d)[Oo](?=[/\-.])|(?<![A-Za-z])[Oo](?=\d)", "0", text)
    for m in _DATE.finditer(text):
        y, mo, d = (m.group(1), m.group(2), m.group(3)) if m.group(1) else (m.group(6), m.group(5), m.group(4))
        try:
            seen.append(datetime.date(int(y), int(mo), int(d)).isoformat())
        except ValueError:
            pass
    seen = [d for d in seen if "2000" <= d[:4] <= "2099"]
    # a one-digit day that begins a two-digit day of the same month is that day cut short («2026/11/2» beside «2026/11/24»)
    seen = [d for d in seen if not (d[8] == "0" and any(o[:8] == d[:8] and o[8] == d[9] and o[8] != "0" for o in seen))]
    return max(set(seen), key=seen.count) if seen else ""


_NO_LABEL = re.compile(r"(?:رقم|No\.?|Number|#)", re.I)


def _loose_rows(rows: list[str], lines: list[dict]) -> list[str]:
    """ROWS INSIDE THE TABLE THAT BECAME NO LINE - a discount, a delivery charge, a line printed without its
    quantity. Between the heading row (quantity and price) and the first totals row, every row with words and a
    figure that no line was made from is handed back, so the person sees it instead of losing it."""
    head = next((i for i, r in enumerate(rows) if _QTY_HEAD.search(r) and _PRICE_HEAD.search(r)), None)
    if head is None:
        return []
    made = {round(l["total"], 3) for l in lines}
    out = []
    for r in rows[head + 1:]:
        if _TOTAL_WORDS.search(r):
            break
        cells = [c.strip() for c in r.split(" | ")]
        figs = [_num(c) for c in cells if _num(c) is not None]
        words = [c for c in cells if _num(c) is None and re.search(r"[A-Za-z\u0600-\u06FF]{2,}", c)]
        if figs and words and not any(round(f, 3) in made for f in figs):
            out.append(" | ".join(cells))
    return out[:10]


def _number_beside_label(text: str) -> str:
    """The figure written next to «رقم» / «No» / «#» - after it, or (handwriting read out of order) before it - that
    is not part of a date."""
    for line in text.splitlines():
        m = _NO_LABEL.search(line)
        if not m:
            continue
        clean = _DATE.sub(" ", line)
        after = re.search(r"[:#\s]*([A-Z]{0,4}-?\d{2,12})", clean[clean.find(m.group(0)) + len(m.group(0)):] if m.group(0) in clean else "")
        if after:
            return after.group(1)
        before = re.findall(r"([A-Z]{0,4}-?\d{2,12})", clean[:clean.find(m.group(0))] if m.group(0) in clean else "")
        if before:
            return before[-1]
    return ""


def _split_run(cells: list[str], qty_first: bool | None) -> list[dict]:
    """A row holding several lines: walk it, and each time three figures in a row of the walk make
    quantity x price = total (in any order of the three), close a line with the words seen since the last one."""
    out, words, figs = [], [], []
    for c in cells:
        v = _num(c)
        if v is None:
            w = _LABELS.sub(" ", c).strip(" :-")
            if re.search(r"[A-Za-z\u0600-\u06FF]", w) and not _TOTAL_WORDS.fullmatch(w):
                if figs and not words:
                    figs = []          # words after stray figures start a new line
                words.append(w)
            continue
        figs.append(v)
        if len(figs) >= 3:
            a, b, c = figs[-3], figs[-2], figs[-1]
            # any of the three can be the total: the model may put «الإجمالي 500» before «كمية 2 سعر 250»
            for q, p, t in ((a, b, c), (b, a, c), (b, c, a), (c, b, a), (a, c, b), (c, a, b)):
                if q > 0 and p > 0 and t > 0 and abs(q * p - t) <= 0.005 and words:
                    if qty_first is None and q != int(q) and p == int(p):
                        q, p = p, q
                    out.append({"description": max(words, key=len), "qty": q, "unitPrice": p, "total": t})
                    words, figs = [], []
                    break
    return out


def _table(rows: list[str], qty_first: bool | None = None, multi: bool = False) -> list[dict]:
    """Item rows found by arithmetic: a row with three figures where quantity x unit price = line total, its words the
    description. A row number («2») is just a figure that takes part in no product."""
    lines = []
    for r in rows:
        cells = [c.strip() for c in r.split(" | ")]
        figs = [(i, _num(c)) for i, c in enumerate(cells)]
        figs = [(i, v) for i, v in figs if v is not None]
        # A DROPPED DECIMAL POINT. The English pass read «12.00» as «1200»; a bare whole number of three digits or
        # more is ALSO offered as its hundredth. Only the arithmetic below can choose it, so a real 1200 that fits
        # the product is kept and a misread one is not taken on faith.
        figs += [(i, v / 100) for i, v in figs if re.fullmatch(r"\d{3,}", cells[i].strip())]
        # A POINT READ AS A SPACE, ZEROS READ AS THE LETTER O («12 OO» for 12.00): offered as a figure too, and
        # again only the arithmetic can take it.
        for i, c in enumerate(cells):
            m = re.fullmatch(r"(\d+)\s+([0-9Oo]{2,3})", c.strip())
            if m and _num(c) is None:
                figs.append((i, float(m.group(1) + "." + m.group(2).replace("O", "0").replace("o", "0"))))
        words = [c for c in cells if _num(c) is None and re.search(r"[A-Za-z\u0600-\u06FF]", c)]
        # A handwritten line carries its own labels («qty 2 price 250 total 500»): those are not the description,
        # and a «total» among them does not make the line a totals row. A row is a totals row when its DESCRIPTION
        # - the words left once labels are gone - is a total word, or nothing is left.
        named = [w for w in (_LABELS.sub(" ", c).strip(" :-") for c in words) if re.search(r"[A-Za-z\u0600-\u06FF]", w)]
        if len(figs) < 3 or not named or _TOTAL_WORDS.search(max(named, key=len)):
            continue
        words = named
        best = None
        for ti, t in figs:
            for qi, q in figs:
                for pi, p in figs:
                    if len({ti, qi, pi}) < 3 or t <= 0 or q <= 0 or p <= 0:
                        continue
                    if abs(q * p - t) > 0.005:
                        continue
                    # the heading's order outranks a guess: 12 x 30 and 30 x 12 both make 360
                    fits = qty_first is None or (qi < pi) == qty_first
                    key = (t, fits)
                    if best is None or key > best[3]:
                        best = (q, p, t, key)
        if best and multi:
            # HANDWRITING READ AS ONE RUN: several lines can arrive in one row («Dell 2 250 500 حبر 5 12 60»).
            # Take each product in turn, left to right, each with the words just before it.
            lines += _split_run(cells, qty_first)
            continue
        if best:
            q, p, t, key = best
            if not key[1] and qty_first is not None:
                q, p = p, q
            if qty_first is None and q != int(q) and p == int(p):   # no heading: the whole number is the quantity
                q, p = p, q
            # a cell with Arabic letters, or with plain words, before a run of OCR symbol soup («vg.i41.J»)
            clean = [w for w in words if _ARABIC.search(w)] or [w for w in words if re.fullmatch(r"[A-Za-z][A-Za-z ]+[A-Za-z0-9 ]*", w)] or words
            lines.append({"description": max(clean, key=len), "qty": q, "unitPrice": p, "total": t})
    return lines


def _grand_total(rows: list[str], lines: list[dict]) -> float | None:
    """The figure on a «total» row that the lines add up to; failing that, the last figure on a «total» row."""
    s = round(sum(l["total"] for l in lines), 3)
    candidates = []
    for r in rows:
        if _TOTAL_WORDS.search(r):
            candidates += [v for v in (_num(c) for c in r.split(" | ")) if v is not None]
    for v in candidates:
        if lines and abs(v - s) <= 0.005:
            return v
    return candidates[-1] if candidates else (s if lines else None)


_TAX_WORD = re.compile(r"(?i)ضريب|ض\.?ق\.?م|\bvat\b|\btax\b|\bgst\b")


def _tax_rate(lines: list[dict], seen: set[float], page: str = "", base: float | None = None) -> float | None:
    """THE TAX RATE, PROVEN FROM THE PAGE - never guessed. If the page shows a figure X and also the figure
    lines + X, then X is the tax and X / lines is its rate (360 + 50.40 = 410.40 -> 14%). Only a whole-looking
    rate (two decimals at most, up to 30%) counts, and two different provable rates mean no answer.
    base: the amount taxed when it is not the lines' sum (after a discount, with a shipping charge)."""
    s = round(base, 3) if base is not None else (round(sum(l["total"] for l in lines), 3) if lines else 0)
    if s <= 0:
        return None
    # A tax the page never NAMES is no tax: a line the reader missed (500 + a lost 60 = 560) looks exactly like one.
    if page and not _TAX_WORD.search(page):
        return None
    rates = set()
    for x in seen:
        if 0 < x < s and round(s + x, 3) in seen:
            r = x / s * 100
            if r <= 30 and abs(r - round(r, 2)) < 0.005:
                rates.add(round(r, 2))
    return rates.pop() if len(rates) == 1 else None


_FIG = re.compile(r"\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?")


def _labelled(text: str) -> list[dict]:
    """A HANDWRITTEN LIST, NOT A TABLE: «لابتوب: Dell / كمية: 30 / السعر: 12 / الإجمالي: 360», one field to a line.
    No row holds quantity, price and total together, so the arithmetic is asked of the PAGE: three of its figures
    with quantity x price = total make a line, whatever lines they sit on. Which is the quantity: the one written
    beside a quantity word, else the one written first. The words before them are the description. A figure
    followed by % is a rate, never a quantity."""
    figs = []
    for m in _FIG.finditer(text):
        after = text[m.end():m.end() + 2]
        if after.strip().startswith("%"):
            continue
        v = _num(m.group())
        if v is not None and v > 0:
            figs.append((m.start(), m.end(), v))
    out, used = [], set()
    for _ in range(10):
        best = None
        n = len(figs)
        for i in range(n):
            for j in range(i + 1, n):
                for k in range(n):
                    if len({i, j, k}) < 3 or {i, j, k} & used:
                        continue
                    a, b, c = figs[i][2], figs[j][2], figs[k][2]
                    if c > max(a, b) and abs(a * b - c) <= 0.005 and (best is None or i + j + k < sum(best)):
                        best = (i, j, k)
        if best is None:
            break
        i, j, k = best
        used |= {i, j, k}
        def label(ix):
            return text[max(0, figs[ix][0] - 14):figs[ix][0]]
        q, p = i, j
        if _PRICE_HEAD.search(label(i)) and not _PRICE_HEAD.search(label(j)) or _QTY_HEAD.search(label(j)) and not _QTY_HEAD.search(label(i)):
            q, p = j, i
        # the description: the words before the first of the two, on its line, less the label just before the figure
        start = min(figs[i][0], figs[j][0])
        line = text[:start].split("\n")[-1]
        # the field's own label just before the figure («كمية :») is not part of the description
        line = re.sub(r"[^\s|:]+\s*:\s*[|\s]*$", "", line)
        words = [w for w in re.split(r"[\s|:،,.\-]+", line) if w and not _FIG.fullmatch(w)]
        desc = " ".join(words).strip()
        if not desc:
            prev = [l for l in text[:start].split("\n")[:-1] if l.strip()]
            desc = re.sub(r"[|:\s]+", " ", prev[-1]).strip() if prev else ""
        out.append({"description": desc or "?", "qty": figs[q][2], "unitPrice": figs[p][2], "total": figs[k][2]})
    return out


def _written_rate(text: str) -> float | None:
    """The one percentage written on a handwritten page (14%), up to 30: its tax rate, for a person to check."""
    rates = {round(float(m), 2) for m in re.findall(r"(\d+(?:\.\d+)?)\s*%", text)}
    rates = {r for r in rates if 0 < r <= 30}
    return rates.pop() if len(rates) == 1 else None


def _check(fields: dict, seen: set[float]) -> list[dict]:
    """Each figure must be on the page, each line must multiply out, the lines must add up to the total."""
    notes = []
    lines = fields.get("lines") or []
    for i, l in enumerate(lines, 1):
        q, p, t = l.get("qty"), l.get("unitPrice"), l.get("total")
        for name, v in (("qty", q), ("unitPrice", p), ("total", t)):
            if isinstance(v, (int, float)) and round(float(v), 3) not in seen:
                notes.append({"line": i, "code": "not_on_page", "field": name, "value": v})
        if all(isinstance(v, (int, float)) for v in (q, p, t)) and abs(q * p - t) > 0.005:
            notes.append({"line": i, "code": "line_mismatch", "expected": round(q * p, 3), "value": t})
    total = fields.get("total")
    if isinstance(total, (int, float)) and lines:
        s = round(sum(float(l.get("total") or 0) for l in lines), 3)
        d, h = float(fields.get("discount") or 0), float(fields.get("shipping") or 0)
        taxed_h = h if fields.get("shippingTaxed", True) else 0.0
        s = round(s - d + taxed_h, 3)
        if isinstance(fields.get("taxRate"), (int, float)):
            s = round(s * (100 + fields["taxRate"]) / 100, 3)   # the total includes the proven tax
        s = round(s + (h - taxed_h), 3)
        if abs(s - total) > 0.005:
            notes.append({"code": "total_mismatch", "expected": s, "value": total})
        if round(float(total), 3) not in seen:
            notes.append({"code": "not_on_page", "field": "total", "value": total})
    return notes


def _grounded_code(code: str, page: str) -> bool:
    """A code the model gives must be on the page (its letters and digits, in order, ignoring separators)."""
    squash = lambda t: re.sub(r"[^A-Za-z0-9]", "", t).upper()
    return bool(squash(code)) and squash(code) in squash(page)


def _boxes(page: dict, fields: dict) -> dict:
    """WHERE EACH VALUE WAS READ: for the review screen to draw a frame on the picture around the words a value
    came from. Positions are fractions of the picture's width and height (0..1), from the OCR's own line boxes of
    the picture as sent. A value whose words cannot be found on one OCR line simply gets no frame."""
    W, H = float(page.get("width") or 0), float(page.get("height") or 0)
    ls = page.get("lines") or []
    if W <= 0 or H <= 0 or not ls:
        return {}
    def frac(group):
        x0 = min(l["x"] for l in group); y0 = min(l["y"] for l in group)
        x1 = max(l["x"] + l["w"] for l in group); y1 = max(l["y"] + l["h"] for l in group)
        return [round(x0 / W, 4), round(y0 / H, 4), round((x1 - x0) / W, 4), round((y1 - y0) / H, 4)]
    def row_of(l):
        return [o for o in ls if abs(o["y"] - l["y"]) <= max(8, l["h"] * 0.6)]
    squash = lambda t: re.sub(r"[^A-Za-z0-9]", "", t or "").upper()
    out: dict = {}
    no = squash(fields.get("invoiceNo"))
    parts = [squash(p) for p in re.split(r"[-/]", fields.get("invoiceNo") or "") if p]
    flipped = "".join(reversed(parts))
    if len(no) >= 3:
        hit = next((l for l in ls if no in squash(l["text"]) or (flipped and flipped in squash(l["text"]).replace("O", "0"))), None)
        if hit:
            out["invoiceNo"] = frac([hit])
    if fields.get("date"):
        hit = next((l for l in ls if _well_formed_date(l["text"]) == fields["date"]), None)
        if hit:
            out["date"] = frac([hit])
    sup = (fields.get("supplier") or "").strip()
    if len(sup) >= 3:
        hit = next((l for l in ls if sup in _reading_order(l["text"]) or sup in l["text"]), None)
        if hit:
            out["supplier"] = frac([hit])
    tot = fields.get("total")
    if isinstance(tot, (int, float)):
        hits = [l for l in ls if round(float(tot), 3) in _numbers(l["text"])]
        if hits:
            out["total"] = frac(row_of(hits[-1]))
    rows = []
    for ln in fields.get("lines") or []:
        t = round(float(ln.get("total") or 0), 3)
        q = round(float(ln.get("qty") or 0), 3)
        hit = None
        for l in ls:
            if t in _numbers(l["text"]):
                row = row_of(l)
                if any(q in _numbers(o["text"]) for o in row):
                    hit = row
                    break
        rows.append(frac(hit) if hit else None)
    if any(rows):
        out["lines"] = rows
    return out


def read(image: bytes, suffix: str) -> dict:
    """bytes of a PNG/JPEG/PDF -> {fields, checks, text, seconds}. Raises FileNotFoundError when no engine is here."""
    from app.ml import calls
    started = time.time()
    printed = suffix == ".pdf"
    pdf_rows: list[str] = []
    second = b""
    if suffix == ".pdf":
        pdf = image
        # A PDF WITH ITS OWN TEXT is read as written - nothing to misread. Its picture is still made (and read), so
        # a PDF whose text cannot be laid out as a table, or a scanned one, still gets the reading it had before.
        pdf_rows = _pdf_text_rows(pdf)
        # A PDF is rendered to one picture (Windows' own renderer, its first pages stacked), then read like a
        # photographed invoice - AND RENDERED TWICE, at two sizes: a PDF that holds a scanned picture reads
        # differently at each (one size read «Dell» as «OeIl», the other 30 as 20), so each covers the other.
        image = _pdf_to_png(pdf)
        second = _pdf_to_png(pdf, 1600) if image else b""
        if not image and not pdf_rows:
            return {"error": "pdf_unreadable"}
        suffix = ".png"
    text_table = _table(pdf_rows, _qty_first(pdf_rows)) if pdf_rows else []
    # THE PDF'S TEXT IS TRUSTED ONLY WHEN IT LAYS OUT AS A TABLE. A right-to-left page's text often comes out of the
    # file in pieces («725.000» as «.000» and «725»): then it is set aside entirely and the picture is read instead.
    # And the table must add up: its lines' sum is a figure on one of the page's own total rows. A right-to-left
    # table's columns can come out shifted by a row (25 x 2 = 50 made of two different lines' cells) - that table
    # adds up to no total the page prints, and is set aside.
    if text_table:
        s_ = round(sum(l["total"] for l in text_table), 3)
        # a row of the page other than the lines' own rows (a total's word may come out split: «المجمو ع»)
        def is_line_row(r):
            f = _numbers(r)
            return any(round(l["total"], 3) in f and round(l["qty"], 3) in f for l in text_table)
        on_totals = {round(v, 3) for r in pdf_rows if not is_line_row(r) for v in (_num(c) for c in r.split(" | ")) if v is not None}
        if s_ not in on_totals:
            text_table = []
    if not text_table:
        pdf_rows = []
    angle = 0.0
    straightened = False
    ar = en = {"lines": []}
    ar_rows1, en_rows1, more_ar, more_en, pdf_ar, pdf_en = [], [], [], [], [], []
    if image and not text_table:
        fd, path = tempfile.mkstemp(suffix=suffix if suffix in (".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff") else ".png")
        straight = None
        try:
            with os.fdopen(fd, "wb") as f:
                f.write(image)
            ar = _ocr(path, "ar-SA")
            angle = round(float(ar.get("angle") or 0), 1) if isinstance(ar, dict) else 0.0
            # A TILTED PHOTO IS STRAIGHTENED, then read again: on a slant, each printed row climbs across the page and
            # its cells fall into different rows. Windows reports the slant; the picture is turned back by it.
            if not printed and abs(angle) >= 1.0:
                straight = _straighten(path, angle)
                if straight:
                    again = _ocr(straight, "ar-SA")
                    if not again.get("error") and len(again.get("lines") or []) >= len(ar.get("lines") or []) * 0.7:
                        ar = again
                        path_read = straight
                        straightened = True
                        with open(straight, "rb") as f:
                            image = f.read()
            path_read = straight if straightened else path
            en = _ocr(path_read, "en-US")
            # TWO READINGS, NEITHER TRUSTED ALONE. One pass reads the picture as sent, a second reads it enlarged
            # (a small screenshot's thin text). Each pass fails somewhere different - the number, the date, the
            # item row - so each field comes from the pass that holds a well-formed one.
            ar_rows1 = _rows(ar, rtl=True) if not ar.get("error") else []
            en_rows1 = _latin_rows(en)
            big_ar, big_en = _ocr(path_read, "ar-SA", 0), _ocr(path_read, "en-US", 0)
            if (big_ar.get("scale") or 1) > 1.01 or (big_en.get("scale") or 1) > 1.01:
                more_ar = _rows(big_ar, rtl=True) if not big_ar.get("error") else []
                more_en = _latin_rows(big_en)
            if printed and second:
                fd2, path2 = tempfile.mkstemp(suffix=".png")
                try:
                    with os.fdopen(fd2, "wb") as f:
                        f.write(second)
                    a2, e2 = _ocr(path2, "ar-SA"), _ocr(path2, "en-US", 0)
                    pdf_ar = _rows(a2, rtl=True) if not a2.get("error") else []
                    pdf_en = _latin_rows(e2)
                finally:
                    try: os.remove(path2)
                    except OSError: pass
        finally:
            for x in (path, straight):
                if x:
                    try: os.remove(x)
                    except OSError: pass
        if ar.get("error") and en.get("error") and not pdf_rows:
            return {"error": "ocr_failed", "detail": ar.get("error")}
    # A PDF READ FROM ITS OWN TEXT still gets its frames: its rendered page is read once more, only to find WHERE
    # each value sits (the values themselves stay the text's).
    if image and text_table:
        fd, path = tempfile.mkstemp(suffix=".png")
        try:
            with os.fdopen(fd, "wb") as f:
                f.write(image)
            ar, en = _ocr(path, "ar-SA"), _ocr(path, "en-US")
        finally:
            try: os.remove(path)
            except OSError: pass
    ar_rows, en_rows = ar_rows1, en_rows1
    order = _qty_first(ar_rows + more_ar)
    lines = (text_table or _table(ar_rows, order) or _table(more_ar, order)
             or _table(en_rows, _qty_first(en_rows + more_en)) or _table(more_en, _qty_first(en_rows + more_en))
             or _table(pdf_ar, _qty_first(pdf_ar)) or _table(pdf_en, _qty_first(pdf_en)))
    # THE SAME LINE AS THE OTHER PASSES READ ITS WORDS: one pass gives «لابتوب OeIl», another «Dell ugL11». Each line
    # carries the other passes' descriptions of the very same figures, so the matcher can try them too.
    if lines and not text_table:
        seen_as: dict[tuple, list[str]] = {}
        for rs, o in ((ar_rows, order), (more_ar, order), (en_rows, _qty_first(en_rows + more_en)), (more_en, _qty_first(en_rows + more_en)),
                      (pdf_ar, _qty_first(pdf_ar)), (pdf_en, _qty_first(pdf_en))):
            for x in _table(rs, o) or []:
                k = (*sorted((round(x["qty"], 3), round(x["unitPrice"], 3))), round(x["total"], 3))   # 12x30 is 30x12
                if x["description"] not in seen_as.setdefault(k, []):
                    seen_as[k].append(x["description"])
        for l in lines:
            k = (*sorted((round(l["qty"], 3), round(l["unitPrice"], 3))), round(l["total"], 3))
            alts = [d for d in seen_as.get(k, []) if d != l["description"]][:3]
            # EACH ALPHABET FROM THE PASS THAT READS IT: the Arabic words of the Arabic reading, the Latin words of the
            # others (whole words only - «ugi.41.J» is Arabic misread as Latin). «لابتوب OeIl» + «Dell ugi.41.J» ->
            # «لابتوب Dell».
            ar_words = [w for w in l["description"].split() if re.search(r"[؀-ۿ]", w)]
            latin = []
            for d in alts:
                latin += [w for w in d.split() if re.fullmatch(r"[A-Za-z][A-Za-z\-]+", w) and w not in latin]
            if ar_words and latin:
                both = " ".join(ar_words + latin[:3])
                if both != l["description"] and both not in alts:
                    alts.insert(0, both)
            if alts:
                l["alts"] = alts

    # HANDWRITING. Windows found no line: the page is likely written by hand, which it hardly reads. QARI-OCR, the
    # local handwriting model, reads it instead - and its text then stands in for Windows' everywhere below. A PDF
    # gets it too (a handwritten page scanned to PDF), unless the PDF carries its own typed text.
    #
    # A SECOND OPINION WHEN WINDOWS' LINE LOOKS MISREAD (2026-12-21). Windows Server's OCR found a line on a handwritten
    # page that this machine's Windows 11 did not: its figures were right (30 x 12 = 360) but its words were noise
    # («المشاتٌ لِنوبِ De41» for «لابتوب Dell»), and because a line WAS found the handwriting model was never asked.
    # Now it is also asked when every line Windows found reads like misread handwriting (_misread). Its reading is
    # taken only when it finds lines of its own; Windows' words stay on each line as alternatives for the matcher.
    handwriting = False
    second_opinion = bool(lines) and not pdf_rows and not text_table and image and _misread(lines)
    if (not lines or second_opinion) and not pdf_rows and image:
        from app.ml import qari
        if qari.available():
            mime = "image/png" if suffix == ".png" or straightened else "image/bmp" if suffix == ".bmp" else "image/jpeg"
            qtext = qari.read_text(image, mime)
            if qtext:
                q_rows = qari.rows(qtext)
                q_lines = _table(q_rows, _qty_first(q_rows), multi=True) or _labelled(qtext)
                if second_opinion:
                    if q_lines:
                        _keep_windows_words(q_lines, lines)
                        handwriting = True
                        lines = q_lines
                        ar_rows, en_rows, more_ar, more_en = q_rows, [], [], []
                elif q_lines or len(qtext) > 40:
                    handwriting = True
                    lines = q_lines
                    ar_rows, en_rows, more_ar, more_en = q_rows, [], [], []

    # the PDF's own text is the first reading of the page; the OCR's follow it
    text = "\n".join(pdf_rows + ar_rows)
    latin = "\n".join(_latin_cells(pdf_rows) + en_rows)
    if not (text or latin).strip():
        return {"error": "nothing_read"}

    system = ("You read the header of a supplier invoice from OCR text. Use ONLY what the text holds; never invent a "
              "value. supplier: the seller's name as written (Arabic if written in Arabic) - the seller, not the customer. "
              "invoiceNo: the invoice number (prefer the Latin pass for codes). date: the invoice date as ISO yyyy-MM-dd "
              "(the text may show it day-month-year). currency: ISO code (د.ك = KWD, ر.س = SAR, ج.م = EGP, د.إ = AED, "
              "$ = USD). Leave a field empty when the text does not show it.")
    user = "Arabic pass (rows, cells split by |):\n" + text + "\n\nLatin pass:\n" + latin
    llm = calls._engine()
    with calls._llm_lock:
        out = llm.create_chat_completion(
            messages=[{"role": "system", "content": system}, {"role": "user", "content": user[:6000]}],
            response_format={"type": "json_object", "schema": SCHEMA}, temperature=0.0, max_tokens=300)
    fields = json.loads(out["choices"][0]["message"]["content"])
    rows = pdf_rows + ar_rows + en_rows + more_ar + more_en
    fields["lines"] = lines
    fields["total"] = _grand_total(rows, lines)
    if fields.get("invoiceNo") and not _grounded_code(fields["invoiceNo"], "\n".join([text, latin] + more_ar + more_en)):
        fields["invoiceNo"] = ""
    every = "\n".join([text, latin] + more_ar + more_en)
    seen = _numbers(every)
    sure = {"invoiceNo": False, "date": False}
    # a PDF's own text is exact: its codes are searched in all of it, Arabic lines included
    code = _well_formed_code("\n".join([latin] + more_en + ([text] if handwriting or text_table else [])))
    squash = lambda t: re.sub(r"[^A-Za-z0-9]", "", t or "").upper()
    if code and squash(fields.get("invoiceNo")) != squash(code):
        fields["invoiceNo"] = code; sure["invoiceNo"] = True   # the whole well-formed number, not a piece the model kept («2026-06061»)
    elif code:
        sure["invoiceNo"] = True
    elif not code:
        # no system-style code: the number written beside «رقم» / «No» / «#», and never a date
        if _DATE.search(fields.get("invoiceNo") or ""):
            fields["invoiceNo"] = ""
        near = _number_beside_label(every)
        if near and not fields.get("invoiceNo"):
            fields["invoiceNo"] = near
        sure["invoiceNo"] = bool(near) and fields.get("invoiceNo") == near
    # A LATIN NUMBER READ INSIDE AN ARABIC LINE comes back with its parts reversed («8842-INV» for «INV-8842»): the
    # Latin pass keeps the printed order, so when it holds the reversed form, that form is the number.
    no = fields.get("invoiceNo") or ""
    parts = re.split(r"[-/]", no)
    if len(parts) > 1:
        sep = "-" if "-" in no else "/"
        flipped = sep.join(reversed(parts))
        latin_text = "\n".join([latin] + more_en)
        if flipped != no and flipped in latin_text and no not in latin_text:
            fields["invoiceNo"] = flipped
    day = _well_formed_date(every)
    if day:
        fields["date"] = day; sure["date"] = True
    fields["taxNumbers"] = _tax_numbers(every)

    # THE DISCOUNT AND THE SHIPPING CHARGE, PROVEN BY THE TOTAL. A figure on a «خصم» row and one on a «شحن» row are
    # only candidates; a combination is taken when the page's own figures close on it: lines - discount + shipping
    # (+ the tax, on the shipping too or not) is a figure on the page. Nothing proven - nothing taken, as before.
    s_lines = round(sum(float(l.get("total") or 0) for l in lines), 3) if lines else 0
    disc_c, ship_c, bare_c = _charges(rows) if lines and not handwriting else ([], [], [])
    if not disc_c:
        disc_c = [x for x in bare_c if 0 < x < s_lines]
    fields["discount"], fields["shipping"], fields["shippingTaxed"] = 0, 0, True
    rate = None
    proven = False
    if disc_c or ship_c:
        totals = set()
        for r in rows:
            if _TOTAL_WORDS.search(r):
                totals |= {round(v, 3) for v in (_num(c) for c in r.split(" | ")) if v is not None}
        best = None
        for d in [0.0] + disc_c:
            for h in [0.0] + ship_c:
                if d == 0 and h == 0:
                    continue
                for taxed in (True, False):
                    if h == 0 and not taxed:
                        continue
                    base = round(s_lines - d + (h if taxed else 0), 3)
                    if base <= 0:
                        continue
                    r_ = _tax_rate(lines, seen, every, base=base)
                    grand = round((base * (100 + r_) / 100 if r_ is not None else base) + (0 if taxed else h), 3)
                    if grand in totals or (r_ is not None and grand in seen):
                        score = (int(d > 0) + int(h > 0), r_ is not None)
                        if best is None or score > best[0]:
                            best = (score, d, h, taxed, r_, grand)
        if best:
            _, d, h, taxed, rate, grand = best
            fields["discount"], fields["shipping"], fields["shippingTaxed"] = d, h, taxed
            fields["total"] = grand
            proven = True
    if not proven:
        rate = _tax_rate(lines, seen, every)
    fields["taxRate"] = rate
    if fields["taxRate"] is None and handwriting and lines:
        fields["taxRate"] = _written_rate(every)
    # ONE MEANING FOR «total»: the invoice's grand total, tax included. A page's own total may come back as the
    # lines' sum (360) or as the sum with tax (410.40); with a proven rate both become 410.40, so no screen ever adds
    # the tax twice.
    if fields["taxRate"] is not None and lines and not proven:
        with_tax = round(s_lines * (100 + fields["taxRate"]) / 100, 3)
        if not isinstance(fields.get("total"), (int, float)) or abs(float(fields["total"]) - s_lines) <= 0.005:
            fields["total"] = with_tax
            seen.add(round(with_tax, 3))   # computed here from figures that ARE on the page: not a figure to doubt
    if proven:
        seen.add(round(float(fields["total"]), 3))
    # handwriting is never "sure": a person reads every field of it; a PDF's own text is
    if handwriting:
        sure = {k: False for k in sure}
    used = {round(float(fields["discount"]), 3), round(float(fields["shipping"]), 3)} - {0.0}
    # the page's own sums are not lost rows: the lines' sum, the grand total, the tax amount
    sums = {s_lines}
    if isinstance(fields.get("total"), (int, float)):
        sums.add(round(float(fields["total"]), 3))
        sums.add(round(float(fields["total"]) - (s_lines - float(fields["discount"]) + float(fields["shipping"])), 3))
    loose = [] if handwriting else [r for r in _loose_rows(pdf_rows + ar_rows, lines)
                                    if not ((_DISCOUNT_WORD.search(r) or _SHIPPING_WORD.search(r)) and _numbers(r) & used)
                                    and not (_numbers(r) & sums)]
    # THE FRAMES ARE DRAWN ON THE PICTURE THAT WAS READ. For a straightened photo or a PDF that is not the file the
    # person sent, so that picture travels back with them (the screen shows it in place of the file).
    boxes = {} if handwriting else _boxes({**ar, "lines": (ar.get("lines") or []) + (en.get("lines") or [])}, fields)
    picture = base64.b64encode(image).decode("ascii") if boxes and (printed or straightened) and image else None
    return {"fields": fields, "checks": _check(fields, seen), "text": text, "latin": latin, "handwriting": handwriting,
            "sure": sure, "loose": loose, "angle": angle, "straightened": straightened, "pdfText": bool(text_table),
            "boxes": boxes, "picture": picture,
            "seconds": round(time.time() - started, 1)}


_HARAKAT = re.compile(r"[\u064B-\u0652]")
_MIXED = re.compile(r"(?=\S*[A-Za-z])(?=\S*\d)\S+|\S*[A-Za-z][+*#@]\S*|\S*[+*#@][A-Za-z]\S*")


def _misread_words(description: str) -> bool:
    """Words that read like Windows misreading handwriting, never like a printed item name.

    * Arabic carrying vowel marks («المشاتٌ لِنوبِ»): a printed invoice almost never writes them, and Windows puts them on
      handwriting it cannot read.
    * a Latin word glued to digits or symbols («De41», «q+H2», «ugL11») where a name was written. Code shapes a printed
      line really carries are let through: capitals then digits («G7», «X200», «A-4») and digits then a unit («512GB»).
      And one odd word is not enough for the page: _misread needs EVERY line to look this way.
    """
    if _HARAKAT.search(description or ""):
        return True
    return any(_MIXED.fullmatch(w) and not re.fullmatch(r"[A-Z]{1,4}-?\d{1,6}|\d+[A-Za-z]{1,3}", w)
               for w in (description or "").split())


def _misread(lines: list[dict]) -> bool:
    """True when EVERY line Windows found has misread-looking words - a printed table with one code in it stays Windows'."""
    return bool(lines) and all(_misread_words(str(l.get("description") or "")) for l in lines)


def _keep_windows_words(q_lines: list[dict], w_lines: list[dict]) -> None:
    """Windows' words for the same figures ride along on the model's line as alternatives (qty x price in either order)."""
    def key(l):
        return (*sorted((round(float(l.get("qty") or 0), 3), round(float(l.get("unitPrice") or 0), 3))), round(float(l.get("total") or 0), 3))
    by = {}
    for w in w_lines:
        by.setdefault(key(w), []).append(str(w.get("description") or ""))
    for q in q_lines:
        alts = [d for d in by.get(key(q), []) if d and d != q.get("description")]
        if alts:
            q["alts"] = (q.get("alts") or []) + [a for a in alts if a not in (q.get("alts") or [])][:3]


def _latin_cells(rows: list[str]) -> list[str]:
    """The Latin cells with a figure in them (codes, numbers, dates) of rows taken from a PDF's own text."""
    out = []
    for r in rows:
        cells = [c for c in r.split(" | ") if re.search(r"\d", c) and re.fullmatch(r"[A-Za-z0-9.,:/#\- ]+", c)]
        if cells:
            out.append(" | ".join(cells))
    return out
