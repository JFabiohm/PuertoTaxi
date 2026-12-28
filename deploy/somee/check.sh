#!/usr/bin/env bash
# Verificación obligatoria antes de publicar en producción.
# Ejecuta: cd deploy/somee && ./check.sh
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
ENV_FILE="${ENV_FILE:-$HERE/.env}"

# shellcheck source=env.sh
source "$HERE/env.sh"
load_env "$ENV_FILE"

# Compuerta de tests compartida (SQL local, nunca producción).
"$ROOT/scripts/test-gate.sh"

# Detectar el SDK de .NET sin hardcodear una ruta de usuario:
# 1) DOTNET_ROOT si ya está definido; 2) $HOME/.dotnet si existe; 3) PATH.
if [[ -z "${DOTNET_ROOT:-}" && -x "$HOME/.dotnet/dotnet" ]]; then
  export DOTNET_ROOT="$HOME/.dotnet"
fi
if [[ -n "${DOTNET_ROOT:-}" && -d "$DOTNET_ROOT" ]]; then
  export PATH="$DOTNET_ROOT:$PATH"
fi
command -v dotnet >/dev/null 2>&1 || \
  fail "No se encontró dotnet. Instala el SDK de .NET 10 o exporta DOTNET_ROOT."

echo "== 1/5 Compilando solución =="
dotnet build "$ROOT/PuertoTaxi.slnx" --nologo -v q

echo "== 2/5 Tests de integración =="
if [[ -n "${TEST_DB_TEMPLATE:-}" ]]; then
  # En Linux no hay LocalDB: la plantilla apunta al SQL local de pruebas.
  export PUERTOTAXI_TEST_DB_TEMPLATE="$TEST_DB_TEMPLATE"
  echo "Usando la BD de pruebas configurada en .env"
else
  echo "AVISO: sin TEST_DB_TEMPLATE; en Linux los tests necesitan SQL."
fi
dotnet test "$ROOT/PuertoTaxi.slnx" --nologo -v q

echo "== 3/5 Build del frontend =="
(cd "$ROOT/frontend" && npm run build)

echo "== 4/5 Validando configuración de producción =="
_otp_test_mode="$(printf '%s' "${OTP_TEST_MODE:-}" | tr '[:upper:]' '[:lower:]')"
if [[ "$_otp_test_mode" != "false" ]]; then
  fail "OTP_TEST_MODE debe ser false en $ENV_FILE (actual: '${OTP_TEST_MODE:-vacío}')."
fi

for var in SOMEE_HOST SOMEE_EXTRA_HOSTS SOMEE_SITE_URL FRONTEND_API_URL FRONTEND_ORIGINS; do
  value="${!var:-}"
  [[ -z "$value" ]] && continue
  case "$value" in
    *tuusuario.somee.com*|*tu-sitio.netlify.app*|*tu-frontend.web.app*|*tu-frontend.netlify.app*)
      fail "El valor de $var en $ENV_FILE aún contiene un placeholder ($value)." ;;
  esac
done

for var in JWT_KEY SEED_ADMIN_PASSWORD; do
  value="${!var:-}"
  case "$value" in
    CAMBIA-*|*CAMBIA-*)
      fail "Sustituye el placeholder de $var en $ENV_FILE." ;;
  esac
done

if [[ "${CONNECTION_STRING:-}" == *"..."* ]]; then
  fail "Pega la connection string real de Somee en CONNECTION_STRING dentro de $ENV_FILE."
fi

validate_admin_password "${SEED_ADMIN_PASSWORD:-}" "SEED_ADMIN_PASSWORD"

_proxy_enabled_raw="${PROXY_ENABLED:-true}"
_proxy_enabled="$(printf '%s' "$_proxy_enabled_raw" | tr '[:upper:]' '[:lower:]')"
case "$_proxy_enabled" in
  1|true|yes|on)
    if [[ -z "${PROXY_KNOWN_PROXIES:-}" && -z "${PROXY_KNOWN_NETWORKS:-}" ]]; then
      fail "PROXY_ENABLED=true requiere PROXY_KNOWN_PROXIES o PROXY_KNOWN_NETWORKS con los proxies confiables."
    fi
    if ! python3 - "${PROXY_KNOWN_PROXIES:-}" "${PROXY_KNOWN_NETWORKS:-}" <<'PY'
import ipaddress
import sys

proxies, networks = sys.argv[1], sys.argv[2]
for value in [v.strip() for v in proxies.split(",") if v.strip()]:
    try:
        ipaddress.ip_address(value)
    except ValueError:
        raise SystemExit(f"PROXY_KNOWN_PROXIES contiene una IP inválida: {value}")
for value in [v.strip() for v in networks.split(",") if v.strip()]:
    try:
        ipaddress.ip_network(value, strict=False)
    except ValueError:
        raise SystemExit(f"PROXY_KNOWN_NETWORKS contiene una red CIDR inválida: {value}")
PY
    then
      fail "PROXY_KNOWN_PROXIES/PROXY_KNOWN_NETWORKS deben contener IPs o redes CIDR válidas."
    fi
    ;;
  0|false|no|off)
    ;;
  *)
    fail "PROXY_ENABLED debe ser true o false (actual: '$_proxy_enabled_raw')."
    ;;
esac

echo "Revisando paquetes NuGet vulnerables..."
if ! _vuln_out="$(DOTNET_CLI_UI_LANGUAGE=en dotnet list "$ROOT/PuertoTaxi.slnx" package --vulnerable --include-transitive 2>&1)"; then
  printf '%s\n' "$_vuln_out" >&2
  fail "No se pudo ejecutar la revisión de paquetes NuGet vulnerables."
fi
if printf '%s\n' "$_vuln_out" | grep -qi "has the following vulnerable packages"; then
  printf '%s\n' "$_vuln_out" >&2
  fail "Se encontraron paquetes NuGet con vulnerabilidades conocidas."
fi
echo "Paquetes NuGet: sin vulnerabilidades reportadas."

echo "== 5/5 Comprobaciones rápidas =="
if curl -fsS --max-time 10 http://localhost:5218/health >/dev/null 2>&1; then
  echo "API local: OK"
else
  echo "API local: apagada (no bloquea la publicación)"
fi
if curl -fsS --max-time 10 http://localhost:5173/ >/dev/null 2>&1; then
  echo "Frontend local: OK"
else
  echo "Frontend local: apagado (no bloquea la publicación)"
fi

echo
echo "VERIFICACIÓN COMPLETA: listo para publicar con ./all.sh"
