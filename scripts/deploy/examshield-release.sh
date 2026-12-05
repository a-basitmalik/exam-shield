#!/usr/bin/env bash
# Runs on the ExamShield host. A versioned publish is staged and checked before activation.
set -euo pipefail
umask 077

mode="${1:?Specify prepare, stage, or activate}"
release="${2:?Specify a release identifier}"
[[ "$release" =~ ^[0-9a-zA-Z][0-9a-zA-Z-]{3,50}$ ]]
base=/opt/examshield-releases
build="$base/$release"
active=/opt/examshield
data=/var/lib/examshield
database="$data/examshield.db"
unit=examshield.service

initialize() (
    cd "$build/app"
    export ExamShield__DataDir="$1" ASPNETCORE_ENVIRONMENT=Production DOTNET_CLI_TELEMETRY_OPTOUT=1
    runuser -u examshield --preserve-environment -- "$build/app/ExamShield.Web" --initialize-only
    local rows
    rows=$(sqlite3 -readonly "$1/examshield.db" 'SELECT COUNT(*) FROM Staff WHERE Active = 1;')
    [[ "$rows" -ge 3 ]]
)

wait_for_web() {
    local url="$1" status
    for i in $(seq 1 20); do
        status=$(curl -s --max-time 4 -o /dev/null -w '%{http_code}' "$url/api/candidate/me" || true)
        [[ "$status" != 401 ]] || return 0
        sleep 1
    done
    return 1
}

case "$mode" in
    prepare)
        install -d -m 0755 "$base"
        mkdir -m 0755 "$build"
        mkdir -m 0755 "$build/app"
        tar -xzf - -C "$build/app"
        chmod -R a+rX "$build/app"
        test -x "$build/app/ExamShield.Web"
        ;;
    stage)
        stage="$build/staging"
        install -d -m 0700 -o examshield -g examshield "$stage"
        sqlite3 -readonly "$database" ".backup '$stage/examshield.db'"
        chown examshield:examshield "$stage/examshield.db"
        chmod 0600 "$stage/examshield.db"
        initialize "$stage"
        (
            cd "$build/app"
            export ExamShield__DataDir="$stage" ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=http://127.0.0.1:14330
            exec runuser -u examshield --preserve-environment -- "$build/app/ExamShield.Web"
        ) > "$build/staging.log" 2>&1 &
        stage_pid=$!
        trap 'kill "$stage_pid" 2>/dev/null || true; wait "$stage_pid" 2>/dev/null || true' EXIT
        wait_for_web http://127.0.0.1:14330
        curl -fsS http://127.0.0.1:14330/candidate/ | grep -q 'candidate.js?v=14'
        touch "$build/staged"
        printf 'Staged release against a copy of the live database.\n'
        ;;
    activate)
        test -f "$build/staged"
        test -d "$active"
        test ! -e "$build/previous"
        exec 9>"$base/deploy.lock"
        flock -n 9
        active_attempts() { sqlite3 -readonly "$database" 'SELECT COUNT(*) FROM Attempts WHERE Status IN (1, 2, 3, 6);'; }
        [[ "$(active_attempts)" == 0 ]]
        systemctl stop "$unit"
        moved=0
        upgraded=0
        rollback() {
            trap - EXIT
            systemctl stop "$unit" || true
            if [[ "$moved" == 1 ]]; then
                if [[ -L "$active" ]]; then unlink "$active"; fi
                mv "$build/previous" "$active"
            fi
            if [[ "$upgraded" == 1 ]]; then sqlite3 "$database" ".restore '$build/pre-upgrade.db'"; fi
            systemctl start "$unit"
            printf 'Activation failed. Restored the previous ExamShield release.\n' >&2
        }
        trap rollback EXIT
        [[ "$(active_attempts)" == 0 ]]
        sqlite3 -readonly "$database" ".backup '$build/pre-upgrade.db'"
        upgraded=1
        initialize "$data"
        mv "$active" "$build/previous"
        moved=1
        ln -s "$build/app" "$active"
        systemctl start "$unit"
        wait_for_web http://127.0.0.1:4330
        curl -fsS http://127.0.0.1:4330/candidate/ | grep -q 'candidate.js?v=14'
        trap - EXIT
        printf 'Activated %s. ExamShield is serving the updated client.\n' "$release"
        ;;
    *) exit 2 ;;
esac
