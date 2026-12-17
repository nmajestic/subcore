#!/usr/bin/env bash
set -euo pipefail

SUBCORE_VERSION="${SUBCORE_VERSION:-latest}"
SUBCORE_INSTALL_DIR="${SUBCORE_INSTALL_DIR:-$HOME/.local/share/subcore}"
SUBCORE_BIN_DIR="${SUBCORE_BIN_DIR:-$HOME/.local/bin}"
SUBCORE_REPO="${SUBCORE_REPO:-nmajestic/subcore}"

SKIP_HOST_INSTALL=0
FROM_TARBALL=""
EXPECTED_CHECKSUM=""

usage() {
  cat <<'EOF'
Usage: install.sh [options]

Options:
  --skip-host-install         Skip running 'subcore install' after installing binaries
  --from-tarball <path>       Install from a local subcore-linux-x64.tar.gz tarball
  --checksum <sha256>         Expected SHA-256 checksum when using --from-tarball
  -h, --help                  Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --skip-host-install)
      SKIP_HOST_INSTALL=1
      shift
      ;;
    --from-tarball)
      if [[ $# -lt 2 ]]; then
        echo "Error: --from-tarball requires a file path." >&2
        exit 1
      fi
      FROM_TARBALL="$2"
      shift 2
      ;;
    --checksum)
      if [[ $# -lt 2 ]]; then
        echo "Error: --checksum requires a SHA-256 hex value." >&2
        exit 1
      fi
      EXPECTED_CHECKSUM="$2"
      shift 2
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "Error: Unknown option '$1'." >&2
      usage >&2
      exit 1
      ;;
  esac
done

OS="$(uname -s)"
ARCH="$(uname -m)"
if [[ "$OS" == MINGW* || "$OS" == MSYS* || "$OS" == CYGWIN* ]]; then
  echo "Error: This installer is for Linux. On Windows x64, run this in PowerShell instead:" >&2
  echo "  irm https://raw.githubusercontent.com/nmajestic/subcore/main/scripts/install.ps1 | iex" >&2
  exit 1
fi
if [[ "$OS" != "Linux" || "$ARCH" != "x86_64" ]]; then
  echo "Error: Unsupported platform '${OS}/${ARCH}'. Subcore supports Linux x86_64 and Windows x64." >&2
  exit 1
fi

for cmd in tar sha256sum mktemp; do
  if ! command -v "$cmd" >/dev/null 2>&1; then
    echo "Error: Required command '$cmd' is not installed." >&2
    exit 1
  fi
done

DOWNLOAD_DIR=""
STAGING_DIR=""

cleanup() {
  if [[ -n "$DOWNLOAD_DIR" && -d "$DOWNLOAD_DIR" ]]; then
    rm -rf "$DOWNLOAD_DIR"
  fi
  if [[ -n "$STAGING_DIR" && -d "$STAGING_DIR" ]]; then
    rm -rf "$STAGING_DIR"
  fi
}
trap cleanup EXIT

TARBALL_PATH=""
if [[ -n "$FROM_TARBALL" ]]; then
  if [[ ! -f "$FROM_TARBALL" ]]; then
    echo "Error: Tarball not found at '$FROM_TARBALL'." >&2
    exit 1
  fi
  if [[ -z "$EXPECTED_CHECKSUM" ]]; then
    echo "Error: --checksum <sha256> is required when using --from-tarball." >&2
    exit 1
  fi
  TARBALL_PATH="$FROM_TARBALL"
else
  if ! command -v curl >/dev/null 2>&1; then
    echo "Error: Required command 'curl' is not installed." >&2
    exit 1
  fi

  DOWNLOAD_DIR="$(mktemp -d)"
  if [[ "$SUBCORE_VERSION" == "latest" ]]; then
    BASE_URL="https://github.com/${SUBCORE_REPO}/releases/latest/download"
  else
    BASE_URL="https://github.com/${SUBCORE_REPO}/releases/download/${SUBCORE_VERSION}"
  fi

  TARBALL_PATH="${DOWNLOAD_DIR}/subcore-linux-x64.tar.gz"
  CHECKSUMS_PATH="${DOWNLOAD_DIR}/SHA256SUMS.txt"

  echo "Downloading Subcore (${SUBCORE_VERSION}) from ${BASE_URL}..."
  curl -fsSL "${BASE_URL}/subcore-linux-x64.tar.gz" -o "$TARBALL_PATH"
  curl -fsSL "${BASE_URL}/SHA256SUMS.txt" -o "$CHECKSUMS_PATH"

  EXPECTED_CHECKSUM="$(awk '$2 ~ /^(\*|\.\/)?subcore-linux-x64\.tar\.gz$/ { print $1; exit }' "$CHECKSUMS_PATH")"
  if [[ -z "$EXPECTED_CHECKSUM" ]]; then
    echo "Error: Could not find subcore-linux-x64.tar.gz entry in SHA256SUMS.txt." >&2
    exit 1
  fi
fi

ACTUAL_CHECKSUM="$(sha256sum "$TARBALL_PATH" | awk '{ print tolower($1) }')"
EXPECTED_LOWER="$(printf '%s' "$EXPECTED_CHECKSUM" | tr '[:upper:]' '[:lower:]')"
if [[ "$ACTUAL_CHECKSUM" != "$EXPECTED_LOWER" ]]; then
  echo "Error: SHA-256 checksum mismatch for subcore-linux-x64.tar.gz." >&2
  echo "  Expected: $EXPECTED_LOWER" >&2
  echo "  Actual:   $ACTUAL_CHECKSUM" >&2
  exit 1
fi

mkdir -p "$SUBCORE_INSTALL_DIR" "$SUBCORE_BIN_DIR"
STAGING_DIR="$(mktemp -d "${SUBCORE_INSTALL_DIR}/.staging.XXXXXX")"

tar -xzf "$TARBALL_PATH" -C "$STAGING_DIR"

if [[ ! -f "$STAGING_DIR/subcore" || ! -f "$STAGING_DIR/subcore-mcp" ]]; then
  echo "Error: Archive is missing expected 'subcore' or 'subcore-mcp' binary." >&2
  exit 1
fi

chmod 0755 "$STAGING_DIR/subcore" "$STAGING_DIR/subcore-mcp"

# Atomic rename on the same filesystem avoids ETXTBSY if subcore-mcp is currently running.
mv -f "$STAGING_DIR/subcore" "$SUBCORE_INSTALL_DIR/subcore"
mv -f "$STAGING_DIR/subcore-mcp" "$SUBCORE_INSTALL_DIR/subcore-mcp"

if [[ -d "$STAGING_DIR/link" ]]; then
  if [[ -d "$SUBCORE_INSTALL_DIR/link" ]]; then
    mv "$SUBCORE_INSTALL_DIR/link" "$STAGING_DIR/link.old"
  fi
  mv "$STAGING_DIR/link" "$SUBCORE_INSTALL_DIR/link"
fi

for bin_name in subcore subcore-mcp; do
  TMP_LINK="${SUBCORE_BIN_DIR}/.${bin_name}.tmp.$$"
  ln -s "${SUBCORE_INSTALL_DIR}/${bin_name}" "$TMP_LINK"
  mv -f "$TMP_LINK" "${SUBCORE_BIN_DIR}/${bin_name}"
done

echo "Installed Subcore to ${SUBCORE_INSTALL_DIR}"
echo "Symlinked binaries in ${SUBCORE_BIN_DIR}"

if [[ ":${PATH}:" != *":${SUBCORE_BIN_DIR}:"* ]]; then
  echo "Note: ${SUBCORE_BIN_DIR} is not on your PATH."
  echo "Add it with: export PATH=\"${SUBCORE_BIN_DIR}:\$PATH\""
fi

if [[ "$SKIP_HOST_INSTALL" -eq 0 ]]; then
  "${SUBCORE_BIN_DIR}/subcore" install
fi
