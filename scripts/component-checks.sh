#!/usr/bin/env bash
set -euo pipefail

report_dir=${1:-}
if [[ -z "$report_dir" ]]; then
    report_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-components.XXXXXX")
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

trivy_image=aquasec/trivy:0.76.2
syft_image=anchore/syft:v1.57.1
temp_dir=$(mktemp -d "${TMPDIR:-/tmp}/volt-component-input.XXXXXX")

cleanup() {
    local result=$?
    if ! rm -rf -- "$temp_dir" && (( result == 0 )); then
        result=1
    fi
    printf '%s\n' "$result" > "$report_dir/exit_code"
    exit "$result"
}
trap cleanup EXIT

cache_dir=${VOLT_TRIVY_CACHE_DIR:-"$temp_dir/cache"}
mkdir -p "$cache_dir" "$temp_dir/locks/backend" "$temp_dir/locks/frontend"
cache_dir=$(cd "$cache_dir" && pwd)
cp src/backend/api/packages.lock.json "$temp_dir/locks/backend/"
cp src/frontend/package-lock.json "$temp_dir/locks/frontend/"

{
    for image in "$trivy_image" "$syft_image"; do
        if ! docker image inspect "$image" >/dev/null 2>&1; then
            docker pull "$image" >&2
        fi
        docker image inspect --format '{{.Id}} {{json .RepoDigests}}' "$image"
    done
    docker run --rm "$trivy_image" --version
    docker run --rm "$syft_image" version
} > "$report_dir/scanners.txt"

# Files in the bind-mounted cache must remain writable by the CI runner.
trivy_container=(docker run --rm --user "$(id -u):$(id -g)" -v "$cache_dir:/cache")
"${trivy_container[@]}" "$trivy_image" --cache-dir /cache image --download-db-only
cp "$cache_dir/db/metadata.json" "$report_dir/trivy-db.json"

run_trivy() {
    "${trivy_container[@]}" --network none -v "$temp_dir:/scan:ro" \
        "$trivy_image" --cache-dir /cache "$@"
}

run_trivy fs --offline-scan --skip-db-update --scanners vuln --pkg-types library \
    --include-dev-deps --list-all-pkgs --format json /scan/locks > "$report_dir/dependencies-trivy.json"
jq -e '
    any(.Results[]; (.Target | endswith("backend/packages.lock.json")) and (.Packages | length > 0)) and
    any(.Results[]; (.Target | endswith("frontend/package-lock.json")) and (.Packages | length > 0))
' "$report_dir/dependencies-trivy.json" >/dev/null

export COMPOSE_ANSI=never COMPOSE_PROGRESS=plain
project="volt-components-$(basename "$temp_dir" | sed 's/.*\.//' | tr '[:upper:]' '[:lower:]')"
compose=(docker compose --ansi never --progress plain -p "$project" -f src/compose.yaml)
"${compose[@]}" build --pull backend frontend

for service in backend frontend; do
    image="$project-$service"
    docker image inspect --format '{{.Id}} {{.Os}}/{{.Architecture}}' "$image" \
        > "$report_dir/$service-image.txt"
    docker save --output "$temp_dir/$service.tar" "$image"

    docker run --rm --network none -e SYFT_CHECK_FOR_APP_UPDATE=false -v "$temp_dir:/scan:ro" \
        "$syft_image" "docker-archive:/scan/$service.tar" -o cyclonedx-json > "$report_dir/$service.cdx.json"
    jq -e '.bomFormat == "CycloneDX" and (.components | length > 0)' "$report_dir/$service.cdx.json" >/dev/null

    run_trivy image --offline-scan --skip-db-update --skip-java-db-update --scanners vuln \
        --list-all-pkgs --format json --input "/scan/$service.tar" > "$report_dir/$service-trivy.json"
    jq -e 'any(.Results[]; .Class == "os-pkgs" and (.Packages | length > 0))' \
        "$report_dir/$service-trivy.json" >/dev/null
    rm -- "$temp_dir/$service.tar"
done

for target in dependencies backend frontend; do
    printf '%s: %s сигналов Trivy\n' "$target" \
        "$(jq '[.Results[] | (.Vulnerabilities // [])[]] | length' "$report_dir/$target-trivy.json")"
done
printf 'PASS dependency SCA, two image scans and two CycloneDX SBOMs completed\n'
