#!/usr/bin/env bash
# Compila Céfiro para Linux (x64, autocontenido: no necesita .NET instalado para funcionar).
# Deja todo en artifacts/linux/cefiro: servicio, consola, interfaz y archivos de instalación.
# Uso: packaging/linux/publicar.sh
set -euo pipefail

cd "$(dirname "$0")/../.."
OUT="artifacts/linux/cefiro"
RID="linux-x64"
COMMON=(-c Release -r "$RID" --self-contained true -p:DebugType=none -p:DebugSymbols=false --nologo)

command -v dotnet >/dev/null || { echo "Falta el SDK de .NET 10: sudo pacman -S dotnet-sdk" >&2; exit 1; }

rm -rf "$OUT"
mkdir -p "$OUT"

echo "==> Servicio"
dotnet publish src/Cefiro.Service/Cefiro.Service.csproj "${COMMON[@]}" -o "$OUT"
echo "==> Consola (cefiro-cli)"
dotnet publish tools/Cefiro.Cli/Cefiro.Cli.csproj "${COMMON[@]}" -o "$OUT"
if [[ -f src/Cefiro.Desktop/Cefiro.Desktop.csproj ]]; then
    echo "==> Interfaz"
    dotnet publish src/Cefiro.Desktop/Cefiro.Desktop.csproj "${COMMON[@]}" -o "$OUT"
fi

# Los archivos de instalación van con lo publicado.
mkdir -p "$OUT/linux"
cp packaging/linux/cefiro.service packaging/linux/modules-load-cefiro.conf packaging/linux/modprobe-cefiro.conf \
   packaging/linux/instalar.sh packaging/linux/desinstalar.sh "$OUT/linux/"
[[ -f packaging/linux/cefiro.desktop ]] && cp packaging/linux/cefiro.desktop packaging/linux/cefiro-bandeja.desktop "$OUT/linux/"
[[ -f src/Cefiro.App/Assets/cefiro-256.png ]] && cp src/Cefiro.App/Assets/cefiro-256.png "$OUT/linux/cefiro.png"
chmod +x "$OUT/linux/"*.sh

echo
echo "Listo: $OUT ($(du -sh "$OUT" | cut -f1))"
echo "Para instalar: sudo $OUT/linux/instalar.sh"
