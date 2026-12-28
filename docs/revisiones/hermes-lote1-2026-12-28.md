# Revisión y verificación de Hermes — Lote 1 (28-dic-2026)

> Ejecutado por Hermes Agent (proveedor gratuito Nous Portal) con la skill de proyecto `puertotaxi` y `AGENTS.md`. No modificó archivos ni hizo commit/push. Los cambios del Lote 1 siguen **sin commitear** en el repo.

## Verificación (build + tests con `puertotaxi-sql`)

Estado inicial: 18 archivos modificados, 10 nuevos sin seguimiento y 2 eliminados. El diff de archivos rastreados muestra 294 inserciones y 3007 eliminaciones; no incluye los archivos nuevos. No modifiqué archivos.
Compilación: correcta, 0 advertencias y 0 errores. Suite completa: 82 pasados, 0 fallidos, 0 omitidos; duración 1 min 26 s.

## Revisión independiente del diff (solo lectura)

La implementación cubre los requisitos principales, incluidos el guard de OTP, la respuesta de refresh por cookie y la normalización de teléfonos. Encontré carreras en la rotación de refresh y en la emisión OTP entre procesos, además de un posible quiebre con teléfonos existentes; no corrí tests, según la instrucción.

Crítica: sin hallazgos.  
Alta: sin hallazgos.

Media:
- `src/PuertoTaxi.Api/Services/TokenService.cs:100-105, 125-129` — Una segunda petición concurrente puede leer el token ya revocado y entrar en la rama de reuso, que revoca también el token descendiente recién emitido al ganador. El camino `affected == 0` evita esto solo si ambas peticiones leyeron el token antes de la actualización. Distinguir reuso real de concurrencia legítima —por ejemplo, con idempotencia o una ventana de gracia— antes de revocar la cadena.
- `src/PuertoTaxi.Api/Services/TokenService.cs:119-142` — La revocación se ejecuta antes de insertar y guardar el token sustituto, sin una transacción que abarque ambas operaciones. Si falla o se cancela `SaveChangesAsync`, el refresh original queda revocado y no hay uno nuevo. Envolver la actualización condicional y la inserción en una transacción.
- `src/PuertoTaxi.Api/Services/OtpService.cs:21-44, 47-84` — El bloqueo por teléfono solo coordina llamadas dentro de este proceso. Con varias instancias, dos solicitudes pueden pasar el cooldown y el límite diario, y ambas invalidar códigos antes de insertar los propios; podrían quedar códigos activos duplicados. Aplicar coordinación en la base de datos o un bloqueo distribuido.
- `src/PuertoTaxi.Api/Services/PhoneNumbers.cs:20-28` y `src/PuertoTaxi.Api/Services/OtpService.cs:194-196` — Antes, la normalización guardaba solo dígitos; ahora un número local de 8 dígitos se convierte a `506…`. Si la BD ya contiene pasajeros con el formato anterior, el lookup no los encontrará y podría crear cuentas duplicadas. Antes de publicar, normalizar los teléfonos almacenados y reconciliar posibles duplicados.

VEREDICTO: CAMBIOS NECESARIOS

