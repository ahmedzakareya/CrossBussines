"""Vision router — POST /vision/invoice: a photographed supplier invoice becomes draft fields.

Called only by .NET, after it has decided the caller may record a purchase invoice and the egress policy has approved
the purpose (DocumentReading, Internal only). The picture arrives base64-encoded in JSON, like /speech. Nothing is kept.
"""
import base64
import binascii
import json
import os

from fastapi import APIRouter, Depends, HTTPException
from fastapi.concurrency import run_in_threadpool
from pydantic import BaseModel, Field

from app.ml import invoice
from app.security import require_secret

router = APIRouter(prefix="/vision", tags=["vision"], dependencies=[Depends(require_secret)])


class InvoiceRequest(BaseModel):
    imageBase64: str = Field(min_length=16, max_length=8_200_000)
    suffix: str = Field(default=".png", max_length=6)


@router.get("/status")
async def status() -> dict:
    return {"available": invoice.available()}


@router.post("/invoice")
async def read_invoice(body: InvoiceRequest) -> dict:
    if not invoice.available():
        raise HTTPException(status_code=503, detail="ocr_missing")
    try:
        image = base64.b64decode(body.imageBase64, validate=True)
    except (binascii.Error, ValueError):
        raise HTTPException(status_code=400, detail="image_not_base64")
    if len(image) > invoice.MAX_BYTES:
        raise HTTPException(status_code=413, detail="image_too_large")
    try:
        result = await run_in_threadpool(invoice.read, image, body.suffix.lower())
    except FileNotFoundError:
        raise HTTPException(status_code=503, detail="model_missing")
    _keep_last(image, body.suffix.lower(), result)
    return result


def _keep_last(image: bytes, suffix: str, result: dict) -> None:
    """DIAGNOSIS ONLY, OFF BY DEFAULT: with CROSSBUY_AI_KEEP_LAST set to a folder on this machine, the LAST picture
    and what was read from it are kept there (each new one overwrites it) - so a reading that failed for a person
    can be replayed on the very same file. Unset, nothing is kept."""
    folder = os.environ.get("CROSSBUY_AI_KEEP_LAST", "").strip()
    if not folder:
        return
    try:
        os.makedirs(folder, exist_ok=True)
        with open(os.path.join(folder, "last-invoice" + (suffix if suffix.startswith(".") else ".png")), "wb") as f:
            f.write(image)
        with open(os.path.join(folder, "last-invoice.json"), "w", encoding="utf-8") as f:
            json.dump(result, f, ensure_ascii=False, indent=1)
    except OSError:
        pass
