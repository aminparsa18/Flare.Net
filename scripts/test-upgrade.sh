#!/usr/bin/env bash
# Upgrades a real standalone stack from one Flare version to another, then rolls it back both ways that
# docs/how-to/deploy/upgrade-and-roll-back.md describes, and checks the data after every step. It backs up and
# restores with the same commands as that page, so change the two together.
#
#   scripts/test-upgrade.sh FROM TO [CLICKHOUSE_IMAGE]
#
#   FROM, TO           a release tag (0.7.0), or "local" to build the working tree
#   CLICKHOUSE_IMAGE   run this ClickHouse image throughout instead of the one each version's files name
#
#   scripts/test-upgrade.sh 0.7.0 local        # before a release: can people upgrade to this tree, and back?
#   KEEP=1 scripts/test-upgrade.sh 0.7.0 local # leave the stack running afterwards to look at it
#
# "Roll back in place" (old images, new data) is reported but doesn't fail the run when only credentials are lost:
# that is a documented limit of some releases. Everything else that fails exits 1. Needs docker, python3 and the
# release tags in the local git clone. Uses its own project name, volumes and ports.
set -euo pipefail

[ $# -ge 2 ] || { sed -n '2,20p' "$0"; exit 2; }
FROM=$1 TO=$2 CH_IMAGE=${3:-}
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PROJECT=flare-upgrade-test
WORK="$(mktemp -d)"
API=http://localhost:18080 OTLP=http://localhost:14318
WEBHOOK=https://hooks.example.com/services/T000/B000/s3cr3t-w4rd
COOKIE=""
SOFT_FAILURES=0

log()  { printf '\n==> %s\n' "$*"; }
ok()   { printf '  ok    %s\n' "$*"; }
fail() { printf '  FAIL  %s\n' "$*"; exit 1; }

cleanup() {
	local code=$?
	if [ "$code" -ne 0 ]; then compose logs --tail 25 2>/dev/null || true; fi
	if [ -z "${KEEP:-}" ]; then
		compose down -v --remove-orphans >/dev/null 2>&1 || true
		rm -rf "$WORK"
	else
		echo "Kept: project $PROJECT, files in $WORK"
	fi
	exit "$code"
}

compose() { (cd "$WORK/stack" && docker compose -p "$PROJECT" "$@"); }

# The dashboard is left out: it stores nothing.
services() { compose config --services | grep -v '^dashboard$'; }

# Puts a version's own compose file and migrations in place, as install.sh does. .env survives, as it does there.
use_version() {
	mkdir -p "$WORK/stack"
	rm -rf "$WORK/stack/db" "$WORK/stack/docker-compose.yml"
	if [ "$1" = local ]; then
		cp "$ROOT/docker-compose.install.yml" "$WORK/stack/docker-compose.yml"
		mkdir -p "$WORK/stack/db" && cp -R "$ROOT/db/clickhouse" "$WORK/stack/db/clickhouse"
		export DOCKERHUB_USERNAME=flare-upgrade-test FLARE_IMAGE_TAG=local
	else
		git -C "$ROOT" archive "v$1" docker-compose.install.yml db/clickhouse | tar -x -C "$WORK/stack"
		mv "$WORK/stack/docker-compose.install.yml" "$WORK/stack/docker-compose.yml"
		export DOCKERHUB_USERNAME=apardev FLARE_IMAGE_TAG="$1"
	fi
	if [ -n "$CH_IMAGE" ]; then
		printf 'services:\n  clickhouse:\n    image: %s\n' "$CH_IMAGE" > "$WORK/stack/docker-compose.override.yml"
	fi
}

start() {
	# shellcheck disable=SC2046
	compose up -d --remove-orphans $(services) >"$WORK/up.log" 2>&1 || { cat "$WORK/up.log"; return 1; }
	for _ in $(seq 1 60); do
		if curl -fsS -o /dev/null "$API/health" 2>/dev/null && curl -fsS -o /dev/null "$OTLP/health" 2>/dev/null; then
			ok "started, $(compose exec -T clickhouse clickhouse-server --version | cut -d' ' -f1-4)"
			return 0
		fi
		sleep 2
	done
	echo "ingest or api did not become healthy in 2 minutes"
	return 1
}

api() { # METHOD PATH [JSON]
	curl -fsS -X "$1" "$API$2" -H 'Accept: application/json' -H "Cookie: $COOKIE" \
		${3:+-H 'Content-Type: application/json' --data "$3"}
}

sign_in() { # bootstrap|login
	COOKIE="$(curl -fsS -D - -o /dev/null -X POST "$API/api/auth/$1" -H 'Content-Type: application/json' \
		--data '{"username":"admin","password":"correct-horse-battery"}' | tr -d '\r' |
		sed -n 's/^[Ss]et-[Cc]ookie: \(flare_session=[^;]*\).*/\1/p')"
	[ -n "$COOKIE" ]
}

send_log() { # BODY
	local now; now="$(python3 -c 'import time; print(time.time_ns())')"
	curl -fsS -o /dev/null -X POST "$OTLP/v1/logs" -H 'Content-Type: application/json' --data '{"resourceLogs":[{
		"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"upgrade-test"}}]},
		"scopeLogs":[{"logRecords":[{"timeUnixNano":"'"$now"'","severityNumber":9,"body":{"stringValue":"'"$1"'"}}]}]}]}'
}

has_log() { api POST /api/logs/search '{}' | grep -q "$1"; }

expect_log() { # BODY
	for _ in $(seq 1 30); do
		if has_log "$1"; then ok "log '$1' is searchable"; return; fi
		sleep 1
	done
	fail "log '$1' is not searchable"
}

# Reads mask a credential but keep its last 4 characters, so a value this version can't decrypt ends differently.
channel_intact() {
	api GET /api/notification-channels | WEBHOOK="$WEBHOOK" python3 -c '
import json, os, sys
c = [c for c in json.load(sys.stdin)["channels"] if c["name"] == "ops"]
sys.exit(0 if c and c[0]["webhookUrl"].endswith(os.environ["WEBHOOK"][-4:]) else 1)'
}

check_account_and_project() {
	sign_in login || fail "the admin account can't sign in"
	ok "the admin account signs in"
	api GET /api/projects | grep -q '"payments"' || fail "the project is gone"
	ok "the project is there"
}

backup() {
	mkdir -p "$WORK/backup"
	compose stop >/dev/null 2>&1
	for v in clickhouse-data redis-data identity-data; do
		docker run --rm -v "${PROJECT}_$v:/data:ro" -v "$WORK/backup:/backup" alpine tar -czf "/backup/$v.tar.gz" -C /data .
	done
	cp -R "$WORK/stack" "$WORK/backup/stack"
}

restore() {
	compose down --remove-orphans >/dev/null 2>&1
	for v in clickhouse-data redis-data identity-data; do
		docker run --rm -v "${PROJECT}_$v:/data" -v "$WORK/backup:/backup:ro" alpine \
			sh -c "find /data -mindepth 1 -delete && tar -xzf /backup/$v.tar.gz -C /data"
	done
}

trap cleanup EXIT
if docker volume ls -q | grep -q "^${PROJECT}_"; then
	docker compose -p "$PROJECT" down -v --remove-orphans >/dev/null 2>&1 || true
fi

if [ "$FROM" = local ] || [ "$TO" = local ]; then
	log "Building the working tree"
	for image in "api Flare.Api" "ingest Flare.Ingest" "alert-worker Flare.AlertWorker"; do
		read -r name dir <<<"$image"
		docker build -q -f "$ROOT/src/$dir/Dockerfile" -t "flare-upgrade-test/flare-$name:local" "$ROOT"
	done
fi

log "Start $FROM and put data in it"
use_version "$FROM"
cat > "$WORK/stack/.env" <<ENV
CLICKHOUSE_HTTP_PORT=18123
FLARE_API_PORT=18080
FLARE_INGEST_GRPC_PORT=14317
FLARE_INGEST_HTTP_PORT=14318
FLARE_DASHBOARD_PORT=17777
ENV
start || fail "$FROM did not start"
sign_in bootstrap || fail "bootstrap"
api PUT /api/settings/auth '{"enabled":true,"localEnabled":true}' >/dev/null
api POST /api/projects '{"name":"payments","description":"","servicePatterns":["upgrade-*"]}' >/dev/null
api POST /api/notification-channels '{"name":"ops","type":"Webhook","webhookUrl":"'"$WEBHOOK"'"}' >/dev/null
send_log before-upgrade
expect_log before-upgrade
channel_intact || fail "the channel's webhook URL doesn't read back on $FROM"
ok "account, project and channel created"

log "Back up"
backup
ok "$(du -sh "$WORK/backup" | cut -f1) in three volumes"

log "Upgrade to $TO"
use_version "$TO"
start || fail "$TO did not start"
check_account_and_project
expect_log before-upgrade
channel_intact || fail "the channel's webhook URL is lost"
ok "the channel's webhook URL is readable"
send_log after-upgrade
expect_log after-upgrade
# Credentials written before encryption existed are encrypted shortly after the first start.
sleep 5

log "Roll back in place to $FROM (old images, upgraded data)"
use_version "$FROM"
if start; then
	check_account_and_project
	expect_log before-upgrade
	expect_log after-upgrade
	send_log after-in-place-rollback
	expect_log after-in-place-rollback
	if channel_intact; then
		ok "the channel's webhook URL is readable"
	else
		echo "  LOST  the channel's webhook URL: $FROM can't read credentials that $TO stored"
		SOFT_FAILURES=1
	fi
else
	echo "  LOST  $FROM does not start on data that $TO upgraded"
	SOFT_FAILURES=1
fi

log "Roll back by restoring the backup"
restore
start || fail "$FROM did not start on the restored backup"
check_account_and_project
expect_log before-upgrade
if has_log after-upgrade; then fail "the restored data contains a log sent after the backup"; fi
ok "nothing from after the backup"
channel_intact || fail "the channel's webhook URL is lost"
ok "the channel's webhook URL is readable"
send_log after-restore
expect_log after-restore

log "Passed: $FROM -> $TO, and back by restoring the backup"
if [ "$SOFT_FAILURES" -eq 0 ]; then
	echo "Rolling back in place also works."
else
	echo "Rolling back in place does NOT keep everything, see LOST above. Say so in the upgrade guide's version notes."
fi
