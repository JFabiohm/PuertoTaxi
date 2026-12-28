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

DEV_STARTED_SQL=0
cleanup() {
  if [ "$DEV_STARTED_SQL" -eq 1 ]; then
    puertotaxi-sql stop >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

# En Linux no hay LocalDB: si no hay cadena explícita, usa el SQL local de
# pruebas (base PuertoTaxiDev) y lo deja encendido para la API.
if [[ -z "${ConnectionStrings__Default:-}" ]]; then
  if ! command -v puertotaxi-sql >/dev/null 2>&1; then
    echo "ERROR: define ConnectionStrings__Default o instala el helper puertotaxi-sql." >&2
    exit 1
  fi
  if ! puertotaxi-sql status 2>/dev/null | grep -q "Encendido"; then
    echo "[dev] Iniciando SQL Server local para la API (base PuertoTaxiDev)..."
    puertotaxi-sql start >/dev/null
    DEV_STARTED_SQL=1
  fi
  SA_PASSWORD="${PUERTOTAXI_SQL_SA_PASSWORD:-PruebaLocalSql!2026}"
  export ConnectionStrings__Default="Server=127.0.0.1,1433;Database=PuertoTaxiDev;User Id=sa;Password=${SA_PASSWORD};TrustServerCertificate=True;Encrypt=False"
fi

# El SDK local queda en ~/.dotnet si el sistema solo trae runtime.
if [ -d "$HOME/.dotnet" ]; then
  export DOTNET_ROOT="$HOME/.dotnet"
  export PATH="$DOTNET_ROOT:$PATH"
fi

"$ROOT_DIR/scripts/test-gate.sh"

dotnet run --project src/PuertoTaxi.Api --launch-profile http "$@"
