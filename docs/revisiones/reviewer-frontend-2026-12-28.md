# Revisión de línea base del frontend — 28-dic-2026

> Revisión en solo lectura del frontend React (`frontend/`) previa al rediseño de estilos y al cambio de nombre de la app a **Un Taxi Rojo**. No se modificó código en la revisión. Veredicto: `VEREDICTO: CAMBIOS NECESARIOS`.

## 1. Mapa del frontend actual

| Archivo | Propósito |
| --- | --- |
| `frontend/src/main.jsx` | Entrada React 19 (`StrictMode`), monta `App` e importa `styles.css`. |
| `frontend/src/App.jsx` | Landing pública, modal de autenticación (staff email/contraseña y pasajero OTP), panel de pasajero, enrutado por rol a `AdminPanel`/`DriverPanel`, `Footer`, `Feedback`, `PanelHeader`, `Navigation` y `TripList`. Estado global (`user`, `trips`, `trip`, `emergency`, `login`, `otp`, `loading`, `error`, `notice`, `section`, `publicSection`). |
| `frontend/src/components/DriverPanel.jsx` | Disponibilidad, GPS (`watchPosition`), peticiones disponibles, servicios activos (iniciar/completar con precio), emergencia 10-33 y SignalR (`TripCreated`, `EmergencyCreated`). |
| `frontend/src/components/AdminPanel.jsx` | Estadísticas, peticiones pendientes, viajes activos, choferes activos con ubicación en vivo, emergencias activas, alta/edición/desactivación de choferes, pasajeros y usuarios; SignalR (`DriverLocationUpdated`). |
| `frontend/src/api.js` | Cliente `fetch` con cookies (`credentials: 'include'`), `X-Cookie-Auth: 1`, refresh single-flight en 401, `sessionStorage` solo para el perfil (`puertotaxi.user`) y catálogo de endpoints. |
| `frontend/src/styles.css` | Único CSS global (~104 líneas, sin variables ni tema oscuro). |
| `frontend/index.html` | `lang="es"`, `theme-color` teal, `<title>` antiguo, sin favicon/manifest/meta description. |
| `frontend/public/` | `_redirects` (proxy Netlify→Somee), `_headers` (CSP), `robots.txt`, `sitemap.xml`, `.well-known/security.txt`. |
| `frontend/package.json` | React 19, `@microsoft/signalr`, Vite 7; sin tests. |
| `frontend/vite.config.js` | Config mínima con `@vitejs/plugin-react`. |
| `netlify.toml` | `base="frontend"`, build `npm run build`, publish `dist`, `VITE_API_URL` de producción. |

Flujos:
- **Sin sesión:** landing (`home`), formulario de solicitud (`trips`), emergencia (`emergency`); al enviar abre modal de auth y reanuda la acción pendiente tras verificar OTP.
- **Pasajero:** nav `Inicio | Viajes | Perfil`.
- **Chofer:** nav `Inicio | Peticiones | Servicios | Perfil`.
- **Admin:** nav `Inicio | Peticiones | Pasajeros | Choferes | Emergencias | Perfil` (existe sección `users` en JSX sin entrada en la nav).
- SignalR se abre por separado en `DriverPanel` y `AdminPanel` a `${API_URL}/hubs/taxi` con `withCredentials` y reconexión automática.

## 2. Hallazgos de estilos, UX y lógica visible

### Altas

1. **10-33 sin confirmación y con coordenadas fijas `0, 0`** (`DriverPanel.jsx:100`): un clic dispara emergencia real con ubicación inventada. Requiere cambio coordinado con backend (P1.2); fuera del rediseño puramente visual.
2. **Sesión no validada al cargar** (`App.jsx:39-57`, `api.js`): se pinta el panel desde `sessionStorage` aunque la cookie haya vencido; el 401 limpia storage pero no `user`. Sugerencia: llamar `api.me()` al montar con usuario guardado; si falla, `clearSession()` + `setUser(null)`.
3. **Flujo OTP reanudado frágil y mensajes sobrescritos** (`App.jsx:116-137`): `execute` anidado y mensaje final siempre “Sesión de pasajero iniciada.”, pisando el resultado de la acción pendiente. Usar `pendingAction` capturada y un solo `execute`.
4. **Ubicación de choferes siempre “Sin ubicación” en Admin** (`AdminPanel.jsx:120` vs `RealtimeNotifier.cs:26`): el evento emite `latitude`/`longitude` pero el panel lee `lastLat`/`lastLng`.
5. **Editar chofer: la placa se envía pero el backend la ignora** (`AdminPanel.jsx:78,136`; `UpdateDriverRequest` no tiene `LicensePlate`): construir payload explícito y dejar placa `readOnly` en edición (o soporte backend con unicidad 409, fuera de alcance).
6. **Accesibilidad base insuficiente** (`styles.css`, `App.jsx:221-228,315-317`, `AdminPanel.jsx:140-147`, `DriverPanel.jsx:125`): sin `:focus-visible`, contrastes bajos (~4.0–4.4:1), `Feedback` sin `role="alert"`/`aria-live`, modales sin `Esc`/trampa/retorno de foco, targets táctiles pequeños (<44 px).
7. **Layout del pasajero roto en escritorio** (`styles.css:62`, `App.jsx:267-300`): `.layout` es de dos columnas y en `home` hay tres tarjetas; historial cae en columna de 380 px y en `trips`/`profile` queda medio ancho vacío.
8. **Idioma y terminología inconsistentes** (`App.jsx:194,214,292,342`; `DriverPanel.jsx:97,98,111,119,124`; `AdminPanel.jsx:114,115,120,137`): “Login”, “Cash”, “CUALQUIERA”, “SEDÁN”, estados crudos `Pending/Accepted/InProgress/Completed/Cancelled/Available/Offline/OnTrip`; convive “Taxista” con “Chofer”. Crear `labels.js` con mapas `STATUS_LABEL`, `DRIVER_STATUS_LABEL`, `PAYMENT_LABEL`, `UNIT_TYPE_LABELS`, etc., manteniendo valores crudos para lógica y clases CSS.

### Medias

9. **Estados de carga/vacío confundidos y botones sin deshabilitar** (`App.jsx:59-68,292,342`; `DriverPanel.jsx:108-111,119,124`; `AdminPanel.jsx:113,124,135`): listas iniciales `[]` muestran “No hay…” antes de cargar; faltan `disabled` en acciones mutantes para evitar dobles clics.
10. **`AdminPanel` carga 6 endpoints con `Promise.all`** (`AdminPanel.jsx:21-31`): un fallo oculta todo; reconsulta todo aunque solo se vea una sección; `users` nunca alcanzable desde la nav. Cargar por sección o tolerar fallos parciales (`Promise.allSettled`), decidir si “Usuarios” entra o se elimina.
11. **Duplicación de “Mis servicios” en chofer y condición muerta** (`DriverPanel.jsx:115-121` vs `124`): extraer componentes; retirar rama muerta; ajustar layout de `requests` a una columna.
12. **Formulario de alta/edición de chofer flojo** (`AdminPanel.jsx:136`): `required={!editingId || field !== 'password'}` siempre verdadero; `unitType`/`currentZone` texto libre en vez de select; `email` sin `type="email"`/`autoComplete`; usar catálogo compartido y validar solo campos editables. `SEDAN` vs `SEDÁN` a revisar sin romper datos existentes.
13. **Modal de auth con pestañas incompletas y feedback duplicado** (`App.jsx:221-228`): las pestañas desaparecen al cambiar a Pasajero; `Feedback` se renderiza dos veces; faltan `autoComplete="tel"`/`"one-time-code"`, `inputMode="tel"`, `aria-describedby`.
14. **Errores de `api.js` poco robustos** (`api.js:78-88`): si la respuesta no es JSON puede mostrar HTML largo; si el JSON no trae `detail`/`title`/`errors`, `new Error(payload)` da `[object Object]`. Limpiar/truncar y usar `message`/`error` como fallback.
15. **Sin tokens CSS, sin tema oscuro y con CSS muerto** (`styles.css`): colores hex fijos, sin `color-scheme` ni `@media (prefers-color-scheme: dark)`, clases muertas (`.centered`, `.auth-card`, `.landing-card`, `.landing-action`, `.environment`), `.small` con `!important`, `.page` sin max-width, `font-family: Inter` sin cargar, falta `.status-ontrip`.
16. **Tablas admin poco amigables en móvil y sin semántica** (`styles.css:84-87`, `AdminPanel.jsx:155-158`): `min-width: 650px`, `<th>` sin `scope="col"`; plantear tarjetas apiladas en ≤760 px o scroll controlado.
17. **Eratas/valores ambiguos en catálogos visibles** (`App.jsx:15-36`): `Plamas`, `BarrrancaCentro`, `Almedros`, `El Boli`; `SEDÁN` vs `SEDAN`. **No cambiar valores persistidos sin confirmar con Fabio**; separar `{ value, label }` y alinear con backend antes de tocar datos.
18. **Reloj GPS y errores de red silenciosos en chofer/admin** (`DriverPanel.jsx:53-55,40,45`; `AdminPanel.jsx:55-59`): `watchPosition` sin `.catch()` ni throttle; SignalR traga errores y no muestra estado de conexión; admin no escucha `EmergencyCreated/Resolved`. Cambios de tiempo real/hosting: fuera del rediseño salvo indicadores simples y limpieza segura.

### Bajas

19. Footer con contraste bajo y teléfono `+506 72751834` sin formato (`+506 7275-1834`).
20. `toLocaleString()` sin locale (`AdminPanel.jsx:130`): usar `'es-CR'`.
21. Código duplicado: imports duplicados en `AdminPanel.jsx:2,4`; markup de header repetido; `connection.off('EmergencyCreated')` sin handler; evento falso `{preventDefault(){}}` en `App.jsx:134`.
22. `api.me` y `api.cancelTrip` ya existen sin usar (`api.js:108,125`): oportunidades para validar sesión y botón Cancelar (si aplica).
23. PWA/metadatos ausentes: sin manifest, iconos, favicon, meta description ni `color-scheme`; `theme-color` teal (`index.html:6`) y título viejo (`index.html:7`).
24. `frontend/README.md` desactualizado (PowerShell, Firebase Hosting, `VITE_FIREBASE_*`, SMS).

## 3. Inventario de marca/nombre — cambiar a “Un Taxi Rojo”

Cambiar (UI/metadatos):
- `frontend/index.html:6-7`: `<title>` → “Un Taxi Rojo — Taxis en Puntarenas” (o similar); `theme-color` rojo de marca.
- `frontend/src/App.jsx:193,259,323`: marca “PT”/“Puerto Taxi Puntarenas” → “Un Taxi Rojo · Puntarenas” (o “Un Taxi Rojo”).
- `frontend/src/App.jsx:292`: “Estado actualizado desde la API PuertoTaxi.” → texto sin marca técnica.
- `frontend/src/components/DriverPanel.jsx:125`: “Central Puerto Taxi” → “Central de Un Taxi Rojo” / “Central”.
- `frontend/README.md:1,3`: nombre del frontend.
- Nuevos `frontend/public/manifest.webmanifest`, favicon/iconos SVG (marca “Un Taxi Rojo”).
- Fuera del frontend React (coordinar aparte): SMS OTP en `OtpService.cs:54`, `wwwroot/`, `legacy/` (estos dos últimos candidatos a retirarse según P0.3/P2.1).

No cambiar sin decisión explícita (técnico):
- `frontend/package.json` (`"name": "puertotaxi-frontend"`), `USER_KEY = 'puertotaxi.user'` (cambiarla cerraría sesiones activas).
- Dominio/URLs (`taxisrojoscr.netlify.app`, `TaxisPuntarenas.somee.com`), `netlify.toml`, `_redirects`, `_headers`, `sitemap.xml`, `robots.txt`, `.well-known/security.txt`.
- Plantilla WhatsApp `puertotaxi_otp`, rutas `/api/*`, `/hubs/taxi`, eventos SignalR, enums/contratos C#.

## 4. Recomendaciones para el rediseño

### Paleta y estética sugerida
- Base clara: fondo `#faf7f6`/`#f7f5f4`, superficie `#ffffff`, texto `#1f1b1b`, secundario `#5c5454` (≥4.5:1), borde `#e6dcdc`.
- Marca: `#b91c1c` (contraste ~6.4:1 con blanco), hover `#991b1b`, tinte `#fdecec`.
- Acento taxi: ámbar `#b45309` / tinte `#fff4dc` para pendientes/alertas suaves.
- Semánticos: éxito `#1f7a4d` (fondo `#e7f6ee`), info/en curso `#1d4ed8` (fondo `#e8f0ff`); peligro diferenciado del primario rojo (delineado + confirmación).
- Modo oscuro con tokens y `@media (prefers-color-scheme: dark)` (fondo `#181314`, superficie `#221b1c`, texto `#f4eeee`, borde `#3a2e2f`, marca aclarada `#f87171`); `<meta name="color-scheme" content="light dark">` y `color-scheme` en CSS.
- Tipografía del sistema (`system-ui, -apple-system, "Segoe UI", Roboto, sans-serif`), sin fuentes externas (CSP).
- Marca: SVG propio en `public/` (insignia/monograma/silueta de taxi rojo), reutilizado en header, favicon y manifest; evitar emojis 🚕.

### Estructura CSS recomendada
- Un solo `src/styles.css` por secciones comentadas (o dividir en `src/styles/*.css` importados; no hace falta más).
- Orden: tokens `:root` + override oscuro; reset/base (`box-sizing`, tipografía, `:focus-visible`, `::selection`); layout (`.page` con `max-width` ~1120–1200 px, `.topbar`, `.main-nav`, `.layout`); componentes (`.card`, botones, formularios, `.status`, `.trip`, `.table-wrap`, `.modal`, `.feedback`, `.stats-grid`, `.site-footer`); utilidades mínimas; media queries.
- Conservar nombres de clases existentes donde se pueda para reducir riesgo; eliminar CSS muerto; quitar `!important` de `.small`; cubrir `.status-ontrip`; `@media (prefers-reduced-motion)`; targets ≥44 px en móvil; `:focus-visible` visible.

### Componentes reutilizables sugeridos (sin dependencias nuevas)
- `src/labels.js` (o `.jsx`): mapas de etiquetas en español y helpers de clase de estado; valores crudos intactos.
- `components/Modal.jsx`: backdrop, `role="dialog"`, `aria-modal`, `aria-labelledby`, `Esc`, foco inicial/retorno.
- `components/Feedback.jsx`: `role="alert"` para error, `aria-live="polite"` para aviso.
- `components/TripRequestForm.jsx`: hoy duplicado en `App.jsx:210-216` y `272-278`.
- `components/TripCard.jsx` / `TripList.jsx`: etiquetas español, estado, cancelar si aplica.
- `components/ServicesList.jsx` / `RequestList.jsx` para `DriverPanel` (elimina duplicación).
- `components/Field.jsx`, `EmptyState.jsx`/carga, `DataTable.jsx` con `scope="col"` y vista apilada móvil.
- `Topbar`/`BrandHeader` reutilizable.

### Conservar / reemplazar
- Conservar: roles y flujo OTP/login, contratos `api.js`, eventos SignalR, `USER_KEY` (o migrar con fallback), footer de crédito/teléfono, `_redirects`, `_headers`, `netlify.toml`, endpoints.
- Reemplazar: paleta teal `#0f766e`, `theme-color`, título/marca “Puerto Taxi”, `font-family: Inter`, CSS muerto, layout roto del pasajero, estados en inglés, botón “Login”, estética de `wwwroot`/`legacy`.
- No introducir: Tailwind, router, librerías UI/iconos por CDN, Firebase, fuentes externas. Respetar CSP (`script-src 'self'`, `style-src 'self' 'unsafe-inline'`, `font-src 'self' data:`, `img-src 'self' data: https:`, `connect-src 'self' wss: ...`).

### Checklist de verificación
1. `cd frontend && npm run build` sin errores; `dist/index.html` con título nuevo.
2. Prueba manual/flujo: landing → solicitud → OTP → viaje; emergencia; login chofer → disponibilidad/ubicación/aceptar/iniciar/completar; login admin → peticiones/choferes/emergencias.
3. Navegación por teclado en modal, formularios y nav (Tab, Shift+Tab, Esc, foco visible).
4. Vista móvil ~360 px sin scroll horizontal salvo tablas controladas; botones ≥44 px.
5. Modo claro y oscuro; contraste AA.
6. `grep` de marca vieja en `frontend/src/`, `frontend/index.html`, `frontend/public/` y verificar que solo queden referencias técnicas justificadas.

## 5. Riesgos y regresiones a vigilar
- **Clases dinámicas de estado:** `status-${status.toLowerCase()}` en `DriverPanel.jsx:97,119,124` y `TripList` en `App.jsx:342`. Mantener valores crudos para clases/filtros aunque se muestren etiquetas en español.
- **Selectores usados por JS:** solo clases de estado; ids `login-title` y `deactivate-driver-title` usados por `aria-labelledby`. Conservarlos si se mantiene la estructura.
- **Contratos JSON:** mantener `zone`, `exactAddress`, `paymentMethod` (`Cash`/`Sinpe`), `hasPet`, `mariaStyle`, `unitType` (`CreateTripRequest`); no enviar etiquetas traducidas.
- **`sessionStorage`:** `puertotaxi.user` solo guarda perfil; si se renombra la clave o el shape, usuarios con sesión abierta quedan fuera. No guardar tokens en storage.
- **Cookies/seguridad:** no cambiar `API_URL`, path del hub, `credentials: 'include'`, `X-Cookie-Auth: 1`, CORS ni `_redirects` sin coordinar backend/hosting. Netlify→Somee sigue en HTTP plano (fuera del rediseño).
- **SignalR:** no romper `/hubs/taxi`, `withCredentials`, eventos `TripCreated`, `EmergencyCreated`, `DriverLocationUpdated` ni limpieza (`off`/`stop`).
- **Build/CSP:** sin `<script>` inline ni fuentes/iconos/CDN externos en `index.html`; assets propios en `public/` o `import`; no editar `dist/` a mano.
- **Elasticidad de estilos:** reglas limitadas a `button.primary/.secondary/.outline`; si se usan `<a>` u otros elementos, ajustar selectores.
- **Sin tests de frontend:** validar con `npm run build` y checklist manual; Vitest sería decisión aparte.
- **Duplicación:** formulario de solicitud (landing y pasajero) y tarjeta “Mis servicios” (chofer) duplicados; extraer antes de reestilizar para no dejar una copia vieja.

## 6. Huecos de tests
- No hay tests automatizados de frontend; validar build + checklist manual.
- Prioridades futuras: clases/etiquetas de estado, flujo OTP pendiente (viaje/emergencia), mapeo `DriverLocationUpdated` con `latitude/longitude`.
