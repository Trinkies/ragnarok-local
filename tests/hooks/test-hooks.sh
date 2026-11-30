#!/usr/bin/env bash
# Verifies the Claude Code guardrail hooks. Runs in CI and locally: bash tests/hooks/test-hooks.sh
set -uo pipefail
cd "$(dirname "$0")/../.."
failures=0

expect() { # expect <exit-code> <hook> <description> <json>
  local expected="$1" hook="$2" description="$3" json="$4" actual
  printf '%s' "$json" | bash ".claude/hooks/$hook" >/dev/null 2>&1
  actual=$?
  if [ "$actual" -eq "$expected" ]; then
    echo "ok   $description"
  else
    echo "FAIL $description (expected $expected, got $actual)"
    failures=$((failures + 1))
  fi
}

# Fake credentials are assembled at runtime so secret scanners do not flag this file.
gh_token="ghp_$(printf 'a%.0s' {1..36})"
ant_key="sk-ant-$(printf 'b%.0s' {1..30})"
pem="-----BEGIN RSA ""PRIVATE KEY-----"

expect 0 guard-files.sh "normal C# file is allowed" '{"tool_name":"Write","tool_input":{"file_path":"src/A.cs","content":"class A {}"}}'
expect 0 guard-files.sh ".env.example is allowed" '{"tool_name":"Write","tool_input":{"file_path":".env.example","content":"CHAT_MODEL=llama3.2"}}'
expect 2 guard-files.sh ".env is blocked" '{"tool_name":"Write","tool_input":{"file_path":"/repo/.env","content":"X=1"}}'
expect 2 guard-files.sh "local appsettings is blocked" '{"tool_name":"Edit","tool_input":{"file_path":"src/appsettings.Development.local.json"}}'
expect 2 guard-files.sh "GitHub token in content is blocked" "{\"tool_name\":\"Write\",\"tool_input\":{\"file_path\":\"a.cs\",\"content\":\"var t = \\\"$gh_token\\\";\"}}"
expect 2 guard-files.sh "Anthropic key in content is blocked" "{\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"a.yml\",\"new_string\":\"key: $ant_key\"}}"
expect 2 guard-files.sh "private key is blocked" "{\"tool_name\":\"Write\",\"tool_input\":{\"file_path\":\"a.txt\",\"content\":\"$pem\"}}"
expect 2 guard-files.sh "password in connection string is blocked" '{"tool_name":"Write","tool_input":{"file_path":"a.json","content":"Server=x;Password=hunter22;"}}'

expect 0 guard-bash.sh "dotnet test is allowed" '{"tool_name":"Bash","tool_input":{"command":"dotnet test"}}'
expect 0 guard-bash.sh "push of a feature branch is allowed" '{"tool_name":"Bash","tool_input":{"command":"git push -u origin feature/x"}}'
expect 2 guard-bash.sh "force push is blocked" '{"tool_name":"Bash","tool_input":{"command":"git push --force origin feature/x"}}'
expect 2 guard-bash.sh "push to main is blocked" '{"tool_name":"Bash","tool_input":{"command":"git push origin main"}}'
expect 2 guard-bash.sh "--no-verify is blocked" '{"tool_name":"Bash","tool_input":{"command":"git commit --no-verify -m x"}}'
expect 2 guard-bash.sh "git add -A is blocked" '{"tool_name":"Bash","tool_input":{"command":"git add -A"}}'
expect 2 guard-bash.sh "printing .env is blocked" '{"tool_name":"Bash","tool_input":{"command":"cat .env"}}'

expect 0 format-csharp.sh "format hook never blocks" '{"tool_name":"Write","tool_input":{"file_path":"README.md"}}'

if [ "$failures" -gt 0 ]; then
  echo "$failures hook test(s) failed"
  exit 1
fi
echo "all hook tests passed"
