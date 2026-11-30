"""PaddleOCR sidecar for ragnarok-local.

A small HTTP wrapper so the .NET app can use PaddleOCR without embedding Python.
The model is loaded once at startup; requests are serialised because PaddleOCR's
predictor is not thread-safe and the CPU is saturated by one page anyway.

    POST /ocr     multipart field "file" (PNG/JPEG)  ->  {"text": "...", "lines": 42}
    GET  /health                                     ->  {"status": "ok"}
"""

from __future__ import annotations

import logging
import os
import tempfile
import threading
from contextlib import asynccontextmanager

from fastapi import FastAPI, File, HTTPException, UploadFile
from fastapi.concurrency import run_in_threadpool

LANG = os.environ.get("PADDLEOCR_LANG", "german")
MAX_UPLOAD_BYTES = int(os.environ.get("PADDLEOCR_MAX_UPLOAD_MB", "40")) * 1024 * 1024

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
log = logging.getLogger("paddleocr-sidecar")

_ocr = None
_lock = threading.Lock()


def _load_model():
    # Imported lazily so /health answers quickly while the module itself loads.
    from paddleocr import PaddleOCR

    log.info("Loading PaddleOCR (lang=%s) ...", LANG)
    model = PaddleOCR(
        lang=LANG,
        # Plain detection + recognition. The document-structure pipelines are far too slow on CPU.
        use_doc_orientation_classify=False,
        use_doc_unwarping=False,
        use_textline_orientation=False,
        # oneDNN (MKL-DNN) crashes in Paddle 3.x on many CPUs with
        # "ConvertPirAttribute2RuntimeAttribute not support"; the plain CPU kernels are reliable.
        enable_mkldnn=False,
    )
    log.info("PaddleOCR ready")
    return model


def extract_text(results) -> str:
    """Collects recognised lines from PaddleOCR 3.x predict() results in reading order."""
    lines: list[str] = []
    for res in results:
        data = res if isinstance(res, dict) else getattr(res, "json", {}).get("res", {})
        for text in data.get("rec_texts") or []:
            if text and text.strip():
                lines.append(text.strip())
    return "\n".join(lines)


@asynccontextmanager
async def lifespan(_: FastAPI):
    global _ocr
    _ocr = await run_in_threadpool(_load_model)
    yield


app = FastAPI(title="ragnarok-local PaddleOCR sidecar", lifespan=lifespan)


@app.get("/health")
def health() -> dict:
    if _ocr is None:
        raise HTTPException(status_code=503, detail="model loading")
    return {"status": "ok"}


@app.post("/ocr")
async def ocr(file: UploadFile = File(...)) -> dict:
    if _ocr is None:
        raise HTTPException(status_code=503, detail="model loading")

    content = await file.read(MAX_UPLOAD_BYTES + 1)
    if len(content) > MAX_UPLOAD_BYTES:
        raise HTTPException(status_code=413, detail="image too large")
    if not content:
        raise HTTPException(status_code=400, detail="empty file")

    suffix = os.path.splitext(file.filename or "")[1] or ".png"
    with tempfile.NamedTemporaryFile(suffix=suffix, delete=False) as tmp:
        tmp.write(content)
        path = tmp.name

    try:
        def run() -> str:
            with _lock:
                return extract_text(_ocr.predict(path))

        text = await run_in_threadpool(run)
    finally:
        os.unlink(path)

    return {"text": text, "lines": text.count("\n") + 1 if text else 0}
