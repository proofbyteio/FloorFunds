#!/usr/bin/env bash
# Stop processes started by scripts/local/start.sh (PID files under .local-run/).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
LOCAL_DIR="${FF_LOCAL_DIR:-$ROOT/.local-run}"

stop_pid() {
  local name="$1" file="$LOCAL_DIR/$2"
  [[ -f "$file" ]] || return 0
  local pid
  pid="$(tr -d '[:space:]' < "$file")"
  if [[ -n "$pid" ]] && kill -0 "$pid" 2>/dev/null; then
    kill "$pid" 2>/dev/null || true
    sleep 0.3
    if kill -0 "$pid" 2>/dev/null; then
      kill -9 "$pid" 2>/dev/null || true
    fi
    echo "stopped $name pid=$pid"
  fi
  rm -f "$file"
}

stop_pid "admin-api" "admin-api.pid"
stop_pid "issuer" "issuer.pid"
stop_pid "stand-in" "standin.pid"
# Shell is usually foreground; if a pid was recorded, stop it too
stop_pid "shell" "shell.pid"

# start.sh runs the admin shell in the foreground and writes no pid file, so a shell left behind
# (its terminal closed, or started from another one) is found by its port instead. Only a node
# process running the admin shell's server.mjs is stopped; anything else on the port is left alone.
# shellcheck source=../../ui/admin-shell/own-listener.sh
source "$ROOT/ui/admin-shell/own-listener.sh"

stop_shell() {
  local port="${FF_SHELL_PORT:-5099}" line="" pid="" name="" cmd=""
  if [[ -f "$LOCAL_DIR/ports.env" ]]; then
    line="$(grep -E '^SHELL_PORT=[0-9]+[[:space:]]*$' "$LOCAL_DIR/ports.env" | head -1 || true)"
    if [[ -n "$line" ]]; then
      port="$(printf '%s' "${line#SHELL_PORT=}" | tr -d '[:space:]')"
    fi
  fi
  pid="$(listener_pid "$port" || true)"
  [[ -n "$pid" ]] || return 0
  name="$(cat "/proc/$pid/comm" 2>/dev/null || true)"
  cmd="$(tr '\0' ' ' < "/proc/$pid/cmdline" 2>/dev/null || true)"
  if [[ "$name" == node* && "$cmd" == *ui/admin-shell/server.mjs* ]]; then
    kill "$pid" 2>/dev/null || true
    sleep 0.3
    if kill -0 "$pid" 2>/dev/null; then
      kill -9 "$pid" 2>/dev/null || true
    fi
    echo "stopped shell pid=$pid (port $port)"
  else
    echo "port $port is held by ${name:-a process} pid=$pid, which is not the admin shell; left running"
  fi
}
stop_shell
echo "local-run services stopped (DB left running)."
