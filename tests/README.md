# Tests compartidos (`/tests`)

Todos los frentes (UI, Backend/Procesamiento y API) agregan y ejecutan aquí sus pruebas.
La regla es simple: **si los tests no pasan, el proyecto no se levanta ni se publica**.

## Convenciones
- **Backend/API (xUnit):** `tests/PuertoTaxi.Api.Tests/` (integración y unitarias contra SQL Server local/efímero).
- **UI:** cuando se agregue una suite de frontend (p. ej. Vitest), vivir en `tests/frontend/` o en `frontend/` con script `test`; `scripts/test-gate.sh` ya la ejecuta si existe.
- **End-to-end:** si se agrega, en `tests/e2e/`, preferiblemente con datos locales de prueba.
- **Solo tests necesarios:** cubren el riesgo real de la tarea; evitar inflar la suite con duplicados.
- **Nunca** contra Somee ni bases remotas: los tests de integración crean y borran bases `PuertoTaxiTests_<guid>` en el SQL local (`127.0.0.1:1433`) vía `PUERTOTAXI_TEST_DB_TEMPLATE`.

## Ejecutar
```bash
scripts/test-gate.sh   # gate completo: build + tests backend + build/tests frontend
puertotaxi-sql test    # solo la suite .NET contra SQL local
```

`scripts/test-gate.sh` es la compuerta que usan `scripts/dev.sh` y `deploy/somee/all.sh`
antes de levantar/publicar. El `reviewer` final se apoya en esta misma suite.
