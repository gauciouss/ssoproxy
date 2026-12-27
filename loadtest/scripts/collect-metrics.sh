#!/usr/bin/env bash
set -euo pipefail

INTERVAL=5
OUT_DIR=""
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/../.." && pwd)"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --interval)
      INTERVAL="$2"
      shift 2
      ;;
    --out)
      OUT_DIR="$2"
      shift 2
      ;;
    *)
      echo "Unknown option: $1" >&2
      echo "Usage: $0 [--interval SECONDS] [--out DIR]" >&2
      exit 1
      ;;
  esac
done

if [[ -z "${OUT_DIR}" ]]; then
  TS="$(date +%Y%m%d-%H%M%S)"
  OUT_DIR="${ROOT_DIR}/loadtest/reports/metrics-${TS}"
fi

mkdir -p "${OUT_DIR}"

# 由環境變數或根目錄 .env 載入 REDIS_PASSWORD（禁止寫死密碼）
if [[ -z "${REDIS_PASSWORD:-}" && -f "${ROOT_DIR}/.env" ]]; then
  REDIS_PASSWORD="$(grep -E '^REDIS_PASSWORD=' "${ROOT_DIR}/.env" | head -n1 | cut -d'=' -f2- | tr -d '\r' | sed -e 's/^"//' -e 's/"$//' -e "s/^'//" -e "s/'$//" || true)"
fi

CONTAINERS=(
  "sso-poc-nginx-lb"
  "sso-poc-proxy-1"
  "sso-poc-proxy-2"
  "sso-poc-captcha"
  "sso-poc-redis-master"
  "sso-poc-redis-slave"
  "etreasury"
)

DOCKER_STATS_CSV="${OUT_DIR}/docker-stats.csv"
REDIS_INFO_CSV="${OUT_DIR}/redis-info.csv"
NGINX_STATUS_CSV="${OUT_DIR}/nginx-status.csv"

echo "timestamp,container,cpu_perc,mem_usage,mem_perc,net_io,block_io,pids" > "${DOCKER_STATS_CSV}"
echo "timestamp,target,role,connected_clients,used_memory_human,used_memory_rss_human,instantaneous_ops_per_sec,keyspace_hits,keyspace_misses,db0_keys" > "${REDIS_INFO_CSV}"
echo "timestamp,active_connections,accepts,handled,requests,reading,writing,waiting" > "${NGINX_STATUS_CSV}"

extract_info_field() {
  local raw="$1"
  local key="$2"
  echo "${raw}" | tr -d '\r' | awk -F':' -v k="${key}" '$1==k {print $2; exit}'
}

collect_redis_metrics() {
  local ts="$1"
  local auth_args=()
  if [[ -n "${REDIS_PASSWORD:-}" ]]; then
    auth_args=(-a "${REDIS_PASSWORD}" --no-auth-warning)
  fi

  local targets=("sso-poc-redis-master" "sso-poc-redis-slave")
  for container in "${targets[@]}"; do
    local info=""
    if info="$(docker exec "${container}" redis-cli "${auth_args[@]}" INFO 2>/dev/null)"; then
      local role clients used_mem used_rss ops hits misses db0 db0_keys
      role="$(extract_info_field "${info}" "role")"
      clients="$(extract_info_field "${info}" "connected_clients")"
      used_mem="$(extract_info_field "${info}" "used_memory_human")"
      used_rss="$(extract_info_field "${info}" "used_memory_rss_human")"
      ops="$(extract_info_field "${info}" "instantaneous_ops_per_sec")"
      hits="$(extract_info_field "${info}" "keyspace_hits")"
      misses="$(extract_info_field "${info}" "keyspace_misses")"
      db0="$(extract_info_field "${info}" "db0")"
      db0_keys="$(echo "${db0}" | sed -n 's/.*keys=\([0-9]*\).*/\1/p')"
      echo "${ts},${container},${role:-unknown},${clients:-0},${used_mem:-0},${used_rss:-0},${ops:-0},${hits:-0},${misses:-0},${db0_keys:-0}" >> "${REDIS_INFO_CSV}"
    fi
  done
}

collect_nginx_metrics() {
  local ts="$1"
  local status_raw=""
  if status_raw="$(docker exec sso-poc-nginx-lb wget -qO- http://127.0.0.1/nginx_status 2>/dev/null)"; then
    local active accepts handled requests reading writing waiting
    active="$(echo "${status_raw}" | awk '/Active connections:/ {print $3}')"
    read -r accepts handled requests < <(echo "${status_raw}" | awk 'NR==3 {print $1, $2, $3}')
    reading="$(echo "${status_raw}" | awk 'NR==4 {print $2}')"
    writing="$(echo "${status_raw}" | awk 'NR==4 {print $4}')"
    waiting="$(echo "${status_raw}" | awk 'NR==4 {print $6}')"
    echo "${ts},${active:-0},${accepts:-0},${handled:-0},${requests:-0},${reading:-0},${writing:-0},${waiting:-0}" >> "${NGINX_STATUS_CSV}"
  fi
}

cleanup() {
  echo ""
  echo "[collect-metrics] Stopping collector and summarizing NLog outputs..."
  if [[ -x "${SCRIPT_DIR}/summarize-logs.sh" ]]; then
    "${SCRIPT_DIR}/summarize-logs.sh" > "${OUT_DIR}/nlog-summary.txt" 2>&1 || true
  fi
  echo "[collect-metrics] Metrics saved to: ${OUT_DIR}"
  exit 0
}

trap cleanup INT TERM

echo "[collect-metrics] Collecting every ${INTERVAL}s into ${OUT_DIR} (Ctrl+C to stop)..."

while true; do
  TS="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
  if STATS_OUT="$(docker stats --no-stream --format "{{.Name}},{{.CPUPerc}},{{.MemUsage}},{{.MemPerc}},{{.NetIO}},{{.BlockIO}},{{.PIDs}}" "${CONTAINERS[@]}" 2>/dev/null)"; then
    while IFS= read -r line; do
      [[ -n "${line}" ]] && echo "${TS},${line}" >> "${DOCKER_STATS_CSV}"
    done <<< "${STATS_OUT}"
  fi
  collect_redis_metrics "${TS}"
  collect_nginx_metrics "${TS}"
  sleep "${INTERVAL}"
done
