#!/usr/bin/env bash
# Publishes the Reader sample as portable, self-contained builds: one folder per platform with the program, the .NET runtime
# and the models of the packages (eng, rus and spa, fast and best) in tessdata next to the executable. Nothing has to be
# installed on the target machine.
#
#   tools/publish-reader.sh                      # win-x64, linux-x64 and osx-arm64
#   tools/publish-reader.sh linux-x64            # one platform
#
# Output: artifacts/reader/<rid>/ and one archive per platform: tesseract-reader-<rid>.zip for Windows (when zip is installed),
# tesseract-reader-<rid>.tar.gz for Linux and macOS. The tar.gz is made with GNU tar so that it is right even when the script runs
# on Windows, where files have no Unix mode: every file is 644, directories and the program (tesseract-reader) are 755, owner 0.
# The Reader project has no native binaries of its own; the native libraries in the folder are the ones of Avalonia (Skia).
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
PROJECT="$REPO_ROOT/samples/Reader/Tesseract.Managed.Reader/Tesseract.Managed.Reader.csproj"
OUT="${OUT:-$REPO_ROOT/artifacts/reader}"
TRIM="${TRIM:-false}"

log() { echo "[publish-reader] $*" >&2; }
die() { log "ERROR: $*"; exit 1; }

# tar.gz of one folder with the Unix modes set by tar itself (the file system of Windows has none, and Git Bash shows every
# .dll as executable): directories 755, the program (tesseract-reader) 755, every other file 644. Needs GNU tar.
make_tar() {
  local rid="$1" archive="$OUT/tesseract-reader-$1.tar.gz" tarfile="$OUT/tesseract-reader-$1.tar"
  command -v gzip >/dev/null 2>&1 || { log "no gzip, skipping the archive of $rid"; return 0; }
  tar --version 2>/dev/null | grep -q "GNU tar" || { log "no GNU tar, skipping the archive of $rid"; return 0; }
  rm -f "$archive" "$tarfile"
  local common=(-C "$OUT" --owner=0 --group=0 --numeric-owner --no-recursion)
  (cd "$OUT" && find "$rid" -type d | LC_ALL=C sort) | tar -cf "$tarfile" "${common[@]}" --mode=755 -T -
  (cd "$OUT" && find "$rid" -type f ! -name tesseract-reader | LC_ALL=C sort) | tar -rf "$tarfile" "${common[@]}" --mode=644 -T -
  tar -rf "$tarfile" "${common[@]}" --mode=755 "$rid/tesseract-reader"
  gzip -9 -f "$tarfile"
  log "archive: $archive ($(du -h "$archive" | cut -f1))"
}

if [[ $# -gt 0 ]]; then
  RIDS=("$@")
else
  RIDS=(win-x64 linux-x64 osx-arm64)
fi

for rid in "${RIDS[@]}"; do
  dest="$OUT/$rid"
  log "publishing $rid to $dest"
  rm -rf "$dest"
  dotnet publish "$PROJECT" -c Release -r "$rid" --self-contained true \
    -p:PublishTrimmed="$TRIM" -p:DebugType=none -p:DebugSymbols=false \
    -o "$dest"
  find "$dest" -name "*.pdb" -delete
  [[ -f "$dest/tessdata/fast/eng.traineddata" && -f "$dest/tessdata/best/rus.traineddata" ]] || die "no models in $dest/tessdata"
  cp "$REPO_ROOT/LICENSE" "$dest/LICENSE.txt"
  case "$rid" in
    win-*)
      if command -v zip >/dev/null 2>&1; then
        (cd "$OUT" && rm -f "tesseract-reader-$rid.zip" && zip -qr "tesseract-reader-$rid.zip" "$rid")
      fi
      ;;
    *)
      make_tar "$rid"
      ;;
  esac
  log "done: $rid ($(du -sh "$dest" | cut -f1))"
done
