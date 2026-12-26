#!/usr/bin/env bash
#
# Moves the database volume to the PostgreSQL major version named in compose.yaml. 'instance.sh up' and 'dev.sh'
# run it; on an up-to-date or missing volume it does nothing.
#
#   scripts/postgres-upgrade.sh                upgrade if needed; prints 'upgraded' when it did
#   scripts/postgres-upgrade.sh drop-old --yes delete the previous version's data once you trust the new one
#
# It stops the site, dumps the old database to backups/, restores into a new directory of the same volume, compares
# the data of both, and only then switches. The old data directory is renamed, never changed or deleted. If anything
# fails, the half-built copy is removed, the containers it stopped start again on the old data and it exits 1.
#

set -euo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
LOG_TAG=postgres-upgrade
cd "$ROOT"

detect_engine
ensure_env

VOLUME="${PLAYGROUND_DB_VOLUME:-${PROJECT}_postgres-data}"
DATA=/var/lib/postgresql
IMAGE="$(awk '$1 == "image:" && $2 ~ /postgres:[0-9]+/ { print $2; exit }' "$ROOT/compose.yaml")"
[[ "$IMAGE" =~ postgres:([0-9]+) ]] || die "compose.yaml names no postgres image with a major version."
TARGET_MAJOR="${BASH_REMATCH[1]}"
STAGING="upgrade-${TARGET_MAJOR}"
OLD="${PROJECT}-postgres-old"
NEW="${PROJECT}-postgres-new"
WAIT="${PLAYGROUND_UPGRADE_WAIT:-300}"
STOP_WAIT=120

DB_USER="$(env_value POSTGRES_USER playground)"
DB_NAME="$(env_value POSTGRES_DB playground)"
POSTGRES_PASSWORD="$(env_value POSTGRES_PASSWORD playground)"
export POSTGRES_PASSWORD
export PGPASSWORD="$POSTGRES_PASSWORD"

stopped=()
switched=0
building=0
file=""

in_volume() {
    "$ENGINE" run --rm --network none --entrypoint sh -v "$VOLUME:$DATA" "$IMAGE" -euc "$1" sh "${@:2}"
}

have_image() {
    "$ENGINE" image inspect "$1" >/dev/null 2>&1 || "$ENGINE" pull -q "$1" >/dev/null
}

drop_servers() {
    local name
    for name in "$NEW" "$OLD"; do
        "$ENGINE" inspect "$name" >/dev/null 2>&1 || continue
        "$ENGINE" stop -t "$STOP_WAIT" "$name" >/dev/null 2>&1 || true
        "$ENGINE" rm -f "$name" >/dev/null 2>&1 || true
    done
}

finish() {
    local code=$? id
    trap - EXIT
    drop_servers
    if (( building )); then
        in_volume 'rm -rf "$1/$2"' "$DATA" "$STAGING" || true
        rm -f "$file"
    fi
    if (( code != 0 && ! switched )); then
        for id in ${stopped[@]+"${stopped[@]}"}; do
            detached "$ENGINE" start "$id" >/dev/null || warn "could not start ${id} again."
        done
        warn "the upgrade to PostgreSQL ${TARGET_MAJOR} did not happen; the old data is unchanged."
    fi
    exit "$code"
}

wait_for() {
    local name="$1" port="$2" deadline=$(( SECONDS + WAIT ))
    while (( SECONDS < deadline )); do
        "$ENGINE" exec "$name" pg_isready -q -h 127.0.0.1 -p "$port" -U "$DB_USER" -d "$DB_NAME" && return 0
        if [[ "$("$ENGINE" inspect -f '{{.State.Running}}' "$name")" != true ]]; then break; fi
        sleep 1
    done
    "$ENGINE" logs --tail 40 "$name" >&2 || true
    die "${name} did not become ready."
}

stop_cleanly() {
    "$ENGINE" stop -t "$STOP_WAIT" "$1" >/dev/null
    [[ "$("$ENGINE" inspect -f '{{.State.ExitCode}}' "$1")" == 0 ]] || die "$1 did not shut down cleanly."
}

fingerprint() {
    "$ENGINE" exec -e PGPASSWORD "$NEW" pg_dump -h 127.0.0.1 -p "$1" -U "$DB_USER" -d "$DB_NAME" \
        --no-owner --restrict-key=compare | sed '/^-- Dumped /d' | sha256sum | awk '{ print $1 }'
}

switch_over() {
    in_volume '
        cd "$1"
        for old in [0-9]*; do
            [ -e "$old/docker/PG_VERSION" ] || continue
            [ "$old" = "$2" ] || mv "$old" "retired-$old-$(date -u +%Y%m%dT%H%M%SZ)"
        done
        mv "$3" "$2"
        rm "$2/verified"
        sync' "$DATA" "$TARGET_MAJOR" "$STAGING"
    switched=1
}

"$ENGINE" volume inspect "$VOLUME" >/dev/null 2>&1 || exit 0
have_image "$IMAGE" || die "could not get ${IMAGE}."

if [[ "${1:-}" == drop-old ]]; then
    [[ "${2:-}" == --yes ]] || die "this deletes the previous version's data. Run '$0 drop-old --yes' if you mean it."
    in_volume 'cd "$1"; test -e "$2/docker/PG_VERSION"; for old in retired-*; do [ -d "$old" ] || continue; rm -rf "$old"; echo "deleted $old" >&2; done' "$DATA" "$TARGET_MAJOR"
    exit 0
fi

trap finish EXIT
drop_servers

state="$(in_volume '
    cd "$1"
    [ -e "$2/verified" ] && echo verified
    for version in [0-9]*; do [ -e "$version/docker/PG_VERSION" ] && echo "$version"; done
    true' "$DATA" "$STAGING")"

if [[ "$state" == verified* ]]; then
    log "finishing the switch to PostgreSQL ${TARGET_MAJOR} that was interrupted"
else
    [[ -n "$state" && "$state" != "$TARGET_MAJOR" ]] || exit 0
    [[ "$state" != *$'\n'* ]] || die "the volume ${VOLUME} holds several live versions (${state//$'\n'/, }). Rename all but the right one to retired-<version> and run this again."
    (( state < TARGET_MAJOR )) || die "the volume ${VOLUME} is PostgreSQL ${state}, newer than ${IMAGE}. PostgreSQL cannot go back; use the newer image."

    old_image="${IMAGE/postgres:$TARGET_MAJOR/postgres:$state}"
    have_image "$old_image" || die "could not get ${old_image}."
    mkdir -p "$ROOT/backups"
    in_volume 'rm -rf "$1/$2"' "$DATA" "$STAGING"
    read -r used free < <(in_volume 'echo "$(du -sk "$1/$2/docker" | cut -f1) $(df -Pk "$1" | awk "NR == 2 { print \$4 }")"' "$DATA" "$state")
    needed=$(( used * 2 + 262144 ))
    host_free="$(df -Pk "$ROOT/backups" | awk 'NR == 2 { print $4 }')"
    (( free >= needed && host_free >= needed )) || die "not enough disk space: ${needed} KiB needed, ${free} KiB free for the volume and ${host_free} KiB for backups/."
fi

for service in web postgres; do
    id="$(compose_container "$service")"
    if [[ -n "$id" ]] && running "$id"; then
        log "stopping ${service}"
        stopped+=("$id")
        "$ENGINE" stop -t "$STOP_WAIT" "$id" >/dev/null
    fi
done
[[ -z "$("$ENGINE" ps -q --filter "volume=$VOLUME")" ]] || die "another running container uses the volume ${VOLUME}."

if [[ "$state" != verified* ]]; then
    log "moving the database from PostgreSQL ${state} to ${TARGET_MAJOR}"
    building=1
    detached "$ENGINE" run -d --name "$OLD" --network none -v "$VOLUME:$DATA" "$old_image" \
        postgres -c listen_addresses=127.0.0.1 -c port=5432 -c default_transaction_read_only=on >/dev/null
    wait_for "$OLD" 5432
    detached "$ENGINE" run -d --name "$NEW" --network "container:$OLD" -v "$VOLUME:$DATA" \
        -e PGDATA="$DATA/$STAGING/docker" -e POSTGRES_USER="$DB_USER" -e POSTGRES_DB="$DB_NAME" -e POSTGRES_PASSWORD \
        "$IMAGE" postgres -c listen_addresses=127.0.0.1 -c port=5433 >/dev/null
    wait_for "$NEW" 5433

    umask 077
    file="$ROOT/backups/playground-postgres${state}-$(date -u +%Y%m%dT%H%M%SZ).dump"
    "$ENGINE" exec -e PGPASSWORD "$NEW" pg_dump -h 127.0.0.1 -p 5432 -U "$DB_USER" -d "$DB_NAME" --format=custom >"$file"
    [[ -s "$file" ]] || die "the dump is empty."
    "$ENGINE" exec -i -e PGPASSWORD "$NEW" pg_restore -h 127.0.0.1 -p 5433 -U "$DB_USER" -d "$DB_NAME" \
        --no-owner --exit-on-error --single-transaction <"$file"
    "$ENGINE" exec -e PGPASSWORD "$NEW" psql -qX -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5433 -U "$DB_USER" -d "$DB_NAME" -c 'ANALYZE'

    log "comparing old and new"
    before="$(fingerprint 5432)"
    after="$(fingerprint 5433)"
    [[ -n "$before" && "$before" == "$after" ]] || die "the restored database differs from the original."
    stop_cleanly "$NEW"
    stop_cleanly "$OLD"
    in_volume 'touch "$1/$2/verified"; sync' "$DATA" "$STAGING"
    building=0
    log "the dump of the old database is ${file}"
fi

switch_over
log "the database is on PostgreSQL ${TARGET_MAJOR}. The old data stays in the volume until '$0 drop-old --yes'."
printf 'upgraded\n'
