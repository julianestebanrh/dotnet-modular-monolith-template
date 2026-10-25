#!/bin/bash
# Verifies the compiled email templates are in sync with their MJML sources.
# Runs a clean install (lockfile only), recompiles every template and fails when the
# compiled output differs from what is committed or when a source/output pair is orphaned.
#
# Usage (from any directory):
#   bash scripts/check-email-templates.sh

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TEMPLATES="src/Modules/Notifications/Templates"

cd "$ROOT/tools/email-templates"
npm ci --no-audit --no-fund
npm run build

cd "$ROOT"
# `git diff` covers modified tracked files; `git status` also catches missing or untracked output.
if ! git diff --exit-code -- "$TEMPLATES" || [ -n "$(git status --porcelain -- "$TEMPLATES")" ]; then
  echo "ERROR: compiled email templates are missing or out of date." >&2
  echo "Run 'cd tools/email-templates && npm ci && npm run build' and commit the result." >&2
  git status --short -- "$TEMPLATES" >&2
  exit 1
fi

echo "Email templates are up to date."
