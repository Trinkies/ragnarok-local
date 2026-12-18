#!/usr/bin/env bash
# Proves the product's core promise: once models and OCR weights are in place, the whole stack starts,
# reads a scanned PDF with PaddleOCR and answers a question with sources - without any internet access.
#
# Precondition: the stack ran online once (`docker compose up -d`), so the volumes hold the models.
# Needs: docker compose, jq. Restarts the stack on an internal network and leaves it running there.
set -euo pipefail
cd "$(dirname "$0")/../.."

compose=(docker compose -f docker-compose.yml -f tests/offline/docker-compose.offline.yml)
in_web() { "${compose[@]}" exec -T web "$@"; }
fail() {
  echo "FAIL: $*"
  "${compose[@]}" ps -a || true
  exit 1
}

sample=samples/wartungsprotokoll-scan.pdf
question="Welcher Wasserhärtegrad wurde laut Wartungsprotokoll gemessen?"

echo "== Restarting the stack without internet access"
# down keeps the volumes (models, OCR weights); the network is recreated as internal.
docker compose down
"${compose[@]}" up -d --no-build

echo "== Waiting until Ollama, Qdrant and PaddleOCR are healthy"
status=starting
for _ in $(seq 1 60); do
  status=$(in_web curl -fsS http://localhost:8080/health/ready 2>/dev/null | jq -r .status 2>/dev/null || echo starting)
  echo "$(date +%T) $status"
  [ "$status" = Healthy ] && break
  sleep 10
done
[ "$status" = Healthy ] || fail "stack did not become healthy offline"

echo "== Checking that the network is really isolated"
if in_web curl -sS --max-time 10 -o /dev/null https://huggingface.co 2>/dev/null; then
  fail "the web container reached the internet; the check would prove nothing"
fi

echo "== Uploading $sample (scanned, needs OCR)"
upload=$(in_web curl -fsS -F "file=@-;filename=$(basename "$sample");type=application/pdf" \
  http://localhost:8080/api/documents < "$sample")
echo "$upload"
doc_id=$(jq -r .documentId <<< "$upload")
[ -n "$doc_id" ] && [ "$doc_id" != null ] || fail "upload was not accepted"

doc=""
for _ in $(seq 1 60); do
  doc=$(in_web curl -fsS http://localhost:8080/api/documents | jq -c --arg id "$doc_id" '.[] | select(.id == $id)')
  doc_status=$(jq -r .status <<< "$doc")
  echo "$(date +%T) $doc_status"
  case "$doc_status" in
    Ready) break ;;
    Failed) fail "ingestion failed: $(jq -r .error <<< "$doc")" ;;
  esac
  sleep 10
done
[ "$(jq -r .status <<< "$doc")" = Ready ] || fail "document was not processed in time"
[ "$(jq -r .ocrPageCount <<< "$doc")" -gt 0 ] || fail "no page went through OCR"

# The web app falls back to Tesseract when PaddleOCR fails; make sure the sidecar did the work.
"${compose[@]}" logs --no-color paddleocr | grep -q '"POST /ocr HTTP/1.1" 200' \
  || fail "PaddleOCR did not answer an OCR request (Tesseract fallback?)"

echo "== Asking: $question"
answer=$(in_web curl -fsS --max-time 900 -H "Content-Type: application/json" \
  -d "$(jq -n --arg q "$question" '{question: $q}')" http://localhost:8080/api/ask)
jq -r .answer <<< "$answer"
jq -e --arg f "$(basename "$sample")" '[.sources[].fileName] | index($f) != null' <<< "$answer" > /dev/null \
  || fail "the answer does not cite $(basename "$sample")"

# The chat falls back to the search order when the reranker fails; make sure it scored the hits offline.
"${compose[@]}" logs --no-color reranker | grep -q '"POST /rerank HTTP/1.1" 200' \
  || fail "the reranker did not answer (model not cached, or it tried to reach the internet?)"

echo "== OK: started, ingested with PaddleOCR, re-ranked and answered with sources - all offline"
