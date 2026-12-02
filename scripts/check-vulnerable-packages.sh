#!/usr/bin/env bash
# Exit 0: clean; 1: vulnerabilities; 2: incomplete scan / invalid invocation.
# --input-file is an offline parser-test seam, never used by CI security gates.
set -u
export CI=true DOTNET_CLI_UI_LANGUAGE=en-US LC_ALL=C

status=0
if [ "$#" -eq 0 ]; then
    root="$(cd "$(dirname "$0")/.." && pwd)" || exit 2
    cd "$root" || exit 2
    output="$(dotnet list ModularMonolith.slnx package --vulnerable --include-transitive 2>&1)" || status=$?
elif [ "$#" -eq 2 ] && [ "$1" = '--input-file' ] && [ -r "$2" ]; then
    output="$(< "$2")"
else
    printf '%s\n' 'Usage: bash scripts/check-vulnerable-packages.sh [--input-file FILE]' >&2
    exit 2
fi

if [ -n "$output" ]; then printf '%s\n' "$output"; fi
# Vulnerabilities are classified first. With the SDK's default audit settings the restore prints an
# NU1901-NU1904 warning (an error under TreatWarningsAsErrors) before the table, and the CLI itself exits 0,
# so the advisory rows or the audit codes are the evidence, not the exit status or a generic warning.
# Both direct and transitive vulnerable rows start with '>' and include an advisory URL.
if printf '%s\n' "$output" | grep -Eq 'NU190[1-4]|^[[:space:]]*>[[:space:]]+[^[:space:]]+.*https?://'; then
    printf '%s\n' 'Vulnerable packages detected.' >&2
    exit 1
fi
# Anything else that is not a clean result is an incomplete scan (feed down, NU1900, CLI failure): fail closed.
if [ "$status" -ne 0 ] || printf '%s\n' "$output" | grep -Eiq '(^|[[:space:]:])(error|warning)([[:space:]:]|$)|NU1900|unable to|failed to'; then
    printf '%s\n' 'Vulnerability scan incomplete: command or feed failure.' >&2
    exit 2
fi
if ! printf '%s\n' "$output" | grep -Fq 'has no vulnerable packages given the current sources.' ||
    printf '%s\n' "$output" | grep -Fq 'has the following vulnerable packages'; then
    printf '%s\n' 'Vulnerability scan incomplete: unrecognized or empty output.' >&2
    exit 2
fi
printf '%s\n' 'No vulnerable packages reported.'
