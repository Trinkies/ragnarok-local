#!/usr/bin/env bash
# PreToolUse hook for Bash.
# Blocks commands that rewrite shared history, bypass checks or could leak secrets.
set -euo pipefail

input="$(cat)"
command="$(printf '%s' "$input" | grep -o '"command"[[:space:]]*:[[:space:]]*"\([^"\\]\|\\.\)*"' | head -n1 | sed 's/^"command"[[:space:]]*:[[:space:]]*"//; s/"$//' || true)"

block() {
  echo "Blocked by project guardrail: $1" >&2
  exit 2
}

case "$command" in
  *"git push"*"--force"*|*"git push"*" -f"*) block "force push is not allowed. Create a new commit instead." ;;
  *"git push"*" main"*|*"git push"*":main"*) block "never push to main directly. Push a feature branch and open a pull request." ;;
  *"--no-verify"*) block "--no-verify skips the checks this repo relies on." ;;
  *"git add -A"*|*"git add ."*|*"git add --all"*) block "stage files explicitly (git add <path>) so nothing unintended, like .env or data/, gets committed." ;;
  *"rm -rf /"*|*"rm -rf ~"*|*"rm -rf ."*) block "recursive delete of a root, home or the repository." ;;
  *"cat .env"*|*"printenv"*|*"env | "*) block "do not print environment variables or .env files; they may contain secrets." ;;
esac

exit 0
