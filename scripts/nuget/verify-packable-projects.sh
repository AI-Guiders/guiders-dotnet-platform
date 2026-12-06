#!/usr/bin/env bash
# Every packable project under src/ must be listed in the solution.
#
# `dotnet pack <solution>` only packs projects the solution contains. A packable project that
# is missing from the solution is therefore never published — while a project that DEPENDS on
# it still declares that dependency, so the published package set cannot be restored.
#
# That is not hypothetical: AIGuiders.Platform.LanguageIntelligence.Bundled was never in the
# solution, so it was never published, yet the published
# AIGuiders.Platform.CommandPlane.Slash depended on it — the 0.31.0 package set on nuget.org
# could not be restored.
#
# Fails (exit 1) listing every offender. No-op when the tree is consistent.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
solution="$root/AIGuiders.Platform.slnx"

if [[ ! -f "$solution" ]]; then
    echo "solution not found: $solution" >&2
    exit 1
fi

missing=()

while IFS= read -r project; do
    relative="${project#"$root"/}"
    # IsPackable=false opts a project out of packing on purpose.
    if grep -qE '<IsPackable>[[:space:]]*false[[:space:]]*</IsPackable>' "$project"; then
        continue
    fi
    if ! grep -qF "$relative" "$solution"; then
        missing+=("$relative")
    fi
done < <(find "$root/src" -type f \( -name '*.csproj' -o -name '*.fsproj' \) \
            -not -path '*/bin/*' -not -path '*/obj/*' | sort)

if [[ ${#missing[@]} -gt 0 ]]; then
    echo "ERROR: packable project(s) missing from AIGuiders.Platform.slnx — they would never be published:" >&2
    for item in "${missing[@]}"; do
        echo "  - $item" >&2
    done
    echo >&2
    echo "Either add them to the solution, or mark them <IsPackable>false</IsPackable>." >&2
    exit 1
fi

echo "All packable projects under src/ are in the solution."
