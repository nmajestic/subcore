#!/usr/bin/env bash
# Checks that a published single-file subcore can finish `subcore update` after replacing its own file.
# Usage: check-self-update.sh <path to published subcore>
set -euo pipefail

published="$1"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/home" "$work/install" "$work/release"
cp "$published" "$work/install/subcore"

# The new "subcore" only has to differ from the running one, so that nothing can be read from its path any more.
printf '#!/bin/sh\necho %s\n' "'{\"ok\":true,\"hosts\":[{\"id\":\"test\",\"status\":\"installed\"}]}'" > "$work/release/subcore"
echo new > "$work/release/subcore-mcp"
tar -czf "$work/release.tar.gz" -C "$work/release" subcore subcore-mcp

output="$(HOME="$work/home" "$work/install/subcore" update --from-tarball "$work/release.tar.gz" --install-dir "$work/install")"
echo "$output"
grep -q "Updated Subcore" <<< "$output"
grep -q "refreshed" <<< "$output"
