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

# Polls the registration feed until the version is visible. A package that nuget.org accepted
# but rejected during validation never shows up here — that is the case this catches.
verify_published() {
  local id="$1"
  local version="$2"
  local lower
  lower=$(echo "$id" | tr '[:upper:]' '[:lower:]')
  local deadline=$((SECONDS + verify_timeout))
  local attempt=0

  while (( SECONDS < deadline )); do
    attempt=$((attempt + 1))
    if curl -fsS "$registration/$lower/index.json" 2>/dev/null | grep -q "\"$version\""; then
      echo "verified published: $id $version (after ${attempt} poll(s))"
      return 0
    fi
    if (( attempt % 6 == 0 )); then
      echo "  waiting for $id $version to appear in the feed (${attempt} polls)…"
    fi
    sleep 15
  done

  echo "NOT published: $id $version did not appear within ${verify_timeout}s after a successful push." >&2
  echo "  nuget.org validates asynchronously and rejects invalid uploads silently — check the account." >&2
  return 1
}

files=( $GLOB )
if [[ ${#files[@]} -eq 0 ]]; then
  echo "No packages match: $GLOB" >&2
  exit 1
fi

for f in "${files[@]}"; do
  echo "=== $f ==="
  if ! push_nupkg "$f"; then
    exit 1
  fi

  # The package id and version are read from the nuspec inside the package — that is their
  # source of truth. Deriving them from the file name is guesswork: the version contains dots,
  # and POSIX ERE (bash =~) has no lazy quantifier, so a split on the last dot peels only ".1"
  # off "…Keyboard.0.31.1". The name is used only as a fallback when unzip is unavailable.
  id=""
  version=""
  if command -v unzip >/dev/null 2>&1; then
    nuspec=$(unzip -p "$f" '*.nuspec' 2>/dev/null | head -c 400000 || true)
    id=$(printf '%s' "$nuspec" | grep -o '<id>[^<]*</id>' | head -1 | sed 's/<[^>]*>//g')
    version=$(printf '%s' "$nuspec" | grep -o '<version>[^<]*</version>' | head -1 | sed 's/<[^>]*>//g')
  fi

  if [[ -z "$id" || -z "$version" ]]; then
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
    exit 1
  fi

  if ! verify_published "$id" "$version"; then
    exit 1
  fi
done
