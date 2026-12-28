---
name: puertotaxi
description: "Contexto, reglas y comandos del proyecto PuertoTaxi (taxis de Puntarenas): stack, producción en Somee/Netlify, tests locales, flujo con agentes y auditoría."
version: 1.0.0
author: Fabio / agentes
license: MIT
platforms: [linux]
metadata:
  hermes:
    tags: [puertotaxi, proyecto, somee, netlify, dotnet, react, sqlserver, revision]
    category: software-development
    related_skills: [github, requesting-code-review, codebase-inspection, sdlc-review]
---

# PuertoTaxi

Skill de proyecto para trabajar en **PuertoTaxi** (`/home/fabiohm/Work/PuertoTaxi`). Úsala siempre que la tarea mencione PuertoTaxi, taxis de Puntarenas, `TaxisPuntarenas.somee.com`, `taxisrojoscr.netlify.app`, viajes, choferes, OTP o la app de taxis.

## Contexto obligatorio antes de actuar
- Lee `AGENTS.md` del repo (ya se carga como instrucciones de espacio de trabajo) y, si existe en esta PC, la nota viva del vault:
  `/home/fabiohm/Documents/Obsidian Vault/Proyectos/PuertoTaxi/Contexto.md`
- Auditoría y plan de mejoras:
  - `/home/fabiohm/Documents/Obsidian Vault/Proyectos/PuertoTaxi/Auditoria-2026-12-28.md`
  - `docs/plan-de-mejoras.md`
  - `docs/flujo-github-agentes.md`
  - `docs/flujo-hermes.md`

## Qué es y stack (resumen)
- App de taxis de Puntarenas, Costa Rica. Roles: **pasajero** (OTP por teléfono), **chofer** (email+contraseña; disponibilidad, viajes, GPS, 10-33) y **admin** (flota, estadísticas, emergencias, auditoría).
- Backend: **ASP.NET Core 10** (`src/PuertoTaxi.Api`), **EF Core 10 sobre SQL Server**, SignalR `/hubs/taxi`, FluentValidation, JWT en cookies HttpOnly + Bearer, políticas de rol, rate limiting, WhatsApp Cloud API.
- Frontend: **React 19 + Vite 7** (`frontend/`), autenticación contra la API .NET (Firebase NO se usa para autenticar).
- `src/PuertoTaxi.Api/wwwroot/` es un frontend viejo en JS plano que la API sirve solo en Development (no en Production/Testing); `legacy/` es código aún más antiguo (login Firestore inseguro, no desplegar).

## Producción (MUY IMPORTANTE)
- **API y base de datos están publicadas en Somee** (`http://TaxisPuntarenas.somee.com`, MS SQL hospedado allí, HTTP sin SSL). **Frontend en Netlify** (`https://taxisrojoscr.netlify.app`), que proxya `/api/*`, `/hubs/*` y `/health` al HTTP de Somee.
- **NUNCA** ejecutes tests, migraciones, scripts de borrado ni nada que escriba datos contra Somee. Los tests de integración crean y **borran** bases `PuertoTaxiTests_<guid>`; solo deben correr contra SQL local/efímero.
- **NUNCA** ejecutes `deploy/somee/all.sh`, `publish.sh`, `upload.sh`, `deploy-frontend.sh` ni `check.sh` sin petición explícita de Fabio (publican o tocan producción).
- No hagas `git commit`, `git push` ni despliegues sin que Fabio lo pida.

## Cómo compilar y probar en esta PC
- SDK .NET 10 local en `~/.dotnet` (el `dotnet` del sistema solo tiene runtime):
  ```bash
  export DOTNET_ROOT=/home/fabiohm/.dotnet
  export PATH="$DOTNET_ROOT:$PATH"
  export DOTNET_CLI_TELEMETRY_OPTOUT=1
  ```
- SQL Server 2022 local SOLO para tests, gestionado con `puertotaxi-sql`:
  ```bash
  puertotaxi-sql start        # enciende 127.0.0.1:1433 (sin Docker ni root)
  puertotaxi-sql status
  puertotaxi-sql test         # enciende si hace falta + exporta entorno + dotnet test
  puertotaxi-sql test --filter "FullyQualifiedName~Auth"
  puertotaxi-sql stop
  ```
- Build y frontend:
  ```bash
  cd /home/fabiohm/Work/PuertoTaxi
  dotnet build PuertoTaxi.slnx --nologo
  (cd frontend && npm ci && npm run build)
  ```
- La app también corre en Windows/Somee; en esta PC es Linux (Omarchy). No asumas LocalDB.

## Frentes de trabajo (perfiles Hermes)
- Frentes montados: `ui` (React/estilos/UX), `backend` (dominio/servicios/EF-SQL/validaciones) y `api` (controllers/contracts/DTOs/security/realtime). Se lanzan con `ui chat`, `backend chat`, `api chat` o `hermes -p <perfil> -z "..."`.
- Tareas en **Hermes Kanban**, tablero `puertotaxi` (`hermes kanban --board puertotaxi list`). Handoff entre frentes: crear tarea con `--assignee <perfil>` y enlazar dependencias con `hermes kanban link <padre> <hijo>`; comentar avances con `hermes kanban comment <id> "..." --author <perfil>`.
- Tests compartidos en `tests/` (ver `tests/README.md`); compuerta `scripts/test-gate.sh` (SQL local `puertotaxi-sql`, build frontend). `scripts/dev.sh` y `deploy/somee/check.sh` la ejecutan antes de levantar/publicar. Guía completa: `docs/flujo-frentes-hermes.md`.

## Convenciones
- Idioma: español (es-419) en UI, mensajes, comentarios, docs e informes.
- Código legible por secciones, manejo de errores explícito, credenciales fuera del repo (placeholders o variables de entorno).
- Si cambias el modelo EF, genera migración y sincroniza `PuertoTaxi.Database.sql` (script idempotente para Somee).
- Los identificadores existentes de C#/JS se mantienen (PascalCase en C#, camelCase en JS); dominio en español.

## Tu rol recomendado en este proyecto (Hermes)
Este repo ya tiene a **OpenCode** para el ciclo `coder → reviewer → tester` y workflows de GitHub Actions (`.github/workflows/ci.yml` y `agentes-review.yml`). Hermes aporta una **segunda opinión independiente** y apoyo transversal:

1. **Revisor independiente / auditor**: revisa un diff local o un PR con foco en seguridad, regresiones, coherencia con producción (Somee/Netlify) y tests faltantes. No edites código en revisiones.
2. **Auditor de plan**: contrasta `docs/plan-de-mejoras.md` con el estado real del repo y reporta qué quedó pendiente o ya resuelto.
3. **Documentación y contexto**: mantén al día `Proyectos/PuertoTaxi/Contexto.md` (vault), la auditoría y `docs/` cuando se cierre una tarea, sin inventar resultados. Las tareas del proyecto viven en el tablero **Hermes Kanban** `puertotaxi` (`hermes kanban --board puertotaxi list`), no en un `.md` aparte.
4. **Apoyo con GitHub** (cuando `gh auth login` esté hecho): revisar PRs, checks, issues; no mergees ni pushees sin permiso.

## Reglas para revisiones con Hermes
- Trabaja en **solo lectura**: no modifiques archivos, no hagas commits/push, no cambies configuración de producción.
- Cita **archivo y línea aproximada** verificados leyendo el código; si no hay problemas, dilo explícitamente.
- Clasifica hallazgos por severidad (crítica / alta / media / baja) y termina con un veredicto claro: `APROBADO`, `APROBADO CON CAMBIOS MENORES` o `CAMBIOS NECESARIOS`.
- Si necesitas ejecutar pruebas, usa únicamente SQL local vía `puertotaxi-sql`.
- Antes de opinar sobre seguridad de producción, recuerda: Somee = datos reales; Netlify → Somee viaja por HTTP mientras Somee no tenga SSL.

## Cómo se te invoca desde la terminal de Fabio
- One-shot: `hermes chat --in /home/fabiohm/Work/PuertoTaxi -q "<tarea>" --oneshot -Q`
- Revisión de diff local o PR: ver `docs/flujo-hermes.md` (`scripts/hermes-review.sh` si existe).
