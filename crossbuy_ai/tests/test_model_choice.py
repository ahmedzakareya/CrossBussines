"""The model is chosen BY NAME, and a model that cannot be had fails LOUDLY (2026-12-18).

Run:  python -I -X utf8 tests/test_model_choice.py      (from crossbuy_ai/)

Why: find_model() used to take the first .gguf by name. An evaluation file (Qwen3-30B…) sorts before Qwen3-4B…, so
it silently became the engine; it never loaded on the card, gpu_llm gave up with a warning nobody saw, and the
assistant had no model for hours. Nothing here loads weights or needs a database: the model files are empty files
in a temporary folder, and the "server" is an executable that exits at once.
"""
from __future__ import annotations

import logging
import os
import sys
import tempfile

sys.stdout.reconfigure(encoding="utf-8")
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
os.environ["CROSSBUY_LLAMA_SERVER_PORT"] = "18391"     # a port nothing answers on, set before gpu_llm is imported
os.environ.pop("LLM_MODEL", None)

from app.config import Settings  # noqa: E402
from app.ml import gpu_llm, intent_llm  # noqa: E402

FAILURES: list[str] = []


def check(name: str, cond: bool, detail: str = "") -> None:
    print(f"  {'PASS' if cond else 'FAIL'}  {name}" + ("" if cond else f"  {detail}"))
    if not cond:
        FAILURES.append(name)


class Caught(logging.Handler):
    def __init__(self):
        super().__init__(logging.DEBUG); self.records: list[logging.LogRecord] = []

    def emit(self, record):
        self.records.append(record)

    def errors(self):
        return [r.getMessage() for r in self.records if r.levelno >= logging.ERROR]


caught = Caught()
logging.getLogger("crossbuy").addHandler(caught)
logging.getLogger("crossbuy").setLevel(logging.DEBUG)

FOUR = "Qwen3-4B-Instruct-2507-Q4_K_M.gguf"
THIRTY = "Qwen3-30B-A3B-Instruct-2507-IQ4_XS.gguf"


def folder(*names: str) -> str:
    d = tempfile.mkdtemp(prefix="cb-models-")
    for n in names:
        open(os.path.join(d, n), "wb").close()
    return d


print("the configured model")
check("the default setting is the 4B Q4_K_M", Settings().llm_model == FOUR, Settings().llm_model)
os.environ["LLM_MODEL"] = "Other.gguf"
check("LLM_MODEL overrides it", Settings().llm_model == "Other.gguf", Settings().llm_model)
os.environ.pop("LLM_MODEL")

d = folder(THIRTY, FOUR, "Qwen3-4B-Instruct-2507-UD-Q8_K_XL.gguf")
check("a file that sorts first (the 30B) is not taken", sorted(os.listdir(d))[0] == THIRTY)
got = intent_llm.find_model(d, FOUR)
check("the configured name is chosen beside it", got == os.path.join(d, FOUR), str(got))
check("no problem is reported when it is found", intent_llm.MODEL_PROBLEM == "", intent_llm.MODEL_PROBLEM)
full = os.path.join(d, THIRTY)
check("a full path is honoured as it is", intent_llm.find_model("C:/nowhere", full) == full)

print("a missing model is loud, never a silent fallback")
caught.records.clear()
d2 = folder(THIRTY, "Qwen3-4B-Instruct-2507-UD-Q8_K_XL.gguf")
got = intent_llm.find_model(d2, FOUR)
check("no other .gguf is taken in its place", got is None, str(got))
check("the problem names the configured file and what is there",
      FOUR in intent_llm.MODEL_PROBLEM and THIRTY in intent_llm.MODEL_PROBLEM and "LLM_MODEL" in intent_llm.MODEL_PROBLEM,
      intent_llm.MODEL_PROBLEM)
check("it is logged as an ERROR", any(FOUR in m for m in caught.errors()), str(caught.errors()))

caught.records.clear()
got = intent_llm.find_model(folder(), FOUR)
check("an empty models/ is a normal checkout: None, quietly", got is None and intent_llm.MODEL_PROBLEM == "" and not caught.errors(),
      f"{got} {intent_llm.MODEL_PROBLEM!r} {caught.errors()}")

print("a server that cannot come up is an ERROR with a reason")
caught.records.clear()
os.environ["CROSSBUY_LLAMA_SERVER"] = sys.executable   # "python -m <file.gguf> …" exits at once with an error
gpu_llm._failed_at = 0.0
gpu_llm.last_error = ""
got = gpu_llm.server(os.path.join(d, FOUR))
check("server() gives None (the caller uses the CPU)", got is None)
check("last_error says it exited and that nothing answers on the port",
      "exited with code" in gpu_llm.last_error and "18391" in gpu_llm.last_error and FOUR in gpu_llm.last_error, gpu_llm.last_error)
check("it is logged as an ERROR, not a warning", any("exited with code" in m for m in caught.errors()), str(caught.errors()))
check("it does not retry on every request", gpu_llm.server(os.path.join(d, FOUR)) is None and gpu_llm._failed_at > 0)

os.environ["CROSSBUY_LLAMA_SERVER"] = os.path.join(d, "no-such-server.exe")
gpu_llm._failed_at = 0.0
check("a missing executable means no card path at all (None, no start)", gpu_llm.server(os.path.join(d, FOUR)) is None)

print("/ready shows it")
try:
    from app import main
    intent_llm.MODEL_PROBLEM = ""
    gpu_llm.last_error = "llama-server with X exited with code 1; nothing answers on port 18391"
    st = main._llm_state()
    check("/ready's llm state is error with the reason when nothing answers",
          st["state"] == "error" and "exited with code 1" in st["error"] and st["answering"] is False, str(st))
    check("it names the configured model", st["configured"] == FOUR, str(st))
    gpu_llm.last_error = ""
    st = main._llm_state()
    check("with no failure recorded and no server it is cold, not error", st["state"] == "cold" and st["error"] == "", str(st))
except ImportError as e:
    check("app.main imports", False, repr(e))

print("\n" + "=" * 62)
if FAILURES:
    print(f"FAILED: {len(FAILURES)}")
    for f in FAILURES:
        print(f"   - {f}")
    sys.exit(1)
print("ALL CHECKS PASSED")
