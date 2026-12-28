#!/usr/bin/env bash
# ============================================================================
# test-gate.sh — Compuerta única de tests antes de levantar/publicar
# ============================================================================
# Corre la verificación completa del proyecto usando SOLO el SQL Server local
# de pruebas (puertotaxi-sql, 127.0.0.1). Nunca apunta a Somee ni a otra BD
# remota. Si algo falla, sale con código != 0 y bloquea deploy/arranque.
#
# Uso:
#   scripts/test-gate.sh
# ============================================================================
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

if ! command -v puertotaxi-sql >/dev/null 2>&1; then
  echo "ERROR: falta el helper 'puertotaxi-sql' (SQL Server local de pruebas) en el PATH." >&2
  exit 1
fi

STARTED_SQL=0
cleanup() {
  if [ "$STARTED_SQL" -eq 1 ]; then
    puertotaxi-sql stop >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

if ! puertotaxi-sql status 2>/dev/null | grep -q "Encendido"; then
  echo "[test-gate] Iniciando SQL Server local de pruebas..."
  puertotaxi-sql start >/dev/null
  STARTED_SQL=1
fi

# Exporta PUERTOTAXI_TEST_DB_TEMPLATE y el SDK local de .NET en ~/.dotnet.
eval "$(puertotaxi-sql env)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

echo "[test-gate] Backend: build..."
dotnet build PuertoTaxi.slnx --nologo

echo "[test-gate] Backend: tests (SQL Server local)..."
dotnet test PuertoTaxi.slnx --no-build --nologo

if [ -f frontend/package.json ]; then
  if [ ! -d frontend/node_modules ]; then
    echo "[test-gate] Frontend: instalando dependencias (npm ci)..."
    (cd frontend && npm ci)
  fi

  echo "[test-gate] Frontend: build..."
  (cd frontend && npm run build)

  # Si el proyecto agrega una suite de frontend (p. ej. Vitest), se ejecuta sola.
  if (cd frontend && node -e "const p=require('./package.json'); process.exit(p.scripts && p.scripts.test ? 0 : 1)"); then
    echo "[test-gate] Frontend: tests..."
    (cd frontend && npm test -- --run)
  fi
fi

echo "[test-gate] OK: build y tests pasaron. Se puede levantar/publicar."
