#!/usr/bin/env bash
set -euo pipefail

report_dir=${1:-}
if [[ -z "$report_dir" ]]; then
    report_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-dast.XXXXXX")
fi
mkdir -p "$report_dir"
report_dir=$(cd "$report_dir" && pwd)
component_report=${2:-}
if [[ -n "$component_report" ]]; then component_report=$(cd "$component_report" && pwd); fi
cd "$(dirname "${BASH_SOURCE[0]}")/.."

require() {
    command -v "$1" >/dev/null 2>&1 || { printf 'Missing required command: %s\n' "$1" >&2; exit 1; }
}

require curl
require docker
require git
require jq
require openssl
require shasum

printf 'Отчёт: %s\n' "$report_dir"
trap 'printf "%s\n" "$?" > "$report_dir/exit_code"' EXIT
git rev-parse HEAD > "$report_dir/checked_commit"
if [[ -n $(git status --porcelain) ]]; then printf 'working-tree\n' > "$report_dir/source_state"; else printf 'clean\n' > "$report_dir/source_state"; fi
cp dast/scan-scope.md dast/plan-*.json "$report_dir/"
shasum -a 256 scripts/dast-checks.sh dast/plan-*.json src/compose.yaml \
    src/backend/Dockerfile src/backend/api/Program.cs src/frontend/Dockerfile src/frontend/nginx.conf \
    > "$report_dir/input-sha256.txt"
rm -f -- "$report_dir/http-observations.json"
: > "$report_dir/http-observations.ndjson"

temp_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-dast-input.XXXXXX")
project="volt-dast-$(openssl rand -hex 6)"
jwt_key=$(openssl rand -hex 32)
encryption_key=$(openssl rand -base64 32)
zap_key=$(openssl rand -hex 24)
compose=(docker compose --ansi never --progress plain -p "$project" -f src/compose.yaml)
network="${project}_default"
zap_image=${VOLT_ZAP_IMAGE:-zaproxy/zap-stable:2.16.0@sha256:391f66efa53b30de40d4a1c6e28146477263552fc828bc7613c9cd11a2949908}

cleanup() {
    local result=$?
    if [[ -n ${zap_container:-} ]] && ! docker rm -f "$zap_container" >/dev/null; then
        if (( result == 0 )); then result=1; fi
    fi
    local cleanup_failed=0
    "${compose[@]}" down --volumes >/dev/null 2>&1 || cleanup_failed=1
    rm -rf -- "$temp_dir" || cleanup_failed=1
    if (( cleanup_failed )); then
        if (( result == 0 )); then result=1; fi
    fi
    printf '%s\n' "$result" > "$report_dir/exit_code"
    exit "$result"
}
trap cleanup EXIT

if ! docker image inspect "$zap_image" >/dev/null 2>&1; then
    docker pull "$zap_image"
fi

export VOLT_JWT_KEY="$jwt_key" VOLT_SECRET_ENCRYPTION_KEY="$encryption_key" VOLT_API_PORT=0 VOLT_FRONTEND_PORT=0 VOLT_POSTGRES_PORT=0 COMPOSE_ANSI=never COMPOSE_PROGRESS=plain
if [[ -n "$component_report" ]]; then
    [[ $(cat "$component_report/exit_code") == 0 ]]
    cmp "$component_report/checked_commit" "$report_dir/checked_commit"
    override="$temp_dir/images.json"
    printf '{"services":{}}\n' > "$override"
    for service in backend frontend; do
        image=$(jq -er '.Metadata.RepoTags[0]' "$component_report/$service-trivy.json")
        installed=$(docker image inspect --format '{{.Id}} {{.Os}}/{{.Architecture}}' "$image")
        [[ "$installed" == "$(cat "$component_report/$service-image.txt")" ]] || {
            printf 'Component scan image mismatch: %s\n' "$service" >&2
            exit 1
        }
        jq --arg service "$service" --arg image "$image" '.services[$service] = {image:$image}' \
            "$override" > "$override.next"
        mv "$override.next" "$override"
    done
    compose+=(-f "$override")
    "${compose[@]}" up --no-build --detach
else
    "${compose[@]}" up --build --detach
fi
api_url="http://$("${compose[@]}" port backend 8080)"

wait_for_health() {
    local attempt
    for attempt in {1..30}; do
        if curl --noproxy '*' --fail --silent --show-error --max-time 3 "$api_url/health" >/dev/null; then return; fi
        sleep 1
    done
    "${compose[@]}" logs --tail 80 backend >&2
    return 1
}

direct_json() {
    local method=$1 path=$2 token=${3:-} body=${4:-}
    local output="$temp_dir/response.json"
    local args=(--noproxy '*' --silent --show-error --max-time 10 --output "$output" --write-out '%{http_code}' --request "$method")
    [[ -n "$token" ]] && args+=(--header "Authorization: Bearer $token")
    [[ -n "$body" ]] && args+=(--header 'Content-Type: application/json' --data "$body")
    curl "${args[@]}" "$api_url$path"
}

register() {
    local prefix=$1 email status
    email="${prefix}-$(openssl rand -hex 6)@example.test"
    status=$(direct_json POST /api/auth/register '' "$(jq -nc --arg email "$email" --arg name "$prefix" --arg password 'Dast-test-password-2026' '{email:$email,displayName:$name,password:$password}')")
    [[ "$status" == 201 ]] || { printf 'Registration for %s returned HTTP %s\n' "$prefix" "$status" >&2; return 1; }
    jq -er 'select((.token | type == "string" and length > 0) and (.email | type == "string")) | [.token, .email] | join(" ")' "$temp_dir/response.json"
}

wait_for_health
owner=$(register owner)
reader=$(register reader)
outsider=$(register outsider)
read -r owner_token owner_email <<< "$owner"
read -r reader_token reader_email <<< "$reader"
read -r _ outsider_email <<< "$outsider"

status=$(direct_json POST /api/workspaces "$owner_token" '{"name":"DAST workspace"}')
[[ "$status" == 201 ]] || { printf 'Workspace creation returned HTTP %s\n' "$status" >&2; exit 1; }
workspace_id=$(jq -r '.id' "$temp_dir/response.json")
fixture_value="dast-$(openssl rand -hex 16)"
status=$(direct_json POST "/api/workspaces/$workspace_id/secrets" "$owner_token" \
    "$(jq -nc --arg value "$fixture_value" '{name:"DAST secret",description:"Synthetic data",value:$value}')")
[[ "$status" == 201 ]] || { printf 'Secret creation returned HTTP %s\n' "$status" >&2; exit 1; }
secret_id=$(jq -r '.id' "$temp_dir/response.json")
status=$(direct_json POST "/api/secrets/$secret_id/readers" "$owner_token" "$(jq -nc --arg email "$reader_email" '{email:$email}')")
[[ "$status" == 201 ]] || { printf 'Grant creation returned HTTP %s\n' "$status" >&2; exit 1; }

substitute_path() {
    local value=$1
    value=${value//\{workspaceId\}/$workspace_id}
    value=${value//\{secretId\}/$secret_id}
    printf '%s' "$value"
}

substitute_body() {
    jq --arg email "$outsider_email" 'walk(if type == "string" then gsub("\\{outsiderEmail\\}"; $email) else . end)' <<< "$1"
}

zap_api() {
    curl --proxy "$zap_url" --noproxy '' --fail --silent --show-error --max-time 10 \
        --header "X-ZAP-API-Key: $zap_key" "http://zap/$1"
}

start_zap() {
    local phase=$1
    zap_container="volt-zap-${project}-${phase}"
    docker run --pull never --detach --rm --name "$zap_container" --network "$network" -p 127.0.0.1::8090 \
        "$zap_image" zap.sh -daemon -host 0.0.0.0 -port 8090 \
        -config "api.key=$zap_key" -config 'api.addrs.addr.name=.*' \
        -config api.addrs.addr.regex=true -config start.checkForUpdates=false \
        -config start.checkAddonUpdates=false -config start.installAddonUpdates=false >/dev/null
    local address attempt
    address=$(docker port "$zap_container" 8090 | head -n 1)
    zap_url="http://$address"
    for attempt in {1..30}; do
        if zap_api JSON/core/view/version/ 2>/dev/null | jq -e '.version | type == "string"' >/dev/null; then
            return
        fi
        sleep 1
    done
    printf 'ZAP did not expose a working local API (%s)\n' "$phase" >&2
    return 1
}

stop_zap() {
    docker rm -f "$zap_container" >/dev/null
    unset zap_container zap_url
}

send_through_zap() {
    local phase=$1 service=$2 method=$3 path=$4 expected=$5 token=${6:-} body=${7:-}
    local output="$temp_dir/http-body"
    local origin
    case "$service" in
        backend) origin='http://backend:8080' ;;
        frontend) origin='http://frontend:80' ;;
        *) printf 'Unexpected DAST service: %s\n' "$service" >&2; return 1 ;;
    esac
    if [[ "$path" != /* || "$path" == //* || "$path" == *[[:space:]]* ]]; then
        printf 'Invalid DAST path\n' >&2
        return 1
    fi
    local headers="$temp_dir/http-headers"
    local args=(--proxy "$zap_url" --noproxy '' --silent --show-error --max-time 10
        --dump-header "$headers" --output "$output" --write-out '%{http_code}' --request "$method")
    [[ -n "$token" ]] && args+=(--header "Authorization: Bearer $token")
    [[ -n "$body" ]] && args+=(--header 'Content-Type: application/json' --data "$body")
    local actual identity_verified=false fixture_value_verified=false no_store=false
    actual=$(curl "${args[@]}" "$origin$path")
    if [[ "$path" == /api/users/me && "$actual" == 200 && "$expected" == 200 ]]; then
        local expected_email=$owner_email
        if [[ "$phase" == reader ]]; then expected_email=$reader_email; fi
        if jq -e --arg email "$expected_email" '.email == $email' "$output" >/dev/null; then
            identity_verified=true
        fi
    fi
    if [[ "$path" == "/api/secrets/$secret_id" && "$method" == GET && "$actual" == 200 ]]; then
        if jq -e --arg value "$fixture_value" '.value == $value' "$output" >/dev/null; then
            fixture_value_verified=true
        fi
    fi
    if grep -Eiq '^cache-control:.*[[:blank:],]no-store([[:space:],]|$)' "$headers"; then
        no_store=true
    fi
    jq -nc --arg phase "$phase" --arg service "$service" --arg method "$method" --arg path "$path" \
        --argjson expected "$expected" --argjson actual "$actual" \
        --argjson identity_verified "$identity_verified" --argjson fixture_value_verified "$fixture_value_verified" \
        --argjson no_store "$no_store" \
        '{phase:$phase,service:$service,method:$method,path:$path,expected:$expected,actual:$actual,identity_verified:$identity_verified,fixture_value_verified:$fixture_value_verified,no_store:$no_store}' \
        >> "$report_dir/http-observations.ndjson"
    [[ "$actual" == "$expected" ]] || { printf '%s %s %s: expected HTTP %s, got %s\n' "$service" "$method" "$path" "$expected" "$actual" >&2; return 1; }
    if [[ "$path" == /api/users/me && "$expected" == 200 && "$identity_verified" != true ]]; then
        printf 'Unexpected profile for %s\n' "$phase" >&2
        return 1
    fi
    if [[ "$path" == "/api/secrets/$secret_id" && "$method" == GET && "$expected" == 200 && "$fixture_value_verified" != true ]]; then
        printf 'Unexpected test secret for %s\n' "$phase" >&2
        return 1
    fi
    if [[ "$fixture_value_verified" == true && "$no_store" != true ]]; then
        printf 'Secret response is missing Cache-Control: no-store for %s\n' "$phase" >&2
        return 1
    fi
}

run_plan() {
    local plan=$1 token=${2:-} phase
    phase=$(jq -r '.name' "$plan")
    while IFS= read -r request; do
        local service method path expected body
        service=$(jq -r '.service // "backend"' <<< "$request")
        method=$(jq -r '.method' <<< "$request")
        path=$(substitute_path "$(jq -r '.path' <<< "$request")")
        expected=$(jq -r '.expected' <<< "$request")
        body=$(jq -c '.body // empty' <<< "$request")
        [[ -n "$body" ]] && body=$(substitute_body "$body")
        send_through_zap "$phase" "$service" "$method" "$path" "$expected" "$token" "$body"
    done < <(jq -c '.requests[]' "$plan")
}

save_phase() {
    local phase=$1 pending attempt
    for attempt in {1..60}; do
        pending=$(zap_api JSON/pscan/view/recordsToScan/ | jq -er '.recordsToScan | tonumber')
        [[ "$pending" == 0 ]] && break
        sleep 1
    done
    [[ "$pending" == 0 ]] || { printf 'ZAP passive scan queue did not drain (%s)\n' "$phase" >&2; return 1; }

    zap_api 'JSON/core/view/alerts/?start=0&count=10000' |
        jq -e '.alerts | map({pluginId, alertRef, name, risk, confidence, method, url: (.url | split("?")[0])})' \
        > "$report_dir/${phase}-alerts.json"
    zap_api OTHER/core/other/jsonreport/ |
        jq -e 'select(.site | type == "array") | {version: ."@version", generated: ."@generated", site: [
            .site[] | {name: ."@name", host: ."@host", port: ."@port", alerts: [
                (.alerts // [])[] | {pluginid, alertRef, name, riskcode, confidence, count, cweid}
            ]}
        ]}' > "$report_dir/${phase}-report.json"
    docker inspect --format '{{.Image}}' "$zap_container" > "$report_dir/${phase}-zap-image.txt"
    printf 'ZAP %s: %s alerts\n' "$phase" "$(jq 'length' "$report_dir/${phase}-alerts.json")"
}

start_zap anonymous
run_plan dast/plan-anon.json
save_phase anonymous
stop_zap

start_zap owner
run_plan dast/plan-owner.json "$owner_token"
save_phase owner
stop_zap

start_zap reader
run_plan dast/plan-reader.json "$reader_token"
status=$(direct_json GET /api/users/me "$reader_token")
[[ "$status" == 200 ]] || { printf 'Reader profile returned HTTP %s\n' "$status" >&2; exit 1; }
reader_id=$(jq -r '.id' "$temp_dir/response.json")
status=$(direct_json DELETE "/api/secrets/$secret_id/readers/$reader_id" "$owner_token")
[[ "$status" == 204 ]] || { printf 'Access revocation returned HTTP %s\n' "$status" >&2; exit 1; }
send_through_zap reader frontend GET "/api/secrets/$secret_id" 404 "$reader_token"
save_phase reader
stop_zap

jq -s '.' "$report_dir/http-observations.ndjson" > "$report_dir/http-observations.json"
rm "$report_dir/http-observations.ndjson"
backend_container=$("${compose[@]}" ps -q backend)
frontend_container=$("${compose[@]}" ps -q frontend)
postgres_container=$("${compose[@]}" ps -q postgres)
if [[ -n "$component_report" ]]; then
    for service in backend frontend; do
        container=$("${compose[@]}" ps -q "$service")
        running_image=$(docker inspect --format '{{.Image}}' "$container")
        running_id=$(docker image inspect --format '{{.Id}} {{.Os}}/{{.Architecture}}' "$running_image")
        [[ "$running_id" == "$(cat "$component_report/$service-image.txt")" ]]
    done
    docker inspect --format '{{json .NetworkSettings.Ports}}' \
        "$backend_container" "$frontend_container" "$postgres_container" |
        jq -e -s 'length == 3 and all(.[]; [.[] | .[]?] as $ports |
          ($ports | length) > 0 and all($ports[]; .HostIp == "127.0.0.1"))' >/dev/null

    # Inspect only the synthetic row's table in the disposable test database.
    # Keep neither the dump nor the fixture value in the evidence.
    "${compose[@]}" exec -T postgres pg_dump -U volt -d volt \
        --data-only --table=public.secrets > "$temp_dir/secrets.sql"
    grep -F 'COPY public.secrets ' "$temp_dir/secrets.sql" >/dev/null
    marker_in_dump=false
    if grep -F -- "$fixture_value" "$temp_dir/secrets.sql" >/dev/null; then marker_in_dump=true; fi
    jq -n --argjson marker_in_plaintext_dump "$marker_in_dump" \
        '{synthetic_fixture:true,component_image_ids_matched:true,published_ports_loopback_only:true,
          reader_get_after_revoke:404,marker_in_plaintext_dump:$marker_in_plaintext_dump}' \
        > "$report_dir/storage-boundary.json"
    [[ "$marker_in_dump" == false ]] || { printf 'Secret marker was found in PostgreSQL dump\n' >&2; exit 1; }
    printf 'S13: revoked reader gets 404; synthetic secret marker absent from PostgreSQL dump\n'
fi
jq -n \
    --arg checked_commit "$(cat "$report_dir/checked_commit")" \
    --arg source_state "$(cat "$report_dir/source_state")" \
    --arg backend_image "$(docker inspect --format '{{.Image}}' "$backend_container")" \
    --arg frontend_image "$(docker inspect --format '{{.Image}}' "$frontend_container")" \
    --arg postgres_image "$(docker inspect --format '{{.Image}}' "$postgres_container")" \
    --arg zap_image_ref "$zap_image" \
    --arg zap_version "$(jq -er '.version' "$report_dir/anonymous-report.json")" \
    --arg scope 'dast/scan-scope.md' \
    '{checked_commit:$checked_commit,source_state:$source_state,targets:["http://backend:8080","http://frontend:80"],scope:$scope,passes:["anonymous","owner","reader"],backend_image:$backend_image,frontend_image:$frontend_image,postgres_image:$postgres_image,zap_image_ref:$zap_image_ref,zap_version:$zap_version}' \
    > "$report_dir/run-info.json"

printf 'PASS DAST completed: anonymous, owner and reader traffic passed through ZAP\n'
