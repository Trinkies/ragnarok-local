#!/usr/bin/env bash
# Stop hook: before Claude reports "done", build and run the unit tests if C# code changed.
# Exit code 2 sends the failure back to Claude, which then keeps working instead of stopping.
set -uo pipefail

input="$(cat)"
cd "${CLAUDE_PROJECT_DIR:-.}" || exit 0

# Avoid endless loops: if this stop was already triggered by this hook, let Claude stop.
if printf '%s' "$input" | grep -q '"stop_hook_active"[[:space:]]*:[[:space:]]*true'; then
  exit 0
fi

# Only run when C# or project files differ from HEAD (staged, unstaged or untracked).
changed="$(git status --porcelain -- '*.cs' '*.razor' '*.csproj' '*.props' 2>/dev/null)"
if [ -z "$changed" ]; then
  exit 0
fi

if ! output="$(dotnet build ragnarok-local.slnx --nologo -v q 2>&1)"; then
  printf 'Build failed. Fix it before finishing:\n%s\n' "$(printf '%s' "$output" | grep -E 'error|warning' | head -n 30)" >&2
  exit 2
fi

if ! output="$(dotnet test tests/Ragnarok.UnitTests --no-build --nologo -v q 2>&1)"; then
  printf 'Unit tests failed. Fix them before finishing:\n%s\n' "$(printf '%s' "$output" | tail -n 40)" >&2
  exit 2
fi

exit 0
