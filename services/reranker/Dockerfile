FROM python:3.11-slim

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

COPY app.py .

# Create the model cache folder before the volume is mounted, so the named volume
# inherits the user's ownership. Otherwise Docker creates it as root and the download fails.
RUN useradd --create-home --uid 10002 reranker \
    && mkdir -p /home/reranker/.cache/fastembed \
    && chown -R reranker:reranker /app /home/reranker
USER reranker

# The model (about 0.6 GB) is downloaded on first start into the cache folder; mount a volume there.
ENV RERANKER_MODEL=BAAI/bge-reranker-v2-m3-int8 \
    RERANKER_CACHE_DIR=/home/reranker/.cache/fastembed \
    HF_HUB_DISABLE_TELEMETRY=1 \
    PYTHONUNBUFFERED=1

EXPOSE 8867
HEALTHCHECK --interval=30s --timeout=5s --start-period=300s --retries=5 \
    CMD curl -fsS http://localhost:8867/health || exit 1

CMD ["uvicorn", "app:app", "--host", "0.0.0.0", "--port", "8867", "--workers", "1"]
