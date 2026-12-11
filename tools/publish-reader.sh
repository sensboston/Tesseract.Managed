#!/usr/bin/env bash
# Publishes the Reader sample as one self-contained executable per platform: the program, the .NET runtime, the native
# libraries of Avalonia (Skia) and the models of the packages (eng, rus and spa, fast and best) in a single file. Nothing has
# to be installed on the target machine. On the first start the models and the native libraries are unpacked to a folder of
# the user (DOTNET_BUNDLE_EXTRACT_BASE_DIR, by default ~/.net or %TEMP%\.net), later starts reuse them.
#
#   tools/publish-reader.sh                      # win-x64, linux-x64, linux-arm64, osx-arm64 and osx-x64
#   tools/publish-reader.sh linux-x64            # one platform
#
# Output: artifacts/reader/tesseract-reader-<rid> (tesseract-reader-<rid>.exe for Windows) and SHA256SUMS.txt.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
PROJECT="$REPO_ROOT/samples/Reader/Tesseract.Managed.Reader/Tesseract.Managed.Reader.csproj"
OUT="${OUT:-$REPO_ROOT/artifacts/reader}"

log() { echo "[publish-reader] $*" >&2; }
die() { log "ERROR: $*"; exit 1; }

if [[ $# -gt 0 ]]; then
  RIDS=("$@")
else
  RIDS=(win-x64 linux-x64 linux-arm64 osx-arm64 osx-x64)
fi

mkdir -p "$OUT"
for rid in "${RIDS[@]}"; do
  build="$OUT/build-$rid"
  log "publishing $rid"
  rm -rf "$build"
  dotnet publish "$PROJECT" -c Release -r "$rid" --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false \
    -o "$build"
  case "$rid" in
    win-*) program=tesseract-reader.exe; target="tesseract-reader-$rid.exe" ;;
    *) program=tesseract-reader; target="tesseract-reader-$rid" ;;
  esac
  [[ -f "$build/$program" ]] || die "no $program in $build"
  # Everything is in the one file; whatever else publish wrote next to it is not needed.
  cp "$build/$program" "$OUT/$target"
  chmod 755 "$OUT/$target"
  rm -rf "$build"
  log "done: $target ($(du -h "$OUT/$target" | cut -f1))"
done

(cd "$OUT" && sha256sum tesseract-reader-* | sed 's/ \*/  /' > SHA256SUMS.txt)
log "checksums: $OUT/SHA256SUMS.txt"
