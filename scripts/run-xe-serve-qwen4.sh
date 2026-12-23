#!/usr/bin/env bash

set -euo pipefail

MODEL_DIR="${1:-/mnt/synology-backup/models/native/Qwen4-35B-A3B-XeBit4.9}"
PLE_DIR="${2:-/mnt/synology-backup/models/native/Qwen4-35B-A3B-PLE}"
CONTAINER_NAME="${XE_SERVE_CONTAINER_NAME:-esi-ai-xe-serve-qwen4}"
PORT="${XE_SERVE_PORT:-8000}"
IMAGE="${XE_SERVE_IMAGE:-ghcr.io/sergiiob/xe-serve:v0.9.0}"

if [[ ! -d "$MODEL_DIR" ]]; then
  echo "Native XeBit model directory not found: $MODEL_DIR" >&2
  exit 1
fi
PLE_FILE="$PLE_DIR/ngram_int8_row128.bin"
if [[ ! -f "$PLE_FILE" ]]; then
  echo "PLE table not found: $PLE_FILE" >&2
  exit 1
fi

docker rm -f "$CONTAINER_NAME" >/dev/null 2>&1 || true

docker run -d \
  --name "$CONTAINER_NAME" \
  --device /dev/dri \
  --ipc host \
  --shm-size 16g \
  -p "127.0.0.1:${PORT}:8000" \
  -v "$MODEL_DIR:/models:ro" \
  -v "$PLE_FILE:/ngram/ngram_int8_row128.bin:ro" \
  "$IMAGE" \
  serve \
  --model /models \
  --ngram-table /ngram/ngram_int8_row128.bin \
  --host 0.0.0.0 \
  --port 8000 \
  --no-vision \
  --reasoning-effort off
