"""Reranker sidecar for ragnarok-local.

Scores how well each passage answers a query with the multilingual cross-encoder bge-reranker-v2-m3
(INT8 ONNX via fastembed, CPU). The model is downloaded once into the cache volume on first start;
after that the sidecar needs no internet.

    POST /rerank  {"query": "...", "passages": ["...", ...]}  ->  {"scores": [0.93, 0.01, ...]}
    GET  /health                                            ->  {"status": "ok"}

Scores are the model's logits passed through a sigmoid, so they lie between 0 and 1 and keep their
meaning across queries (unlike scores normalised per request).
"""

from __future__ import annotations

import logging
import math
import os
import threading
from contextlib import asynccontextmanager

from fastapi import FastAPI, HTTPException
from fastapi.concurrency import run_in_threadpool
from pydantic import BaseModel

MODEL = os.environ.get("RERANKER_MODEL", "BAAI/bge-reranker-v2-m3-int8")
CACHE_DIR = os.environ.get("RERANKER_CACHE_DIR", "/home/reranker/.cache/fastembed")
MAX_PASSAGES = int(os.environ.get("RERANKER_MAX_PASSAGES", "100"))
MAX_PASSAGE_CHARS = int(os.environ.get("RERANKER_MAX_PASSAGE_CHARS", "4000"))
BATCH_SIZE = int(os.environ.get("RERANKER_BATCH_SIZE", "8"))

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
log = logging.getLogger("reranker-sidecar")

_model = None
_lock = threading.Lock()


class RerankRequest(BaseModel):
    query: str
    passages: list[str]


def _load_model():
    # Imported lazily so /health answers quickly while the module itself loads.
    from fastembed.rerank.cross_encoder import TextCrossEncoder

    log.info("Loading reranker %s ...", MODEL)
    model = TextCrossEncoder(model_name=MODEL, cache_dir=CACHE_DIR)
    log.info("Reranker ready")
    return model


def sigmoid(logit: float) -> float:
    """Maps a cross-encoder logit to 0..1 without overflowing for large magnitudes."""
    if logit >= 0:
        return 1.0 / (1.0 + math.exp(-logit))
    z = math.exp(logit)
    return z / (1.0 + z)


def validate(request: RerankRequest) -> list[str]:
    """Checks the request and cuts overlong passages (the model reads at most 512 tokens anyway)."""
    if not request.query.strip():
        raise HTTPException(status_code=400, detail="empty query")
    if len(request.passages) > MAX_PASSAGES:
        raise HTTPException(status_code=413, detail=f"at most {MAX_PASSAGES} passages")
    return [p[:MAX_PASSAGE_CHARS] for p in request.passages]


def score(model, query: str, passages: list[str]) -> list[float]:
    if not passages:
        return []
    logits = model.rerank(query, passages, batch_size=BATCH_SIZE)
    return [round(sigmoid(float(x)), 4) for x in logits]


@asynccontextmanager
async def lifespan(_: FastAPI):
    global _model
    _model = await run_in_threadpool(_load_model)
    yield


app = FastAPI(title="ragnarok-local reranker sidecar", lifespan=lifespan)


@app.get("/health")
def health() -> dict:
    if _model is None:
        raise HTTPException(status_code=503, detail="model loading")
    return {"status": "ok"}


@app.post("/rerank")
async def rerank(request: RerankRequest) -> dict:
    if _model is None:
        raise HTTPException(status_code=503, detail="model loading")

    passages = validate(request)

    def run() -> list[float]:
        # One request at a time: a single request already uses every core.
        with _lock:
            return score(_model, request.query, passages)

    return {"scores": await run_in_threadpool(run)}
