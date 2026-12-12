#!/bin/sh
set -eu

cleanup() {
    if [ -n "${NGINX_PID:-}" ] && kill -0 "$NGINX_PID" 2>/dev/null; then
        kill -TERM "$NGINX_PID" 2>/dev/null || true
    fi
    if [ -n "${NODE_PID:-}" ] && kill -0 "$NODE_PID" 2>/dev/null; then
        kill -TERM "$NODE_PID" 2>/dev/null || true
    fi
}

trap 'cleanup; wait 2>/dev/null || true; exit 0' TERM INT

node .output/server/index.mjs &
NODE_PID=$!

nginx -g "daemon off;" &
NGINX_PID=$!

while kill -0 "$NODE_PID" 2>/dev/null && kill -0 "$NGINX_PID" 2>/dev/null; do
    sleep 1 &
    wait $! || true
done

cleanup
wait "$NODE_PID" 2>/dev/null || true
wait "$NGINX_PID" 2>/dev/null || true
exit 1
