#!/usr/bin/env bash
# Replay the workflow's release step with a fake gh. Pass a revision to reproduce the old behavior.
set -eu
if [[ $# -gt 0 ]]; then
  workflow=$(git show "$1:.github/workflows/build.yml")
else
  workflow=$(cat .github/workflows/build.yml)
fi
step=$(sed -n '/^          tag="v\$VERSION"/,$p' <<< "$workflow")
export GH_REPO=example/project GITHUB_SHA=current VERSION=1.4.0

gh() {
  case "$1 $2" in
    'release view') [[ "$published" != missing ]] ;;
    'api '*) echo "$published" ;;
    'release create') echo "$@" ;;
    *) return 2 ;;
  esac
}
export -f gh

if message=$(published=previous bash -e -c "$step"); then
  echo "A stale release was silently accepted" >&2
  exit 1
fi
[[ "$message" == *"Increment Version"* ]]
result=$(published=current bash -e -c "$step")
[[ -z "$result" ]]
result=$(published=missing bash -e -c "$step")
[[ "$result" == *"release create v1.4.0 dist/ANCAD_SQLite-manual-install-v1.4.0.zip dist/ANCAD_SQLite-nanoCAD24-26-v1.4.0.zip "* ]]
echo "Verified stale tag, same-commit rerun and two-asset release"
