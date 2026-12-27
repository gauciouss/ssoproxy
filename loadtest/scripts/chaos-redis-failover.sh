#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/../.." && pwd)"
WARMUP_SECONDS="${WARMUP_SECONDS:-30}"
FAILOVER_TIMEOUT="${FAILOVER_TIMEOUT:-60}"
SENTINEL_CONTAINERS=("sso-poc-sentinel-1" "sso-poc-sentinel-2" "sso-poc-sentinel-3")

if [[ -z "${REDIS_PASSWORD:-}" && -f "${ROOT_DIR}/.env" ]]; then
  REDIS_PASSWORD="$(grep -E '^REDIS_PASSWORD=' "${ROOT_DIR}/.env" | head -n1 | cut -d'=' -f2- | tr -d '\r' | sed -e 's/^"//' -e 's/"$//' -e "s/^'//" -e "s/'$//" || true)"
fi

log() {
  echo "[$(date -u +%Y-%m-%dT%H:%M:%SZ)] [chaos-redis] $*"
}

query_master_addr() {
  for s in "${SENTINEL_CONTAINERS[@]}"; do
    if docker inspect -f '{{.State.Running}}' "${s}" 2>/dev/null | grep -q true; then
      local out=""
      if out="$(docker exec "${s}" redis-cli -p 26379 SENTINEL get-master-addr-by-name mymaster 2>/dev/null)"; then
        local ip port
        ip="$(echo "${out}" | sed -n '1p' | tr -d '\r')"
        port="$(echo "${out}" | sed -n '2p' | tr -d '\r')"
        if [[ -n "${ip}" ]]; then
          echo "${ip}:${port:-6379}"
          return 0
        fi
      fi
    fi
  done
  return 1
}

find_container_by_ip() {
  local target_ip="$1"
  for c in "sso-poc-redis-master" "sso-poc-redis-slave"; do
    local cip=""
    cip="$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "${c}" 2>/dev/null || true)"
    if [[ "${cip}" == "${target_ip}" ]]; then
      echo "${c}"
      return 0
    fi
  done
  return 1
}

AUTH_ARGS=()
if [[ -n "${REDIS_PASSWORD:-}" ]]; then
  AUTH_ARGS=(-a "${REDIS_PASSWORD}" --no-auth-warning)
fi

log "Starting Redis Sentinel failover drill"
log "Warmup window: ${WARMUP_SECONDS}s (ensure k6 PROFILE=chaos is running)"
sleep "${WARMUP_SECONDS}"

OLD_ADDR="$(query_master_addr || true)"
if [[ -z "${OLD_ADDR}" ]]; then
  log "ERROR: Unable to query active Redis master from Sentinels"
  exit 1
fi
OLD_IP="${OLD_ADDR%%:*}"
OLD_CONTAINER="$(find_container_by_ip "${OLD_IP}" || echo "sso-poc-redis-master")"
log "Active Redis master detected: ${OLD_CONTAINER} (${OLD_ADDR})"

FAIL_START="$(date +%s)"
log "STOPPING active master ${OLD_CONTAINER}..."
docker stop "${OLD_CONTAINER}" >/dev/null

NEW_ADDR=""
PROMOTED="false"
ELAPSED=0
while [[ ${ELAPSED} -lt ${FAILOVER_TIMEOUT} ]]; do
  sleep 1
  ELAPSED=$((ELAPSED + 1))
  CANDIDATE_ADDR="$(query_master_addr || true)"
  if [[ -n "${CANDIDATE_ADDR}" && "${CANDIDATE_ADDR}" != "${OLD_ADDR}" ]]; then
    CANDIDATE_IP="${CANDIDATE_ADDR%%:*}"
    CANDIDATE_CONTAINER="$(find_container_by_ip "${CANDIDATE_IP}" || true)"
    if [[ -n "${CANDIDATE_CONTAINER}" ]]; then
      if docker exec "${CANDIDATE_CONTAINER}" redis-cli "${AUTH_ARGS[@]}" PING 2>/dev/null | grep -q PONG; then
        NEW_ADDR="${CANDIDATE_ADDR}"
        PROMOTED="true"
        break
      fi
    fi
  fi
done

FAIL_END="$(date +%s)"
RTO=$((FAIL_END - FAIL_START))

if [[ "${PROMOTED}" == "true" ]]; then
  NEW_CONTAINER="$(find_container_by_ip "${NEW_ADDR%%:*}" || echo "unknown")"
  log "FAILOVER SUCCEEDED: New master ${NEW_CONTAINER} (${NEW_ADDR}) promoted in RTO=${RTO}s"
else
  log "FAILOVER FAILED: Sentinel did not promote a new master within ${FAILOVER_TIMEOUT}s"
fi

log "RESTARTING former master ${OLD_CONTAINER} to rejoin as replica..."
docker start "${OLD_CONTAINER}" >/dev/null
sleep 5
REPL_ROLE="$(docker exec "${OLD_CONTAINER}" redis-cli "${AUTH_ARGS[@]}" INFO replication 2>/dev/null | tr -d '\r' | awk -F':' '$1=="role" {print $2; exit}' || echo "unknown")"
log "${OLD_CONTAINER} rejoined with replication role=${REPL_ROLE}"

if [[ "${PROMOTED}" != "true" ]]; then
  exit 1
fi
