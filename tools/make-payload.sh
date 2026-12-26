#!/usr/bin/env bash
# Rebuilds the loader and copies the exact files XenonPatcher installs into BepInEx/plugins/Xenon.
set -euo pipefail
cd "$(dirname "$0")/.."

dotnet build src/Xenon.Loader/Xenon.Loader.csproj -c Release -v q -nologo

OUT="src/Xenon.Loader/bin/Release/netstandard2.1"
DEST="src/Xenon.Patcher/Payload"
rm -rf "$DEST"
mkdir -p "$DEST"

# Only the loader, the shared core and the System.Text.Json runtime closure are shipped.
# Unity/BepInEx assemblies are compile-only and never copied. Framework facades stay out of the payload.
FILES=(
  Xenon.Loader.dll
  Xenon.Core.dll
  Xenon.Loader.deps.json
  System.Text.Json.dll
  System.Text.Encodings.Web.dll
  Microsoft.Bcl.AsyncInterfaces.dll
  System.Memory.dll
  System.Buffers.dll
  System.Numerics.Vectors.dll
  System.Runtime.CompilerServices.Unsafe.dll
  System.Threading.Tasks.Extensions.dll
)

for file in "${FILES[@]}"; do
  if [ ! -f "$OUT/$file" ]; then
    echo "Missing loader output file: $OUT/$file" >&2
    exit 1
  fi
  cp "$OUT/$file" "$DEST/$file"
done

echo "Payload ready in $DEST:"
ls -la "$DEST"
