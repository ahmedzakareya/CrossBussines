"""HANDWRITING: QARI-OCR, a local vision model, for the invoices Windows' own OCR cannot read (owner, 2026-12-10).

Windows.Media.Ocr reads PRINT well and handwriting hardly at all («Veil laptop q+H2» for "Dell laptop qty 2"). QARI-OCR
(NAMAA-Space, Qwen2-VL-2B fine-tuned for Arabic, Apache-2.0) read the same handwriting-style page almost whole. On a
PRINTED table it did worse than Windows (it lost the table and repeated lines), so it is a FALLBACK only: the reader
asks it when Windows found no line at all.

  * Model: models/qari-ocr-0.3/qari-Q8_0.gguf + mmproj-Q8_0.gguf (8-bit: the model card advises against 4-bit for OCR).
  * Served by the same llama-server build as the assistant, on its own port (8092 by default), started on first use as
    this service's child, ADOPTED if one already answers there (never a second copy - see gpu_llm, 2026-12-10).
  * Local only. Nothing leaves the machine.

CROSSBUY_QARI_PORT / CROSSBUY_QARI=off.
"""
from __future__ import annotations

import atexit
import base64
import json
import logging
import os
import re
import subprocess
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path

from app.ml import gpu_llm

log = logging.getLogger("crossbuy.qari")

PORT = int(os.environ.get("CROSSBUY_QARI_PORT", "8092"))
_DIR = Path(__file__).resolve().parents[2] / "models" / "qari-ocr-0.3"
MODEL, PROJ = _DIR / "qari-Q8_0.gguf", _DIR / "mmproj-Q8_0.gguf"
PROMPT = ("Below is the image of one page of a document. Just return the plain text representation of this document "
          "as if you were reading it naturally. Do not hallucinate.")

_proc: subprocess.Popen | None = None
_lock = threading.Lock()
_failed_at = 0.0


def available() -> bool:
    return os.environ.get("CROSSBUY_QARI", "").lower() not in ("off", "0", "false", "no") \
        and MODEL.is_file() and PROJ.is_file() and gpu_llm._exe() is not None


def answering() -> bool:
    """True when the reading model is loaded and its server answers. Never starts it."""
    return _health()


def _health() -> bool:
    try:
        with urllib.request.urlopen(f"http://127.0.0.1:{PORT}/health", timeout=3) as r:
            return r.status == 200
    except Exception:
        return False


def _stop() -> None:
    global _proc
    p, _proc = _proc, None
    if p and p.poll() is None:
        try:
            p.terminate(); p.wait(timeout=10)
        except Exception:
            try: p.kill()
            except Exception: pass


atexit.register(_stop)


def _ensure() -> bool:
    global _proc, _failed_at
    if not available():
        return False
    with _lock:
        if _health():                       # ours, or one left by an earlier copy of this service: use it
            return True
        if time.time() - _failed_at < 300:
            return False
        _stop()
        args = [gpu_llm._exe(), "-m", str(MODEL), "--mmproj", str(PROJ), "--host", "127.0.0.1", "--port", str(PORT),
                "-ngl", "99", "-c", "8192", "--parallel", "1", "--no-webui"]
        try:
            _proc = subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                     creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        except Exception as e:
            log.warning("qari: could not start: %s", e); _failed_at = time.time(); return False
        t0 = time.time()
        while time.time() - t0 < 120:
            if _proc.poll() is not None:
                break
            if _health():
                log.info("qari: ready in %.1fs (port %d)", time.time() - t0, PORT)
                return True
            time.sleep(1)
        log.warning("qari: did not become ready"); _stop(); _failed_at = time.time()
        return False


def read_text(image: bytes, mime: str) -> str:
    """The page as plain text, lines in reading order; "" when the model is not here or fails."""
    if not _ensure():
        return ""
    body = {"messages": [{"role": "user", "content": [
        {"type": "image_url", "image_url": {"url": f"data:{mime};base64,{base64.b64encode(image).decode()}"}},
        {"type": "text", "text": PROMPT}]}], "temperature": 0, "max_tokens": 900}
    try:
        req = urllib.request.Request(f"http://127.0.0.1:{PORT}/v1/chat/completions", json.dumps(body).encode(),
                                     {"Content-Type": "application/json"})
        with urllib.request.urlopen(req, timeout=300) as r:
            out = json.load(r)
        html = out["choices"][0]["message"]["content"] or ""
    except Exception as e:
        log.warning("qari: reading failed: %s", e)
        return ""
    # it answers in light HTML (<h3>, <br>, <i>): block tags become line breaks, the rest go
    text = re.sub(r"(?i)<\s*(br|/h\d|/p|/div|/li|/tr)\s*/?>", "\n", html)
    text = re.sub(r"<[^>]+>", "", text)
    lines, seen = [], set()
    for l in (x.strip() for x in text.splitlines()):
        if l and l not in seen:             # the model can loop on a line; a repeat says nothing new
            seen.add(l); lines.append(l)
    return "\n".join(lines[:120])


_NUM = re.compile(r"^\d{1,3}(?:[,٬]\d{3})*(?:[.٫]\d+)?$|^\d+(?:[.٫]\d+)?$")


def rows(text: str) -> list[str]:
    """Its lines as the reader's rows: every figure a cell of its own, the words between figures one cell."""
    out = []
    for line in text.splitlines():
        cells, words = [], []
        for tok in line.replace("|", " ").split():
            t = tok.strip(".:،,")
            if _NUM.match(t):
                if words: cells.append(" ".join(words)); words = []
                cells.append(t)
            else:
                words.append(tok)
        if words: cells.append(" ".join(words))
        if cells: out.append(" | ".join(cells))
    return out
