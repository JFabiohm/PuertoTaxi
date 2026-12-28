#!/usr/bin/env bash
# ============================================================================
# hermes.sh — delega tareas del repo PuertoTaxi a Hermes Agent
# ============================================================================
# Permite que Hermes haga trabajo pesado (leer código, correr tests, resumir
# salidas largas, revisar diffs) sin gastar tokens de OpenCode.
#
# Uso:
#   scripts/hermes.sh task "<tarea>"     # tarea libre; Hermes usa las skills del proyecto
#   scripts/hermes.sh review local       # revisión independiente de los cambios sin commitear
#   scripts/hermes.sh review pr <número> # revisión independiente de un PR de GitHub (requiere gh auth)
#
# Variables opcionales:
#   HERMES_MAX_TURNS=30   # límite de iteraciones de herramientas
#   HERMES_BIN=hermes     # binario alternativo
# ============================================================================
set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
HERMES_BIN="${HERMES_BIN:-hermes}"
MAX_TURNS="${HERMES_MAX_TURNS:-30}"
VAULT_NOTE="${HOME}/Documents/Obsidian Vault/Proyectos/PuertoTaxi/Contexto.md"

if ! command -v "$HERMES_BIN" >/dev/null 2>&1; then
  echo "ERROR: no se encontró '${HERMES_BIN}' en el PATH." >&2
  exit 1
fi

usage() {
  sed -n '2,16p' "$0" | sed 's/^# \{0,1\}//'
}

# Ejecuta Hermes en modo one-shot dentro del repo.
# El prompt viaja por stdin (--query-file -) para evitar problemas con comillas,
# backticks o signos de $ en el texto de la tarea.
run_hermes() {
  local prompt="$1"
  # La skill de proyecto `puertotaxi` se carga sola al estar el repo en
  # skills.trusted_project_dirs; no pasar -s puertotaxi (Hermes lo rechaza).
  printf '%s' "$prompt" | "$HERMES_BIN" chat \
    --in "$REPO_DIR" \
    --query-file - \
    --oneshot -Q \
    --max-turns "$MAX_TURNS"
}

reglas_comunes() {
  cat << EOF
Repo: $REPO_DIR
Normas obligatorias:
- Lee AGENTS.md y sigue la skill de proyecto 'puertotaxi'.
- Responde en español (es-419), claro y conciso.
- NO hagas git commit, git push ni cambios en producción (Somee/Netlify).
- NO ejecutes deploy/somee/*.sh. Si corres tests, usa solo el SQL local (puertotaxi-sql test) y nunca una base remota.
EOF
}

cmd_task() {
  local tarea="${*:-}"
  if [ -z "$tarea" ]; then
    echo "ERROR: falta la tarea. Ejemplo: scripts/hermes.sh task \"Resume qué falta en docs/plan-de-mejoras.md\"" >&2
    exit 2
  fi
  local prompt
  prompt="$(reglas_comunes)

Tarea asignada por OpenCode/Fabio:
$tarea"
  run_hermes "$prompt"
}

cmd_review() {
  local modo="${1:-local}"

  case "$modo" in
    local)
      if [ -z "$(git -C "$REPO_DIR" status --porcelain)" ]; then
        echo "No hay cambios locales (ni staged, ni unstaged, ni sin seguimiento) que revisar." >&2
        exit 1
      fi
      local prompt
      prompt="$(reglas_comunes)

Actúa como REVISOR DE CÓDIGO INDEPENDIENTE en modo SOLO LECTURA. No modifiques archivos ni ejecutes comandos que cambien el repo.
Revisa los cambios locales sin commitear de este repositorio:
1. Ejecuta 'git status --short' y 'git diff HEAD --stat' y luego 'git diff HEAD'.
2. Revisa también los archivos nuevos sin seguimiento que sean parte del trabajo (lee su contenido).
3. Contrasta con el contexto: AGENTS.md, docs/plan-de-mejoras.md, docs/flujo-github-agentes.md y la nota del vault '$VAULT_NOTE' (si existe).
4. Evalúa en este orden: correctitud, seguridad (OTP/sesiones/roles/secretos), regresiones con producción Somee/Netlify, eficiencia y tests faltantes.

Formato de salida:
- Resumen en 2 o 3 frases.
- Hallazgos por severidad (crítica / alta / media / baja), cada uno con archivo:línea aproximada, problema y sugerencia concreta. No inventes problemas de estilo.
- Huecos de tests prioritarios (breve).
- Última línea exacta, sin texto después:
  VEREDICTO: APROBADO  |  VEREDICTO: APROBADO CON CAMBIOS MENORES  |  VEREDICTO: CAMBIOS NECESARIOS"
      run_hermes "$prompt"
      ;;
    pr)
      local pr="${2:-}"
      if [ -z "$pr" ]; then
        echo "ERROR: indica el número de PR. Ejemplo: scripts/hermes.sh review pr 12" >&2
        exit 2
      fi
      local prompt
      prompt="$(reglas_comunes)

Actúa como REVISOR DE CÓDIGO INDEPENDIENTE en modo SOLO LECTURA sobre el Pull Request #${pr} de este repositorio.
1. Usa la skill 'github' y el CLI 'gh' para leer el PR y su diff (por ejemplo: gh pr view $pr, gh pr diff $pr).
   Si 'gh' no está autenticado o falla, dilo claramente y termina sin inventar.
2. Revisa el diff con foco en correctitud, seguridad (OTP/sesiones/roles/secretos), regresiones con producción Somee/Netlify, eficiencia y tests faltantes.
3. Puedes leer archivos completos del repo para dar contexto.

Formato de salida:
- Resumen en 2 o 3 frases.
- Hallazgos por severidad (crítica / alta / media / baja) con archivo:línea aproximada, problema y sugerencia concreta.
- Huecos de tests prioritarios (breve).
- Última línea exacta: VEREDICTO: APROBADO | VEREDICTO: APROBADO CON CAMBIOS MENORES | VEREDICTO: CAMBIOS NECESARIOS"
      run_hermes "$prompt"
      ;;
    *)
      echo "Modo de revisión desconocido: $modo (usa 'local' o 'pr <número>')" >&2
      exit 2
      ;;
  esac
}

case "${1:-}" in
  task)
    shift
    cmd_task "$@"
    ;;
  review)
    shift
    cmd_review "$@"
    ;;
  ""|-h|--help|help)
    usage
    ;;
  *)
    echo "Comando desconocido: $1" >&2
    usage >&2
    exit 2
    ;;
esac
