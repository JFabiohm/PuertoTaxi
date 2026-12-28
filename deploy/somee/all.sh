#!/usr/bin/env bash
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"

# Regla del proyecto: nada se publica sin pasar antes la verificación.
"$HERE/check.sh"

# Construir ambos artefactos (API en publish/ y frontend en frontend/dist)
# antes de subir nada a producción.
"$HERE/publish.sh"
"$HERE/deploy-frontend.sh"

# Subir la API por FTP a Somee.
"$HERE/upload.sh"

echo
echo "Todo listo: API en Somee y frontend/dist listo para Netlify."
