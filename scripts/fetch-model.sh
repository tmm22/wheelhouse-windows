#!/usr/bin/env bash
# Downloads the subject-detection model that background removal uses (ISNet general-use, ONNX,
# Apache-2.0 — see models/README.md) and verifies its SHA-256.
#   scripts/fetch-model.sh                 # into ./models (git-ignored)
#   scripts/fetch-model.sh path/to/folder  # somewhere else, e.g. an app's output folder
set -euo pipefail

NAME="isnet-general-use.onnx"
URL="https://github.com/danielgatis/rembg/releases/download/v0.0.0/$NAME"
SHA256="60920e99c45464f2ba57bee2ad08c919a52bbf852739e96947fbb4358c0d964a"

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIR="${1:-$REPO/models}"
DEST="$DIR/$NAME"

sha256() {
    if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1
    else shasum -a 256 "$1" | cut -d' ' -f1
    fi
}

if [ -f "$DEST" ] && [ "$(sha256 "$DEST")" = "$SHA256" ]; then
    echo "$DEST is already up to date."
    exit 0
fi

mkdir -p "$DIR"
TMP="$(mktemp "${TMPDIR:-/tmp}/$NAME.XXXXXX")"
trap 'rm -f "$TMP"' EXIT

echo "Downloading $NAME (179 MB)…"
curl --fail --location --retry 3 --silent --show-error --output "$TMP" "$URL"

ACTUAL="$(sha256 "$TMP")"
if [ "$ACTUAL" != "$SHA256" ]; then
    echo "Checksum mismatch for $NAME: expected $SHA256, got $ACTUAL." >&2
    exit 1
fi

chmod 644 "$TMP"
mv "$TMP" "$DEST"
trap - EXIT
echo "Saved $DEST"
