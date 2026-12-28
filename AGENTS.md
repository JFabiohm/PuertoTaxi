# Instrucciones para agentes — PuertoTaxi

Este archivo lo leen automáticamente OpenCode, Claude Code, Codex y otros agentes cuando trabajan en este repo.

## Contexto persistente adicional (en la PC de Fabio)
Si existe, lee también la nota de contexto y bitácora del proyecto:
`/home/fabiohm/Documents/Obsidian Vault/Proyectos/PuertoTaxi/Contexto.md`
Allí están registradas las decisiones, hallazgos y trabajo previo con agentes. Actualízala al cerrar una tarea relevante cuando trabajes en la PC de Fabio.

## Qué es PuertoTaxi
Sistema de gestión de taxis para Puntarenas, Costa Rica, con 3 roles:
- **Pasajero:** login OTP por teléfono (SMS/WhatsApp Cloud API), crea/consulta viajes, chat y emergencias por WhatsApp.
- **Chofer:** login email + contraseña (creado por admin), disponibilidad, aceptar/iniciar/completar viajes, ubicación GPS y emergencias.
- **Admin:** estadísticas, gestión de choferes, resolución de emergencias y auditoría.

## Stack
- **Backend:** ASP.NET Core 10 (`src/PuertoTaxi.Api`, `net10.0`), EF Core 10 sobre **SQL Server**, SignalR (`/hubs/taxi`), FluentValidation, JWT en cookies HttpOnly + Bearer, políticas de rol (`PassengerOnly`, `DriverOnly`, `AdminOnly`, `DriverOrAdmin`), rate limiting, WhatsApp Cloud API (Meta).
- **Frontend:** React 19 + Vite 7 (`frontend/`), JavaScript `.jsx`, `@microsoft/signalr`. La autenticación la hace la API .NET, **no** Firebase (Firebase solo está preparado como hosting opcional).
- **BD:** SQL Server. Script idempotente `PuertoTaxi.Database.sql` + migraciones EF Core en `src/PuertoTaxi.Api/Data/Migrations`. **Si cambias el modelo EF, genera la migración y sincroniza `PuertoTaxi.Database.sql`** para poder ejecutarlo en el panel de Somee.
- **Tests:** xUnit + `Microsoft.AspNetCore.Mvc.Testing` en `tests/PuertoTaxi.Api.Tests/`. Cada clase crea una base `PuertoTaxiTests_<guid>` y la elimina al final.

## Producción (prohibido tocar sin permiso explícito)
- **API y base de datos:** publicadas en **Somee** (`http://TaxisPuntarenas.somee.com`, MS SQL Server hospedado allí, sitio HTTP sin SSL, app pool `win-x86`, `OutOfProcess`).
- **Frontend:** publicado en **Netlify** (`https://taxisrojoscr.netlify.app`). `frontend/public/_redirects` proxya `/api/*`, `/hubs/*` y `/health` al `http://` de Somee para evitar mixed content en el navegador (el tramo Netlify → Somee sigue siendo HTTP plano: tenlo presente al revisar seguridad/cookies).
- **NUNCA** ejecutes `dotnet test` ni scripts de migración/borrado apuntando a la conexión de Somee. Los tests **borran bases de datos**.
- **NUNCA** ejecutes `deploy/somee/all.sh`, `publish.sh`, `upload.sh` ni `deploy-frontend.sh` sin que Fabio lo pida explícitamente.

## Compilación y tests en Linux (esta máquina)
La PC tiene solo runtime .NET en `/usr/bin/dotnet`; el SDK 10 está instalado en `~/.dotnet`:
```bash
export DOTNET_ROOT=$HOME/.dotnet
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
```
En Linux no hay LocalDB: exporta `PUERTOTAXI_TEST_DB_TEMPLATE` apuntando a un **SQL Server local/efímero** (contenedor Docker o la instancia local de pruebas `puertotaxi-sql`):
```bash
export PUERTOTAXI_TEST_DB_TEMPLATE="Server=127.0.0.1,1433;Database={db};User Id=sa;Password=TU_PASSWORD_LOCAL_DE_PRUEBA;TrustServerCertificate=True;Encrypt=False"
dotnet build PuertoTaxi.slnx
dotnet test PuertoTaxi.slnx
```
Frontend:
```bash
cd frontend && npm ci && npm run build
```

## Convenciones y flujo de trabajo
- **Idioma:** español (es-419) en UI, mensajes de error, comentarios, documentación e informes. Identificadores de código existentes en C#/JS se mantienen en su estilo (`PascalCase` C#, `camelCase` funciones JS/variables).
- **Estilo:** código legible por secciones, funciones pequeñas, manejo explícito de errores, sin dependencias innecesarias. Credenciales siempre fuera del repo (placeholders o variables de entorno).
- **Git:** **no hacer `git commit` ni `git push`** sin petición explícita de Fabio. No despliegues a Somee/Netlify sin permiso.
- **Organización por frentes y tareas:** el trabajo se agrupa por frente de superficie (UI, Backend/Procesamiento, API) con tests compartidos en `/tests`; `coder`, `reviewer` y `tester` son apoyo de implementación/compuerta final, no dueños de áreas. Las tareas del proyecto viven en **Hermes Kanban**, tablero `puertotaxi` (`hermes kanban --board puertotaxi list`); no duplicar tareas en el vault. Perfiles Hermes montados: `ui`, `backend` y `api` (`hermes profile list`; wrapper `ui`/`backend`/`api`). Agentes OpenCode equivalentes: `~/.config/opencode/agents/{ui,backend,api}.md`. Guía: `docs/flujo-frentes-hermes.md`.
- **Compuerta de tests:** `scripts/test-gate.sh` corre build + tests backend (SQL local `puertotaxi-sql`, nunca Somee) + build/tests frontend. `scripts/dev.sh` solo levanta la API si el gate pasa; `deploy/somee/check.sh`/`all.sh` lo ejecutan antes de publicar. Tareas y handoffs entre frentes se hacen desde Kanban.
- **Flujo con subagentes:** `coder` implementa → `reviewer` revisa en solo lectura (severidades crítica/alta/media/baja) → corregir críticos/altos → `tester` ejecuta tests. Máximo 2 rondas de corrección. Antes de integrar/publicar, el gate de tests debe pasar.
- **Comandos de proyecto en OpenCode:**
  - `/reviewer [contexto]` — revisión de cambios locales con el agente `reviewer`.
  - `/tester [contexto]` — ejecución de tests con el agente `tester`.
  - `/dev <tarea>` — ciclo completo `coder` → `reviewer` → `tester` (definido globalmente por Fabio).
- **CI en GitHub:**
  - `.github/workflows/ci.yml`: build .NET 10 + tests contra SQL Server 2022 efímero + build frontend en cada PR/push a `master`.
  - `.github/workflows/agentes-review.yml`: agente `reviewer` automático en PRs (bloquea si hay `VEREDICTO: CAMBIOS NECESARIOS`, salvo `REVIEW_STRICT=false`) y agente `tester` bajo demanda con comentarios `/tester` o ejecución manual. Guía completa en `docs/flujo-github-agentes.md`.
