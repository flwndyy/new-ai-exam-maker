#!/usr/bin/env bash
# Tests for infra/deploy/deploy-on-ec2.sh symlink switch and auto-rollback (Linux only: needs real symlinks).
# systemctl, curl, install, chown and sleep are replaced by stubs on PATH, so no root or systemd is needed.
# Run: bash infra/deploy/deploy-on-ec2.test.sh

set -uo pipefail

SCRIPT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/deploy-on-ec2.sh"
REAL_SLEEP="$(command -v sleep)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

STUB_BIN="$WORK/bin"
mkdir -p "$STUB_BIN"

# systemctl: logs every call; `restart` fails while `current` points at $FAIL_RESTART_RELEASE.
cat >"$STUB_BIN/systemctl" <<'EOF'
#!/usr/bin/env bash
echo "systemctl $*" >>"$STUB_LOG"
if [ "$1" = "restart" ] && [ "$(basename "$(readlink -f "$APP_ROOT/current")")" = "${FAIL_RESTART_RELEASE:-}" ]; then
  exit 1
fi
exit 0
EOF

# curl (health check): fails while `current` points at $FAIL_HEALTH_RELEASE.
cat >"$STUB_BIN/curl" <<'EOF'
#!/usr/bin/env bash
if [ "$(basename "$(readlink -f "$APP_ROOT/current")")" = "${FAIL_HEALTH_RELEASE:-}" ]; then
  exit 22
fi
exit 0
EOF

# install -d [-o U] [-g G] [-m M] DIR: create the directory, ignore ownership.
cat >"$STUB_BIN/install" <<'EOF'
#!/usr/bin/env bash
mkdir -p "${@: -1}"
EOF

printf '#!/usr/bin/env bash\nexit 0\n' >"$STUB_BIN/chown"
printf '#!/usr/bin/env bash\nexec %q 0.05\n' "$REAL_SLEEP" >"$STUB_BIN/sleep"
chmod +x "$STUB_BIN"/*

# Release archive with the two executables the script chmods.
mkdir -p "$WORK/pkg"
touch "$WORK/pkg/ExamMaker.Api" "$WORK/pkg/ExamMaker.Worker"
tar -czf "$WORK/release.tar.gz" -C "$WORK/pkg" .

FAILURES=0
CASE_DIR=""
RC=0
OUTPUT=""

# run_case NAME WITH_PREVIOUS(yes|no) [VAR=VALUE...]: deploys release "new" over optional release "old".
run_case() {
  local name="$1" with_prev="$2"
  shift 2
  CASE_DIR="$WORK/$name"
  mkdir -p "$CASE_DIR/app/releases"
  if [ "$with_prev" = "yes" ]; then
    mkdir -p "$CASE_DIR/app/releases/old"
    ln -s "$CASE_DIR/app/releases/old" "$CASE_DIR/app/current"
  fi
  : >"$CASE_DIR/stub.log"
  RC=0
  OUTPUT="$(env "$@" \
    PATH="$STUB_BIN:$PATH" \
    STUB_LOG="$CASE_DIR/stub.log" \
    APP_ROOT="$CASE_DIR/app" \
    APP_USER=nobody \
    RELEASE_ID=new \
    ARCHIVE_PATH="$WORK/release.tar.gz" \
    SKIP_MIGRATIONS=1 \
    HEALTH_TIMEOUT_SECONDS=1 \
    bash "$SCRIPT" 2>&1)" || RC=$?
}

current_release() {
  basename "$(readlink -f "$CASE_DIR/app/current")"
}

restart_count() {
  grep -c '^systemctl restart' "$CASE_DIR/stub.log" || true
}

check() {
  local name="$1" condition="$2"
  if eval "$condition"; then
    echo "ok   - $name"
  else
    echo "FAIL - $name ($condition)"
    echo "$OUTPUT" | sed 's/^/       | /'
    FAILURES=$((FAILURES + 1))
  fi
}

run_case restart-fails yes FAIL_RESTART_RELEASE=new
check "restart failure exits non-zero" '[ "$RC" -ne 0 ]'
check "restart failure restores previous symlink" '[ "$(current_release)" = old ]'
check "restart failure restarts previous release" '[ "$(restart_count)" -eq 2 ]'
check "restart failure reports systemctl error" '[[ "$OUTPUT" == *"systemctl restart failed"* ]]'

run_case health-fails yes FAIL_HEALTH_RELEASE=new
check "health failure exits non-zero" '[ "$RC" -ne 0 ]'
check "health failure restores previous symlink" '[ "$(current_release)" = old ]'

run_case restart-fails-no-previous no FAIL_RESTART_RELEASE=new
check "restart failure without previous exits non-zero" '[ "$RC" -ne 0 ]'
check "restart failure without previous warns" '[[ "$OUTPUT" == *"No previous release available"* ]]'

run_case success yes
check "healthy deploy exits zero" '[ "$RC" -eq 0 ]'
check "healthy deploy switches symlink" '[ "$(current_release)" = new ]'
check "healthy deploy restarts once" '[ "$(restart_count)" -eq 1 ]'

if [ "$FAILURES" -ne 0 ]; then
  echo "$FAILURES check(s) failed."
  exit 1
fi
echo "All checks passed."
