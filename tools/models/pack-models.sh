#!/usr/bin/env bash
# Packs the model packages of Tesseract.Managed:
#   Tesseract.Managed.Models.<code>       one language, its tessdata_fast and tessdata_best models (languages.tsv);
#                                         eng has only best, because English fast is part of Tesseract.Managed itself;
#   Tesseract.Managed.Models.Set.<name>   a set of languages: a package with dependencies only (sets.tsv);
#   Tesseract.Managed.Models.All          every language package, dependencies only.
# The models are downloaded at the pinned commits and checked against src/Tesseract.Managed/Facade/ModelManifest.tsv (size
# and SHA-256); downloads are kept in the cache folder. The application chooses what is copied with the MSBuild property
# TesseractModels: fast (default), best or both (package/Model.targets).
#
# Usage: tools/models/pack-models.sh [--out DIR] [--cache DIR] [NAME...]
#   NAME is a language code (rus), a set (Set.WesternEurope) or All; without names everything is packed.
#        tools/models/pack-models.sh --core
#   only puts English fast into src/Tesseract.Managed/models/fast for "dotnet pack" of Tesseract.Managed.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
MANIFEST="$REPO_ROOT/src/Tesseract.Managed/Facade/ModelManifest.tsv"
LANGUAGES="$SCRIPT_DIR/languages.tsv"
SETS="$SCRIPT_DIR/sets.tsv"
PROJECT="$SCRIPT_DIR/package/ModelPackage.csproj"
TARGETS="$SCRIPT_DIR/package/Model.targets"
ICON="$REPO_ROOT/src/Tesseract.Managed/icon.png"
VERSION="${MODELS_VERSION:-4.1.1}"
PREFIX="Tesseract.Managed.Models"
URL="https://github.com/sensboston/Tesseract.Managed"

OUT="$REPO_ROOT/artifacts/model-packages"
CACHE="${MODEL_CACHE_DIR:-$REPO_ROOT/artifacts/model-cache}"
names=()
core=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --out) OUT="$2"; shift 2 ;;
    --cache) CACHE="$2"; shift 2 ;;
    --core) core=1; shift ;;
    -h|--help) sed -n '2,15p' "$0"; exit 0 ;;
    *) names+=("$1"); shift ;;
  esac
done

log() { echo "[pack-models] $*" >&2; }
die() { log "ERROR: $*"; exit 1; }
xml() { sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g' <<< "$1"; }

language_name() { awk -F'\t' -v c="$1" '$1 == c {print $2}' "$LANGUAGES"; }
all_languages() { grep -v '^#' "$LANGUAGES" | cut -f1; }
all_sets() { grep -v '^#' "$SETS" | cut -f1; }

# Puts the model of a language and variant into a folder; returns 1 when the variant has no such model.
fetch() {
  local variant="$1" lang="$2" dest="$3"
  local line commit size sha file cached
  line="$(awk -F'\t' -v v="$variant" -v p="$lang.traineddata" '$1 == v && $2 == p {print $3 "\t" $4}' "$MANIFEST")"
  [[ -n "$line" ]] || return 1
  size="${line%%$'\t'*}"
  sha="${line##*$'\t'}"
  commit="$(awk -F'\t' -v v="$variant" '$1 == "commit" && $2 == v {print $3}' "$MANIFEST")"
  cached="$CACHE/$variant/$lang.traineddata"
  mkdir -p "$CACHE/$variant" "$dest"
  if [[ ! -f "$cached" || "$(sha256sum "$cached" | awk '{print $1}')" != "$sha" ]]; then
    log "downloading $variant/$lang ($size bytes)"
    curl --fail --silent --show-error --location --retry 3 --retry-delay 2 --output "$cached.part" \
      "https://raw.githubusercontent.com/tesseract-ocr/tessdata_$variant/$commit/$lang.traineddata"
    [[ "$(wc -c < "$cached.part" | tr -d '[:space:]')" == "$size" ]] || die "size mismatch for $variant/$lang"
    [[ "$(sha256sum "$cached.part" | awk '{print $1}')" == "$sha" ]] || die "SHA-256 mismatch for $variant/$lang"
    mv "$cached.part" "$cached"
  fi
  cp "$cached" "$dest/$lang.traineddata"
}

# Writes the nuspec and packs it. $1 id, $2 title, $3 description, $4 tags, $5 stage folder, $6 dependency ids (space
# separated), $7 1 when the stage has model files.
pack() {
  local id="$1" title="$2" description="$3" tags="$4" stage="$5" deps="$6" models="$7"
  cp "$ICON" "$stage/icon.png"
  {
    echo '<?xml version="1.0" encoding="utf-8"?>'
    echo '<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">'
    echo '  <metadata>'
    echo "    <id>$id</id>"
    echo "    <version>$VERSION</version>"
    echo "    <title>$(xml "$title")</title>"
    echo '    <authors>sensboston</authors>'
    echo '    <license type="expression">Apache-2.0</license>'
    echo '    <copyright>Models: Copyright (c) Tesseract authors (tessdata_fast, tessdata_best); packaging: Copyright (c) 2026 sensboston</copyright>'
    echo '    <icon>icon.png</icon>'
    echo '    <readme>README.md</readme>'
    echo "    <projectUrl>$URL</projectUrl>"
    echo "    <description>$(xml "$description")</description>"
    echo "    <tags>$tags</tags>"
    if [[ -n "$deps" ]]; then
      echo '    <dependencies>'
      local dep
      for dep in $deps; do echo "      <dependency id=\"$dep\" version=\"$VERSION\" />"; done
      echo '    </dependencies>'
    fi
    echo '  </metadata>'
    echo '  <files>'
    if [[ "$models" == 1 ]]; then
      # Each model named with its folder: NuGet expands "tessdata/**" differently on Windows and Linux, and 4.1.0, packed
      # on Linux, put the variant folders at the root (fast/, best/), where Model.targets does not look.
      local model variant
      while IFS= read -r model; do
        variant="$(basename "$(dirname "$model")")"
        echo "    <file src=\"tessdata/$variant/$(basename "$model")\" target=\"tessdata/$variant\" />"
      done < <(find "$stage/tessdata" -name '*.traineddata' | sort)
      echo "    <file src=\"buildTransitive/$id.targets\" target=\"buildTransitive\" />"
    fi
    echo '    <file src="icon.png" target="" />'
    echo '    <file src="README.md" target="" />'
    echo '  </files>'
    echo '</package>'
  } > "$stage/$id.nuspec"
  dotnet pack "$PROJECT" -c Release -o "$OUT" --nologo -v q \
    -p:NuspecFile="$(native "$stage/$id.nuspec")" -p:NuspecBasePath="$(native "$stage")" \
    -p:BaseIntermediateOutputPath="$(native "$WORK/obj/$id")/" >/dev/null \
    || die "dotnet pack failed for $id"
  [[ "$models" == 1 ]] && check_layout "$OUT/$id.$VERSION.nupkg" "$stage"
  log "packed $id $VERSION"
}

# The package holds every model of the stage at tessdata/<variant>/, the path Model.targets copies from, and no model
# anywhere else: a package that would copy nothing is not published.
check_layout() {
  local package="$1" stage="$2" entries model rel
  entries="$(unzip -Z1 "$package")" || die "cannot list $package"
  while IFS= read -r model; do
    rel="tessdata/${model#"$stage/tessdata/"}"
    grep -qx "$rel" <<< "$entries" || die "$(basename "$package") lacks $rel"
  done < <(find "$stage/tessdata" -name '*.traineddata')
  if grep '\.traineddata$' <<< "$entries" | grep -qv '^tessdata/\(fast\|best\)/'; then
    die "$(basename "$package") has models outside tessdata/fast and tessdata/best"
  fi
}

native() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else echo "$1"; fi; }

pack_language() {
  local code="$1" name stage variants="" readme_variants
  name="$(language_name "$code")"
  [[ -n "$name" ]] || die "unknown language $code (see languages.tsv)"
  local id="$PREFIX.$code"
  stage="$WORK/$id"
  rm -rf "$stage"; mkdir -p "$stage/buildTransitive"
  if [[ "$code" != eng ]] && fetch fast "$code" "$stage/tessdata/fast"; then variants="fast"; fi
  if fetch best "$code" "$stage/tessdata/best"; then variants="${variants:+$variants }best"; fi
  [[ -n "$variants" ]] || die "no model for $code"
  cp "$TARGETS" "$stage/buildTransitive/$id.targets"
  local description
  if [[ "$code" == eng ]]; then
    description="The English model of tessdata_best (float, slower and more exact) for Tesseract.Managed. English of tessdata_fast is part of Tesseract.Managed itself. Copied to tessdata/best next to the application with TesseractModels=best or both."
  elif [[ "$variants" == fast ]]; then
    description="The $name model of tessdata_fast for Tesseract.Managed ($code; tessdata_best has no such model). Copied to tessdata/fast next to the application."
  else
    description="The $name models of tessdata_fast and tessdata_best for Tesseract.Managed ($code). The MSBuild property TesseractModels chooses what is copied next to the application: fast (default), best or both."
  fi
  readme_variants="$(sed 's/ / and /' <<< "$variants")"
  cat > "$stage/README.md" <<EOF
# $id

The $name models ($readme_variants) for [Tesseract.Managed]($URL), language code \`$code\`.

The models are copied to \`tessdata/fast\` and \`tessdata/best\` next to the application, where \`OcrModelStore\` finds them
without the network. Choose what is copied in the project file:

\`\`\`xml
<PropertyGroup>
  <TesseractModels>fast</TesseractModels> <!-- fast (default), best or both -->
</PropertyGroup>
\`\`\`

\`\`\`csharp
var store = new OcrModelStore(OcrModelStore.DefaultCacheDirectory);
OcrModel model = await store.LoadAsync("$code", ModelVariant.Fast);
\`\`\`

The models are the files of tessdata_fast and tessdata_best (Apache-2.0) at the commits that Tesseract.Managed pins; their
sizes and SHA-256 are checked.
EOF
  pack "$id" "Tesseract.Managed $name model" "$description" "tesseract ocr tessdata traineddata model $code" "$stage" "" 1
}

pack_set() {
  local set="$1" title langs id stage deps="" code list=""
  if [[ "$set" == All ]]; then
    id="$PREFIX.All"; title="all languages"; langs="$(all_languages | tr '\n' ' ')"
  else
    set="${set#Set.}"
    title="$(awk -F'\t' -v s="$set" '$1 == s {print $2}' "$SETS")"
    langs="$(awk -F'\t' -v s="$set" '$1 == s {print $3}' "$SETS")"
    [[ -n "$langs" ]] || die "unknown set $set (see sets.tsv)"
    id="$PREFIX.Set.$set"
  fi
  for code in $langs; do
    deps="$deps $PREFIX.$code"
    list="$list, $(language_name "$code")"
  done
  list="${list#, }"
  stage="$WORK/$id"
  rm -rf "$stage"; mkdir -p "$stage"
  cat > "$stage/README.md" <<EOF
# $id

The models of $title for [Tesseract.Managed]($URL): $list.

This package has no files of its own; it depends on the language packages \`$PREFIX.<code>\`. The MSBuild property
\`TesseractModels\` chooses what they copy next to the application: \`fast\` (default), \`best\` or \`both\`.
EOF
  pack "$id" "Tesseract.Managed models: $title" "The models of $title for Tesseract.Managed: $list. Depends on the language packages; TesseractModels=fast (default), best or both chooses what is copied." \
    "tesseract ocr tessdata traineddata model" "$stage" "$deps" 0
}

if [[ "$core" == 1 ]]; then
  fetch fast eng "$REPO_ROOT/src/Tesseract.Managed/models/fast" || die "no English fast in the manifest"
  log "done: src/Tesseract.Managed/models/fast/eng.traineddata"
  exit 0
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$OUT"
if [[ ${#names[@]} -eq 0 ]]; then
  mapfile -t names < <(all_languages; all_sets | sed 's/^/Set./'; echo All)
fi
for n in "${names[@]}"; do
  case "$n" in
    All|Set.*) pack_set "$n" ;;
    *) pack_language "$n" ;;
  esac
done
log "done: $OUT"
