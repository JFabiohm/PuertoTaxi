#!/usr/bin/env bash
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"

# Regla del proyecto: nada se publica sin pasar antes la verificación y los tests.
"$HERE/check.sh"

# Construir ambos artefactos (API en publish/ y frontend en frontend/dist)
# antes de subir nada a producción.
"$HERE/publish.sh"
"$HERE/deploy-frontend.sh" build

# Subir primero la API por FTP a Somee.
"$HERE/upload.sh"

# El deploy del frontend a Netlify queda como último paso explícito, después
# de la API (si NETLIFY_DEPLOY=true; si no, solo imprime el comando manual).
"$HERE/deploy-frontend.sh" deploy

echo
echo "Todo listo: API en Somee y frontend/dist listo para Netlify."
