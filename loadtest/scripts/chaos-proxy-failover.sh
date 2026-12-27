#!/usr/bin/env bash
set -euo pipefail

WARMUP_SECONDS="${WARMUP_SECONDS:-30}"
OUTAGE_SECONDS="${OUTAGE_SECONDS:-45}"
TARGET_NODE="${TARGET_NODE:-sso-poc-proxy-1}"
HEALTH_TIMEOUT="${HEALTH_TIMEOUT:-60}"

log() {
  echo "[$(date -u +%Y-%m-%dT%H:%M:%SZ)] [chaos-proxy] $*"
}

log "Starting proxy failover drill targeting ${TARGET_NODE}"
log "Warmup window: ${WARMUP_SECONDS}s (ensure k6 PROFILE=chaos is running)"
sleep "${WARMUP_SECONDS}"

STOP_EPOCH="$(date +%s)"
log "STOPPING ${TARGET_NODE}..."
docker stop "${TARGET_NODE}" >/dev/null

log "Holding outage for ${OUTAGE_SECONDS}s while verifying surviving traffic via Nginx LB..."
ELAPSED=0
while [[ ${ELAPSED} -lt ${OUTAGE_SECONDS} ]]; do
  CODE="$(curl -s -o /dev/null -w '%{http_code}' -H 'Host: test1.gd.com' http://127.0.0.1/target-web/health || echo '000')"
  log "During outage (${ELAPSED}s): /target-web/health HTTP ${CODE}"
  sleep 5
  ELAPSED=$((ELAPSED + 5))
done

log "STARTING ${TARGET_NODE}..."
docker start "${TARGET_NODE}" >/dev/null

WAIT=0
RECOVERED="false"
while [[ ${WAIT} -lt ${HEALTH_TIMEOUT} ]]; do
  if docker exec "${TARGET_NODE}" wget -q --spider http://127.0.0.1:8080/health 2>/dev/null; then
    RECOVERED="true"
    break
  fi
  sleep 2
  WAIT=$((WAIT + 2))
done

END_EPOCH="$(date +%s)"
TOTAL_DURATION=$((END_EPOCH - STOP_EPOCH))

if [[ "${RECOVERED}" == "true" ]]; then
  log "RECOVERED: ${TARGET_NODE} healthy in ${WAIT}s after start (total drill duration: ${TOTAL_DURATION}s)"
  exit 0
fi

log "TIMEOUT: ${TARGET_NODE} did not report healthy within ${HEALTH_TIMEOUT}s"
exit 1
