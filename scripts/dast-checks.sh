#!/usr/bin/env bash
set -euo pipefail

report_dir=${1:-}
if [[ -z "$report_dir" ]]; then
    report_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-dast.XXXXXX")
fi
mkdir -p "$report_dir"
report_dir=$(cd "$report_dir" && pwd)
cd "$(dirname "${BASH_SOURCE[0]}")/.."

require() {
    command -v "$1" >/dev/null 2>&1 || { printf 'Missing required command: %s\n' "$1" >&2; exit 1; }
}

require curl
require docker
require jq
require openssl

git rev-parse HEAD > "$report_dir/checked_commit"
if [[ -n $(git status --porcelain) ]]; then printf 'working-tree\n' > "$report_dir/source_state"; else printf 'clean\n' > "$report_dir/source_state"; fi
cp dast/scan-scope.md dast/plan-*.json "$report_dir/"

temp_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-dast-input.XXXXXX")
project="volt-dast-$(openssl rand -hex 6)"
jwt_key=$(openssl rand -hex 32)
compose=(docker compose --ansi never --progress plain -p "$project" -f src/compose.yaml)
network="${project}_default"
zap_image=${VOLT_ZAP_IMAGE:-zaproxy/zap-stable:2.16.0}

cleanup() {
    local result=$?
    docker rm -f "${zap_container:-}" >/dev/null 2>&1 || true
    "${compose[@]}" down --volumes >/dev/null 2>&1 || true
    rm -rf -- "$temp_dir"
    printf '%s\n' "$result" > "$report_dir/exit_code"
    exit "$result"
}
trap cleanup EXIT

export VOLT_JWT_KEY="$jwt_key" VOLT_API_PORT=0 VOLT_FRONTEND_PORT=0 VOLT_POSTGRES_PORT=0 COMPOSE_ANSI=never COMPOSE_PROGRESS=plain
"${compose[@]}" up --build --detach backend postgres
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
    local args=(--noproxy '*' --silent --show-error --output "$output" --write-out '%{http_code}' --request "$method")
    [[ -n "$token" ]] && args+=(--header "Authorization: Bearer $token")
    [[ -n "$body" ]] && args+=(--header 'Content-Type: application/json' --data "$body")
    curl "${args[@]}" "$api_url$path"
}

register() {
    local prefix=$1 email="${prefix}-$(openssl rand -hex 6)@example.test"
    local status
    status=$(direct_json POST /api/auth/register '' "$(jq -nc --arg email "$email" --arg name "$prefix" --arg password 'Dast-test-password-2026' '{email:$email,displayName:$name,password:$password}')")
    [[ "$status" == 201 ]] || { printf 'Registration for %s returned HTTP %s\n' "$prefix" "$status" >&2; return 1; }
    jq -r '.token + " " + .email' "$temp_dir/response.json"
}

wait_for_health
read -r owner_token owner_email <<< "$(register owner)"
read -r reader_token reader_email <<< "$(register reader)"
read -r outsider_token outsider_email <<< "$(register outsider)"

status=$(direct_json POST /api/workspaces "$owner_token" '{"name":"DAST workspace"}')
[[ "$status" == 201 ]] || { printf 'Workspace creation returned HTTP %s\n' "$status" >&2; exit 1; }
workspace_id=$(jq -r '.id' "$temp_dir/response.json")
status=$(direct_json POST "/api/workspaces/$workspace_id/secrets" "$owner_token" '{"name":"DAST secret","description":"Synthetic data","value":"dast-synthetic-value"}')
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

start_zap() {
    local phase=$1
    zap_container="volt-zap-${project}-${phase}"
    docker run --detach --rm --name "$zap_container" --network "$network" -p 127.0.0.1::8090 \
        "$zap_image" zap.sh -daemon -host 0.0.0.0 -port 8090 -config api.disablekey=true >/dev/null
    local address attempt
    address=$(docker port "$zap_container" 8090 | head -n 1)
    zap_url="http://$address"
    for attempt in {1..30}; do
        if curl --noproxy '*' --fail --silent --show-error --max-time 3 "$zap_url/JSON/core/view/version/" >/dev/null; then return; fi
        sleep 1
    done
    docker logs "$zap_container" >&2
    return 1
}

stop_zap() {
    docker rm -f "$zap_container" >/dev/null
    unset zap_container zap_url
}

send_through_zap() {
    local phase=$1 method=$2 path=$3 expected=$4 token=${5:-} body=${6:-}
    local output="$temp_dir/http-body"
    local args=(--proxy "$zap_url" --noproxy '' --silent --show-error --output "$output" --write-out '%{http_code}' --request "$method")
    [[ -n "$token" ]] && args+=(--header "Authorization: Bearer $token")
    [[ -n "$body" ]] && args+=(--header 'Content-Type: application/json' --data "$body")
    local actual
    actual=$(curl "${args[@]}" "http://backend:8080$path")
    jq -nc --arg phase "$phase" --arg method "$method" --arg path "$path" --argjson expected "$expected" --argjson actual "$actual" \
        '{phase:$phase,method:$method,path:$path,expected:$expected,actual:$actual}' >> "$report_dir/http-observations.ndjson"
    [[ "$actual" == "$expected" ]] || { printf '%s %s: expected HTTP %s, got %s\n' "$method" "$path" "$expected" "$actual" >&2; return 1; }
}

run_plan() {
    local plan=$1 token=${2:-} phase
    phase=$(jq -r '.name' "$plan")
    while IFS= read -r request; do
        local method path expected body
        method=$(jq -r '.method' <<< "$request")
        path=$(substitute_path "$(jq -r '.path' <<< "$request")")
        expected=$(jq -r '.expected' <<< "$request")
        body=$(jq -c '.body // empty' <<< "$request")
        [[ -n "$body" ]] && body=$(substitute_body "$body")
        send_through_zap "$phase" "$method" "$path" "$expected" "$token" "$body"
    done < <(jq -c '.requests[]' "$plan")
}

save_phase() {
    local phase=$1
    curl --noproxy '*' --fail --silent --show-error "$zap_url/JSON/core/view/alerts/?start=0&count=999999" > "$report_dir/${phase}-alerts.json"
    curl --noproxy '*' --fail --silent --show-error "$zap_url/OTHER/core/other/jsonreport/" > "$report_dir/${phase}-report.json"
    jq -e 'type == "object"' "$report_dir/${phase}-alerts.json" >/dev/null
    docker image inspect --format '{{.Id}} {{json .RepoDigests}}' "$zap_image" > "$report_dir/${phase}-zap-image.txt"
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
send_through_zap reader GET "/api/secrets/$secret_id" 404 "$reader_token"
save_phase reader
stop_zap

jq -s '.' "$report_dir/http-observations.ndjson" > "$report_dir/http-observations.json"
rm "$report_dir/http-observations.ndjson"
backend_container=$("${compose[@]}" ps -q backend)
jq -n \
    --arg checked_commit "$(cat "$report_dir/checked_commit")" \
    --arg source_state "$(cat "$report_dir/source_state")" \
    --arg backend_image "$(docker inspect --format '{{.Image}}' "$backend_container")" \
    --arg target 'http://backend:8080' \
    --arg scope 'dast/scan-scope.md' \
    '{checked_commit:$checked_commit,source_state:$source_state,target:$target,scope:$scope,passes:["anonymous","owner","reader"],backend_image:$backend_image}' \
    > "$report_dir/run-info.json"

printf 'PASS DAST completed: anonymous, owner and reader traffic passed through ZAP\n'
