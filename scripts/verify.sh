#!/usr/bin/env bash
set -euo pipefail

report_dir=${1:-}
if [[ -z "$report_dir" ]]; then
    report_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-verification.XXXXXX")
fi
mkdir -p "$report_dir"
report_dir=$(cd "$report_dir" && pwd)
cd "$(dirname "${BASH_SOURCE[0]}")/.."

printf 'Отчёт: %s\n' "$report_dir"
trap 'printf "%s\n" "$?" > "$report_dir/exit_code"' EXIT
git rev-parse HEAD > "$report_dir/checked_commit"
if [[ -n $(git status --porcelain) ]]; then
    printf 'working-tree\n' > "$report_dir/source_state"
else
    printf 'clean\n' > "$report_dir/source_state"
fi

verify_stand() (
    export VOLT_JWT_KEY
    VOLT_JWT_KEY=$(openssl rand -hex 32)
    export VOLT_SECRET_ENCRYPTION_KEY
    VOLT_SECRET_ENCRYPTION_KEY=$(openssl rand -base64 32)
    export VOLT_API_PORT=0 VOLT_FRONTEND_PORT=0 VOLT_POSTGRES_PORT=0
    export COMPOSE_ANSI=never COMPOSE_PROGRESS=plain
    local project_id
    project_id="volt-verify-$(openssl rand -hex 6)"
    local compose=(docker compose --ansi never --progress plain -p "$project_id" -f src/compose.yaml)
    trap '"${compose[@]}" down --volumes' EXIT

    "${compose[@]}" up --build --detach
    local api_url front_url health page status
    api_url="http://$("${compose[@]}" port backend 8080)"
    front_url="http://$("${compose[@]}" port frontend 80)"
    if ! health=$(wait_for_http "$api_url/health"); then
        "${compose[@]}" logs --tail 40 backend
        return 1
    fi
    if [[ "$health" != *'"status":"ok"'* || "$health" != *'"service":"volt-api"'* ]]; then
        printf 'FAIL /health returned an unexpected response\n' >&2
        return 1
    fi
    printf 'PASS backend /health\n'

    if ! page=$(wait_for_http "$front_url/"); then
        "${compose[@]}" logs --tail 40 frontend
        return 1
    fi
    status=$(curl --noproxy '*' --silent --show-error --max-time 5 -o /dev/null -w '%{http_code}' "$front_url/api/users/me")
    if [[ "$page" != *'id="root"'* || "$status" != 401 ]]; then
        printf 'FAIL frontend or nginx API routing (profile status: %s)\n' "$status" >&2
        return 1
    fi
    printf 'PASS frontend serves Volt and forwards /api to the backend\n'
    "${compose[@]}" images backend frontend postgres

    # A healthy stand with an injected JWT key cannot detect an embedded fallback.
    local backend_image startup
    backend_image=$(docker inspect --format '{{.Image}}' "$("${compose[@]}" ps -q backend)")
    if startup=$(docker run --rm --network none --ulimit core=0 "$backend_image" 2>&1); then
        printf 'FAIL backend started without a runtime JWT signing key\n' >&2
        return 1
    fi
    if [[ "$startup" != *'Задайте ключ подписи JWT'* ]]; then
        printf 'FAIL backend did not report a missing JWT signing key\n' >&2
        return 1
    fi
    printf 'PASS built backend refuses to start without a runtime JWT signing key\n'
)

wait_for_http() {
    curl --noproxy '*' --fail --silent --show-error --retry 20 --retry-all-errors \
        --retry-delay 1 --max-time 3 --retry-max-time 30 "$1"
}

verify() {
    printf 'checked_commit=%s\n' "$(cat "$report_dir/checked_commit")"
    printf 'source_state=%s\n' "$(cat "$report_dir/source_state")"
    dotnet --version
    docker compose version
    verify_stand
    dotnet run --configuration Release --project src/backend/tests/s06/Volt.S06.Checks.csproj -p:EnableProjectDataOnBuild=false
    dotnet run --configuration Release --project src/backend/tests/s07/Volt.S07.Checks.csproj -p:EnableProjectDataOnBuild=false
    printf 'PASS S08 verification completed\n'
}

verify 2>&1 | tee "$report_dir/verification.log"
