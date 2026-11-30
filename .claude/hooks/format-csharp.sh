#!/usr/bin/env bash
# PostToolUse hook for Edit|Write|MultiEdit: formats the C# file that was just changed.
# Never blocks; formatting problems are reported but do not stop the session.
set -uo pipefail

input="$(cat)"
file_path="$(printf '%s' "$input" | grep -o '"file_path"[[:space:]]*:[[:space:]]*"[^"]*"' | head -n1 | sed 's/.*:[[:space:]]*"\(.*\)"/\1/')"

case "$file_path" in
  *.cs)
    cd "${CLAUDE_PROJECT_DIR:-.}" || exit 0
    dotnet format whitespace ragnarok-local.slnx --include "$file_path" --verbosity quiet >/dev/null 2>&1 \
      || echo "dotnet format could not format $file_path" >&2
    ;;
esac

exit 0
