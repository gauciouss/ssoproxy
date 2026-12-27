#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/../.." && pwd)"

CPUS="${LOADTEST_PROXY_CPUS:-2.0}"
MEM="${LOADTEST_PROXY_MEM:-1024m}"
MODE="direct"
STEPS="50,100,200,300,400,500,600,800,1000"
STEP_DURATION="30s"
STEP_COOLDOWN="5s"
SLA_P95="100"
SLA_ERR="0.001"
WORKLOAD="proxy_and_me"
TOKEN_POOL="20"
SKIP_RECREATE="false"
HEALTH_TIMEOUT=60

usage() {
  cat <<EOF
Usage: $(basename "$0") [options]

Measure the maximum sustainable RPS a single ssoproxy container can handle
under a P95 latency SLA, outputting a per-step comparison table and verdict.

Options:
  --cpus <float>           CPU limit for sso-poc-proxy1 (default: ${CPUS})
  --mem <size>             Memory limit for sso-poc-proxy1 (default: ${MEM})
  --mode <direct|lb>       direct hits sso-poc-proxy1:8080; lb stops proxy-2 and routes via Nginx (default: ${MODE})
  --steps <csv>            Comma-separated RPS steps (default: ${STEPS})
  --step-duration <dur>    Duration per step, e.g. 30s, 1m (default: ${STEP_DURATION})
  --step-cooldown <dur>    Cooldown pause between steps (default: ${STEP_COOLDOWN})
  --sla-p95 <ms>           P95 latency SLA threshold in ms (default: ${SLA_P95})
  --sla-err <rate>         Max error rate, e.g. 0.001 for 0.1% (default: ${SLA_ERR})
  --workload <type>        proxy_and_me | proxy_only | me_only (default: ${WORKLOAD})
  --token-pool <int>       Pre-issued token pool size (default: ${TOKEN_POOL})
  --skip-recreate          Do not recreate sso-poc-proxy1 before running
  -h, --help               Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --cpus) CPUS="$2"; shift 2 ;;
    --mem) MEM="$2"; shift 2 ;;
    --mode) MODE="$2"; shift 2 ;;
    --steps) STEPS="$2"; shift 2 ;;
    --step-duration) STEP_DURATION="$2"; shift 2 ;;
    --step-cooldown) STEP_COOLDOWN="$2"; shift 2 ;;
    --sla-p95) SLA_P95="$2"; shift 2 ;;
    --sla-err) SLA_ERR="$2"; shift 2 ;;
    --workload) WORKLOAD="$2"; shift 2 ;;
    --token-pool) TOKEN_POOL="$2"; shift 2 ;;
    --skip-recreate) SKIP_RECREATE="true"; shift ;;
    -h|--help) usage; exit 0 ;;
    *)
      echo "Unknown option: $1" >&2
      usage >&2
      exit 1
      ;;
  esac
done

if [[ "${MODE}" != "direct" && "${MODE}" != "lb" ]]; then
  echo "Invalid --mode: ${MODE} (must be 'direct' or 'lb')" >&2
  exit 1
fi

if [[ "${WORKLOAD}" != "proxy_and_me" && "${WORKLOAD}" != "proxy_only" && "${WORKLOAD}" != "me_only" ]]; then
  echo "Invalid --workload: ${WORKLOAD} (must be 'proxy_and_me', 'proxy_only', or 'me_only')" >&2
  exit 1
fi

export LOADTEST_PROXY_CPUS="${CPUS}"
export LOADTEST_PROXY_MEM="${MEM}"

COMPOSE_FILES=(-f "${ROOT_DIR}/docker-compose.yml" -f "${ROOT_DIR}/docker-compose.loadtest.yml")
PROXY2_STOPPED="false"

cleanup() {
  if [[ "${PROXY2_STOPPED}" == "true" ]]; then
    echo "[single-capacity] Restoring sso-poc-proxy-2..."
    docker start sso-poc-proxy-2 >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

if [[ "${SKIP_RECREATE}" != "true" ]]; then
  echo "[single-capacity] Applying spec ${CPUS} vCPU / ${MEM} RAM to sso-poc-proxy1..."
  docker compose "${COMPOSE_FILES[@]}" up -d --no-deps --force-recreate sso-poc-proxy1

  echo "[single-capacity] Waiting for sso-poc-proxy-1 health check..."
  WAIT=0
  HEALTHY="false"
  while [[ ${WAIT} -lt ${HEALTH_TIMEOUT} ]]; do
    if docker exec sso-poc-proxy-1 wget -q --spider http://127.0.0.1:8080/health 2>/dev/null; then
      HEALTHY="true"
      break
    fi
    sleep 2
    WAIT=$((WAIT + 2))
  done

  if [[ "${HEALTHY}" != "true" ]]; then
    echo "[single-capacity] ERROR: sso-poc-proxy-1 did not become healthy within ${HEALTH_TIMEOUT}s" >&2
    exit 1
  fi
fi

if [[ "${MODE}" == "lb" ]]; then
  echo "[single-capacity] Stopping sso-poc-proxy-2 so Nginx LB routes 100% to sso-poc-proxy-1..."
  docker stop sso-poc-proxy-2 >/dev/null
  PROXY2_STOPPED="true"
fi

TS="$(date -u +%Y%m%d-%H%M%S)"
REPORT_PREFIX="single-${CPUS}c-${MEM}-${MODE}-${TS}"

echo "[single-capacity] Running k6 PERF-TC-15 (spec=${CPUS}c/${MEM}, mode=${MODE}, workload=${WORKLOAD}, steps=${STEPS}, slaP95=${SLA_P95}ms)..."
docker compose "${COMPOSE_FILES[@]}" --profile runner run --rm --no-deps \
  -e PROXY_CPUS="${CPUS}" \
  -e PROXY_MEM="${MEM}" \
  -e SINGLE_TARGET_MODE="${MODE}" \
  -e STEPS="${STEPS}" \
  -e STEP_DURATION="${STEP_DURATION}" \
  -e STEP_COOLDOWN="${STEP_COOLDOWN}" \
  -e SLA_P95_MS="${SLA_P95}" \
  -e SLA_MAX_ERROR_RATE="${SLA_ERR}" \
  -e WORKLOAD_MIX="${WORKLOAD}" \
  -e TOKEN_POOL_SIZE="${TOKEN_POOL}" \
  -e REPORT_PREFIX="${REPORT_PREFIX}" \
  k6 run /loadtest/k6/scenarios/07-single-container-capacity.js
