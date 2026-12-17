"""CrossBuy AI Service — FastAPI app (Phase 0: infrastructure only).

No AI capability yet. This step only proves the service runs, /health is
open, and protected routes reject calls without the shared secret.
"""
import asyncio

from fastapi import Depends, FastAPI
from fastapi.middleware.cors import CORSMiddleware

from app.routers import anomaly, assist, calls, compose, diag, forecast, inventory, reorder, speech, understand, vision
from app.security import require_secret

app = FastAPI(
    title="CrossBuy AI Service",
    version="0.1.0",
    description="Internal AI layer for CrossBuy. Called only by the .NET backend.",
)

# Internal service: do not allow any browser origin. Calls come from .NET only.
app.add_middleware(
    CORSMiddleware,
    allow_origins=[],
    allow_methods=[],
    allow_headers=[],
)


@app.on_event("startup")
async def warm_tail_engine() -> None:
    """Load the local model's weights in the background, before anyone asks.

    The first call loads 2.3 GB and takes the better part of a minute. Paying that inside a
    request puts a forty-second silence in a chat box, and a forty-second silence reads as broken
    — the same misreading that once made me call a nine-second answer a missing one. Warming it
    here moves the cost to startup, where nobody is waiting on it.

    In a thread, so the service answers /health and every cheap route while this runs; and
    swallowed, because a missing or unreadable model is a normal checkout, not a failed boot.
    """
    from app.config import get_settings

    if not get_settings().intent_llm_enabled:
        return

    import threading

    def _warm() -> None:
        try:
            from app.ml.intent_llm import engine
            eng = engine()
            if eng is not None:
                # warm() loads AND flips the readiness flag. complete() deliberately refuses to
                # load, so until this finishes every caller is told "not available" at once
                # instead of queueing behind 2.3 GB of weights.
                eng.warm()
        except Exception:
            pass

    threading.Thread(target=_warm, name="warm-intent-llm", daemon=True).start()


@app.get("/health", tags=["system"])
async def health() -> dict[str, str]:
    """Open, unauthenticated liveness probe."""
    return {"status": "ok", "service": "crossbuy-ai"}


def _free_mb() -> int | None:
    """Free physical memory in MB (Windows), or None where it cannot be read."""
    try:
        import ctypes

        class _Mem(ctypes.Structure):
            _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong),
                        ("ullTotalPhys", ctypes.c_ulonglong), ("ullAvailPhys", ctypes.c_ulonglong),
                        ("ullTotalPageFile", ctypes.c_ulonglong), ("ullAvailPageFile", ctypes.c_ulonglong),
                        ("ullTotalVirtual", ctypes.c_ulonglong), ("ullAvailVirtual", ctypes.c_ulonglong),
                        ("ullAvailExtendedVirtual", ctypes.c_ulonglong)]
        m = _Mem()
        m.dwLength = ctypes.sizeof(_Mem)
        if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m)):
            return None
        return int(m.ullAvailPhys // (1024 * 1024))
    except Exception:
        return None


# The reading model (Qari-OCR, about 2.2 GB) runs on the integrated GPU, which shares system memory: below this much
# free memory its weights are paged out and one invoice takes close to the app's 120-second limit (108 s measured on
# 2026-12-16 with ~400 MB free).
VISION_NEEDS_MB = 3000


@app.get("/ready", tags=["system"])
async def ready() -> dict[str, object]:
    """Open readiness probe for invoice reading, unlike /health which only says the process is alive.

    vision: "answering" (the reading model is loaded and its server answers), "cold" (not loaded yet: the first read
    loads it, which takes longer) or "off" (not installed or switched off). slow: free memory is below what the model
    needs to stay in memory, so a read may run past the app's time limit. Cheap: never starts the model.
    """
    from app.ml import qari

    if not qari.available():
        vision = "off"
    else:
        vision = "answering" if await asyncio.to_thread(qari.answering) else "cold"
    free = _free_mb()
    return {"vision": vision, "freeMb": free, "visionNeedsMb": VISION_NEEDS_MB,
            "slow": free is not None and free < VISION_NEEDS_MB, "llm": await asyncio.to_thread(_llm_state)}


def _llm_state() -> dict[str, object]:
    """The language model's state, so a model that cannot be had is SEEN (2026-12-18): which file is configured,
    whether its server answers on the card's port, and the last reason it failed. Cheap: never starts anything."""
    from app.config import get_settings
    from app.ml import gpu_llm, intent_llm

    path = intent_llm.find_model()
    answering = gpu_llm._get("/health", timeout=1) == 200
    problem = intent_llm.MODEL_PROBLEM or gpu_llm.last_error
    return {"configured": get_settings().llm_model, "found": bool(path), "answering": answering,
            "state": "answering" if answering else ("error" if problem else "cold"), "error": problem}


@app.get("/ping", tags=["system"], dependencies=[Depends(require_secret)])
async def ping() -> dict[str, str]:
    """Protected sample route — proves the X-AI-Secret guard works (401 without it)."""
    return {"status": "authorized"}


app.include_router(diag.router)
app.include_router(anomaly.router)
app.include_router(forecast.router)
app.include_router(inventory.router)
app.include_router(reorder.router)
# Which of the catalogue's questions is this? The only route that sees free user text, which is
# why it runs here on loopback rather than anywhere a question could leave the building.
app.include_router(understand.router)
# Turning a sentence into a query over a governed surface. Reached only for a surface-backed
# question, and constrained by a grammar to the columns that surface just declared.
app.include_router(compose.router)
app.include_router(speech.router)   # speech to text: a voice message becomes words (Whisper, on this machine)
app.include_router(vision.router)   # a photographed supplier invoice -> draft fields (Windows OCR + local model)
app.include_router(calls.router)    # call summaries: a recorded call's words and summary, in the background
app.include_router(assist.router)   # the assistant in a conversation (summary, questions) and message translation


@app.on_event("startup")
async def resume_call_summaries() -> None:
    """A call summary that was queued or half-done when the service stopped starts again from its audio."""
    try:
        from app.ml.calls import resume_unfinished
        resume_unfinished()
    except Exception:
        pass
