#!/usr/bin/env bash
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
ENV_FILE="${ENV_FILE:-$HERE/.env}"
MODE="${1:-all}"

# shellcheck source=env.sh
source "$HERE/env.sh"

case "$MODE" in
  all|build|deploy) ;;
  *) fail "Uso: $0 [all|build|deploy]" ;;
esac

load_env "$ENV_FILE"

DIST="$ROOT/frontend/dist"

if [[ "$MODE" == "all" || "$MODE" == "build" ]]; then
  SOMEE_HOST="${SOMEE_HOST:-}"
  SOMEE_HOST="${SOMEE_HOST#http://}"
  SOMEE_HOST="${SOMEE_HOST#https://}"
  SOMEE_HOST="${SOMEE_HOST%%/*}"
  [[ -z "$SOMEE_HOST" || "$SOMEE_HOST" == "tuusuario.somee.com" ]] && \
    fail "Configura SOMEE_HOST en $ENV_FILE antes de preparar el frontend."

  # FRONTEND_API_URL permite apuntar al mismo origen de Netlify y usar las
  # reescrituras de _redirects (evita mixed content si Somee no tiene SSL).
  SITE_URL="${FRONTEND_API_URL:-${SOMEE_SITE_URL:-https://$SOMEE_HOST}}"
  SITE_HOST="${SITE_URL#http://}"
  SITE_HOST="${SITE_HOST#https://}"
  SITE_HOST="${SITE_HOST%%/*}"

  echo "Generando build de producción con VITE_API_URL=$SITE_URL"
  echo "(sin modificar frontend/.env.production versionado)"
  cd "$ROOT/frontend"
  # VITE_API_URL se pasa por el entorno del proceso; Vite le da prioridad sobre .env.production.
  VITE_API_URL="$SITE_URL" npm run build

  [[ -f "$DIST/index.html" ]] || fail "No se generó $DIST/index.html."

  # _redirects: solo hace falta si el frontend (Netlify) llama a su propio
  # origen y necesita proxy hacia Somee (HTTP de origen).
  if [[ "$SITE_HOST" != "$SOMEE_HOST" ]]; then
    cat > "$DIST/_redirects" <<EOF2
# Generado por deploy-frontend.sh: proxy hacia Somee ($SOMEE_HOST).
/api/*        http://$SOMEE_HOST/api/:splat      200
/hubs/*       http://$SOMEE_HOST/hubs/:splat     200
/health       http://$SOMEE_HOST/health          200
/health/ready http://$SOMEE_HOST/health/ready    200
EOF2
    echo "Generado dist/_redirects -> http://$SOMEE_HOST"
  else
    rm -f "$DIST/_redirects"
    echo "VITE_API_URL apunta directo a $SOMEE_HOST; se omite dist/_redirects."
  fi

  echo
  echo "Build listo para Netlify: $DIST"
  find "$DIST" -maxdepth 1 -type f -printf '  %f\n' | sort
fi

if [[ "$MODE" == "all" || "$MODE" == "deploy" ]]; then
  case "${NETLIFY_DEPLOY:-false}" in
    1|true|TRUE|yes|YES|on|ON)
      [[ -f "$DIST/index.html" ]] || fail "No existe $DIST/index.html. Ejecuta primero deploy-frontend.sh build."
      command -v netlify >/dev/null 2>&1 || \
        fail "NETLIFY_DEPLOY=true pero no se encontró el CLI 'netlify' (npm i -g netlify-cli)."
      netlify deploy --prod --dir="$DIST"
      ;;
    *)
      echo
      echo "Para publicar en Netlify ejecuta:"
      echo "  netlify deploy --prod --dir=\"$DIST\""
      echo "(o define NETLIFY_DEPLOY=true en $ENV_FILE para hacerlo desde este script)"
      ;;
  esac
fi
