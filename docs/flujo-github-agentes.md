# Flujo de trabajo en GitHub con agentes (OpenCode)

Este documento explica cómo funciona y cómo activar el flujo donde **agentes de IA revisan que los cambios del código estén adecuados antes de aprobar/mergear un PR**, usando tu suscripción de **OpenCode Go**.

## 1. Piezas del flujo

Se separan dos niveles (buena práctica: lo determinista no depende de un modelo y lo que juzga código usa agentes especializados):

| Workflow | Archivo | Cuándo corre | Qué hace | ¿Bloquea merge si está rojo?* |
| --- | --- | --- | --- | --- |
| **CI — build y tests** | `.github/workflows/ci.yml` | PR a `master`, push a `master`, manual | Compila .NET 10, corre **todos los tests de integración** contra un SQL Server 2022 efímero del runner y compila el frontend React. Sube `.trx` y cobertura como artefacto. | Sí (recomendado requerirlo en protección de rama) |
| **Agentes — reviewer y tester** | `.github/workflows/agentes-review.yml` | `reviewer`: automático en PR abierto/actualizado a `master`. `tester`: comentario `/tester` o manual. | **`reviewer`**: revisa el diff en solo lectura (bugs, concurrencia, seguridad por roles, regresiones con Somee/Netlify, tests) y comenta su informe. **`tester`**: ejecuta build y tests en runner con SQL Server y analiza fallos/cobertura. | `reviewer` marca rojo si el veredicto es `CAMBIOS NECESARIOS` (configurable). `tester` marca rojo si los tests no pasan. |

\* Un check rojo **solo impide hacer merge** si activas *Branch protection* (reglas de protección de rama) en GitHub — ver paso 4.

### Diagrama del ciclo en un PR

```text
Rama feature ──git push + PR a master──▶ GitHub Actions
                                          ├── Job 1 (sin IA): dotnet build + dotnet test (SQL 2022) + npm run build
                                          └── Job 2 (IA): reviewer lee `git diff base...head`
                                                ├── Escribe/actualiza comentario 🤖 en el PR
                                                └── Veredicto:
                                                    • APROBADO / CON CAMBIOS MENORES → check ✅ verde
                                                    • CAMBIOS NECESARIOS → check ❌ rojo
```

En el local sigues teniendo el ciclo `coder` → `reviewer` → `tester` y los comandos `/reviewer` y `/tester` dentro de OpenCode.

## 2. Cómo se autentica OpenCode en GitHub Actions

OpenCode usa el proveedor `opencode-go` (tu suscripción de OpenCode Go). Según la documentación oficial y el catálogo `models.dev`, el proveedor `opencode-go` lee la variable de entorno **`OPENCODE_API_KEY`**.

> **No uses tu token OAuth de la PC.** El login que haces con `/connect` en la terminal guarda tokens OAuth de corta duración ligados a tu sesión local. Para servidores CI corresponde una **API key personal** de tu workspace de OpenCode.

Pasos para generar y guardar la clave:

1. Entra a **https://opencode.ai/console** con la cuenta con la que tienes la suscripción Go (`Fabio`).
2. Ve a la sección **API keys** (o **Go subscription → API keys**). La documentación indica que en planes Go y Go Plus la clave personal del suscriptor cubre el uso de Go.
3. Crea una **Personal API key** y cópiala (empieza por el formato de token de OpenCode; guárdala solo en GitHub Secrets, nunca en archivos del repo).
4. En GitHub abre tu repositorio `JFabiohm/PuertoTaxi` → **Settings** → **Secrets and variables** → **Actions** → pestaña **Secrets** → **New repository secret**:
   - **Name:** `OPENCODE_API_KEY`
   - **Secret:** *(pega la API key personal)*
5. Opcional — en la pestaña **Variables** (`Settings → Secrets and variables → Actions → Variables → New repository variable`) puedes definir:

   | Variable | Valores posibles | Por defecto | Para qué sirve |
   | --- | --- | --- | --- |
   | `OPENCODE_MODEL` | Cualquier modelo de Go, p. ej. `opencode-go/kimi-k3.2-flash`, `opencode-go/kimi-k3`, `opencode-go/glm-5.3-flash` | `opencode-go/kimi-k3.2-flash` | Modelo que usan `reviewer` y `tester` |
   | `REVIEW_STRICT` | `true` / `false` | `true` | Si es `true`, el job `reviewer` falla cuando el veredicto es `CAMBIOS NECESARIOS` (bloqueable en protección de rama). Si es `false`, solo comenta y deja el check verde. |

### Sobre usar la acción oficial `anomalyco/opencode/github`

Existe una acción oficial (`anomalyco/opencode/github@latest`) orientada a `@opencode` / `/oc` y asistente generalista con permisos de push para implementar cambios. Aquí elegimos workflows con **`opencode run --agent reviewer` / `--agent tester`** directamente porque:

- Funciona en OpenCode **v2.5+** sin depender de comandos internos de GitHub de versiones intermedias (verificamos localmente que `opencode run --standalone --agent reviewer --format json` corre limpio en v2.5.1 y la acción instala la última v2).
- Los agentes corren con **sus propios permisos estrictos** definidos en `.opencode/agents/` (reviewer 100 % solo lectura; tester sin permiso para editar `src/**` ni hacer `git push`/`commit`).
- Nos da control exacto sobre el **gate de veredicto** (`VEREDICTO:`), el formato de comentario fijo sin duplicados y el modelo de tu suscripción Go.

## 3. Cómo se usa (día a día)

### Revisión automática al abrir un PR
1. Creas una rama, haces tus commits y abres un PR hacia `master` (p. ej. con `gh pr create --fill`).
2. Automáticamente corren `CI` (`Backend .NET 10 + SQL Server (tests)` y `Frontend React + Vite (build)`) y `Revisión con agente reviewer`.
3. El bot publica (o actualiza en cada push nuevo al PR) un comentario `## 🤖 Revisión automática — agente reviewer` con hallazgos por severidad y veredicto.

### Invocar agentes con comentarios en el PR
Escribe en un comentario del PR (debe ser una cuenta tuya o colaborador con permisos en el repo):

| Comentario | Qué lanza |
| --- | --- |
| `/reviewer` o `/review` (puedes añadir texto detrás) | Vuelve a correr la revisión del diff del PR con `reviewer` |
| `/tester` o `/tests` | Corre los tests con el agente `tester` (con SQL Server efímero) y analiza fallos/cobertura |

### Ejecución manual
Pestaña **Actions** → workflow **`Agentes — reviewer y tester`** → **Run workflow**:
- `pr`: número del PR.
- `agente`: `reviewer`, `tester` o `ambos`.

## 4. Protección de rama `master` (para que GitHub obligue a pasar la revisión)

Los agentes ya dejan checks verdes/rojos, pero para **impedir que se haga merge con checks rojos**:

1. Ve en GitHub a **Settings → Branches → Add branch ruleset** (o *Add rule* en versiones anteriores de la interfaz).
2. En **Branch name pattern** pon: `master` (o `~DEFAULT_BRANCH`).
3. Activa:
   - **Require a pull request before merging** (opcional pero recomendado: obliga a trabajar por PR y no pushear directo a `master`).
   - **Require status checks to pass**. En *Search for status checks* busca y selecciona los nombres exactos de los jobs (aparecen después de la primera ejecución del workflow):
     - `Backend .NET 10 + SQL Server (tests)`
     - `Frontend React + Vite (build)`
     - `Revisión con agente reviewer`
     - (Opcional) `Pruebas con agente tester` si quieres correr `tester` en cada PR — por defecto está bajo demanda para ahorrar tu cuota.
4. Guarda (*Create* / *Save changes*).

> Si activas protección de rama, tus propios `git push` directos a `master` serán rechazados: tendrás que pasar por ramas y PRs (que es justo lo que hace valioso a este flujo de agentes).

## 5. Cómo subir estos archivos al repo (cuando tú lo decidas)

Por tu regla de trabajo, **no se hizo `git commit` ni `git push`** automáticamente. Cuando quieras probarlo en GitHub, desde `~/Work/PuertoTaxi`:

```bash
# 1) Autenticar GitHub CLI (instalado localmente en ~/.local/bin/gh)
~/.local/bin/gh auth login

# 2) Crear rama para la propuesta (no tocamos master directo)
git checkout -b feat/flujo-github-agentes

# 3) Revisar qué se va a incluir antes de commitear
git status

# 4) Commit y push (confirma tú o pídemelo explícitamente)
git add .github .opencode AGENTS.md README.md docs/ tests/PuertoTaxi.Api.Tests/EdgeCasesAdicionalesTests.cs
git commit -m "Agregar CI de build/tests, flujo de agentes reviewer/tester y plan de mejoras"
git push -u origin feat/flujo-github-agentes

# 5) Abrir PR
~/.local/bin/gh pr create --base master --title "Flujo de GitHub con agentes reviewer y tester" --body "Agrega CI determinista (build + tests SQL Server + frontend) y revisión automática de PRs con agentes de OpenCode."
```

Después configura `OPENCODE_API_KEY` (paso 2) y revisa la pestaña **Actions**.

## 6. Seguridad y consumo de cuota (qué está diseñado para proteger)

- **Cuota de OpenCode Go:** `reviewer` corre solo una vez por push en PRs no-borrador del mismo repo (no corre en forks anónimos para no exponer tu API key). `tester` es bajo demanda para no gastar tokens ejecutando tests redundantes con `ci.yml`.
- **Solo colaboradores invocan por comentarios:** un comentario `/tester` de un usuario externo sin rol `OWNER`/`MEMBER`/`COLLABORATOR` es ignorado.
- **Sin inyección de shell/JS por títulos de PR o salidas del modelo:** los textos se leen desde JSON/archivos (`/tmp/pr.json`, `/tmp/review.md`) y se pasan a GitHub Script con variables de entorno.
- **Sin push del agente en PRs automáticos:** `GITHUB_TOKEN` tiene permisos de lectura de código (`contents: read`) y escritura **solo** para publicar comentarios (`issues: write`). El agente no puede mergear ni subir commits.
- **Contra prompt injection en el código del PR:** `reviewer` no puede editar archivos ni ejecutar comandos arbitrarios (solo `git diff/log/show/status/rev-parse/merge-base` y herramientas de lectura; lectura de `.env` denegada). En `tester` se restringe `edit` de producción y `git commit`/`push`/`sudo`. Aun así, toma el informe del LLM como **asesoría de revisión**: por eso el CI determinista (`ci.yml`) siempre corre aparte.
- **Secrets en CI:** `OPENCODE_API_KEY` se entrega solo como variable de entorno del proceso `opencode run`, nunca se imprime ni se escribe en el repo.

## 7. Verificación realizada antes de entregar (en esta máquina)

| Comprobación | Herramienta | Resultado |
| --- | --- | --- |
| Sintaxis y esquema de los 2 workflows | `actionlint` v1.7.12 | 0 errores (`EXIT=0`) |
| Parseo YAML e identificación de jobs | Python `yaml.safe_load` | `ci.yml` → `backend`, `frontend`; `agentes-review.yml` → `reviewer`, `tester` |
| Sintaxis de cada bloque `run:` Bash (`bash -n`) y de cada bloque Python heredoc | `bash -n` + `compile()` de Python | Todos OK |
| Resolución de `--agent reviewer` con `.opencode/agents/reviewer.md` (`mode: all`) | `opencode run --standalone --agent reviewer` (v2.5.1 real) | Ejecutó `git status --short` con permiso `allow` (sin `--auto`) y terminó con `VEREDICTO: APROBADO` |
| Resolución de `--agent tester` con `.opencode/agents/tester.md` | `opencode run --standalone --agent tester` (v2.5.1 real) | Ejecutó `dotnet --list-sdks` con permiso `allow` y respetó la línea final `VEREDICTO TESTS:` |
| Simulación end-to-end del job `reviewer` sobre un diff con contraseña hardcodeada (repo temporal aislado en `/tmp`) | Flujo idéntico al del YAML (`git diff base...head` + `opencode run` + parser JSONL + grep `VEREDICTO:`) | Detectó la credencial como hallazgo **crítico**, produjo `VEREDICTO: CAMBIOS NECESARIOS` y el script del gate marcó salida de **bloqueo (rojo)** como se diseñó |
| Instalación de OpenCode en runner | Script oficial `https://opencode.ai/install` | Instala en `$HOME/.opencode/bin` (agregado al `PATH` del job) |

## 8. Solución de problemas

- **Error `Falta el secreto OPENCODE_API_KEY`:** no agregaste el secreto en GitHub o lo escribiste en *Variables* en vez de *Secrets*. Va en **Secrets**.
- **Error 401 / `OpenCode Go subscription required` al llamar al modelo:** la API key no corresponde a un workspace con suscripción Go activa o fue revocada. Genera otra en https://opencode.ai/console y actualiza el secreto.
- **El check del agente está rojo pero quiero mergear:** revisa el comentario 🤖. Si es un falso positivo, corrige el prompt en `.opencode/agents/reviewer.md`, o pon la variable de repo `REVIEW_STRICT=false` temporalmente para que no bloquee por veredicto del LLM (los tests deterministas siguen protegiendo).
- **Tests fallan en `ci.yml` pero pasaban en tu PC:** revisa el artefacto `resultados-backend-<run_id>` (`.trx`) o los logs del paso *Ejecutar tests de integración*. En CI SQL Server tarda unos segundos en aceptar el primer login SA; el paso de espera ya espera puerto 1433 + 12 s adicionales.
