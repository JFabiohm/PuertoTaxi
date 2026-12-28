#!/usr/bin/env bash
# ============================================================================
# dev.sh — Arranque de la API condicionado por tests
# ============================================================================
# Regla del proyecto: si los tests no pasan, la app no se levanta.
# Ejecuta scripts/test-gate.sh y, solo si pasa, inicia la API en Development.
# Uso: scripts/dev.sh [args extra para dotnet run]
# ============================================================================
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

"$ROOT_DIR/scripts/test-gate.sh"

# El SDK local queda en ~/.dotnet si el sistema solo trae runtime.
if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="$HOME/.dotnet"
  export PATH="$DOTNET_ROOT:$PATH"
fi

exec dotnet run --project src/PuertoTaxi.Api --launch-profile http "$@"
