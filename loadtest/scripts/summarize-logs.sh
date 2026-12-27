#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/../.." && pwd)"

PROXY_LOG_DIR="${ROOT_DIR}/ssoproxy/logs"
CAPTCHA_LOG_DIR="${ROOT_DIR}/captchaservice/logs"

TOKENS=(
  "\[SSO_AUTH_SUCCESS\]"
  "\[SSO_AUTH_FAIL\]"
  "\[SSO_TOKEN_EXPIRED\]"
  "\[SSO_MIDDLEWARE_AUTO_REFRESH\]"
  "\[SSO_REFRESH_SUCCESS\]"
  "\[SSO_REFRESH_FAIL\]"
  "\[SSO_GLOBAL_ERROR\]"
  "\[SSO_API_TOKEN_ERROR\]"
  "SSO-001"
  "SSO-003"
  "SSO-004"
  "SSO-005"
  "99-999"
  "CAPTCHA_RATE_LIMITED"
  "\"level\":\"ERROR\""
  "\|ERROR\|"
)

echo "=== NLog Diagnostic Summary ($(date -u +%Y-%m-%dT%H:%M:%SZ)) ==="

count_dir() {
  local label="$1"
  local dir="$2"
  echo ""
  echo "--- ${label}: ${dir} ---"
  if [[ ! -d "${dir}" ]]; then
    echo "(directory not found)"
    return
  fi

  local files=()
  while IFS= read -r f; do
    files+=("${f}")
  done < <(find "${dir}" -maxdepth 1 -type f -name '*.log' | sort)

  if [[ ${#files[@]} -eq 0 ]]; then
    echo "(no .log files found)"
    return
  fi

  echo "Files scanned: ${#files[@]}"
  for pattern in "${TOKENS[@]}"; do
    local total=0
    total="$(grep -E -c -- "${pattern}" "${files[@]}" 2>/dev/null | awk -F':' '{sum += $NF} END {print sum+0}')"
    printf "  %-34s %s\n" "${pattern}" "${total}"
  done
}

count_dir "ssoproxy" "${PROXY_LOG_DIR}"
count_dir "captchaservice" "${CAPTCHA_LOG_DIR}"
