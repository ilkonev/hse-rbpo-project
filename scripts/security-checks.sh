#!/usr/bin/env bash
set -euo pipefail

report_dir=${1:-}
if [[ -z "$report_dir" ]]; then
    report_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-security.XXXXXX")
fi
mkdir -p "$report_dir"
report_dir=$(cd "$report_dir" && pwd)
cd "$(dirname "${BASH_SOURCE[0]}")/.."
repo_dir=$(pwd -P)
printf 'Отчёт: %s\n' "$report_dir"
trap 'printf "%s\n" "$?" > "$report_dir/exit_code"' EXIT

semgrep_image=semgrep/semgrep:1.175.0
gitleaks_image=ghcr.io/gitleaks/gitleaks:v8.30.1
git rev-parse HEAD > "$report_dir/checked_commit"
if [[ -n $(git status --porcelain) ]]; then
    printf 'working-tree\n' > "$report_dir/source_state"
else
    printf 'clean\n' > "$report_dir/source_state"
fi
if [[ $(git rev-parse --is-shallow-repository) == true ]]; then
    printf 'Недоступна полная история. Используйте git fetch --unshallow.\n' >&2
    exit 1
fi
git for-each-ref --format='%(objectname) %(refname)' > "$report_dir/history_refs"

temp_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-scan-input.XXXXXX")
trap 'result=$?; printf "%s\n" "$result" > "$report_dir/exit_code"; rm -rf -- "$temp_dir"' EXIT
snapshot="$temp_dir/source"
mkdir "$snapshot"
while IFS= read -r -d '' path; do
    if [[ -f "$path" && ! -L "$path" && "$repo_dir/$path" != "$report_dir/"* ]]; then
        mkdir -p "$snapshot/$(dirname "$path")"
        cp -- "$path" "$snapshot/$path"
    fi
done < <(git ls-files -z --cached --others --exclude-standard)

for image in "$semgrep_image" "$gitleaks_image"; do
    if ! docker image inspect "$image" >/dev/null 2>&1; then
        docker pull "$image"
    fi
    docker image inspect --format '{{.Id}} {{json .RepoDigests}}' "$image"
done > "$report_dir/tool-images.txt"

docker run --rm --network none -v "$snapshot:/source:ro" -v "$temp_dir:/scan" -w /source \
    "$semgrep_image" semgrep scan --disable-version-check --metrics=off \
    --config .semgrep.yml --json --output /scan/semgrep.json src/backend/api src/frontend/src
# Only scanner metadata and locations are persisted, with no source excerpts.
jq '{
    version,
    results: [.results[] | {check_id, path, start, end, extra: (.extra | {message, severity})}],
    errors: [.errors[] | {code, level, type, path, spans: [.spans[]? | {file, start, end}]}],
    scanned: .paths.scanned
}' "$temp_dir/semgrep.json" > "$report_dir/semgrep.json"

scan_secrets() {
    local mode=$1 input=$2 report=$3 status=0
    shift 3
    docker run --rm --network none -e GIT_CONFIG_COUNT=1 -e GIT_CONFIG_KEY_0=safe.directory \
        -e GIT_CONFIG_VALUE_0=/input -v "$input:/input:ro" -v "$temp_dir:/scan" \
        "$gitleaks_image" "$mode" --config /scan/source/.gitleaks.toml \
        --no-banner --redact=100 --exit-code 23 --report-format json \
        --report-path "/scan/$report.json" "$@" /input || status=$?
    if [[ "$status" != 0 && "$status" != 23 ]]; then
        return "$status"
    fi
    # Strip Match, Secret, commit messages and identities before uploading.
    jq 'map({RuleID,File,StartLine,EndLine,Commit,Fingerprint})' \
        "$temp_dir/$report.json" > "$report_dir/$report.json"
}

scan_secrets dir "$snapshot" gitleaks-tree
scan_secrets git "$repo_dir" gitleaks-history --log-opts='--all HEAD --full-history'

printf 'Semgrep: %s, Gitleaks (tree): %s, Gitleaks (history): %s\n' \
    "$(jq '.results | length' "$report_dir/semgrep.json")" \
    "$(jq 'length' "$report_dir/gitleaks-tree.json")" \
    "$(jq 'length' "$report_dir/gitleaks-history.json")"

# History remains visible for triage. A new match in the current tree fails CI.
if ! jq -e 'length == 0' "$report_dir/gitleaks-tree.json" >/dev/null; then
    printf 'Gitleaks нашёл сигналы в текущих файлах. Проверьте маскированный отчёт.\n' >&2
    exit 1
fi
