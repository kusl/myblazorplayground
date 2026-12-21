#!/usr/bin/env bash
#
# The whole site in containers behind a Cloudflare quick tunnel. Needs podman (or docker), no .NET SDK.
#
#   scripts/instance.sh up [--no-build] [--no-pull] [--new-url]
#                                                      pull newer images, build, start, open the tunnel, print the URL
#   scripts/instance.sh url                            print the current public URL
#   scripts/instance.sh setup-code                     print the one-time code for /setup
#   scripts/instance.sh status                         what is running and whether it answers (exit 1 if not)
#   scripts/instance.sh logs [web|postgres|tunnel] [-f]
#   scripts/instance.sh backup                         dump the database to backups/
#   scripts/instance.sh restore <file>                 restore a dump (replaces everything)
#   scripts/instance.sh down                           stop everything, keep the data
#   scripts/instance.sh reset --yes                    stop everything and delete the data
#   scripts/instance.sh schedule                       run 'up' after every boot and daily (systemd user timer)
#   scripts/instance.sh unschedule                     remove that timer
#
# 'up' asks the registries for newer base, postgres and cloudflared images (a manifest check, no download when
# nothing changed) and recreates the containers when an image, compose.yaml or .env changed, or when the site is
# running but not answering. A quick tunnel's URL changes whenever the tunnel restarts, which 'up' does only with
# --new-url, when it is not running, when cloudflared changed or when Cloudflare reports the tunnel as gone.
#

set -euo pipefail
source "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
LOG_TAG=instance
cd "$ROOT"

SELF="$ROOT/scripts/instance.sh"
TUNNEL_CONTAINER="${PLAYGROUND_TUNNEL_CONTAINER:-myblazorplayground-tunnel}"
CLOUDFLARED_IMAGE="${CLOUDFLARED_IMAGE:-docker.io/cloudflare/cloudflared:latest}"
URL_WAIT="${PLAYGROUND_URL_WAIT:-120}"
READY_WAIT="${PLAYGROUND_READY_WAIT:-300}"
STUCK_WAIT="${PLAYGROUND_STUCK_WAIT:-60}"
TUNNEL_METRICS="${PLAYGROUND_TUNNEL_METRICS:-127.0.0.1:20290}"
LOCK_WAIT="${PLAYGROUND_LOCK_WAIT:-1800}"
UNIT="myblazorplayground-instance"
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
STATE_DIR="${XDG_STATE_HOME:-$HOME/.local/state}/$PROJECT"
CONFIG_STAMP="$STATE_DIR/compose.sha256"

usage() {
    awk 'NR > 1 && /^#/ { sub(/^# ?/, ""); print; next } NR > 1 { exit }' "$SELF"
}

command="${1:-up}"
[[ $# -gt 0 ]] && shift

case "$command" in
    up | down | reset | restore)
        if [[ -z "${PLAYGROUND_INSTANCE_LOCKED:-}" ]] && command -v flock >/dev/null 2>&1; then
            export PLAYGROUND_INSTANCE_LOCKED=1
            flock -n "$SELF" true || log "waiting for another instance.sh run to finish"
            exec flock -o -w "$LOCK_WAIT" "$SELF" bash "$SELF" "$command" "$@"
        fi
        ;;
esac

detect_engine
ensure_env
WEB_PORT="$(env_value PLAYGROUND_WEB_PORT 8090)"
TARGET="http://127.0.0.1:${WEB_PORT}"

own_scope() {
    if [[ -z "${OWN_SCOPE:-}" ]]; then
        OWN_SCOPE=0
        if [[ "$ENGINE" == podman ]] && command -v systemd-run >/dev/null 2>&1 \
            && systemctl --user show-environment >/dev/null 2>&1; then
            OWN_SCOPE=1
        fi
    fi
    (( OWN_SCOPE ))
}

detached() {
    if own_scope; then
        systemd-run --user --scope --quiet --collect -- "$@"
    else
        "$@"
    fi
}

image_id() {
    "$ENGINE" image inspect -f '{{.Id}}' "$1" 2>/dev/null || true
}

container_image_id() {
    "$ENGINE" inspect -f '{{.Image}}' "$1" 2>/dev/null || true
}

base_images() {
    awk 'toupper($1) == "FROM" {
            image = ""
            for (i = 2; i <= NF; i++) if ($i !~ /^--/) { image = $i; break }
            if (image != "" && !(image in stages)) print image
            if (NF >= 4 && toupper($(NF - 1)) == "AS") stages[$NF] = 1
        }' "$ROOT/Containerfile"
}

pull_images() {
    local image
    log "checking the registries for newer images"
    for image in $(base_images) "$CLOUDFLARED_IMAGE"; do
        "$ENGINE" pull -q "$image" >/dev/null || warn "could not check ${image}; keeping the local copy."
    done
    "${COMPOSE[@]}" pull postgres >/dev/null || warn "could not check the postgres image; keeping the local copy."
}

compose_container() {
    "$ENGINE" ps -aq \
        --filter "label=com.docker.compose.project=${PROJECT}" \
        --filter "label=com.docker.compose.service=$1" | awk 'NR == 1'
}

outdated_services() {
    local service id ref
    for service in postgres web; do
        id="$(compose_container "$service")"
        [[ -n "$id" ]] || continue
        ref="$("$ENGINE" inspect -f '{{.Config.Image}}' "$id" 2>/dev/null || true)"
        [[ -n "$ref" && "$(container_image_id "$id")" == "$(image_id "$ref")" ]] || printf '%s\n' "$service"
    done
}

running() {
    [[ "$("$ENGINE" inspect -f '{{.State.Running}}' "$1" 2>/dev/null || true)" == "true" ]]
}

config_hash() {
    cat "$ROOT/compose.yaml" "$ROOT/.env" | sha256sum | awk '{ print $1 }'
}

config_changed() {
    [[ "$(cat "$CONFIG_STAMP" 2>/dev/null || true)" != "$(config_hash)" ]]
}

web_stuck() {
    local id deadline=$(( SECONDS + STUCK_WAIT ))
    id="$(compose_container web)"
    [[ -n "$id" ]] && running "$id" || return 1
    while (( SECONDS < deadline )); do
        http_ok "${TARGET}/health/ready" && return 1
        sleep 3
    done
    return 0
}

remove_services() {
    local service id ids=()
    for service in web postgres; do
        id="$(compose_container "$service")"
        [[ -n "$id" ]] && ids+=("$id")
    done
    (( ${#ids[@]} )) || return 0
    "$ENGINE" stop -t 30 "${ids[@]}" >/dev/null 2>&1 || true
    "$ENGINE" rm -f "${ids[@]}" >/dev/null
}

start_services() {
    local reason="$1" service id present=0 missing=0
    for service in postgres web; do
        if [[ -n "$(compose_container "$service")" ]]; then present=1; else missing=1; fi
    done
    if [[ -z "$reason" ]] && (( present )); then
        if (( missing )); then
            reason="a container is missing"
        elif config_changed; then
            reason="compose.yaml or .env changed"
        fi
    fi
    if [[ -n "$reason" ]]; then
        log "recreating postgres and web (${reason})"
        remove_services
        detached "${COMPOSE[@]}" up -d postgres web
    elif (( missing )); then
        log "creating postgres and web"
        detached "${COMPOSE[@]}" up -d postgres web
    else
        log "starting postgres and web"
        for service in postgres web; do
            id="$(compose_container "$service")"
            running "$id" || detached "$ENGINE" start "$id" >/dev/null
        done
    fi
    mkdir -p "$STATE_DIR"
    config_hash >"$CONFIG_STAMP"
}

tunnel_url() {
    "$ENGINE" logs "$TUNNEL_CONTAINER" 2>&1 | grep -oE 'https://[A-Za-z0-9.-]+\.trycloudflare\.com' | tail -n 1 || true
}

tunnel_running() {
    running "$TUNNEL_CONTAINER"
}

tunnel_outdated() {
    [[ "$(container_image_id "$TUNNEL_CONTAINER")" != "$(image_id "$CLOUDFLARED_IMAGE")" ]]
}

public_status() {
    local url="$1" code attempt
    for attempt in 1 2 3; do
        code="$(http_status "${url}/health/ready")"
        [[ "$code" == 530 || "$code" == 502 ]] || break
        (( attempt < 3 )) && sleep 5
    done
    printf '%s\n' "$code"
}

tunnel_connected() {
    [[ "$(http_status "http://${TUNNEL_METRICS}/ready")" != 503 ]]
}

tunnel_gone() {
    local url code
    tunnel_running || return 1
    url="$(tunnel_url)"
    [[ -n "$url" ]] || return 0
    tunnel_connected || { warn "cloudflared has no connection to Cloudflare; opening a new tunnel."; return 0; }
    code="$(public_status "$url")"
    case "$code" in
        530 | 502) warn "Cloudflare answers ${code} for ${url}: the tunnel is gone; opening a new one."; return 0 ;;
        000) warn "could not reach ${url} from here; keeping the tunnel." ;;
    esac
    return 1
}

wait_ready() {
    local deadline=$(( SECONDS + READY_WAIT ))
    while (( SECONDS < deadline )); do
        http_ok "${TARGET}/health/ready" && return 0
        sleep 3
    done
    return 1
}

start_tunnel() {
    local fresh="$1"
    if (( fresh )) || ! tunnel_running || tunnel_outdated; then
        "$ENGINE" rm -f "$TUNNEL_CONTAINER" >/dev/null 2>&1 || true
        log "opening a quick tunnel to ${TARGET}"
        detached "$ENGINE" run -d --name "$TUNNEL_CONTAINER" --network host --restart unless-stopped \
            "$CLOUDFLARED_IMAGE" tunnel --no-autoupdate --metrics "$TUNNEL_METRICS" --url "$TARGET" >/dev/null
    fi
    local deadline=$(( SECONDS + URL_WAIT )) url=""
    while (( SECONDS < deadline )); do
        url="$(tunnel_url)"
        [[ -n "$url" ]] && break
        tunnel_running || { "$ENGINE" logs "$TUNNEL_CONTAINER" >&2 || true; die "cloudflared stopped before announcing a URL."; }
        sleep 2
    done
    [[ -n "$url" ]] || die "no tunnel URL after ${URL_WAIT}s (see: $SELF logs tunnel)."
    printf '%s\n' "$url"
}

setup_code() {
    "${COMPOSE[@]}" logs web 2>&1 | grep -oE 'SETUP CODE: [A-Z0-9-]+' | tail -n 1 | sed 's/SETUP CODE: //' || true
}

scheduled() {
    [[ -f "$UNIT_DIR/$UNIT.timer" ]]
}

service_unit() {
    cat <<UNIT
[Unit]
Description=my blazor playground: pull newer images, rebuild and keep the site up

[Service]
Type=oneshot
WorkingDirectory=${ROOT}
Environment=CONTAINER_ENGINE=${ENGINE}
ExecStart=/usr/bin/env bash "${SELF}" up
TimeoutStartSec=30min
KillMode=process
UNIT
}

timer_unit() {
    cat <<UNIT
[Unit]
Description=Run ${UNIT}.service after boot and every night

[Timer]
OnBootSec=2min
OnCalendar=*-*-* 04:30:00
Persistent=true

[Install]
WantedBy=timers.target
UNIT
}

warn_if_unit_stale() {
    scheduled || return 0
    [[ "$(cat "$UNIT_DIR/$UNIT.service" 2>/dev/null || true)" == "$(service_unit)" \
        && "$(cat "$UNIT_DIR/$UNIT.timer")" == "$(timer_unit)" ]] \
        || warn "the installed timer is from an older instance.sh; run '$SELF schedule' to replace it."
    return 0
}

warn_if_scheduled() {
    scheduled && warn "the timer from '$SELF schedule' starts the site again; run '$SELF unschedule' to stop that."
    return 0
}

case "$command" in
    up)
        build=1
        pull=1
        fresh=0
        for arg in "$@"; do
            case "$arg" in
                --no-build) build=0 ;;
                --no-pull) pull=0 ;;
                --new-url) fresh=1 ;;
                *) die "unknown flag '$arg' (try --help)." ;;
            esac
        done
        (( pull )) && pull_images
        if (( build )); then
            if git -C "$ROOT" rev-parse HEAD >/dev/null 2>&1; then
                SOURCE_REVISION="$(git -C "$ROOT" rev-parse HEAD)"
                export SOURCE_REVISION
            fi
            log "building the web image"
            if [[ "$ENGINE" == podman ]]; then export BUILDAH_FORMAT=docker; fi
            "${COMPOSE[@]}" build web
        fi
        reason=""
        outdated="$(outdated_services | paste -sd ' ' -)"
        if [[ -n "$outdated" ]]; then
            reason="newer image for: ${outdated}"
        elif web_stuck; then
            reason="web is running but ${TARGET} does not answer"
        fi
        start_services "$reason"
        log "waiting for ${TARGET}/health/ready"
        wait_ready || { "${COMPOSE[@]}" logs --tail 60 web >&2 || true; die "the site did not become ready in ${READY_WAIT}s."; }
        (( fresh )) || ! tunnel_gone || fresh=1
        url="$(start_tunnel "$fresh")"
        code="$(setup_code)"
        cat >&2 <<BANNER

  my blazor playground is up.

  Public URL:  ${url}
  Local URL:   ${TARGET}
$( [[ -n "$code" ]] && printf '  Setup code:  %s  (open %s/setup to create the first administrator)\n' "$code" "$url" )

  The quick tunnel URL changes when the tunnel restarts. '$SELF url' prints the current one.

BANNER
        warn_if_unit_stale
        printf '%s\n' "$url"
        ;;
    url)
        url="$(tunnel_url)"
        [[ -n "$url" ]] || die "no tunnel is running (try: $SELF up --no-build)."
        printf '%s\n' "$url"
        ;;
    setup-code)
        code="$(setup_code)"
        [[ -n "$code" ]] || die "no setup code in the log: setup is done, or the site has not started."
        printf '%s\n' "$code"
        ;;
    status)
        healthy=1
        "${COMPOSE[@]}" ps
        "$ENGINE" ps --filter "name=${TUNNEL_CONTAINER}"
        if http_ok "${TARGET}/health/ready"; then
            log "site: ready at ${TARGET}"
        else
            healthy=0
            warn "site: not answering at ${TARGET}"
        fi
        url="$(tunnel_url)"
        if ! tunnel_running || [[ -z "$url" ]]; then
            healthy=0
            warn "tunnel: not running"
        elif ! tunnel_connected; then
            healthy=0
            warn "tunnel: ${url} (cloudflared has no connection to Cloudflare)"
        else
            code="$(public_status "$url")"
            case "$code" in
                2??) log "tunnel: ${url} (answering)" ;;
                000) warn "tunnel: ${url} (could not reach it from here)" ;;
                *) healthy=0; warn "tunnel: ${url} (HTTP ${code})" ;;
            esac
        fi
        if scheduled && command -v systemctl >/dev/null 2>&1; then
            systemctl --user list-timers --all "$UNIT.timer" --no-pager || true
            systemctl --user is-failed --quiet "$UNIT.service" \
                && warn "the last timer run failed: journalctl --user -u ${UNIT}.service -n 50"
        fi
        warn_if_unit_stale
        (( healthy )) || { warn "not healthy; '$SELF up --no-build --no-pull' repairs it."; exit 1; }
        ;;
    logs)
        what="${1:-web}"
        shift || true
        case "$what" in
            web | postgres) "${COMPOSE[@]}" logs "$@" "$what" ;;
            tunnel) "$ENGINE" logs "$@" "$TUNNEL_CONTAINER" ;;
            *) die "logs takes web, postgres or tunnel." ;;
        esac
        ;;
    backup)
        mkdir -p "$ROOT/backups"
        file="$ROOT/backups/playground-$(date -u +%Y%m%dT%H%M%SZ).dump"
        user="$(env_value POSTGRES_USER playground)"
        db="$(env_value POSTGRES_DB playground)"
        "${COMPOSE[@]}" exec -T postgres pg_dump -U "$user" -d "$db" --format=custom >"$file"
        [[ -s "$file" ]] || { rm -f "$file"; die "the dump is empty."; }
        log "wrote ${file}"
        ;;
    restore)
        file="${1:-}"
        [[ -f "$file" ]] || die "restore needs a dump file made by '$SELF backup'."
        user="$(env_value POSTGRES_USER playground)"
        db="$(env_value POSTGRES_DB playground)"
        "${COMPOSE[@]}" stop web
        "${COMPOSE[@]}" exec -T postgres pg_restore -U "$user" -d "$db" --clean --if-exists --no-owner <"$file"
        detached "${COMPOSE[@]}" start web
        log "restored ${file}"
        ;;
    down)
        "$ENGINE" rm -f "$TUNNEL_CONTAINER" >/dev/null 2>&1 || true
        "${COMPOSE[@]}" down
        warn_if_scheduled
        ;;
    reset)
        [[ "${1:-}" == "--yes" ]] || die "reset deletes the database. Run '$SELF reset --yes' if you mean it."
        "$ENGINE" rm -f "$TUNNEL_CONTAINER" >/dev/null 2>&1 || true
        "${COMPOSE[@]}" down -v
        warn_if_scheduled
        ;;
    schedule)
        require systemctl
        mkdir -p "$UNIT_DIR"
        service_unit >"$UNIT_DIR/$UNIT.service"
        timer_unit >"$UNIT_DIR/$UNIT.timer"
        systemctl --user daemon-reload
        systemctl --user enable --now "$UNIT.timer"
        systemctl --user reset-failed "$UNIT.service" >/dev/null 2>&1 || true
        log "scheduled: after boot and at 04:30 daily. Runs: journalctl --user -u ${UNIT}.service"
        if [[ "$(loginctl show-user "$(id -un)" --property=Linger --value 2>/dev/null || true)" != "yes" ]]; then
            warn "lingering is off, so the timer only runs while you are logged in: sudo loginctl enable-linger $(id -un)"
        fi
        ;;
    unschedule)
        require systemctl
        systemctl --user disable --now "$UNIT.timer" >/dev/null 2>&1 || true
        rm -f "$UNIT_DIR/$UNIT.timer" "$UNIT_DIR/$UNIT.service"
        systemctl --user daemon-reload
        log "the timer is gone; the site keeps running."
        ;;
    -h | --help | help)
        usage
        ;;
    *)
        die "unknown command '$command' (try --help)."
        ;;
esac
