#!/usr/bin/env bash
# Refuses personal data in this public repo: data files, bank account numbers, and words from a private list.
#   check-private.sh --staged   the commit hook
#   check-private.sh --all      every tracked file; factory verify and CI
# The private word list is ~/pennywise-private/blocked-words.txt (one per line), or $PENNYWISE_BLOCKED_WORDS.
# CI does not have that list and checks the rest.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
words=${PENNYWISE_BLOCKED_WORDS:-$HOME/pennywise-private/blocked-words.txt}
# Real amounts of the owner, one per line, for example 1.234,56. Also only on his machine.
amounts=${PENNYWISE_BLOCKED_AMOUNTS:-$HOME/pennywise-private/blocked-amounts.txt}
case "${1:---staged}" in
  --staged) list() { git diff --cached --name-only --diff-filter=ACMR -z; }; show() { git show ":$1"; } ;;
  --all)    list() { git ls-files -z; }; show() { if [ -f "$1" ]; then cat "$1"; fi; } ;;
  *) echo "use --staged or --all" >&2; exit 2 ;;
esac
patterns=$(mktemp); trap 'rm -f "$patterns"' EXIT; trap 'exit 130' INT; trap 'exit 143' TERM
if [ -f "$words" ]; then grep -v '^[[:space:]]*$' "$words" > "$patterns" || true
elif [ -z "${CI:-}" ]; then echo "note: no word list at $words, names are not checked" >&2; fi
fail=0
refuse() { echo "refused: $1"; fail=1; }
while IFS= read -r -d '' f; do
  shopt -s nocasematch
  case "$f" in
    private/*|data/*) refuse "$f is in a private folder"; continue ;;
    samples/*) ;;
    *.xlsx|*.xls|*.ods|*.csv|*.tsv|*.mt940|*.sta|*.pdf) refuse "$f is a data file outside samples/"; continue ;;
  esac
  shopt -u nocasematch
  body=$(show "$f" | tr -d '\0')
  # Any Dutch account number. Test data uses the made-up bank code TEST.
  ibans=$(grep -oiE 'NL[0-9]{2} ?[A-Z]{4}( ?[0-9]){10}' <<<"$body" | grep -viE '^NL[0-9]{2} ?TEST' || true)
  [ -z "$ibans" ] || refuse "$f contains a bank account number"
  # The matching word itself is not printed: this output can end up in a public pull request.
  # An amount can have its cents in a tag of their own. The line is named, the amount is not.
  if [ -s "$amounts" ]; then
    lines=$(sed -E 's#</?small>##g; s/<[^>]*>/ /g' <<<"$body" | grep -nwFf "$amounts" | cut -d: -f1 | head -5 | tr '\n' ' ' || true)
    [ -z "$lines" ] || refuse "$f has an amount from the real data of the owner, line $lines: use a made-up one"
  fi
  if [ -s "$patterns" ] && grep -qiwFf "$patterns" <<<"$body"; then refuse "$f contains a word from the private list"; fi
done < <(list)
exit $fail
