#!/usr/bin/env bash
# Run from the repository root in devenv shell. Output is a local test artifact, not a release.
set -euo pipefail
if [[ $# != 1 || -e "$1" ]]; then
  echo "Usage: bash tools/package-linux.sh <new-output-directory>" >&2
  exit 2
fi
mkdir -p -- "$1"
out=$(realpath -- "$1")
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
base=rhi-linux-x64
bundle="$stage/$base"
# An empty targeting-pack root forces restore of the portable .NET packs instead of
# reusing the SDK's preinstalled Nix-built apphost/runtime (absolute ELF loader, newer glibc).
mkdir "$stage/packs"
publish=(-c Release -r linux-x64 --self-contained
         "-p:NetCoreTargetingPackRoot=$stage/packs" -p:AllowMissingPrunePackageData=true)
dotnet publish RHI.Linux.Desktop/RHI.Linux.Desktop.csproj "${publish[@]}" -o "$bundle/desktop"
dotnet publish RHI.Linux.Cli/RHI.Linux.Cli.csproj "${publish[@]}" -o "$bundle/cli"
cp LICENSE "$bundle/LICENSE"
cp docs/linux/DESKTOP.md "$bundle/README.md"
sha=$(git rev-parse HEAD)
dirty=$(git status --porcelain --untracked-files=normal)
printf 'fork HEAD: %s\nworking tree: %s\n' "$sha" "$([[ -n "$dirty" ]] && echo modified || echo clean)" > "$bundle/SOURCE.txt"
cp catalog/manifest.lock.json "$bundle/catalog.lock.json"
tar -C "$stage" -czf "$out/$base.tar.gz" "$base"
(cd "$out" && sha256sum "$base.tar.gz" > SHA256SUMS)
printf 'Artifact: %s/%s.tar.gz\n' "$out" "$base"
