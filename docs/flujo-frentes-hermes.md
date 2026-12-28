# Flujo de trabajo por frentes + Hermes Kanban

> Este es el flujo acordado con Fabio: agentes por **frente de superficie** (no por rol que repite el mismo código), tareas en **Hermes Kanban**, contexto en el vault y tests compartidos en `/tests` como compuerta.

## Frentes y perfiles montados

| Frente | Perfil Hermes | Wrapper | Superficie (PuertoTaxi) | Agente OpenCode |
| --- | --- | --- | --- | --- |
| UI | `ui` | `ui` | `frontend/` (React, estilos, componentes, accesibilidad) | `~/.config/opencode/agents/ui.md` |
| Backend/Procesamiento | `backend` | `backend` | `Domain/`, `Services/`, `Data/`, `Validation/`, migraciones, SQL | `~/.config/opencode/agents/backend.md` |
| API | `api` | `api` | `Controllers/`, `Contracts/`, `Mapping/`, `Security/`, `Realtime/`, `Program.cs` | `~/.config/opencode/agents/api.md` |

Perfiles Hermes: `hermes profile list`. Cada uno tiene su descripción y `SOUL.md` con las reglas comunes.
También siguen disponibles `default` (orquestación/otras tareas) y los agentes OpenCode `coder`, `reviewer`, `tester` como apoyo de ejecución/compuerta.

Reglas comunes a los tres:
- Leer el contexto del proyecto en el vault (`~/Documents/Obsidian Vault/Proyectos/<Proyecto>/`; PuertoTaxi: `Proyectos/PuertoTaxi/Contexto.md`).
- Trabajar en su superficie; las tareas y handoffs van por Hermes Kanban.
- Agregar solo tests necesarios en `tests/` y ejecutar `scripts/test-gate.sh` antes de entregar.
- No hacer commit/push ni tocar producción sin permiso explícito.

## Kanban

Tablero de PuertoTaxi: `puertotaxi` (`hermes kanban boards list`).

```bash
hermes kanban --board puertotaxi list
hermes kanban --board puertotaxi show <id>
hermes kanban --board puertotaxi comment <id> "avance..." --author ui
```

Crear una tarea para un frente (el dispatcher del gateway la ejecuta automáticamente cuando está `ready`; usa `--initial-status blocked` para dejarla solo registrada):

```bash
hermes kanban --board puertotaxi create "[API] Exponer endpoint X" \
  --body "Contrato, criterios y tests esperados" \
  --assignee api \
  --workspace dir:/home/fabiohm/Work/PuertoTaxi \
  --created-by user
```

Handoff entre frentes (el hijo queda bloqueado hasta que el padre esté `done`):

```bash
# Backend termina un servicio y deja la tarea de su API
hermes kanban --board puertotaxi link <tarea_backend> <tarea_api>
# API termina el contrato y avisa a UI para consumirlo
hermes kanban --board puertotaxi link <tarea_api> <tarea_ui>
```

- Si un frente necesita algo de otro, crea la tarea hija asignada al perfil correspondiente y deja comentario/estado `blocked` en la suya.
- Las tareas nuevas sin `--initial-status blocked` quedan listas para que el dispatcher las tome (`~60 s`); para trabajo manual con OpenCode puede usarse `--initial-status blocked` y `comment` al avanzar.
- También se puede invocar directamente un perfil: `ui chat`, `backend chat`, `api chat` o `hermes -p api -z "..."`.

## Tests y compuerta

- Todos los tests viven bajo `tests/` (ver `tests/README.md`).
- `scripts/test-gate.sh`: corre build + tests backend contra SQL Server local (`puertotaxi-sql`, nunca Somee), build frontend y tests de frontend si existen. Si falla, sale con error.
- `scripts/dev.sh`: ejecuta el gate y solo si pasa levanta la API en Development.
- `deploy/somee/all.sh`: ejecuta el gate antes de `check.sh`/publicación; `deploy/somee/check.sh` también lo invoca.
- CI (`.github/workflows/ci.yml`) mantiene el gate equivalente en GitHub con SQL Server efímero.
- Ronda final antes de publicar: `reviewer` sobre el diff + `tester`/gate en verde + revisión independiente de Hermes si se pide; solo entonces `git push`.

## Vault

- Contexto/documentación por proyecto: `~/Documents/Obsidian Vault/Proyectos/<Proyecto>/` (PuertoTaxi: `Contexto.md`, `Auditoria-2026-12-28.md`).
- Las tareas **no** se duplican en Markdown: la fuente de verdad es Hermes Kanban.
