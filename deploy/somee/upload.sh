#!/usr/bin/env bash
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
ENV_FILE="${ENV_FILE:-$HERE/.env}"
OUT="${OUT:-$HERE/publish}"

# shellcheck source=env.sh
source "$HERE/env.sh"

load_env "$ENV_FILE"

command -v curl >/dev/null 2>&1 || fail "Necesitas curl para usar este script."
command -v python3 >/dev/null 2>&1 || fail "Necesitas python3 para usar este script."

for var in SOMEE_FTP_HOST SOMEE_FTP_USER SOMEE_FTP_PASSWORD; do
  [[ -z "${!var:-}" ]] && fail "Configura $var en $ENV_FILE para subir por FTP."
done

[[ -d "$OUT" ]] || fail "No existe $OUT. Ejecuta primero ./publish.sh."

port="${SOMEE_FTP_PORT:-21}"
root="${SOMEE_REMOTE_ROOT:-/}"
root="/${root#/}"
root="${root%/}"   # si era '/', queda cadena vacía

# FTPS real si SOMEE_FTP_TLS está activo: curl exige TLS en control y datos
# (--ssl-reqd) y Python usa FTP_TLS + prot_p() en todos los accesos.
use_tls=0
tls=()
case "${SOMEE_FTP_TLS:-true}" in
  1|true|TRUE|yes|YES|on|ON) use_tls=1; tls=(--ssl-reqd) ;;
esac

NETRC="$(mktemp "${TMPDIR:-/tmp}/puertotaxi-netrc.XXXXXX")"
chmod 600 "$NETRC"
offline_file="$(mktemp "${TMPDIR:-/tmp}/puertotaxi-offline.XXXXXX")"
printf '<!doctype html><title>Mantenimiento</title><h1>Actualizando API...</h1>' > "$offline_file"

OFFLINE_CREATED=0
SITE_ONLINE=0

# Borra app_offline.htm remoto usando FTPS real cuando aplica.
remove_offline_remote() {
  python3 - "$SOMEE_FTP_HOST" "$port" "$SOMEE_FTP_USER" "$SOMEE_FTP_PASSWORD" "$root" "$use_tls" <<'PY'
import ssl
import sys
from ftplib import FTP, FTP_TLS, error_perm

host, port, user, password, root, use_tls = sys.argv[1:7]
port = int(port)

if use_tls == "1":
    ftp = FTP_TLS(context=ssl.create_default_context())
else:
    ftp = FTP()

ftp.connect(host, port, timeout=30)
ftp.login(user, password)
try:
    if use_tls == "1":
        ftp.prot_p()
    ftp.cwd(root or "/")
    try:
        ftp.delete("app_offline.htm")
    except error_perm:
        pass
finally:
    try:
        ftp.quit()
    except Exception:
        ftp.close()
PY
}

# Limpieza garantizada: temporales locales y, si se subió app_offline.htm pero
# no se logró reactivar el sitio, se intenta borrar de nuevo y se avisa con
# error claro (exit != 0) si sigue fuera de línea.
cleanup() {
  local rc=$?
  trap - EXIT
  rm -f "$NETRC" "$offline_file"

  if [[ "$OFFLINE_CREATED" == "1" && "$SITE_ONLINE" != "1" ]]; then
    echo "Intentando reactivar el sitio (borrar app_offline.htm remoto)..." >&2
    if remove_offline_remote; then
      echo "AVISO: se eliminó app_offline.htm remoto tras el fallo." >&2
    else
      echo "*****************************************************************" >&2
      echo "ERROR CRÍTICO: no se pudo borrar app_offline.htm del servidor." >&2
      echo "El sitio puede seguir mostrando la página de mantenimiento." >&2
      echo "Bórralo por FTP o desde el File Manager de Somee y verifica /health." >&2
      echo "*****************************************************************" >&2
      rc=1
    fi
  fi
  exit "$rc"
}
trap cleanup EXIT

{
  printf 'machine %s\n' "$SOMEE_FTP_HOST"
  printf 'login %s\n' "$SOMEE_FTP_USER"
  printf 'password %s\n' "$SOMEE_FTP_PASSWORD"
} > "$NETRC"

count=0

# IIS bloquea los DLL mientras la app está corriendo: la ponemos offline.
OFFLINE_CREATED=1
curl --silent --show-error --fail --netrc-file "$NETRC" "${tls[@]}" \
  -T "$offline_file" "ftp://${SOMEE_FTP_HOST}:${port}${root}/app_offline.htm"
sleep 3

upload_one() {
  local file="$1" rel url
  rel="${file#$OUT/}"
  url="ftp://${SOMEE_FTP_HOST}:${port}${root}/${rel}"

  curl --silent --show-error --fail \
    --netrc-file "$NETRC" \
    --ftp-create-dirs \
    "${tls[@]}" \
    -T "$file" \
    "$url"

  count=$((count + 1))
  printf '  subido %s\n' "$rel"
}

# El plan free tiene 150 MB: limpiamos la carpeta antes de subir.
if [[ "${SOMEE_FTP_CLEAN:-false}" == "true" ]]; then
  echo "Limpiando $root en el servidor..."
  python3 - "$SOMEE_FTP_HOST" "$port" "$SOMEE_FTP_USER" "$SOMEE_FTP_PASSWORD" "$root" "$use_tls" <<'PY'
import ssl
import sys
from ftplib import FTP, FTP_TLS

host, port, user, password, root, use_tls = sys.argv[1:7]
port = int(port)

if use_tls == "1":
    ftp = FTP_TLS(context=ssl.create_default_context())
else:
    ftp = FTP()

ftp.connect(host, port, timeout=30)
ftp.login(user, password)
try:
    if use_tls == "1":
        ftp.prot_p()
    ftp.cwd(root or "/")

    def wipe():
        for name in list(ftp.nlst()):
            if name in (".", "..", "web.config", "logs", "app_offline.htm"):
                continue
            name = name.rsplit("/", 1)[-1]
            try:
                ftp.cwd(name)
            except Exception:
                try:
                    ftp.delete(name)
                except Exception:
                    pass  # archivo bloqueado por IIS; se sobrescribe al subir
            else:
                wipe()
                ftp.cwd("..")
                try:
                    ftp.rmd(name)
                except Exception:
                    pass

    wipe()
finally:
    try:
        ftp.quit()
    except Exception:
        ftp.close()
PY
fi

echo "Subiendo $OUT a ftp://$SOMEE_FTP_HOST:$port$root/ ..."

# El web.config se sube al final para minimizar ventanas de reinicio.
while IFS= read -r -d '' file; do
  upload_one "$file"
done < <(find "$OUT" -type f ! -name web.config -print0)

if [[ -f "$OUT/web.config" ]]; then
  upload_one "$OUT/web.config"
fi

# Reactivamos la app y solo damos por buena la subida si se logró borrar el offline.
if remove_offline_remote; then
  SITE_ONLINE=1
else
  fail "No se pudo borrar app_offline.htm remoto; el sitio sigue fuera de línea."
fi

echo
echo "Listo: $count archivos subidos. Sitio reactivado."
echo "Comprueba https://$SOMEE_HOST/health y /health/ready"
