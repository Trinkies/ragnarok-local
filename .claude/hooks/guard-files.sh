#!/usr/bin/env bash
# PreToolUse hook for Edit|Write|MultiEdit.
# Blocks writes to secret files and content that looks like a credential.
# Exit code 2 = block; stderr is shown to Claude so it can correct course.
set -euo pipefail

input="$(cat)"

# Extract file_path without requiring jq (Git Bash on Windows often lacks it).
file_path="$(printf '%s' "$input" | grep -o '"file_path"[[:space:]]*:[[:space:]]*"[^"]*"' | head -n1 | sed 's/.*:[[:space:]]*"\(.*\)"/\1/' || true)"
file_name="$(basename "${file_path:-unknown}")"

case "$file_name" in
  .env|.env.*)
    if [ "$file_name" != ".env.example" ]; then
      echo "Blocked: $file_name may contain secrets and must not be created or edited by Claude. Use .env.example with placeholders." >&2
      exit 2
    fi
    ;;
  *.pfx|*.pem|*.key|secrets.json|appsettings.*.local.json)
    echo "Blocked: $file_name is a secret/local-only file (see .gitignore)." >&2
    exit 2
    ;;
esac

# The hook's own test fixtures intentionally contain fake credentials.
case "$file_path" in
  *tests/hooks/*) exit 0 ;;
esac

# Credential patterns: private keys, GitHub/Anthropic/OpenAI/AWS tokens, inline passwords in connection strings.
patterns='-----BEGIN [A-Z ]*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|sk-ant-[A-Za-z0-9_-]{20,}|sk-[A-Za-z0-9]{32,}|AKIA[0-9A-Z]{16}|(Password|Pwd)=[^;"$<{ ]{4,}'
if printf '%s' "$input" | grep -Eq -- "$patterns"; then
  echo "Blocked: the change contains something that looks like a credential. Use configuration/environment variables or GitHub secrets instead." >&2
  exit 2
fi

exit 0
