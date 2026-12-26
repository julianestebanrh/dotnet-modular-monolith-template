#!/usr/bin/env bash
# Behaviour tests for check-secrets.sh. Every case runs in a throwaway repository outside this one.
# Fake credentials are assembled at run time so this file never contains something the scanner flags.
set -euo pipefail

source_root=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
failures=0
zero=0000000000000000000000000000000000000000

a='aZ9kQ2mX7pL4vB8nR3tY'
b='6wC1dF5gH0jS2eUi'
fake_github_token="ghp_${a}${b}"
fake_value="Qx7!${a}"
password_key='Pass''word'

new_repo() {
  rm -rf "$work/repo"
  git init -q "$work/repo"
  cd "$work/repo"
  git config user.email test@example.com
  git config user.name test
  git config commit.gpgsign false
  git config core.hooksPath /dev/null
  mkdir scripts
  cp "$source_root/scripts/check-secrets.sh" scripts/
  cp "$source_root/.gitleaks.toml" .
  git add -A
  git commit -qm base
}

expect() { # expect pass|block <description> <command...>
  local wanted=$1 description=$2 status=0
  shift 2
  # Written aside first, so a command can still read the output of the previous one in $work/output.
  "$@" >"$work/current" 2>&1 || status=$?
  mv "$work/current" "$work/output"
  if { [ "$wanted" = pass ] && [ "$status" -eq 0 ]; } || { [ "$wanted" = block ] && [ "$status" -ne 0 ]; }; then
    echo "ok   - $description"
  else
    echo "FAIL - $description (exit $status)"
    sed 's/^/       /' "$work/output"
    failures=$((failures + 1))
  fi
}

check() { bash scripts/check-secrets.sh "$@"; }
push_check() { echo "refs/heads/x $1 refs/heads/x $2" | bash scripts/check-secrets.sh push; }

stage() { # stage <path> <content>
  mkdir -p "$(dirname "$1")"
  printf '%s\n' "$2" >"$1"
  git add -f "$1"
}

new_repo
stage notes.txt "nothing sensitive here"
expect pass "staged: ordinary file" check staged

new_repo
stage config.txt "token: $fake_github_token"
expect block "staged: GitHub token" check staged
expect pass "staged: the finding is redacted" bash -c "! grep -qF '$fake_github_token' '$work/output'"

for name in .env certificado-año.pfx .env.production certs/server.pfx certs/server.pem id_ed25519 src/secrets.json; do
  new_repo
  stage "$name" "placeholder"
  expect block "staged: sensitive file $name" check staged
done

new_repo
stage .env.example "placeholder"
expect pass "staged: .env.example is allowed" check staged

new_repo
stage src/Api/appsettings.json "{ \"Jwt\": { \"Secret\": \"$fake_value\" } }"
expect block "staged: literal secret in appsettings" check staged

new_repo
stage docker-compose.yml "      SMTP_${password_key}: $fake_value"
expect block "staged: literal password in compose" check staged

new_repo
stage src/Db.cs "var cs = \"Host=db;Username=app;${password_key}=$fake_value\";"
expect block "staged: password inside a connection string" check staged

new_repo
stage src/Mail.cs "var smtp${password_key} = \"$fake_value\";"
expect block "staged: hardcoded password in source" check staged

new_repo
stage docker-compose.yml "      POSTGRES_${password_key}: postgres
      ADMIN_${password_key}: \"\${ADMIN_PASSWORD:?required}\"
      ConnectionStrings__Database: \"Host=postgres;${password_key}=postgres\""
expect pass "staged: local development placeholders" check staged

new_repo
base=$(git rev-parse HEAD)
stage notes.txt "clean"
git commit -qm clean
expect pass "push: clean commits" push_check "$(git rev-parse HEAD)" "$base"
expect pass "push: branch deletion" push_check "$zero" "$base"

stage config.txt "token: $fake_github_token"
git commit -qm leak
git rm -q config.txt
git commit -qm remove
expect block "push: secret removed by a later commit is still blocked" push_check "$(git rev-parse HEAD)" "$base"
expect block "push: new remote branch is scanned" push_check "$(git rev-parse HEAD)" "$zero"
expect block "all: secret anywhere in history" check all

new_repo
base=$(git rev-parse HEAD)
git switch -qc side
stage side.txt "side"
git commit -qm side
git switch -q -
git merge -q --no-ff --no-commit side >/dev/null 2>&1
stage merge-only.txt "token: $fake_github_token"
git commit -qm merge
expect block "push: secret added inside a merge commit" push_check "$(git rev-parse HEAD)" "$base"

new_repo
stage config.txt "token: $fake_github_token"
git commit -qm leak
git update-ref refs/remotes/origin/main HEAD # pushed earlier to the old URL of origin
stage notes.txt "clean"
git commit -qm clean
expect block "push: history is scanned after the remote URL changed" push_check "$(git rev-parse HEAD)" "$zero"

new_repo
stage 'my "app"/.env' "X=1"
expect block "staged: quoted path is still a sensitive file" check staged

dollar_value="Winter\$2026!Acme"
new_repo
stage src/Db.cs "var cs = \"Host=db;${password_key}=$dollar_value\";"
expect block "staged: connection string password containing a dollar sign" check staged
expect pass "staged: no part of that password is printed" bash -c "! grep -qF '2026!Acme' '$work/output'"

new_repo
stage src/Mail.cs "var smtp${password_key} = \"$dollar_value\";"
expect block "staged: hardcoded password containing a dollar sign" check staged

new_repo
stage appsettings.json "{ \"${password_key}\": \"$fake_value,tail-part\" }"
expect block "staged: password containing a comma" check staged
expect pass "staged: the text after the comma is not printed" bash -c "! grep -qF 'tail-part' '$work/output'"

new_repo
mkdir "$work/bin"
for tool in bash git grep sed sort; do ln -sf "$(command -v "$tool")" "$work/bin/$tool"; done
expect block "fails closed when gitleaks is missing" env PATH="$work/bin" "$work/bin/bash" scripts/check-secrets.sh staged

if [ "$failures" -ne 0 ]; then
  echo "$failures test(s) failed"
  exit 1
fi
echo "all secret check tests passed"
