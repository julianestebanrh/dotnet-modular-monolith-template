#!/bin/bash
# Validates Conventional Commits format
# See: https://www.conventionalcommits.org

commit_msg=$(cat "$1")

# Allow merge commits
if echo "$commit_msg" | grep -qE "^Merge (branch|pull request|remote-tracking)"; then
  exit 0
fi

# Conventional commits pattern: type(scope)!: description
pattern="^(build|chore|ci|docs|feat|fix|perf|refactor|revert|style|test)(\([a-z0-9._-]+\))?!?: .+"

if ! echo "$commit_msg" | grep -qE "$pattern"; then
  echo ""
  echo "  ✗ Commit message rejected: \"$commit_msg\""
  echo ""
  echo "  Must follow Conventional Commits:"
  echo "    feat(scope): description"
  echo "    fix: description"
  echo "    feat!: breaking change"
  echo ""
  echo "  Valid types: build · chore · ci · docs · feat · fix · perf · refactor · revert · style · test"
  echo ""
  exit 1
fi
