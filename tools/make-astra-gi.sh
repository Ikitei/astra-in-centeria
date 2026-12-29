#!/bin/bash
# Package only the pinned foundation, the integration, its manifest and licence.
set -euo pipefail
cd "$(dirname "$0")/.."
NAME=AstraCinderia
TFM=$(sed -n 's:.*<TargetFramework>\(.*\)</TargetFramework>.*:\1:p' "$NAME.csproj" | head -1)
BUILD=bin/Release/$TFM
FOUNDATION=foundation/unpacked
for need in "$FOUNDATION/BepInEx/plugins/Astra/Astra.Unity.dll" "$FOUNDATION/chain/Astra.Chain.dll" "$BUILD/$NAME.dll" "$BUILD/astra-item.json" astra-gi.toml LICENSE; do
  [ -f "$need" ] || { echo "Missing $need. Run bash tools/fetch.sh and dotnet build -c Release." >&2; exit 1; }
done

OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT
mkdir -p "$OUT/package"
cp -r "$FOUNDATION/." "$OUT/package/"
mkdir -p "$OUT/package/BepInEx/plugins/$NAME" "$OUT/package/licenses"
cp "$BUILD/$NAME.dll" "$BUILD/astra-item.json" "$OUT/package/BepInEx/plugins/$NAME/"
cp astra-gi.toml "$OUT/package/"
cp LICENSE "$OUT/package/licenses/$NAME-LICENSE.txt"

python tools/moves.py "$OUT/package/packs/moves.astrapack"

# Stock Git Bash includes unzip but may lack zip. Write a seekable archive in either case.
(
  cd "$OUT/package"
  if command -v zip >/dev/null; then
    zip -qr ../astra-gi.zip .
  else
    python -m zipfile -c ../astra-gi.zip *
  fi
)
unzip -tq "$OUT/astra-gi.zip"
mv -f "$OUT/astra-gi.zip" astra-gi.zip
sha256sum astra-gi.zip
