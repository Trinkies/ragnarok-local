FROM python:3.11-slim

# OpenCV (pulled in by PaddleOCR) needs these shared libraries.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgl1 libglib2.0-0 libgomp1 curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

COPY app.py .

# Create the model cache folder before the volume is mounted, so the named volume
# inherits ocr's ownership. Otherwise Docker creates it as root and the download fails.
RUN useradd --create-home --uid 10001 ocr \
    && mkdir -p /home/ocr/.paddlex /home/ocr/.cache \
    && chown -R ocr:ocr /app /home/ocr
USER ocr

# PaddleOCR downloads its models on first start into the user's home; mount a volume there.
ENV PADDLEOCR_LANG=german \
    FLAGS_use_mkldnn=0 \
    PYTHONUNBUFFERED=1

EXPOSE 8866
HEALTHCHECK --interval=30s --timeout=5s --start-period=180s --retries=5 \
    CMD curl -fsS http://localhost:8866/health || exit 1

CMD ["uvicorn", "app:app", "--host", "0.0.0.0", "--port", "8866", "--workers", "1"]
