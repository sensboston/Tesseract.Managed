#!/usr/bin/env bash
# Publishes the Reader for the browser (samples/Reader/Tesseract.Managed.Reader.Browser) into artifacts/web: the AOT compiled
# app and the models it loads from the site at start, models/fast/<lang>.traineddata (they tell the languages; the pages are
# recognized by the server of the site), taken from the model packages that the desktop Reader copies next to its program.
#
#   tools/publish-web.sh                   # build into artifacts/web
#   DEPLOY=user@host:/var/www/site tools/publish-web.sh
#                                          # and copy it to a web server (ssh; SSH_KEY=path for a key)
#
# The page runs .NET on one thread, so it needs no special headers; freeocr.app sends the cross-origin isolation headers
# anyway (Cross-Origin-Opener-Policy: same-origin, Cross-Origin-Embedder-Policy: require-corp), which do no harm.
# Needs the wasm-tools workload (dotnet workload install wasm-tools).
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
BROWSER="$REPO_ROOT/samples/Reader/Tesseract.Managed.Reader.Browser/Tesseract.Managed.Reader.Browser.csproj"
DESKTOP="$REPO_ROOT/samples/Reader/Tesseract.Managed.Reader/Tesseract.Managed.Reader.csproj"
OUT="${OUT:-$REPO_ROOT/artifacts/web}"
LANGS=(eng rus spa)

log() { echo "[publish-web] $*" >&2; }
die() { log "ERROR: $*"; exit 1; }

log "building the desktop Reader for its models"
dotnet build "$DESKTOP" -c Release -o "$OUT.models" >/dev/null
rm -rf "$OUT"
log "publishing the browser app (AOT, this takes a while)"
dotnet publish "$BROWSER" -c Release -o "$OUT.publish"
mv "$OUT.publish/wwwroot" "$OUT"
rm -rf "$OUT.publish"
for kind in fast; do
  mkdir -p "$OUT/models/$kind"
  for lang in "${LANGS[@]}"; do
    src="$OUT.models/tessdata/$kind/$lang.traineddata"
    [[ -f "$src" ]] || die "no $src"
    cp "$src" "$OUT/models/$kind/"
  done
done
rm -rf "$OUT.models"
# Two sample pages to try the app with: https://<site>/?open=samples/phototest.tif
mkdir -p "$OUT/samples"
cp "$REPO_ROOT/samples/images/phototest.tif" "$REPO_ROOT/samples/images/p16_cyrillic_onecol.png" "$OUT/samples/"
# More sample files that are not in the repository (books), from a folder: EXTRA_SAMPLES=dir
if [[ -n "${EXTRA_SAMPLES:-}" ]]; then
  cp "$EXTRA_SAMPLES"/* "$OUT/samples/"
fi
# A stamp in the addresses of the two scripts that have no hash in their names, so that a cache in front of the site (Cloudflare)
# never mixes them with an older version.
stamp="$(date +%Y%m%d%H%M%S)"
sed -i "s|'./_framework/dotnet.js'|'./_framework/dotnet.js?v=$stamp'|" "$OUT/main.js"
sed -i "s|src=\"./main.js\"|src=\"./main.js?v=$stamp\"|" "$OUT/index.html"
rm -f "$OUT/main.js.gz" "$OUT/main.js.br" "$OUT/index.html.gz" "$OUT/index.html.br"
log "done: $OUT ($(du -sh "$OUT" | cut -f1))"

if [[ -n "${DEPLOY:-}" ]]; then
  host="${DEPLOY%%:*}"
  dir="${DEPLOY#*:}"
  ssh_args=()
  [[ -n "${SSH_KEY:-}" ]] && ssh_args=(-i "$SSH_KEY")
  log "copying to $DEPLOY"
  tar -C "$OUT" -czf "$OUT.tar.gz" .
  scp "${ssh_args[@]}" "$OUT.tar.gz" "$host:/tmp/reader-web.tar.gz"
  # Unpacked next to the site and swapped in, so that visitors never see half of a version.
  ssh "${ssh_args[@]}" "$host" "set -e; rm -rf $dir.new; mkdir -p $dir.new; tar -xzf /tmp/reader-web.tar.gz -C $dir.new; \
    rm -f /tmp/reader-web.tar.gz; if [ -d $dir ]; then mv $dir $dir.old; fi; mv $dir.new $dir; rm -rf $dir.old"
  rm -f "$OUT.tar.gz"
  log "deployed"
fi
