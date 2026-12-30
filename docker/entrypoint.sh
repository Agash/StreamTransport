#!/bin/bash
# Starts coturn (STUN + TURN) and the StreamTransport signaling relay in one container. coturn provides
# STUN+TURN on 3478; the relay advertises it (with ephemeral credentials) and serves WebSocket signaling
# on 8080. A single shared secret ties them together.
set -euo pipefail

: "${STREAMTRANSPORT_ADVERTISED_HOST:=localhost}"
: "${TURN_REALM:=streamtransport}"
: "${TURN_MIN_PORT:=49160}"
: "${TURN_MAX_PORT:=49200}"

# A per-container shared secret unless one is supplied. Restarting rotates it, which is fine: clients
# fetch fresh ICE credentials when they (re)join a room.
if [ -z "${STREAMTRANSPORT_TURN_SECRET:-}" ]; then
  STREAMTRANSPORT_TURN_SECRET="$(od -An -N32 -tx1 /dev/urandom | tr -d ' \n')"
fi
export STREAMTRANSPORT_TURN_SECRET

# --- coturn config (TURN REST API ephemeral credentials via static-auth-secret) ---
CONF=/tmp/turnserver.conf
{
  echo "listening-port=3478"
  echo "fingerprint"
  echo "use-auth-secret"
  echo "static-auth-secret=${STREAMTRANSPORT_TURN_SECRET}"
  echo "realm=${TURN_REALM}"
  echo "no-cli"
  echo "log-file=stdout"
  echo "pidfile=/tmp/turnserver.pid"
  echo "no-multicast-peers"
  echo "min-port=${TURN_MIN_PORT}"
  echo "max-port=${TURN_MAX_PORT}"
} > "$CONF"
# external-ip lets coturn advertise the right public address behind NAT (set TURN_EXTERNAL_IP to the
# container host's public IP in production).
[ -n "${TURN_EXTERNAL_IP:-}" ] && echo "external-ip=${TURN_EXTERNAL_IP}" >> "$CONF"

echo "[entrypoint] starting coturn on 3478 (realm ${TURN_REALM})"
turnserver -c "$CONF" &
TURN_PID=$!

# --- relay: advertise coturn, do not run our own STUN ---
export STREAMTRANSPORT_STUN_DISABLED=1
export STREAMTRANSPORT_RELAY_URLS="${STREAMTRANSPORT_RELAY_URLS:-http://0.0.0.0:8080}"
export STREAMTRANSPORT_TURN_URLS="turn:${STREAMTRANSPORT_ADVERTISED_HOST}:3478?transport=udp,turn:${STREAMTRANSPORT_ADVERTISED_HOST}:3478?transport=tcp"

echo "[entrypoint] starting StreamTransport relay on ${STREAMTRANSPORT_RELAY_URLS}"
dotnet StreamTransport.Relay.dll &
RELAY_PID=$!

# Stopping the container stops both. When either ends by itself the other is stopped too, so the container ends and
# is restarted as a whole, never left advertising a TURN server that is gone.
stop() { kill "$TURN_PID" "$RELAY_PID" 2>/dev/null || true; }
trap 'stop; wait; exit 0' INT TERM
STATUS=0
wait -n || STATUS=$?
echo "[entrypoint] coturn or the relay ended (${STATUS}); stopping"
stop
wait || true
[ "$STATUS" -ne 0 ] || STATUS=1
exit "$STATUS"
