#!/usr/bin/env bash
# Blocks secrets and sensitive files before they leave the machine.
#   check-secrets.sh staged         what is about to be committed (pre-commit hook)
#   check-secrets.sh push           commits about to be pushed, read from pre-push stdin (pre-push hook)
#   check-secrets.sh all            the whole history (CI)
set -euo pipefail

cd "$(git rev-parse --show-toplevel)"

# Files that must never be committed, whatever they contain. Binary keystores are invisible to content rules.
forbidden='(^|/)(\.env(\.[^/]*)?|secrets\.json|id_(rsa|dsa|ecdsa|ed25519)|[^/]*\.(pem|pfx|p12|p8|key|ppk|jks|keystore|kdbx|pubxml|publishsettings))$'
allowed='(^|/)\.env\.(example|sample|template)$'
failed=0

if ! command -v gitleaks >/dev/null 2>&1; then
  echo "secret check: gitleaks is required. macOS: brew install gitleaks. Others: https://github.com/gitleaks/gitleaks#installing" >&2
  exit 1
fi

check_names() { # check_names <newline separated paths>
  local hits
  hits=$(printf '%s\n' "$1" | grep -iE "$forbidden" | grep -viE "$allowed" | sort -u || true)
  if [ -n "$hits" ]; then
    echo "secret check: these files must never be committed:" >&2
    printf '%s\n' "$hits" | sed 's/^/  /' >&2
    failed=1
  fi
}

scan() {
  gitleaks git --config .gitleaks.toml --redact --no-banner --verbose "$@" . || failed=1
}

# -z keeps git from quoting unusual paths, which would hide them from the name check.
# Run this before scan: gitleaks exits 0 when its own git log fails, so this is what fails closed.
changed_names() { # changed_names <git log revision arguments...>
  git log --diff-merges=first-parent --diff-filter=ACMR --name-only -z --format= "$@" | tr '\0' '\n'
}

case "${1:-}" in
  staged)
    names=$(git diff --cached --name-only -z --diff-filter=ACMR | tr '\0' '\n')
    check_names "$names"
    scan --pre-commit --staged
    ;;
  push)
    while read -r _ local_sha _ remote_sha; do
      [[ $local_sha =~ ^0+$ ]] && continue # branch or tag deletion
      if [[ ! $remote_sha =~ ^0+$ ]] && git cat-file -e "$remote_sha^{commit}" 2>/dev/null; then
        range="$remote_sha..$local_sha"
      else
        # New or unknown remote ref: scan all of it. Remote-tracking refs are not proof of what the
        # destination already has, for example after the remote URL was changed.
        range="$local_sha"
      fi
      # Every commit is inspected, so a secret removed by a later commit is still caught.
      # shellcheck disable=SC2086 # the range is several git arguments on purpose
      names=$(changed_names $range)
      check_names "$names"
      scan --log-opts="--diff-merges=first-parent $range"
    done
    ;;
  all)
    names=$(changed_names --all)
    check_names "$names"
    scan --log-opts="--diff-merges=first-parent --all"
    ;;
  *)
    echo "usage: check-secrets.sh staged | push | all" >&2
    exit 2
    ;;
esac

if [ "$failed" -ne 0 ]; then
  echo "secret check: BLOCKED. Remove the value (and rotate it if it was ever shared). False positive? See docs/operations/security-automation.md." >&2
  exit 1
fi
