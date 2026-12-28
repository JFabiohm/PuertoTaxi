# Flujo con Hermes Agent en PuertoTaxi

Hermes Agent ya está instalado en esta PC (v1.1.2, `~/.local/bin/hermes`, gateway local corriendo con proveedor gratuito de Nous Portal) y respondió correctamente en modo one-shot. Aquí está cómo se integró al proyecto para **delegarle trabajo pesado y ahorrar tokens/quota de OpenCode**.

## 1. Qué se montó

| Pieza | Dónde | Qué hace |
| --- | --- | --- |
| Proyecto Hermes **PuertoTaxi** (`p_f9fb3401`) | Estado de Hermes (`~/.hermes`) | Agrupa el repo `~/Work/PuertoTaxi` y la carpeta del proyecto en el vault (`~/Documents/Obsidian Vault/Proyectos/PuertoTaxi`). |
| Skill de proyecto **`puertotaxi`** | `~/Work/PuertoTaxi/.hermes/skills/puertotaxi/SKILL.md` | Contexto y reglas del proyecto para Hermes: stack, producción Somee/Netlify, comandos locales (`puertotaxi-sql`), rol de revisor/auditor y seguridad. |
| Confianza del repo | `~/Work/PuertoTaxi` en `skills.trusted_project_dirs` | Hermes carga la skill `puertotaxi` automáticamente en sesiones iniciadas dentro del repo. |
| Puente desde la terminal/OpenCode | `scripts/hermes.sh` | Ejecuta tareas con Hermes one-shot (`task`, `review local`, `review pr <n>`), con las reglas del repo ya inyectadas. |

Además, Hermes ya lee `AGENTS.md` del repo (instrucciones de espacio de trabajo) y la nota viva `Proyectos/PuertoTaxi/Contexto.md` del vault y el tablero Hermes Kanban `puertotaxi`.

## 2. Cuándo usar Hermes en vez de OpenCode

La idea es que **OpenCode** se quede con lo que requiere orquestación fina (decisiones, `coder → reviewer → tester`, ediciones complejas de código) y **Hermes** haga el trabajo pesado de contexto amplio o tareas repetitivas con su cuota gratuita:

| Tarea | Quién | Cómo |
| --- | --- | --- |
| Leer el repo/correr build y tests y devolver solo un resumen/fallos | **Hermes** | `scripts/hermes.sh task "Corre el build y la suite de tests con puertotaxi-sql y dime solo el resultado y fallos; no toques archivos."` |
| Revisión independiente de un diff local (segunda opinión) | **Hermes** | `scripts/hermes.sh review local` |
| Revisión de un PR de GitHub (cuando `gh auth login` esté hecho) | **Hermes** | `scripts/hermes.sh review pr 12` |
| Leer `docs/plan-de-mejoras.md` / auditoría y decir qué falta sin abrir todo en OpenCode | **Hermes** | `scripts/hermes.sh task "Contrasta docs/plan-de-mejoras.md con el estado actual del repo y lista lo pendiente por prioridad."` |
| Actualizar notas de Obsidian / resúmenes / changelog | **Hermes** | `scripts/hermes.sh task "Actualiza el resumen de estado en Proyectos/PuertoTaxi/Contexto.md con lo verificado en el repo, sin inventar."` |
| Explicar un módulo o buscar dónde se usa algo | **Hermes** | `scripts/hermes.sh task "¿Dónde se define y usa la normalización de teléfonos? Responde con archivos y líneas."` |
| Implementar cambios de código | OpenCode (`coder`) o tú | Por ahora las ediciones de código siguen en OpenCode por el control y verificación del flujo `/dev`. |

El script imprime **solo la respuesta final** de Hermes en consola y devuelve el `session_id` para poder retomar la conversación con `hermes --resume <session_id>`. Hermes consume su propio proveedor (Nous Portal gratis), no la cuota de OpenCode Go.

## 3. Cómo se llama directamente (sin el script)

```bash
# Sesión one-shot dentro del repo (carga AGENTS.md y la skill puertotaxi)
cd ~/Work/PuertoTaxi
hermes -z "Revisa si los tests actuales cubren el bloqueo de OTP para admin; responde breve."

# Equivalente explícito, con control de iteraciones y solo respuesta final
hermes chat --in ~/Work/PuertoTaxi -q "tu tarea" --oneshot -Q --max-turns 20 -s puertotaxi

# Chat interactivo normal
cd ~/Work/PuertoTaxi && hermes chat
```

> Si `hermes` no está en el `PATH` de alguna terminal: está en `~/.local/bin/hermes` (tu `.bashrc`/`.profile` ya agregan `~/.local/bin`).

## 4. Modelo y proveedor

`hermes status` muestra actualmente:

- **Proveedor:** Nous Portal, plan gratuito anónimo (`Nous · free tier`).
- **Modelo:** `(not set)` → Hermes usa el modelo por defecto del proveedor; funcionó en la prueba real (`OK_HERMES`).
- No hay API keys de otros proveedores configuradas (OpenRouter, Anthropic, etc. → ✗).

Si quieres respuestas más potentes o estables:

```bash
hermes model     # selector interactivo de proveedor/modelo
hermes auth      # gestionar credenciales/login (Nous, etc.)
```

No se guardó ninguna credencial nueva ni se tocó tu `auth.json` en esta integración.

## 5. Seguridad (importante)

- Hermes corre con tu usuario y tiene acceso a shell y archivos, igual que OpenCode. La skill `puertotaxi` y `AGENTS.md` le prohíben:
  - ejecutar tests/migraciones/scripts contra **Somee** (producción),
  - ejecutar `deploy/somee/*.sh` (`publish.sh`, `all.sh`, `upload.sh`, `check.sh`, `deploy-frontend.sh`),
  - hacer `git commit` / `git push` sin petición explícita.
- Esas reglas están en el prompt y en la documentación, **no** son un sandbox técnico: revisa siempre lo que haga Hermes sobre el repo (con `git diff`/`git status`) antes de commitear o publicar.
- Las revisiones con `scripts/hermes.sh review ...` le piden explícitamente modo **solo lectura**.
- No pongas secretos de producción en prompts ni en archivos que Hermes lea sin necesidad.

## 6. Opciones para llevarlo más lejos (cuando Fabio quiera)

- **Notificaciones y control desde el teléfono:** configurar un canal de mensajería en Hermes (Telegram, WhatsApp, Slack, etc.):
  ```bash
  hermes gateway setup      # o directamente: hermes whatsapp / hermes slack / ...
  hermes send --list        # ver destinos disponibles
  ```
  Con eso, por ejemplo, un workflow de GitHub Actions o un cron puede avisar a Hermes/Fabio con `hermes send`, o Fabio puede pedirle tareas desde el móvil.
- **Tareas programadas (cron de Hermes):**
  ```bash
  hermes cron create --help
  ```
  Ej.: cada mañana revisar `git fetch` + PRs abiertos + `/health/ready` público y dejar un resumen en Obsidian o enviarlo al canal configurado.
- **Cron/automatización con notificación a Hermes:** `hermes webhook subscribe --help` permite activar al agente por eventos HTTP.
- **Kanban de Hermes:** `hermes kanban boards` / `hermes project bind-board` para llevar el backlog de `docs/plan-de-mejoras.md` como tareas con carriles de revisión (útil si quieres que Hermes coordine varios lotes).
- **En GitHub Actions:** se puede añadir un job que instale Hermes y revise PRs como segunda opinión, pero requiere configurar una API key de proveedor estable como secreto y añade tiempo/coste al runner; por ahora el flujo de GitHub usa OpenCode (`reviewer`/`tester`) y Hermes queda como revisor independiente local.

## 7. Verificación hecha

- `hermes project create` → proyecto `puertotaxi` (`p_f9fb3401`) con 2 carpetas (repo + `Contexto` del vault).
- `hermes skills trust /home/fabiohm/Work/PuertoTaxi` → `1 project skill(s) will load...`; `hermes skills list` muestra `puertotaxi` como `project / local / enabled`.
- Respuesta one-shot real con el proveedor gratuito: `OK_HERMES`.
- Prueba de carga de contexto dentro del repo: Hermes respondió con las reglas de `AGENTS.md`/skill (tests con SQL local, prohibido correr tests/migraciones contra Somee, veredicto final).
- **Delegación real #1 — verificación del Lote 1 (sin commitear):** build `0 errores / 0 advertencias` y suite completa **82/82 pasados** (0 fallidos, 0 omitidos, 1 min 26 s); Hermes detuvo el SQL local al terminar. Resultado guardado en `docs/revisiones/hermes-lote1-2026-12-28.md`.
- **Delegación real #2 — revisión independiente del Lote 1:** veredicto `CAMBIOS NECESARIOS` solo con 4 hallazgos **medios** (ninguno crítico/alto):
  1. Carrera en `TokenService.RotateAsync`: una segunda petición concurrente que lea el token ya revocado puede entrar en la rama de reuso y revocar el descendiente recién emitido (conveniencia de ventana de gracia/idempotencia).
  2. La revocación y la inserción del token sustituto no están en una transacción común.
  3. El semáforo por teléfono en `OtpService` solo coordina dentro del mismo proceso (con varias instancias habría carrera).
  4. Migración de datos: si en la BD de Somee existen teléfonos guardados solo con 8 dígitos, la nueva normalización `506...` no los encontraría (reconciliar antes de publicar).
- Nota técnica del script: no pasar `-s puertotaxi` a `hermes chat` (devuelve `unknown_skill`); la skill de proyecto se carga sola por confianza del repo. `scripts/hermes.sh` ya lo tiene corregido.
