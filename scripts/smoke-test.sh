#!/bin/bash
# Smoke test — validates the deployed API is functional.
# Covers health check + full auth flow.
# Extend with domain-specific endpoint tests for your project.
#
# Usage:
#   BASE_URL=https://your-app.example.com ./scripts/smoke-test.sh
#   BASE_URL=http://localhost:5000 ./scripts/smoke-test.sh

set -euo pipefail

BASE_URL="${BASE_URL:-http://localhost:5000}"
EMAIL="smoke-$(date +%s)@test.local"
PASSWORD="Smoke@test123!"

PASS=0
FAIL=0

pass() { echo "  ✓ $1"; ((PASS++)); }
fail() { echo "  ✗ $1"; ((FAIL++)); }

check_status() {
  local label="$1"
  local expected="$2"
  local actual="$3"
  if [ "$actual" -eq "$expected" ]; then
    pass "$label (HTTP $actual)"
  else
    fail "$label — expected HTTP $expected, got HTTP $actual"
  fi
}

echo ""
echo "Smoke test → $BASE_URL"
echo "────────────────────────────────────"

# ── Health ────────────────────────────────────────────────────────────────────
echo ""
echo "[ Health ]"

status=$(curl -s -o /dev/null -w "%{http_code}" "$BASE_URL/health/ready")
check_status "Readiness endpoint" 200 "$status"

status=$(curl -s -o /dev/null -w "%{http_code}" "$BASE_URL/health/live")
check_status "Liveness endpoint" 200 "$status"

# ── Auth ──────────────────────────────────────────────────────────────────────
echo ""
echo "[ Auth ]"

# Register
response=$(curl -s -w "\n%{http_code}" -X POST "$BASE_URL/api/v1/auth/register" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"$EMAIL\",\"password\":\"$PASSWORD\",\"userName\":\"smokeuser\"}")
status=$(echo "$response" | tail -1)
check_status "Register" 201 "$status"

# Login
response=$(curl -s -w "\n%{http_code}" -X POST "$BASE_URL/api/v1/auth/login" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"$EMAIL\",\"password\":\"$PASSWORD\"}")
status=$(echo "$response" | tail -1)
check_status "Login" 200 "$status"

body=$(echo "$response" | head -1)
ACCESS_TOKEN=$(echo "$body" | grep -o '"accessToken":"[^"]*"' | cut -d'"' -f4)
REFRESH_TOKEN=$(echo "$body" | grep -o '"refreshToken":"[^"]*"' | cut -d'"' -f4)

# Get current user
status=$(curl -s -o /dev/null -w "%{http_code}" "$BASE_URL/api/v1/auth/me" \
  -H "Authorization: Bearer $ACCESS_TOKEN")
check_status "Get current user" 200 "$status"

# Refresh token
response=$(curl -s -w "\n%{http_code}" -X POST "$BASE_URL/api/v1/auth/refresh" \
  -H "Content-Type: application/json" \
  -d "{\"refreshToken\":\"$REFRESH_TOKEN\"}")
status=$(echo "$response" | tail -1)
check_status "Refresh token" 200 "$status"

NEW_REFRESH=$(echo "$response" | head -1 | grep -o '"refreshToken":"[^"]*"' | cut -d'"' -f4)

# Logout
status=$(curl -s -o /dev/null -w "%{http_code}" -X POST "$BASE_URL/api/v1/auth/logout" \
  -H "Authorization: Bearer $ACCESS_TOKEN" \
  -H "Content-Type: application/json" \
  -d "{\"refreshToken\":\"$NEW_REFRESH\"}")
check_status "Logout" 200 "$status"

# Token revoked — refresh should now fail
status=$(curl -s -o /dev/null -w "%{http_code}" -X POST "$BASE_URL/api/v1/auth/refresh" \
  -H "Content-Type: application/json" \
  -d "{\"refreshToken\":\"$NEW_REFRESH\"}")
check_status "Refresh after logout is rejected" 400 "$status"

# ForgotPassword anti-enumeration (unknown email always returns 200)
status=$(curl -s -o /dev/null -w "%{http_code}" -X POST "$BASE_URL/api/v1/auth/forgot-password" \
  -H "Content-Type: application/json" \
  -d '{"email":"nonexistent@nowhere.test"}')
check_status "ForgotPassword anti-enumeration" 200 "$status"

# ── Authorization ─────────────────────────────────────────────────────────────
echo ""
echo "[ Authorization ]"

status=$(curl -s -o /dev/null -w "%{http_code}" "$BASE_URL/api/v1/auth/me")
check_status "Protected endpoint without token returns 401" 401 "$status"

# ── Add your domain-specific tests below ─────────────────────────────────────
# echo ""
# echo "[ YourDomain ]"
# status=$(curl -s -o /dev/null -w "%{http_code}" "$BASE_URL/api/v1/your-endpoint" \
#   -H "Authorization: Bearer $ACCESS_TOKEN")
# check_status "Your endpoint" 200 "$status"

# ── Summary ───────────────────────────────────────────────────────────────────
echo ""
echo "────────────────────────────────────"
echo "  Passed: $PASS  |  Failed: $FAIL"
echo ""

if [ $FAIL -gt 0 ]; then
  echo "  SMOKE TEST FAILED"
  exit 1
fi

echo "  SMOKE TEST PASSED"
exit 0
