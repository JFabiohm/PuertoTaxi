# Plan propuesto de cambios para PuertoTaxi

> Propuesta priorizada a partir de la auditoría `reviewer` (32 hallazgos sobre `master` @ `6fa7474`) y la verificación `tester` (59/59 tests originales en verde + 3 tests nuevos de concurrencia/aislamiento en verde = **62/62**).
> **Estado:** propuesta para decidir con Fabio. **No se ha aplicado ningún cambio al código de producción (`src/` ni `frontend/src/`)** en esta sesión.

## Diagnóstico en una frase
La lógica principal de viajes tiene buena base (autorización HTTP por roles, reclamo atómico de viaje al aceptar —verificado también por los nuevos tests de concurrencia— y dirección oculta hasta aceptar), pero **el flujo de autenticación OTP, la cadena HTTP de producción Somee/Netlify y las emergencias 10-33 no están listos para usuarios reales** hasta cerrar los puntos P0/P1.

---

## P0 — Urgente (seguridad de producción, hacer primero / hoy)

| # | Cambio propuesto | Dónde | Por qué / qué riesgo cierra | Cómo verificarlo |
| --- | --- | --- | --- | --- |
| P0.1 | **Comprobar y corregir `Otp__TestMode` en Somee** y bloquearlo por código en producción | Panel Somee (`web.config` vía File Manager HTTPS); `Program.cs` (validar `JwtOptions` igual: fallar al arrancar si `env.IsProduction()` y `Otp:TestMode` u `Otp:ExposeCodeInDevelopment`); `AuthController.cs:77-81` | Hoy `devCode` se devuelve si `Otp:TestMode` **o** `Otp:ExposeCodeInDevelopment` están en `true` **sin mirar entorno**. Si está activo en Somee, cualquiera obtiene el código de cualquier teléfono sin recibir SMS | Test `WebApplicationFactory` con entorno `Production` + `Otp:TestMode=true` → la app **no arranca**; nunca aparece `devCode` en Production |
| P0.2 | **OTP exclusivo para pasajeros** (y cuentas bloqueadas) | `OtpService.VerifyAsync` (`:129-154`), `RequestAsync` | Hoy OTP por teléfono autentica cuentas `Driver` y `Admin` existentes y **ignora `LockoutEndUtc`** (bypass de contraseña y de bloqueo por fuerza bruta) | Tests: OTP al teléfono de admin/chofer → 401 genérico sin token; admin bloqueado por contraseña no entra por OTP |
| P0.3 | **Cerrar acceso público al login legado Firestore** y borrar contraseñas ahí | Consola Firebase `taxi-click-puntarenas` (Firestore Rules + datos `flota_taxistas`); eliminar/archivar `legacy/` del repo | `legacy/logica.js` compara contraseñas en claro en JS descargando documentos → si esas reglas siguen abiertas, las contraseñas guardadas ahí son públicas | Revisar Firestore Rules en consola: `allow read, write: if false` en `flota_taxistas` sin auth; confirmar que no quedan docs con `password` |
| P0.4 | **Arreglar canal de entrega OTP antes de apagar modo prueba** | `OtpService.RequestAsync`, `SmsSender.cs`, `publish.sh`, `production.env.example` | Con `OTP_TEST_MODE=false` y WhatsApp sin configurar cae a `LogSmsSender`, que lanza error en prod (502) **y deja el OTP activo con cooldown de 60 s**. El comentario en `production.env.example` que dice "se escribe en el log" es falso | Test con `ISmsSender`/`WhatsAppSender` simulando excepción → responde error claro y NO deja OTP consumible ni cooldown fantasma |
| P0.5 | **Endurecer `/api/auth/refresh` en modo cookie** | `AuthController.cs:28-31,120-135` | Con cookie HttpOnly, llamar `refresh` sin header `X-Cookie-Auth` devuelve tokens en JSON → JS malicioso puede exfiltrarlos y renovarlos por 30 días | Test con `CookieContainer`: `refresh` en modo cookie jamás devuelve `accessToken`/`refreshToken` en body |
| P0.6 | **Actualizar paquetes vulnerables** | `PuertoTaxi.Api.csproj` (`Microsoft.Bcl.Cryptography` → `10.0.16`), `frontend/package.json` (`vite` → `^7.3.8`, `ws` → `>=7.5.14` vía `npm update vite ws`), quitar `firebase` sin uso de frontend y raíz, revisar runtime .NET de Somee | NU1903 (DoS CVE en criptografía/JSON) y CVE crítico de Vite (RCE en dev server con `--host`). `npm audit` hoy da 2 críticas y 5 altas por dependencias que ni se usan en el código | `dotnet list package --vulnerable --include-transitive` sin altas/críticas; `npm audit` limpio tras retirar firebase; `dotnet build` y `npm run build` verdes |

> **Sobre HTTP en producción (P0 arquitectónico, depende del hosting):** hoy Netlify recibe HTTPS del navegador pero habla **HTTP en claro** con Somee (`_redirects`), y Somee además acepta HTTP directo. Contraseñas, cookies, GPS y emergencias cruzan ese tramo sin cifrar.
> **Cambio recomendado:** dominio propio (p. ej. `puertotaxi.cr` con subdominios `app.puertotaxi.cr` y `api.puertotaxi.cr` — *same-site*, por lo que las cookies `SameSite=Lax` siguen funcionando sin CORS cross-site) con **SSL de extremo a extremo** (certificado en Somee sobre el dominio propio, o migrar la API a un VPS/paas con Caddy/HTTPS automático) y `SOMEE_HTTPS=true` forzando redirección HTTPS en el origen. Quitar el proxy `_redirects` HTTP en cuanto el origen tenga HTTPS real.

---

## P1 — Alta prioridad (corrección de seguridad y confiabilidad del negocio)

1. **Normalización única de teléfonos (`+506` para 8 dígitos):** `OtpService.Normalize`, `Validators.cs` y `WhatsAppSender` → 8 dígitos anteponen `506`, 11 con `506` válidos, guardar siempre canónico y enviar `+506...` a Meta. Evita cuentas duplicadas (`88888888` vs `50688888888`) y mensajes a `+88...`. *Tests:* 3 formatos del mismo número producen un único usuario.
2. **Emergencias confiables (crítico de negocio):**
   - **Pasajero (`EmergencyController` + `WhatsAppSender`):** usar **plantilla de WhatsApp aprobada** (`puertotaxi_emergencia`) en vez de texto libre (que Meta rechaza fuera de ventana de 24 h), **guardar primero en BD + auditoría**, devolver 502/503 con mensaje explícito "Llama al 9-1-1" si falla el envío, y hacerla visible en panel admin y métricas.
   - **10-33 chofer:** quitar `latitude: 0, longitude: 0` fijo en `DriverPanel.jsx:100` y coordenada fallback inventada en `wwwroot`; pedir GPS real con confirmación y si no hay señal enviar marcado explícitamente "sin ubicación" (campo `LocationSource`/`LocationIsApproximate`); asociar `TripId` activo.
   - **Notas y cierre:** incluir `Note` en `EmergencyDto` (hoy ni se muestra), separar `ResolutionNote` para no borrar `Note` al resolver, validadores FluentValidation `MaximumLength(300)` y mapear `DbUpdateException` de índice único (SQL 2601/2627) a **409** en vez de 500.
3. **Concurrencia en OTP y refresh tokens:**
   - `OtpService`: incremento de `Attempts` y consumo (`ConsumedAtUtc`) con `ExecuteUpdateAsync` atómico condicional comprobando filas afectadas = 1; serializar `RequestAsync` por teléfono; quitar piso `Math.Max(10, ...)` en `otp-verify`.
   - `TokenService` + `api.js`: **single-flight** en frontend (una sola promesa de refresh compartida) y en backend rotación atómica con ventana corta de idempotencia y revocación por familia de sesión (no cerrar todos los dispositivos); política de rate limit aparte para `refresh` (hoy 5/min igual que login → cierra sesión admin con `Promise.all` de 6 llamadas).
4. **SignalR acorde a permisos:** `TaxiHub.OnConnectedAsync` solo mete a `DriversGroup` a choferes `IsApproved && IsActive` (y `IHubFilter`); al desactivar/desaprobar chofer desde admin cerrar sus conexiones/quitar de grupos para que deje de recibir peticiones al instante (hoy lo recibe hasta que se caiga el socket). Unificar visibilidad de `EmergencyCreated` con `GET /api/emergency/active`.
5. **Estado de chofer y contingencia en viajes:** impedir salir de `OnTrip` por `PATCH /api/drivers/me/status` (409 condicional SQL); al desactivar/desaprobar chofer cancelar/liberar sus viajes `Accepted` y ofrecer cancelación admin en UI; corregir `Cancel` con execution strategy usando `ExecuteUpdateAsync` sin tracking (o `DbContext` limpio por intento) para que un retry por deadlock no devuelva 409 falso. Añadir **cambio de contraseña propio y reset por admin** (`MeController` / `AdminController`) y validar `Seed:AdminPassword` (mín. política) en `DbSeeder`/`publish.sh`.
6. **Un solo viaje activo por pasajero y catálogo coherente:** índice único filtrado SQL Server sobre `Trips` (`Status` en Pending/Accepted/InProgress — sintaxis sin `IN`), catálogo único para `UnitType` (`"SEDAN"` sin tilde en código, `"Sedán"` solo etiqueta UI), validar `CurrentZone`, y regla explícita de compatibilidad para unidad adaptada/mascota/SINPE.
7. **Forwarded headers y rate limiting seguros tras proxies:** quitar `ASPNETCORE_FORWARDEDHEADERS_ENABLED` de `publish.sh` y configurar `UseForwardedHeaders` explícito con `ForwardLimit` real y `KnownProxies` verificados; añadir límites por cuenta (email/teléfono) además de IP y agrupar IPv6 `/64`; `FallbackPolicy` con `[AllowAnonymous]` explícito; `/health` sin consulta SQL (`Predicate = _ => false`) y SQL solo en `/health/ready`.
8. **Aislamiento de `ApiFactory` en tests:** desregistrar `MaintenanceService` en `ConfigureServices` (corre antes de migrar y cada 10 s interferiendo); no contaminar env vars del proceso; en `DisposeAsync` hacer `base.DisposeAsync()` + limpiar pools SQL antes de `EnsureDeletedAsync` sin tragar errores.

## P2 — Experiencia de usuario y tiempo real (producto)

1. **Unificar en un solo frontend oficial (React en Netlify) y retirar `wwwroot` de producción** (`Program.cs:379-381` servir solo en Development, excluir de publish). `wwwroot` hoy expone una app paralela por HTTP que mezcla cookies y Bearer, corrompe `"1.500"` → `1.5` colones y obliga a mantener tokens en body.
2. **Completar UI React para pasajero y chofer:**
   - Cancelar viaje (`api.cancelTrip` ya existe, falta botón), chat de viaje (o quitar audio hasta completarlo), mostrar tarifa al completar, `hasPet`, e indicadores en español (`Pending` → `Pendiente`, `Cash` → `Efectivo`, `Available` → `Disponible`) reutilizando `STATUS_LABEL`.
   - `AuthContext` en React en vez de `sessionStorage` suelto: al cargar llamar `api.me()` para reconocer cookie válida, sincronizar logout real al fallar sesión, `try/catch` en `JSON.parse`, y formulario para editar nombre (`PATCH /api/me`) con teléfono propio sin enmascarar.
   - Arreglar anidación de `execute` en `App.jsx` para que el mensaje final diga si la emergencia/viaje se creó o falló (no siempre `"Sesión de pasajero iniciada."`).
3. **Arreglar tiempo real y SignalR por hosting:**
   - No pasar SignalR por `_redirects` de Netlify (límite de 26 s en rewrites proxy; con SSE/long polling corta constantemente). Exponer hub en el dominio HTTPS real de la API (`api.dominio.cr/hubs/taxi`) con WebSockets habilitados en hosting.
   - En React: suscribirse a `TripUpdated`/`Message` llamando `invoke('JoinTrip', id)` y re-uniéndose en `onreconnected`; escuchar `EmergencyCreated`/`EmergencyResolved` en `AdminPanel`; mostrar estado de conexión (no `.catch(() => undefined)`); polling de respaldo cada 15-20 s con cleanup mientras el plan de hosting no soporte WebSockets bien.
4. **Bugs puntuales de `AdminPanel`:** leer `latitude`/`longitude` en evento `DriverLocationUpdated` (hoy busca `lastLat` y pinta "Sin ubicación"); quitar o enlazar sección muerta `'users'` y cargar datos solo de la sección visible; `licensePlate` editable solo si `UpdateDriverRequest` lo soporta de verdad (con unicidad 409), si no `readOnly`.
5. **Reglas y validaciones varias:** hash PBKDF2 dummy en login de usuario inexistente y respuesta 401 uniforme también en lockout (evita enumeración y DoS de cuentas); validar formato real base64 en `data:audio/...`; política clara para cancelar en `InProgress` (pasajero/chofer); middleware de validación de `Origin` en mutaciones con cookie y quitar `?access_token=` en `/hubs` si no se usa.

## P3 — Infraestructura, scripts y escalabilidad (mantenimiento)

1. **Scripts de `deploy/somee/` seguros:**
   - `check.sh`: arreglar `DOTNET_ROOT` (`/home/fabio/.dotnet` hardcodeado rompe en esta PC `fabiohm` → usar `$HOME/.dotnet` si existe o `command -v dotnet`); validar placeholders (`tu-sitio.netlify.app`, `CAMBIA-...`) y `OTP_TEST_MODE` antes de publicar; añadir chequeo de paquetes vulnerables (`dotnet list package --vulnerable`).
   - `upload.sh`: FTPS en todo (`curl --ssl-reqd` y `ftplib.FTP_TLS` con `prot_p()` — hoy Python ignora TLS aunque lo actives) o subir `web.config` solo por File Manager HTTPS; `trap` para borrar `app_offline.htm` remoto incluso si falla un paso y **fallar con exit != 0 y alerta grande** si no logra dejar el sitio en línea.
   - `deploy-frontend.sh` / `all.sh`: no sobrescribir `frontend/.env.production` versionado (usar variable de entorno de proceso); generar `_redirects` desde `SOMEE_HOST` mientras aplique; construir **ambos** artefactos (API y frontend) antes de subir nada; publicar Netlify con `netlify deploy --prod --dir=frontend/dist` (o Git conectado) en vez de dejarlo manual a medias.
2. **`PuertoTaxi.Database.sql` transaccional seguro:** `SET XACT_ABORT ON` + `BEGIN TRY ... COMMIT ... END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; THROW; END CATCH` para que un fallo parcial no marque la migración como aplicada en `__EFMigrationsHistory`. Probar el script contra SQL limpio en CI.
3. **Escalabilidad y rendimiento:** paginación en listados admin (`Users`, `Passengers`, `Drivers`, `Active`), `GroupBy` en lugar de `Count`/`Any` por fila, índices que sirvan a las limpiezas de `MaintenanceService` (`CreatedAtUtc` y `ExpiresAtUtc`), throttle en cliente GPS (enviar cada 10–15 s, no en cada evento de `watchPosition`, con `.catch()`).
4. **Higiene del repositorio:** `.gitignore` con `.idea/` y `.env.*.local` (sacar `.idea/` del índice), `*.sh text eol=lf` en `.gitattributes`, eliminar `package.json`/`package-lock.json` raíz sin uso, limpiar `PuertoTaxi.Api.http` (fuera `/weatherforecast/` y credenciales pegadas de otra app Firebase), alinear `PendingTripSeconds` (15 s en `Options.cs` vs 600 s en docs/`appsettings.json`) y READMEs (SMS vs WhatsApp, `.env.production` vs `.env`, quitar instrucciones de Firebase Hosting si solo se usa Netlify).
5. **Ampliar CI con los nuevos tests de riesgo:** pasar los huecos de tests de la auditoría (OTP producción/roles/cookies/concurrencia, emergencias WhatsApp, SignalR, single-flight en Vitest) a tests en CI, y añadir escaneo de secretos (Gitleaks o GitHub Push Protection) y `dotnet list package --vulnerable --include-transitive` como jobs del workflow.

## Orden sugerido de ejecución por PRs pequeños

1. **PR 1 — Seguridad OTP y sesiones:** P0.1, P0.2, P0.4, P0.5, single-flight de `api.js` + tests de regresión. (Rápido de revisar y cierra la toma de cuentas.)
2. **PR 2 — Dependencias y hardening de CI/scripts:** P0.6, `check.sh` (`DOTNET_ROOT` y placeholders), protección de rama con los checks que ya montamos.
3. **PR 3 — Teléfonos y emergencias:** normalización `+506`, emergencia de pasajero persistida + plantilla WhatsApp, 10-33 GPS real, `Note`/`ResolutionNote`, validaciones 409/400 y sus tests.
4. **PR 4 — Concurrencia y reglas de viaje:** OTP atómico, rotación refresh segura, `OnTrip` en `UpdateStatus`, contingencia al desactivar chofer, un viaje activo por pasajero, cambio/reset contraseña y `ApiFactory` aislado.
5. **PR 5 — Frontend unificado y tiempo real:** retiro de `wwwroot` en producción, completar React (cancelar, labels español, `AuthContext`, fixes `AdminPanel`), SignalR directo HTTPS sin proxy Netlify y tests Vitest.
6. **Infraestructura paralela (gestión en Somee/Dominio):** conseguir SSL en origen + dominio propio para sacar el HTTP Netlify → Somee.

## Estado de tests de esta sesión (línea base antes de aplicar cambios)

| Suite | Resultado | Detalle |
| --- | --- | --- |
| Existente en `master` (`AuthTests`, `AdminSecurityTests`, `HardeningTests`, `TripsTests`, `ValidationTests`) | **59/59 pasados** (58 s) | Contra SQL Server 2022 local efímero (`127.0.0.1:1433`), nunca Somee |
| Nuevos en `tests/PuertoTaxi.Api.Tests/EdgeCasesAdicionalesTests.cs` | **3/3 pasados** | Aceptación paralela de un mismo viaje (1 OK / 1 Conflict, perdedor queda `Available`), chofer intruso no inicia/completa/cancela viaje ajeno, pasajero no cancela `InProgress` (403) y chofer sí cancela |
| Suite completa combinada | **62/62 pasados** (1 min 13 s) | 0 fallos, 0 omitidos |
| Frontend `npm run build` | **OK** | Sin tests unitarios de frontend configurados en `package.json` |
