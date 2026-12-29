# PuertoTaxi

Sistema de gestión de taxis para **Puntarenas, Costa Rica** (taxis rojos): solicitud y asignación de viajes en tiempo real, login OTP para pasajeros, gestión de flota para administradores y reporte de emergencias a la central por WhatsApp.

## Arquitectura

```text
Navegador (HTTPS)
   │
   ▼
Netlify — https://taxisrojoscr.netlify.app  (React 19 + Vite 7, estático)
   │  Proxy interno (_redirects): /api/*, /hubs/*, /health, /health/ready
   ▼
Somee — http://TaxisPuntarenas.somee.com    (ASP.NET Core 10, IIS/ANCM)
   │
   ▼
MS SQL Server en Somee                      (EF Core 10)
```

> **Importante:** la API y la base de datos de **producción están en Somee**, y el frontend en **Netlify**. El tramo Netlify → Somee viaja por HTTP mientras Somee no tenga SSL activado.

| Ruta / archivo | Propósito |
| --- | --- |
| `src/PuertoTaxi.Api/` | API ASP.NET Core 10: controllers, servicios, dominio EF Core, SignalR (`/hubs/taxi`), seguridad, validaciones |
| `tests/PuertoTaxi.Api.Tests/` | Tests de integración xUnit (`WebApplicationFactory`) contra SQL Server |
| `frontend/` | SPA React 19 + Vite 7 (`App.jsx`, `AdminPanel.jsx`, `DriverPanel.jsx`, `api.js`) |
| `PuertoTaxi.Database.sql` | Script SQL Server idempotente (equivalente a migraciones EF) para el panel de Somee |
| `PuertoTaxi.slnx` | Solución .NET (formato XML `.slnx` de .NET 10) |
| `deploy/somee/` | Scripts de verificación y publicación manual en Somee (FTP) y Netlify |
| `netlify.toml` | Configuración de build del frontend en Netlify (`base = "frontend"`, `publish = "dist"`) |
| `.github/workflows/` | CI de build/tests y flujo de revisión con agentes de IA (OpenCode) |
| `.opencode/` | Agentes (`reviewer`, `tester`) y comandos (`/reviewer`, `/tester`) de OpenCode para este repo |
| `legacy/` | Versión antigua en HTML/JS plano (no forma parte del build actual) |

## Requisitos

- **SDK de .NET 10** (`dotnet --list-sdks` debe mostrar un SDK `10.x`).
- **SQL Server** para ejecutar los tests de integración (en Windows LocalDB viene incluido; en Linux se usa contenedor o instancia SQL Server vía `PUERTOTAXI_TEST_DB_TEMPLATE`).
- **Node.js 22+** y npm.

## Desarrollo local

### Backend

```bash
dotnet restore PuertoTaxi.slnx
dotnet build PuertoTaxi.slnx

# Variables mínimas de desarrollo (o usa dotnet user-secrets / appsettings.Development.json):
export ConnectionStrings__Default="Server=localhost,1433;Database=PuertoTaxiDev;User Id=sa;Password=TU_PASSWORD_LOCAL;TrustServerCertificate=True"
export Jwt__Key="REEMPLAZAR_POR_CLAVE_ALEATORIA_DE_48_CARACTERES_MINIMO"
export Seed__AdminEmail="admin@puertotaxi.local"
export Seed__AdminPassword="REEMPLAZAR_PASSWORD_ADMIN"

dotnet run --project src/PuertoTaxi.Api --launch-profile http
```

La API escucha por defecto en `http://localhost:5218` (perfil `http`). Endpoints útiles: `/health`, `/health/ready` y `/swagger` (solo Development).

### Frontend

```bash
cd frontend
cp .env.example .env    # VITE_API_URL=http://localhost:5218 en local
npm ci
npm run dev
```

## Pruebas

| Caso de prueba | Comando / preparación | Resultado esperado |
| --- | --- | --- |
| Compilación de solución | `dotnet build PuertoTaxi.slnx` | `Compilación correcta` (0 errores) |
| Tests de integración (Windows LocalDB) | `dotnet test PuertoTaxi.slnx` | Suite de integración en verde; bases temporales borradas |
| Tests de integración (Linux / SQL externo efímero) | `export PUERTOTAXI_TEST_DB_TEMPLATE="Server=127.0.0.1,1433;Database={db};User Id=sa;Password=TU_PASSWORD;TrustServerCertificate=True"` y `dotnet test PuertoTaxi.slnx` | Suite en verde contra SQL local (nunca apuntar a Somee) |
| Build frontend producción | `cd frontend && npm ci && npm run build` | Genera `frontend/dist` sin errores |
| Compuerta completa (backend + frontend) | `scripts/test-gate.sh` | Build backend, suite contra SQL local y build frontend en verde |
| Verificación pre-publicación (Linux) | `cd deploy/somee && ./check.sh` (requiere `.env` con `TEST_DB_TEMPLATE` local) | Compuerta + 2 secciones de validación de producción OK |

> **Nunca** ejecutes tests contra la base de datos de Somee: `ApiFactory` crea y **borra** bases `PuertoTaxiTests_*`.

En Linux, si tu `dotnet` del sistema solo tiene runtime, instala el SDK sin root con el script oficial en `~/.dotnet` y exporta:
```bash
export DOTNET_ROOT=$HOME/.dotnet
export PATH="$DOTNET_ROOT:$PATH"
```

### En la PC de Fabio (Omarchy, ya preparado y verificado)
En la máquina de Fabio ya quedó instalado un SQL Server 2022 local **solo para tests**, sin Docker ni root, escuchando únicamente en `127.0.0.1:1433`, y gestionado con `~/.local/bin/puertotaxi-sql`:

```bash
puertotaxi-sql start     # enciende el SQL Server local de pruebas
puertotaxi-sql status    # verifica que escucha en 127.0.0.1:1433
puertotaxi-sql test      # corre toda la suite dotnet test contra ese SQL local
puertotaxi-sql stop      # lo apaga al terminar
```
(La contraseña SA de este contenedor/instancia desechable local está documentada en la cabecera de `~/.local/bin/puertotaxi-sql` y en la nota del vault; nunca se usa para producción.)

## Publicación en producción (Somee + Netlify)

La guía detallada está en [`deploy/somee/README.md`](deploy/somee/README.md):

1. Configura `deploy/somee/.env` a partir de `production.env.example` (credenciales de FTP, connection string de SQL en Somee, `Jwt__Key`, orígenes `FRONTEND_ORIGINS`, WhatsApp, `OTP_TEST_MODE=false`).
2. Verifica antes de publicar: `cd deploy/somee && ./check.sh`.
3. Publica API (`./all.sh` ejecuta `check.sh` antes de subir por FTP a Somee) y frontend (Netlify conectado al repo o `./deploy-frontend.sh`).

## Revisión automática y agentes en GitHub

Este repo incluye dos pipelines en `.github/workflows/`:

1. **`ci.yml` (determinista, sin IA):** en cada PR a `master` compila .NET 10, corre los tests contra un SQL Server 2022 efímero y compila el frontend React.
2. **`agentes-review.yml` (agentes OpenCode):**
   - **`reviewer`** revisa automáticamente el diff de cada PR (seguridad, bugs, concurrencia, regresiones), comenta el informe en el PR y deja el check en verde o rojo según el veredicto.
   - **`tester`** se invoca comentando `/tester` (o `/tests`) en un PR, o manualmente desde la pestaña Actions; ejecuta los tests en un entorno con SQL Server y reporta fallos y cobertura faltante.

Instrucciones paso a paso para activarlo (secreto `OPENCODE_API_KEY` y protección de rama):
**[`docs/flujo-github-agentes.md`](docs/flujo-github-agentes.md)**.

## Apoyo con Hermes Agent

Para delegar trabajo pesado a Hermes Agent (proveedor gratuito aparte, sin gastar cuota de OpenCode): **[`docs/flujo-hermes.md`](docs/flujo-hermes.md)** y `scripts/hermes.sh` (`task`, `review local`, `review pr <n>`). La skill de proyecto vive en `.hermes/skills/puertotaxi/SKILL.md`.

## Plan de mejoras propuesto

Tras la auditoría de código (`reviewer`) y la ejecución de tests (`tester`, 62/62 en verde) sobre `master`, dejamos documentado el orden priorizado de cambios recomendados (sin aplicarlos aún a producción):
**[`docs/plan-de-mejoras.md`](docs/plan-de-mejoras.md)**.

## Uso con OpenCode en local

Dentro de este directorio, OpenCode carga automáticamente `.opencode/` y `AGENTS.md`:

- `/reviewer` — revisa tus cambios locales sin modificarlos.
- `/tester` — corre los tests y analiza fallos sin tocar código de producción.
- También puedes pedir en lenguaje natural: «usa el subagente `reviewer`» o «usa `tester` para correr la suite».

## Flujo por frentes, Hermes Kanban y test gate

- **Frentes:** perfiles Hermes `ui`, `backend`, `api` (y agentes OpenCode equivalentes) con reglas comunes; contexto en el vault (`Proyectos/PuertoTaxi/Contexto.md`) y tareas en **Hermes Kanban** (`hermes kanban --board puertotaxi list`).
- **Handoffs:** cada frente crea tareas asignadas a otro perfil y las enlaza con `hermes kanban link <padre> <hijo>`.
- **Tests compartidos:** `tests/` (`tests/README.md`).
- **Compuerta:** `scripts/test-gate.sh` (build + tests backend contra SQL local + frontend). `scripts/dev.sh` solo levanta la API si pasa; `deploy/somee/check.sh` la ejecuta antes de publicar. Detalle en `docs/flujo-frentes-hermes.md`.
