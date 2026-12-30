#!/usr/bin/env bash
# Scores the public fixtures against their baselines, each first without an embedding model and then with the default
# one, which `doclens models` fetches if it is not on disk:
#
#   eval/run.sh [--write] [<fixture> ...]
#
# --write writes those fixtures' baselines anew instead. Without a name every fixture runs. It needs the Release build,
# bash and git.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

doclens=(dotnet src/bin/Release/net10.0/doclens.dll)
# Fetched corpora, and the vectors, which a later run uses again.
work=artifacts/eval

mode=--baseline
if [ "${1:-}" = --write ]; then mode=--write-baseline; shift; fi
fixtures=("$@")
if [ ${#fixtures[@]} -eq 0 ]; then
  for dir in eval/fixtures/*/ eval/fetched/*/; do fixtures+=("$(basename "$dir")"); done
fi

# fetch <corpus file> <folder>: the files the corpus file names, at its commit, and nothing else of the repository.
fetch() {
  local commit
  commit="$(git config -f "$1" corpus.commit)"
  git init -q "$2"
  git -C "$2" config core.autocrlf false
  git -C "$2" config remote.origin.url "$(git config -f "$1" corpus.repository)"
  git config -f "$1" --get-all corpus.files | git -C "$2" sparse-checkout set --no-cone --stdin
  if [ "$(git -C "$2" rev-parse -q --verify HEAD || true)" != "$commit" ]; then
    git -C "$2" fetch -q --depth 1 --filter=blob:none origin "$commit"
    git -C "$2" checkout -q "$commit"
  fi
}

# score <fixture folder> <corpus> <configurations>: one eval, on an index of its own and with the vectors kept.
score() {
  local out
  rm -f "$work"/data/corpora/*/index.*
  if ! out="$("${doclens[@]}" eval "$1" --corpus "$2" --only "$3" --data "$work/data" "$mode" "eval/baselines/$(basename "$1").json" 2>&1)"; then
    failed+=("$(basename "$1") ($3)")
  elif grep -q ': skipped, ' <<<"$out"; then
    failed+=("$(basename "$1") ($3): not all of them ran")
  fi
  printf '%s\n\n' "$out"
}

"${doclens[@]}" models
failed=()
for name in "${fixtures[@]}"; do
  if [ -f "eval/fetched/$name/corpus" ]; then
    fixture="eval/fetched/$name"
    corpus="$work/$name"
    fetch "$fixture/corpus" "$corpus"
  else
    fixture="eval/fixtures/$name"
    corpus="$fixture/corpus"
    # A fixture with no corpus of its own asks about the example of the same name.
    [ -d "$corpus" ] || corpus="examples/$name"
  fi
  [ "$mode" = --baseline ] || rm -f "eval/baselines/$name.json"
  DOCLENS_EMBEDDINGS=off score "$fixture" "$corpus" keyword,fuzzy
  score "$fixture" "$corpus" keyword,fuzzy,vector,hybrid
done
if [ ${#failed[@]} -gt 0 ]; then
  printf 'failed: %s\n' "${failed[@]}" >&2
  exit 1
fi
