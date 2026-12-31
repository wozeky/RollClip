#!/usr/bin/env bash
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PKG_DIR="$REPO_ROOT/native/rollclip_blood"
OUT_LIB_DIR="$PKG_DIR/bin/linux-x64"
OUT_HDR_DIR="$PKG_DIR/include"

export PATH="$HOME/.blood/bin:$PATH"
if ! command -v blood >/dev/null 2>&1; then
  echo "error: blood compiler not found on PATH (expected ~/.blood/bin/blood)" >&2
  exit 1
fi

mkdir -p "$OUT_LIB_DIR" "$OUT_HDR_DIR"

echo "==> Blood toolchain: $(blood --version)"
echo "==> Checking rollclip_blood..."
(cd "$PKG_DIR" && blood check)

echo "==> Testing rollclip_blood..."
(cd "$PKG_DIR" && blood test)

echo "==> Building librollclip_blood.so (release cdylib + C11 header)..."
(cd "$PKG_DIR" && blood build rollclip_blood --emit cdylib --emit-header "$OUT_HDR_DIR/rollclip_blood.h" --release -o "$OUT_LIB_DIR/librollclip_blood.so")

ls -lh "$OUT_LIB_DIR/librollclip_blood.so" "$OUT_HDR_DIR/rollclip_blood.h"
