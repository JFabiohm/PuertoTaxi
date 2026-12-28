# Un Taxi Rojo — Frontend

Frontend React 19 + Vite 7 para **Un Taxi Rojo**, el sistema de taxis de Puntarenas, Costa Rica.

La aplicación web consume la API ASP.NET Core y usa cookies HttpOnly para la sesión. No usa Firebase ni fuentes o scripts externos; los estilos y la marca son propios y respetan la CSP de `public/_headers`.

## Desarrollo local

Requisitos: Node.js 22 LTS (o superior) y la API corriendo en `http://localhost:5218`.

```bash
npm ci
cp .env.example .env
npm run dev
```

Ajusta `VITE_API_URL` en `.env` si la API corre en otra dirección. En `.env.example` solo importa `VITE_API_URL`; el frontend no lee las variables `VITE_FIREBASE_*`. Opcionalmente puedes definir `VITE_MAP_TILE_URL` para usar otro servidor de tiles del mapa; por defecto se usan los tiles públicos de OpenStreetMap (`https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png`), permitidos por `img-src` en la CSP.

Comandos disponibles:

```bash
npm run dev      # servidor de desarrollo con recarga en caliente
npm run build    # compila a dist/ para producción
npm run preview  # sirve localmente el build de dist/
```

## Roles y pruebas por rol

- **Pasajero:** marca la ubicación de recogida en un mapa interactivo (con GPS del navegador o tocando/arrastrando el marcador), solicita un código OTP por teléfono, inicia sesión, crea y consulta viajes, y puede enviar una emergencia con su ubicación a la central por WhatsApp.
- **Chofer:** inicia sesión con correo y contraseña, cambia su disponibilidad, consulta peticiones, acepta/inicia/completa viajes, envía su ubicación y activa una alerta 10-33.
- **Administrador:** consulta estadísticas, peticiones, viajes activos, choferes activos con ubicación, pasajeros y emergencias; crea, edita y desactiva choferes.

En Development el OTP se muestra en el modal como código de desarrollo. En producción se envía por WhatsApp Cloud API.

La API debe iniciarse en otra terminal (el SDK de .NET 10 se instala aparte en esta máquina):

```bash
dotnet run --project ../src/PuertoTaxi.Api/PuertoTaxi.Api.csproj --launch-profile http
```

## Autenticación y tiempo real

- La sesión vive en cookies HttpOnly que emite la API. El frontend envía `credentials: 'include'` y el encabezado `X-Cookie-Auth: 1`.
- En `sessionStorage` solo se guarda el perfil (sin tokens) bajo la clave `puertotaxi.user`.
- Ante un 401, `src/api.js` hace un único refresh single-flight a `/api/auth/refresh` y reintenta la petición.
- SignalR conecta a `${VITE_API_URL}/hubs/taxi` con `withCredentials`. El chofer escucha `TripCreated` y `EmergencyCreated`; el administrador escucha `DriverLocationUpdated`.
- Las peticiones pendientes duran 10 minutos por defecto. Cuando el chofer está en estado `Available`, el navegador envía su ubicación con `watchPosition`.

## Variables de entorno y WhatsApp

Solo se necesita `VITE_API_URL` en el frontend. El token de Meta nunca se configura en React: la API .NET envía los OTP y las emergencias desde el servidor.

Variables relevantes del backend:

```text
WhatsApp__PhoneNumberId=<identificador del número de WhatsApp Business>
WhatsApp__AccessToken=<token permanente o de sistema de Meta>
WhatsApp__CentralPhoneNumber=<número de la central en formato internacional, sin + ni espacios>
WhatsApp__GraphApiVersion=v23.0
WhatsApp__OtpTemplateName=puertotaxi_otp
WhatsApp__OtpTemplateLanguage=es
```

La plantilla de autenticación de WhatsApp se sigue llamando `puertotaxi_otp` (nombre técnico del contrato con Meta); si usas otro nombre o idioma, cambia `WhatsApp__OtpTemplateName` y `WhatsApp__OtpTemplateLanguage` en el servidor.

## Estructura

- `index.html`: metadatos, título, `color-scheme`, favicon y manifest.
- `public/`: `_redirects` (proxy de `/api/*`, `/hubs/*` y `/health` a Somee), `_headers` (CSP), iconos, manifest, `robots.txt`, `sitemap.xml` y `.well-known/security.txt`.
- `src/main.jsx`: entrada de React.
- `src/App.jsx`: landing pública, modal de acceso, panel de pasajero, navegación y pie.
- `src/api.js`: cliente `fetch` y catálogo de endpoints.
- `src/labels.js`: etiquetas en español para valores crudos de la API, zonas y tipos de unidad.
- `src/components/`: `AdminPanel`, `DriverPanel`, `DriverTripLists`, `TripRequestForm`, `LocationPicker`, `TripList`, `DataTable`, `Modal`, `Feedback` y `Brand`.
- `src/location.js`: validación y formato de coordenadas de recogida y enlaces a OpenStreetMap.
- El mapa de recogida usa `leaflet` (CSS empaquetado, sin CDN); el marcador es un `divIcon` propio con SVG inline.
- `src/styles.css` + `src/styles/`: tokens, tema claro/oscuro, base, layout, componentes y responsive.

## Publicación en Netlify

La configuración vive en `netlify.toml` en la raíz del repositorio:

- base: `frontend`
- comando: `npm run build`
- directorio publicado: `dist`
- `VITE_API_URL=https://taxisrojoscr.netlify.app`

`public/_redirects` proxya `/api/*`, `/hubs/*` y `/health` al backend HTTP de Somee para que el navegador solo vea HTTPS. El frontend es estático: Netlify no ejecuta la API .NET ni hospeda SQL Server.

Antes de publicar, ejecuta `npm run build` y verifica en producción:

1. Que el título y la marca muestren **Un Taxi Rojo**.
2. Que la CSP permita los recursos propios (sin scripts inline ni fuentes/CDN externas).
3. Que `/api/*` y `/hubs/*` respondan a través del proxy de Netlify.
4. Que la API tenga el origen del frontend en `App__AllowedOrigins`.
