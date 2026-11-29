#!/bin/sh
# Writes loadstone-release.json, the release manifest the Loadstone mod manager reads, for a
# BranteAccess-<version>.zip that package.ps1 (Windows) already built. Loadstone's `package`
# command freezes loadstone-packages/brante-access.json for this version, hashes the zip, and
# embeds the release notes in every language the manifest is translated into; the result is
# then validated. Runs on the Mac (or anywhere with sh, python3 and cargo). Loadstone is a
# checkout beside this repo (../loadstone), or wherever LOADSTONE_DIR points.
#
# Usage: ./package-loadstone.sh [--version X.Y.Z] [--zip FILE] [--notes-dir DIR] [--out FILE]
#   --version    defaults to the Version constant in src/BranteAccess/Plugin.cs
#   --zip        defaults to artifacts/BranteAccess-<version>.zip
#   --notes-dir  defaults to release-notes/<version>; holds en.md plus one <lang>.md per
#                other language of the manifest's description (de.md, pt-BR.md, zh-Hans.md, ...)
#   --out        defaults to artifacts/loadstone-release.json
set -eu

repo="$(cd "$(dirname "$0")" && pwd)"
loadstone="${LOADSTONE_DIR:-$(dirname "$repo")/loadstone}"
manifest="$repo/loadstone-packages/brante-access.json"

version=""
zip=""
notes_dir=""
out=""
while [ $# -gt 0 ]; do
    case "$1" in
        --version) version="${2#v}"; shift 2 ;;
        --zip) zip="$2"; shift 2 ;;
        --notes-dir) notes_dir="$2"; shift 2 ;;
        --out) out="$2"; shift 2 ;;
        -h|--help) sed -n '9,14p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
        *) echo "Unknown argument: $1 (see --help)" >&2; exit 1 ;;
    esac
done

if [ -z "$version" ]; then
    version="$(sed -n 's/.*const string Version = "\([0-9.]*\)".*/\1/p' "$repo/src/BranteAccess/Plugin.cs" | head -1)"
    [ -n "$version" ] || { echo "Could not read the Version constant from src/BranteAccess/Plugin.cs" >&2; exit 1; }
fi
echo "$version" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+$' || { echo "Version must be X.Y.Z, got: $version" >&2; exit 1; }
zip="${zip:-$repo/artifacts/BranteAccess-$version.zip}"
notes_dir="${notes_dir:-$repo/release-notes/$version}"
out="${out:-$repo/artifacts/loadstone-release.json}"

[ -f "$loadstone/Cargo.toml" ] || {
    echo "Loadstone checkout not found: $loadstone (clone github.com/rashadnaqeeb/loadstone beside this repo or set LOADSTONE_DIR)" >&2
    exit 1
}
[ -f "$zip" ] || { echo "Release zip not found: $zip (build it with package.ps1 on Windows)" >&2; exit 1; }
# Loadstone downloads the artifact by this exact name from the release, and players who install
# by hand look for it too, so the attached asset must keep it.
[ "$(basename "$zip")" = "BranteAccess-$version.zip" ] || {
    echo "The zip must be named BranteAccess-$version.zip, got: $(basename "$zip")" >&2
    exit 1
}

# The zip must hold the file the manifest's post-extract check expects, and its plugin must
# report this version (the BepInPlugin attribute stores it as a length-prefixed string), so a
# zip from another build cannot be published under this version.
python3 -I - "$zip" "$version" <<'PY'
import sys, zipfile
path, version = sys.argv[1:]
dll = "BepInEx/plugins/BranteAccess/BranteAccess.dll"
with zipfile.ZipFile(path) as z:
    names = set(z.namelist())
    if dll not in names:
        sys.exit(f"{path} has no {dll}; it is not a package.ps1 build")
    data = z.read(dll)
if bytes([len(version)]) + version.encode() not in data:
    sys.exit(f"{dll} in {path} does not report version {version}")
PY

# Release notes: one file per language the manifest's description is translated into. English is
# passed without a language tag, the others as LANG=FILE.
langs="$(python3 -I -c 'import json,sys; d=json.load(open(sys.argv[1],encoding="utf-8"))["description"]; print(" ".join(d) if isinstance(d, dict) else "en")' "$manifest")"
missing=""
for lang in $langs; do
    f="$notes_dir/$lang.md"
    if [ ! -f "$f" ] || ! grep -q '[^[:space:]]' "$f"; then missing="$missing $lang.md"; fi
done
[ -z "$missing" ] || { echo "Release notes missing or empty in $notes_dir:$missing" >&2; exit 1; }
for f in "$notes_dir"/*.md; do
    lang="$(basename "$f" .md)"
    case " $langs " in
        *" $lang "*) ;;
        *) echo "$f is not one of the manifest's languages ($langs)" >&2; exit 1 ;;
    esac
done
set --
for lang in $langs; do
    if [ "$lang" = en ]; then set -- "$@" --notes-file "$notes_dir/en.md"
    else set -- "$@" --notes-file "$lang=$notes_dir/$lang.md"; fi
done

(cd "$loadstone" && cargo build -q --release -p loadstone-cli)
cli="$loadstone/target/release/loadstone"
mkdir -p "$(dirname "$out")"
"$cli" package --manifest "$manifest" --scope "$repo/loadstone-packages" \
    --version "v$version" --artifact "$zip" "$@" --out "$out"

# Warnings fail the run too: for this manifest they mean a translation is missing or stale.
report="$("$cli" validate --scope "$repo/loadstone-packages" "$out")"
echo "$report"
echo "$report" | grep -q ': 0 error(s), 0 warning(s)\.$' || { echo "Validation reported problems in $out" >&2; exit 1; }
