#!/usr/bin/env bash
# Push nupkg + paired snupkg (snupkg only when nupkg newly published).
# NuGet/Home#10475 — skip-duplicate nupkg + unconditional snupkg breaks symbol validation.
#
# A successful push is NOT a published package: nuget.org accepts the upload (HTTP 201) and
# validates it asynchronously, so a version can be missing from the feed for minutes after the
# push reported success. Every pushed package is therefore verified against the registration
# feed before the script reports the release as done.
set -euo pipefail

GLOB="${1:?usage: push-artifacts.sh 'artifacts/AIGuiders.*.nupkg'}"
key="${NUGET_API_KEY:?NUGET_API_KEY required}"
src="${NUGET_SOURCE:-https://api.nuget.org/v3/index.json}"
registration="${NUGET_REGISTRATION_BASE:-https://api.nuget.org/v3/registration5-semver1}"
verify_timeout="${NUGET_VERIFY_TIMEOUT_SECONDS:-1800}"

shopt -s nullglob

push_nupkg() {
  local pkg="$1"
  local log
  local rc=0
  log=$(dotnet nuget push "$pkg" --api-key "$key" --source "$src" --skip-duplicate 2>&1) || rc=$?
  echo "$log"
  if [[ $rc -eq 0 ]]; then
    return 0
  fi
  if echo "$log" | grep -qiE 'already exists|Conflict'; then
    return 0
  fi
  return 1
}

extract_id_version() {
  local f="$1"
  local id=""
  local version=""
  if command -v unzip >/dev/null 2>&1; then
    local nuspec
    nuspec=$(unzip -p "$f" '*.nuspec' 2>/dev/null | head -c 400000 || true)
    id=$(printf '%s' "$nuspec" | grep -o '<id>[^<]*</id>' | head -1 | sed 's/<[^>]*>//g')
    version=$(printf '%s' "$nuspec" | grep -o '<version>[^<]*</version>' | head -1 | sed 's/<[^>]*>//g')
  fi

  if [[ -z "$id" || -z "$version" ]]; then
    local base rest tail head
    base=$(basename "$f" .nupkg)
    rest="$base"
    version=""
    while [[ "$rest" == *.* ]]; do
      head=${rest%.*}
      tail=${rest##*.}
      if [[ "$tail" =~ ^[0-9][0-9A-Za-z.+-]*$ ]]; then
        version="${tail}${version:+.}$version"
        rest="$head"
      else
        break
      fi
    done
    id="$rest"
  fi

  if [[ -z "$id" || -z "$version" ]]; then
    echo "Cannot determine package id and version from: $f" >&2
    return 1
  fi

  printf '%s|%s\n' "$id" "$version"
}

is_published() {
  local id="$1"
  local version="$2"
  local lower
  lower=$(echo "$id" | tr '[:upper:]' '[:lower:]')
  curl -fsS "$registration/$lower/index.json" 2>/dev/null | grep -q "\"$version\""
}

# Polls the registration feed across all pushed packages concurrently (one pass every 15s)
# so the OIDC API key (~60m lifetime) never expires between pushes and nuget.org async
# validation runs in parallel for the whole package set.
verify_all_published() {
  local pending=("$@")
  local deadline=$((SECONDS + verify_timeout))
  local attempt=0

  while (( ${#pending[@]} > 0 && SECONDS < deadline )); do
    attempt=$((attempt + 1))
    local still_pending=()
    for entry in "${pending[@]}"; do
      local id="${entry%%|*}"
      local version="${entry#*|}"
      if is_published "$id" "$version"; then
        echo "verified published: $id $version (after ${attempt} poll(s))"
      else
        still_pending+=("$entry")
      fi
    done
    pending=("${still_pending[@]}")
    if (( ${#pending[@]} == 0 )); then
      return 0
    fi
    if (( attempt % 4 == 0 )); then
      echo "  waiting for ${#pending[@]} package(s) to appear in the feed (${attempt} polls)…"
    fi
    sleep 15
  done

  echo "NOT published: ${#pending[@]} package(s) did not appear within ${verify_timeout}s after a successful push:" >&2
  for entry in "${pending[@]}"; do
    echo "  - ${entry%%|*} ${entry#*|}" >&2
  done
  echo "  nuget.org validates asynchronously and rejects invalid uploads silently — check the account." >&2
  return 1
}

files=( $GLOB )
if [[ ${#files[@]} -eq 0 ]]; then
  echo "No packages match: $GLOB" >&2
  exit 1
fi

pending=()
for f in "${files[@]}"; do
  echo "=== $f ==="
  if ! push_nupkg "$f"; then
    exit 1
  fi
  if ! entry=$(extract_id_version "$f"); then
    exit 1
  fi
  pending+=("$entry")
done

echo "=== Verifying ${#pending[@]} package(s) in registration feed ==="
verify_all_published "${pending[@]}"
