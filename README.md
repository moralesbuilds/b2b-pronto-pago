# Pronto pago de facturas

Una plataforma Busines to Business (B2B) que permite a un **proveedor** cobrar sus facturas aprobadas **antes** de la fecha de vencimiento. Un **operador** del banco le adelante el dinero aplicando un descuento. Y al vencimiento, el **pagador** que dispone de un **cupo** con el banco pague la factura completa al banco.

Cada factura adelantada consume cupo, y el cupo **nunca** puede quedar en negativo.

**Documentos:** [Arquitectura](ARCHITECTURE.md) · [Uso de IA](AI_USAGE.md) · [Resumen de negocio](BUSINESS_SUMMARY.md) · [Solicitud de pruebas](docs/reqiests)

## Inicio rápido

```bash
git clone https://github.com/moralesbuilds/b2b-pronto-pago.git
cd /b2b-pronto-pago
cp .env.example .env
docker compose -f backend/compose.yaml up -d db
[TODO: comando que aplica las migraciones y carga los datos semilla]
dotnet run --project backend/src/Backend.csproj
cd frontend && npm install && npm start
```

### Levantar el backend y la base de datos

Todos los comandos se ejecutan desde la raíz del repositorio y requieren el archivo `.env` (`cp .env.example .env`).

#### Con Docker (backend y base de datos)

```bash
docker compose -f backend/compose.yaml up -d --build   # construye y levanta backend + db
docker compose -f backend/compose.yaml logs -f backend # ver logs del backend
docker compose -f backend/compose.yaml down            # detener (conserva los datos)
docker compose -f backend/compose.yaml down -v         # detener y borrar el volume db_data
```

El backend queda en http://localhost:5000, la tesorería simulada en http://localhost:5001 y PostgreSQL en `localhost:5432`. Los datos se guardan en los volumes `db_data` (negocio) y `treasurer_data` (pagos de la tesorería).

#### Con Docker solo la base de datos y el backend local

```bash
docker compose -f backend/compose.yaml up -d db
dotnet run --project backend/src/Backend.csproj
```

En `.env`, `ConnectionStrings__Default` debe usar el host `localhost` en lugar de `db`.

#### Sin Docker (PostgreSQL instalado localmente)

Requiere PostgreSQL 18 en ejecución en `localhost:5432`.

```bash
psql -U postgres -h localhost -c "CREATE DATABASE prontopago;"
dotnet run --project backend/src/Backend.csproj
```

En `.env`, ajusta `ConnectionStrings__Default` (host `localhost`, usuario y contraseña de tu instalación).

### Levantar el frontend

El frontend es una aplicación Angular en `frontend/`. Requiere Node.js (ver [Requisitos](#requisitos)).

```bash
cd frontend
npm install   # solo la primera vez o cuando cambie package.json
npm start     # servidor de desarrollo (ng serve)
```

La aplicación queda en http://localhost:4200 y se recarga sola al guardar cambios. Para generar la versión de producción usa `npm run build`; el resultado queda en `frontend/dist/frontend`.

## Requisitos

| Herramienta | Versión probada |
|---|---|
| .NET SDK | 10.0.405 |
| Node.js | 26.8.1 |
| PostgreSQL | 18.7 |
| Docker | 29.9.3 |

Probado en CachyOS (linux) y Windows 11.

## Configuración

Las variables se definen en `.env` (copia de `.env.example`, en la raíz del repositorio). `backend/compose.yaml` lo carga con `env_file`.

| Variable | Para qué sirve | Ejemplo |
|---|---|---|
| `POSTGRES_DB` | Nombre de la base de datos que crea el contenedor `db` | `prontopago` |
| `POSTGRES_USER` | Usuario de PostgreSQL | `postgres` |
| `POSTGRES_PASSWORD` | Contraseña de PostgreSQL | `postgres` |
| `ConnectionStrings__Default` | Cadena de conexión del backend a PostgreSQL. Dentro de Docker el host es `db`; si ejecutas el backend fuera de Docker usa `localhost` | `Host=db;Port=5432;Database=prontopago;Username=postgres;Password=postgres` |
| `Database__MigrateOnStartup` | Opcional (por defecto `true`). Si es `true`, el backend aplica las migraciones pendientes de EF Core al iniciar. Las pruebas de integración lo ponen en `false` | `true` |
| `Jwt__Secret` | Clave con la que el backend firma (HS256) y valida los tokens JWT. Mínimo 32 bytes; el backend no inicia si es más corta. Genérala con `openssl rand -base64 48` y no la publiques | `kR8v...` (salida de `openssl rand -base64 48`) |
| `Jwt__Issuer` | Emisor del token (claim `iss`). Los tokens con otro emisor se rechazan | `http://localhost:5000` |
| `Jwt__Audience` | Destinatario del token (claim `aud`). Los tokens con otra audiencia se rechazan | `prontopago-frontend` |
| `Business__StartTime` | Opcional. Hora inicial del reloj del negocio (ISO 8601 con desfase). El reloj arranca en esa hora al iniciar el backend y avanza al ritmo del reloj real; reiniciar el backend lo devuelve a esa hora. Determina "hoy" y por tanto la fecha valor (RN-02). Vacía = hora real | `2026-03-02T10:00:00-05:00` |
| `Business__UtcOffset` | Opcional (por defecto `-05:00`). Zona horaria del negocio como desfase respecto a UTC; define qué día calendario es "hoy" | `-05:00` |
| `Business__Holidays` | Festivos en formato `yyyy-MM-dd` separados por coma. No son días hábiles para RN-02. El backend no inicia si alguna fecha es inválida | `2026-03-09,2026-05-01` |
| `Disbursement__TreasurerUrl` | Opcional (por defecto `http://localhost:5001`). URL de la tesorería que usa el worker de desembolsos. `backend/compose.yaml` la fija en `http://treasurer:8080` | `http://localhost:5001` |
| `Disbursement__PollInterval` | Opcional (por defecto `00:00:02`). Espera del worker entre consultas a la cola cuando no hay mensajes pendientes | `00:00:02` |
| `Disbursement__BatchSize` | Opcional (por defecto `10`). Mensajes que el worker toma de la cola en cada vuelta | `10` |
| `Disbursement__MaxAttempts` | Opcional (por defecto `3`). Intentos de pago (POST) por ciclo (RN-16) | `3` |
| `Disbursement__RetryBaseDelay` / `Disbursement__RetryBackoffFactor` | Opcionales (por defecto `00:00:02` y `2`). Espera tras el intento n: base × factor^(n−1) | `00:00:02` |
| `Disbursement__StatusCheckDelay` | Opcional (por defecto `00:00:05`). Espera antes de volver a consultar un pago cuando tesorería tampoco respondió la consulta (RN-17) | `00:00:05` |
| `Disbursement__RequestTimeout` / `Disbursement__LockDuration` | Opcionales (por defecto `00:00:10` y `00:01:00`). Tiempo máximo de una llamada a tesorería, y cuánto queda reservado un mensaje tomado. El backend no inicia si la reserva no supera 3 veces el tiempo máximo | `00:00:10` |
| `Disbursement__Enabled` | Opcional (por defecto `true`). Con `false` el worker no arranca; las pruebas de integración lo apagan | `true` |

### Tesorería simulada

Proceso aparte (`backend/treasurer`) que simula el servicio externo de tesorería, con su propio almacén SQLite. Se configura en `.env`, que `backend/compose.yaml` le carga con `env_file` (igual que al backend):

| Variable | Para qué sirve | Por defecto |
|---|---|---|
| `Treasurer__Mode` | `OK` (paga y confirma), `TRANSIENT_ERROR` (falla N veces por referencia con 503 y luego paga), `TIMEOUT_AFTER_SUCCESS` (paga pero corta la conexión sin responder), `PERMANENT_REJECTION` (rechaza con 422 sin pagar) | `OK` |
| `Treasurer__TransientFailures` | Cuántas veces falla cada referencia en `TRANSIENT_ERROR` antes de pagar | `2` |
| `Treasurer__TimeoutDelaySeconds` | Cuánto retiene la solicitud en `TIMEOUT_AFTER_SUCCESS` antes de cortar la conexión | `30` |

```bash
docker compose -f backend/compose.yaml up -d --force-recreate treasurer   # aplica un cambio de .env
```

Para cambiar el modo en un solo escenario sin recrear el contenedor, envía la cabecera `X-TREASURER-MODE` en `POST /confirm_quote` (ver [Confirmar una cotización](#confirmar-una-cotización-rf-03)). Fuera de Docker la tesorería no lee `.env`: las mismas opciones se pasan como variables de entorno o en `backend/treasurer/appsettings.json`, junto con `ConnectionStrings__Treasurer` (por defecto `Data Source=treasurer.db`).

- `POST /pay` con `{"reference": "NEG-1", "amount": 100.50}` ejecuta el pago según el modo. La cabecera `X-TREASURER-MODE` cambia el modo solo para esa solicitud.
- `GET /pay/{reference}` devuelve `PAID` o `REJECTED` (404 si la referencia nunca se pagó ni se rechazó). `executions` cuenta los pagos realmente ejecutados con esa referencia: un valor mayor que 1 es un pago doble.
- `GET /payment_events` devuelve el registro de actividad: una fila por cada `POST /pay` recibido, del más antiguo al más reciente, con `reference`, `amount`, `mode`, `outcome` (`PAID`, `TRANSIENT_ERROR`, `PAID_WITHOUT_RESPONSE`, `REJECTED`) y `receivedAt`. Con `?reference=NEG-1-...` solo los de esa referencia (lista vacía si no tiene). Sirve para ver los reintentos del backend: más de un `PAID` o `PAID_WITHOUT_RESPONSE` para una referencia es un pago doble.

```json
{ "total": 2, "events": [
  { "id": 1, "reference": "NEG-1-3f2a...", "amount": 1980.92, "mode": "TRANSIENT_ERROR", "outcome": "TRANSIENT_ERROR", "receivedAt": "2026-12-24T11:30:32.65+00:00" },
  { "id": 2, "reference": "NEG-1-3f2a...", "amount": 1980.92, "mode": "TRANSIENT_ERROR", "outcome": "PAID", "receivedAt": "2026-12-24T11:30:32.79+00:00" }
] }
```

La tesorería no deduplica por referencia a propósito: cada éxito ejecuta un pago nuevo y queda en la tabla `Payments`, de modo que si el backend reintenta un pago que ya se hizo, el pago doble se ve. Cada solicitud a `POST /pay` queda además en `PaymentAttempts` con su modo y resultado.

## Usuarios de prueba
| Usuario | Rol | Proveedor |
|---|---|---|
| proveedor1@demo.test | `SUPPLIER` | S-001 |
| proveedor2@demo.test | `SUPPLIER` | S-002 |
| operador@demo.test | `OPERATOR` | `N/A` |

**Cómo ingresar:** `POST /signin` con el nombre de usuario (sin contraseña, es un demo). Si el usuario existe responde `200` con un token JWT firmado que dura 1 hora; si no existe, está en blanco o falta el cuerpo responde `401`:

```http
POST /signin
Content-Type: application/json

{ "username": "proveedor1@demo.test" }
```

```json
{ "token": "eyJhbGciOiJIUzI1NiIs..." }
```

```json
{ "code": "InvalidCredentials", "message": "Credenciales invalidas" }
```

El token lleva los claims `sub` (usuario), `name`, `role` (`SUPPLIER` u `OPERATOR`) y, para proveedores, `supplier_id`. Se envía en las demás solicitudes como `Authorization: Bearer <token>`. Ejemplos en [docs/requests/es-01-auth.http](docs/requests/es-00-auth.http).

Los usuarios se cargan con la migración `SeedUsers` (`backend/src/Data/Migrations/*_SeedUsers.cs`), que hay que completar con los usuarios de la tabla anterior.

## Facturas del proveedor (RF-01)

`GET /invoices` lista las facturas del proveedor autenticado con su elegibilidad (RN-08). El proveedor se toma del claim `supplier_id` del token: no hay parámetros y nunca se devuelven facturas de otro proveedor.

```http
GET /invoices
Authorization: Bearer <token de proveedor>
```

Con `Business__StartTime=2026-03-02T10:00:00-05:00` la fecha valor es `2026-03-02` (RN-02) y el plazo es la diferencia en días calendario hasta el vencimiento (RN-03):

```json
{
  "valueDate": "2026-03-02",
  "items": [
    {
      "id": 5,
      "invoice": "INV-005",
      "amount": 8000.00,
      "dueDate": "2026-03-06",
      "status": "AVAILABLE",
      "termDays": 4,
      "eligible": false,
      "ineligibilityReasons": [
        { "code": "TERM_TOO_SHORT", "message": "El plazo es de 4 dias; el minimo es 10." }
      ]
    }
  ]
}
```

| Código | Motivo |
|---|---|
| `NOT_AVAILABLE` | La factura no está `AVAILABLE` (`NEGOTIATED` o `BLOCKED`) |
| `TERM_TOO_SHORT` | Plazo menor a 10 días (incluye facturas vencidas) |
| `TERM_TOO_LONG` | Plazo mayor a 120 días |
| `AMOUNT_TOO_LOW` | Monto menor a 100,00 |
| `IN_ACTIVE_NEGOTIATION` | La factura está en una negociación activa |

Una factura puede tener varios motivos a la vez; `eligible` es `true` solo si la lista está vacía. Sin token o con un token inválido responde `401`; con un token de operador responde `403`:

```json
{ "code": "UnauthorizedUser", "message": "No puede acceder a esta funcionalidad como Operador" }
```

## Cotizar un lote (RF-02)

`POST /quote_invoices` cotiza de 1 a 50 facturas del proveedor autenticado y guarda la cotización como una negociación `QUOTED`. Es una escritura: exige la cabecera `Idempotency-Key` (un UUID). El cliente envía solo los códigos de las facturas; montos, tasas y estados los calcula el servidor (RN-19).

```http
POST /quote_invoices
Authorization: Bearer <token de proveedor>
Idempotency-Key: 6f1c2f9e-3b4a-4c55-9a7e-0d2b8f1e4a10
Content-Type: application/json

{ "invoices": ["INV-002", "INV-003"] }
```

Si todas las facturas son válidas responde `201` con el detalle por factura, los totales, la fecha valor y la vigencia. `annualRate` es una fracción (`0.09` = 9,00 %). `quotedAt` y `expiresAt` están en hora del negocio: su diferencia es la vigencia de la cotización, que el cliente puede mostrar sin comparar con su propio reloj:

```json
{
  "result": "ok",
  "invoices": [
    { "invoice": "INV-002", "amount": 2500.50, "dueDate": "2026-04-01", "termDays": 30, "annualRate": 0.09,
      "discount": 18.75, "commission": 12.50, "net": 2469.25 },
    { "invoice": "INV-003", "amount": 1006.00, "dueDate": "2026-04-01", "termDays": 30, "annualRate": 0.09,
      "discount": 7.55, "commission": 5.03, "net": 993.42 }
  ],
  "negotiationId": 1,
  "valueDate": "2026-03-02",
  "expiresAt": "2026-03-02T10:15:00-05:00",
  "totals": { "amount": 3506.50, "discount": 26.30, "commission": 17.53, "net": 3462.67 },
  "quotedAt": "2026-03-02T10:00:00-05:00"
}
```

Si alguna falla responde `422` con `"result": "failed"`, explica cada factura y no guarda nada (RN-09). Las facturas válidas del lote también traen su cálculo:

```json
{
  "result": "failed",
  "invoices": [
    { "invoice": "INV-002", "amount": 2500.50, "dueDate": "2026-04-01", "termDays": 30, "annualRate": 0.09,
      "discount": 18.75, "commission": 12.50, "net": 2469.25 },
    { "invoice": "INV-005", "errors": [ { "code": "TERM_TOO_SHORT", "message": "El plazo es de 4 dias; el minimo es 10." } ] },
    { "invoice": "INV-010", "errors": [ { "code": "INVOICE_NOT_FOUND", "message": "La factura no existe." } ] }
  ]
}
```

Además de los códigos de RN-08 (tabla anterior):

| Código | Motivo |
|---|---|
| `INVOICE_NOT_FOUND` | La factura no existe o es de otro proveedor (misma respuesta en ambos casos) |
| `DUPLICATE_INVOICE` | El código aparece más de una vez en el lote |
| `PAYER_MISMATCH` | La factura es de otro pagador que la primera factura encontrada del lote |
| `NET_NOT_POSITIVE` | El neto no es mayor que 0 (RN-07). Con las reglas actuales no ocurre en una factura elegible |

Otras respuestas: `400` `InvalidRequest` (cuerpo inválido o con códigos vacíos), `400` `InvalidBatchSize` (0 o más de 50 facturas), `400` `MissingIdempotencyKey` / `InvalidIdempotencyKey`, `401` sin token y `403` `UnauthorizedUser` con un token de operador. Repetir la misma clave devuelve la misma respuesta (también un `422`) con la cabecera `Idempotent-Replayed: true`.

## Confirmar una cotización (RF-03)

`POST /confirm_quote` confirma una cotización `QUOTED` del proveedor autenticado. Revalida todo y, en una sola transacción, pasa la negociación a `CONFIRMED`, marca sus facturas `NEGOTIATED`, reserva el cupo del pagador y deja programado el desembolso. Responde sin esperar el desembolso. Es una escritura: exige la cabecera `Idempotency-Key` (un UUID).

```http
POST /confirm_quote
Authorization: Bearer <token de proveedor>
Idempotency-Key: 9b2d7c1e-5f3a-4e8b-a6d0-1c4f7e2b9a35
Content-Type: application/json

{ "negotiationId": 1 }
```

La cabecera opcional `X-TREASURER-MODE` (`OK`, `TRANSIENT_ERROR`, `TIMEOUT_AFTER_SUCCESS` o `PERMANENT_REJECTION`, sin distinguir mayúsculas) se guarda con el mensaje de desembolso y el worker la reenvía a la tesorería simulada en cada `POST /pay` y `GET /pay/{reference}`; sirve para reproducir los escenarios de tesorería sin reiniciarla. Un valor desconocido responde `400` `InvalidTreasurerMode` sin confirmar nada.

Responde `202` con los valores guardados al cotizar (no se recalculan). `reservedAmount` es el cupo reservado: la suma del valor de las facturas, no del neto (RN-12):

```json
{
  "result": "ok",
  "negotiationId": 1,
  "invoices": [
    { "invoice": "INV-002", "amount": 2500.50, "dueDate": "2026-04-01", "termDays": 30, "annualRate": 0.09,
      "discount": 18.75, "commission": 12.50, "net": 2469.25 }
  ],
  "status": "CONFIRMED",
  "payer": "P-001",
  "valueDate": "2026-03-02",
  "totals": { "amount": 2500.50, "discount": 18.75, "commission": 12.50, "net": 2469.25 },
  "reservedAmount": 2500.50,
  "confirmedAt": "2026-03-02T10:05:00-05:00"
}
```

Si alguna factura ya no es válida responde `422` con `"result": "failed"` y los motivos de cada factura en `errors` (mismos códigos que la cotización); no se reserva nada.

| Código HTTP | `code` | Motivo |
|---|---|---|
| `422` | `InsufficientQuota` | El cupo disponible del pagador no alcanza |
| `409` | `InvalidTransition` | La negociación no está en `QUOTED` (por ejemplo, ya se confirmó) |
| `409` | `QuoteExpired` | La cotización venció (15 minutos o cambio de día hábil) |
| `404` | `NegotiationNotFound` | No existe o es de otro proveedor (misma respuesta en ambos casos) |
| `400` | `InvalidRequest` | El cuerpo no es `{ "negotiationId": <entero mayor que 0> }` |
| `422` | `IdempotencyKeyReused` | La clave ya se usó en otra ruta o con otra negociación |
| `400` | `InvalidTreasurerMode` | `X-TREASURER-MODE` no es un modo de la tesorería simulada |

Sin token responde `401`; con un token de operador, `403` `UnauthorizedUser`.

## Desembolso asíncrono (RF-10)

Un `BackgroundService` dentro del backend (`backend/src/Workers`) atiende los mensajes `DISBURSE_NEGOTIATION` y paga el neto de la negociación (RN-07) en la tesorería. El estado se ve en `GET /negotiations/{id}`:

| Lo que responde tesorería | Qué hace el worker | Estado |
|---|---|---|
| `POST /pay` 200 | El cupo pasa de reservado a utilizado | `DISBURSED` |
| `POST /pay` 503 (o 429, 408) | Reintenta con la misma referencia tras 2 s y 4 s; consulta antes de cada reintento | `DISBURSED`, o `DISBURSEMENT_FAILED` al tercer error |
| `POST /pay` 422 (u otro 4xx) | No reintenta | `DISBURSEMENT_FAILED` |
| Sin respuesta (tiempo agotado, conexión cortada, otro 5xx) | Registra `PAYMENT_RESULT_UNKNOWN` y consulta `GET /pay/{reference}` antes de volver a pagar: `PAID` → `DISBURSED`, 404 → reintenta, sin respuesta → vuelve a consultar | `DISBURSING` hasta conocer el resultado |

En `DISBURSING` y `DISBURSEMENT_FAILED` el cupo y las facturas siguen reservados (RN-14). Una negociación en `DISBURSEMENT_FAILED` la resuelve un operador (RF-09).

## Reintentar o cerrar un desembolso fallido (RF-09)

Solo un operador, y solo sobre una negociación en `DISBURSEMENT_FAILED`. Son escrituras: exigen `Idempotency-Key` (un UUID). No llevan cuerpo.

```http
POST /negotiations/1/retry
Authorization: Bearer <token de operador>
Idempotency-Key: 4f1c2a7e-8b3d-4e6f-9a01-2c5d7e9b1f34
```

- `POST /negotiations/{id}/retry` pasa la negociación a `DISBURSING` y programa un desembolso nuevo (un ciclo nuevo de hasta 3 intentos, RN-16) en la misma transacción. Responde `202` sin esperar el pago y no mueve cupo. La referencia de pago no cambia: el worker consulta `GET /pay/{reference}` antes de pagar, así que si tesorería ya registra el pago pasa a `DISBURSED` sin pagar otra vez (RN-15). Acepta la misma cabecera opcional `X-TREASURER-MODE` que `POST /confirm_quote`.
- `POST /negotiations/{id}/close` pasa la negociación a `CLOSED`, devuelve sus facturas a `AVAILABLE` y libera el cupo reservado (movimiento `RELEASE`), en una transacción. Responde `200`.

```json
{ "negotiationId": 1, "status": "DISBURSING" }
{ "negotiationId": 1, "status": "CLOSED", "releasedAmount": 2500.50 }
```

| Código HTTP | `code` | Motivo |
|---|---|---|
| `409` | `InvalidTransition` | La negociación no está en `DISBURSEMENT_FAILED` (por ejemplo, ya se reintentó o se cerró); no se cambia nada |
| `404` | `NegotiationNotFound` | La negociación no existe |
| `422` | `IdempotencyKeyReused` | La clave ya se usó en otra ruta (otra acción u otra negociación) |
| `400` | `InvalidTreasurerMode` | Solo en `retry`: `X-TREASURER-MODE` no es un modo de la tesorería simulada |

Sin token responde `401`; con un token de proveedor, `403` `UnauthorizedUser`, exista o no la negociación. En el frontend, la lista de negociaciones muestra los botones Reintentar y Cerrar al operador en las filas `DISBURSEMENT_FAILED`; Cerrar pide confirmación porque no se puede deshacer.

## Cancelar una negociación confirmada (RF-06)

Solo el proveedor dueño, y solo mientras la negociación está en `CONFIRMED` (el desembolso todavía no comenzó). Es una escritura: exige `Idempotency-Key` (un UUID). No lleva cuerpo.

```http
POST /negotiations/1/cancel
Authorization: Bearer <token de proveedor>
Idempotency-Key: 7d2e9c41-3a5b-4f8e-b6d0-1e9a2c4f7b83
```

Pasa la negociación a `CANCELLED`, devuelve sus facturas a `AVAILABLE`, libera el cupo reservado (la suma del valor de las facturas, movimiento `RELEASE`) y descarta el desembolso programado, en una transacción. Responde `200`:

```json
{ "negotiationId": 1, "status": "CANCELLED", "releasedAmount": 2500.50 }
```

| Código HTTP | `code` | Motivo |
|---|---|---|
| `409` | `InvalidTransition` | La negociación no está en `CONFIRMED` (por ejemplo, el desembolso ya comenzó o ya se canceló); no se cambia nada |
| `404` | `NegotiationNotFound` | La negociación no existe o es de otro proveedor (misma respuesta en ambos casos) |
| `422` | `IdempotencyKeyReused` | La clave ya se usó en otra ruta (otra acción u otra negociación) |

Sin token responde `401`; con un token de operador, `403` `UnauthorizedUser`, exista o no la negociación. En el frontend, el detalle de la negociación muestra el botón Cancelar negociación solo si `allowedActions` incluye `CANCEL`. Pide confirmación y, si el desembolso empezó antes, recarga la negociación y muestra "El pago ya comenzó y no se puede cancelar".

## Lista de negociaciones (RF-05, RF-08)

`GET /negotiations` lista negociaciones de la más reciente a la más antigua por orden de creación (`id` descendente). No se ordena por `quotedAt` porque va en hora del negocio, y ese reloj vuelve a `Business__StartTime` al reiniciar el backend: una cotización nueva quedaría debajo de otras más viejas. A un proveedor solo le devuelve las suyas: el proveedor se toma del token (RN-19). A un operador le devuelve las de todos los proveedores. Cada elemento trae en `supplier` el nombre del proveedor.

```http
GET /negotiations?page=1&pageSize=20
Authorization: Bearer <token de proveedor u operador>
```

| Parámetro | Valor | Por defecto |
|---|---|---|
| `page` | Entero desde 1 | 1 |
| `pageSize` | Entero de 1 a 100 | 20 |
| `status` | Uno de `QUOTED`, `CONFIRMED`, `DISBURSING`, `DISBURSED`, `DISBURSEMENT_FAILED`, `CANCELLED`, `CLOSED`, `EXPIRED` (RF-08) | Sin filtro |

El filtro `status` compara con el estado que se muestra, no con el guardado: `?status=EXPIRED` incluye las cotizaciones `QUOTED` ya vencidas y `?status=QUOTED` solo las vigentes. Se aplica antes de paginar, así que `totalItems` y `totalPages` cuentan solo las negociaciones filtradas. Un proveedor que lo use sigue viendo solo las suyas. En el frontend el selector de estado aparece solo a operadores; al cambiarlo la lista vuelve a la página 1.

```json
{
  "page": 1,
  "pageSize": 20,
  "totalItems": 1,
  "totalPages": 1,
  "items": [
    {
      "id": 1,
      "supplier": "Proveedor Andino Demo S.A.",
      "status": "EXPIRED",
      "valueDate": "2026-03-02",
      "totalAmount": 3506.50,
      "totalDiscount": 26.30,
      "totalCommission": 17.53,
      "totalNet": 3462.67,
      "quotedAt": "2026-03-02T10:00:00-05:00",
      "expiresAt": "2026-03-02T10:15:00-05:00"
    }
  ]
}
```

Una cotización `QUOTED` cuya vigencia ya pasó se muestra como `EXPIRED` (RN-10); el estado guardado no cambia. `quotedAt` y `expiresAt` van en hora del negocio, como en `POST /quote_invoices`. Una página después de la última responde `200` con `items` vacío.

Otras respuestas: `400` `InvalidPagination` (`page` o `pageSize` fuera de rango o no enteros), `400` `InvalidStatus` (`status` no es uno de los estados de la tabla, escrito en mayúsculas), `401` sin token y `403` `UnauthorizedUser` si el usuario del token no es un operador ni un proveedor registrado.

## Detalle de una negociación (RF-04)

`GET /negotiations/{id}` devuelve una negociación con sus facturas y su línea de tiempo de estados (RN-20). Un operador puede consultar cualquier negociación; un proveedor solo las suyas (RN-19). Es una lectura: no requiere `Idempotency-Key`.

```http
GET /negotiations/1
Authorization: Bearer <token>
```

```json
{
  "id": 1,
  "status": "CONFIRMED",
  "payer": "P-001",
  "valueDate": "2026-03-02",
  "totalAmount": 3000.00,
  "totalDiscount": 53.75,
  "totalCommission": 15.00,
  "totalNet": 2931.25,
  "quotedAt": "2026-03-02T09:59:00-05:00",
  "expiresAt": "2026-03-02T10:14:00-05:00",
  "invoices": [
    { "invoice": "F-00001", "amount": 1000.00, "dueDate": "2026-04-01", "termDays": 30, "annualRate": 0.125000,
      "discount": 10.42, "commission": 5.00, "net": 984.58 }
  ],
  "events": [
    { "id": 2, "eventType": "STATUS_CHANGED", "fromStatus": "QUOTED", "toStatus": "CONFIRMED", "actor": "SUPPLIER",
      "occurredAt": "2026-03-02T09:59:30-05:00", "correlationId": "4bf92f3577b34da6a3ce929d0e0e4736" },
    { "id": 1, "eventType": "STATUS_CHANGED", "fromStatus": null, "toStatus": "QUOTED", "actor": "SUPPLIER",
      "occurredAt": "2026-03-02T09:59:00-05:00", "correlationId": "0af7651916cd43dd8448eb211c80319c" }
  ],
  "allowedActions": ["CANCEL"]
}
```

Montos y tasas son los guardados al cotizar; no se recalculan. `status` sigue el mismo criterio que la lista (una cotización vencida se muestra `EXPIRED`). `events` va del más reciente al más antiguo; un evento `PAYMENT_RESULT_UNKNOWN` indica que tesorería no respondió y el resultado del pago es desconocido (RN-17). `allowedActions` son las acciones que el usuario autenticado puede pedir ahora, según el estado mostrado y su rol: `CONFIRM` (proveedor, `QUOTED`), `CANCEL` (proveedor, `CONFIRMED`), `RETRY` y `CLOSE` (operador, `DISBURSEMENT_FAILED`). Cada endpoint vuelve a validar la acción. Las horas van en hora del negocio.

Otras respuestas: `404` `NegotiationNotFound` si la negociación no existe o es de otro proveedor (misma respuesta en ambos casos), `401` sin token y `403` `UnauthorizedUser` si el usuario del token no es un operador ni un proveedor registrado.

## Cupo del pagador (RF-07)

`GET /available_quota` devuelve el cupo del pagador: límite, reservado, utilizado y disponible. Lo consultan el proveedor y el operador, y los dos ven los mismos totales del pagador, sin detalle por proveedor. Es una lectura: no requiere `Idempotency-Key`.

```http
GET /available_quota
Authorization: Bearer <token>
```

```json
{
  "payerId": "P-001",
  "limit": "50000.00",
  "reserved": "2006.00",
  "used": "0.00",
  "available": "47994.00"
}
```

Los montos van como texto en USD con 2 decimales (RN-01), ya calculados por el backend: `available` = `limit` − `reserved` − `used`, y nunca es negativo (RN-12). El frontend los muestra en una barra fija debajo de la barra de título y debajo del título de cada modal, y los vuelve a consultar al confirmar una cotización.

Otras respuestas: `404` `PayerNotFound` si no hay pagadores, `401` sin token y `403` `UnauthorizedUser` si el usuario del token no es un operador ni un proveedor registrado.

## Ejemplo de uso

1. [TODO: Paso y solicitud]
2. [TODO: Paso y solicitud]
3. [TODO: Resultado esperado]

## Reproducir los escenarios
 
**Reiniciar los datos entre escenarios:** `[comando]`
 
| Escenario | Preparación | Archivo |
|---|---|---|
| ES-00 | Autenticacion | [docs/requests/es-00-auth.http]() |
| ES-01 | Lote válido con tesoreria `OK` | [docs/requests/es-01-lote-valido-tesoreria-ok.http]() |
| ES-02 | [] | [docs/requests/es-02-lote-con-facturas-no-elegibles.http]() |
| ES-03 | [] | [docs/requests/es-03-confirmacion-repetida-misma-clave.http]() |
| ES-04 | [] | [docs/requests/es-04-misma-clave-contenido-distinto.http]() |
| ES-05 | [] | [docs/requests/es-05-confirmaciones-simultaneas-superan-cupo.http]() |
| ES-06 | [] | [docs/requests/es-06-tesoreria-error-temporal.http]() |
| ES-07 | [] | [docs/requests/es-07-tesoreria-timeout-despues-de-pagar.http]() |
| ES-08 | [] | [docs/requests/es-08-tesoreria-rechazo-definitivo.http]() |
| ES-09 | [] | [docs/requests/es-09-mensaje-de-desembolso-duplicado.http]() |
| ES-10 | [] | [docs/requests/es-10-transiciones-y-rol-no-permitidos.http]() |
| ES-11 | [] | [docs/requests/es-11-acceso-ajeno-y-tokens-invalidos.http]() |
| ES-12 | [Cómo adelantar el reloj] | [docs/requests/es-12-cotizacion-vencida.http]() |

# Pruebas

```bash
[TODO: pruebas unitarias]
[TODO: pruebas de integración]
cd frontend && npx ng test --watch=false   # pruebas del frontend (Vitest)
```

## Estructura del repositorio
 
```text
backend/        [ ]
frontend/       [ ]
docs/requests/  [ ]
```

## Decisiones principales
 
<!-- Una línea por decisión de la sección 7. El detalle va en ARCHITECTURE.md. -->
 
| Tema | Decisión | Motivo |
|---|---|---|
| 1. Persistencia y atomicidad | [ ] | [ ] |
| 2. Idempotencia y vigencia de claves | [ ] | [ ] |
| 3. Concurrencia del cupo | [ ] | [ ] |
| 4. Pago único y resultado desconocido | [ ] | [ ] |
| 5. Reinicio durante un desembolso | [ ] | [ ] |
| 6. Cambio de tasa tras cotizar | [ ] | [ ] |
| 7. Cambio de día hábil | [ ] | [ ] |
| 8. Servicios de AWS | [ ] | [ ] |

## Supuestos

Lo que el enunciado no define y yo decidi:
 
| Regla | Ambigüedad | Lo que asumí |
|---|---|---|
| RN-15 (referencia de pago) | No se define cómo se identifica un pago ante tesorería. | Una referencia por negociación, `NEG-{id}-{guid}`, guardada en `Negotiations.DisbursementReference` en la misma transacción que pasa a `DISBURSING` y que nunca cambia (tampoco cuando un operador reintente). El sufijo aleatorio evita que, tras reiniciar la base del negocio sin borrar el almacén de tesorería, una negociación nueva con el mismo `id` encuentre pagos viejos. |
| RN-15 (mensajes repetidos) | No se define qué pasa si hay dos mensajes de desembolso para la misma negociación. | Solo actúa el mensaje pendiente más antiguo de la negociación; los demás se marcan procesados sin efectos (`LastError` empieza con "Sin efectos"). Lo mismo un mensaje cuya negociación no está en `CONFIRMED` ni `DISBURSING`. |
| RN-16 (qué es un intento) | No se define qué cuenta como intento ni qué es un error temporal. | Cada `POST /pay` cuenta como intento y se registra (`PAYMENT_ATTEMPTED`) antes de enviarlo; las consultas `GET /pay/{reference}` no cuentan. Error temporal: 503, 429 o 408. Rechazo definitivo: 422 u otro 4xx. Esperas: 2 s y luego 4 s (configurables). |
| RN-17 (resultado desconocido) | No se define qué es "no responde" ni qué hacer si la consulta tampoco responde. | Desconocido: tiempo agotado (10 s), conexión cortada o un 5xx distinto de 503. Antes de reintentar se consulta `GET /pay/{reference}`; un 404 se toma como "no se pagó". Si la consulta tampoco responde, la negociación sigue en `DISBURSING` y se vuelve a consultar cada 5 s, sin límite: nunca pasa a `DISBURSEMENT_FAILED` con un resultado desconocido. Si al tercer intento el resultado queda desconocido y la consulta responde 404, pasa a `DISBURSEMENT_FAILED`. |
| RF-09 (acciones del operador) | No se definen las rutas, las respuestas ni qué pasa con dos acciones a la vez. | `POST /negotiations/{id}/retry` (202, no espera el pago) y `POST /negotiations/{id}/close` (200), solo para operadores; un proveedor recibe 403 exista o no la negociación. El estado cambia con un `UPDATE` condicional desde `DISBURSEMENT_FAILED`: de dos acciones a la vez solo una gana y la otra recibe 409 `InvalidTransition` (el mismo código que al confirmar una negociación que no está en `QUOTED`). Reintentar acepta `X-TREASURER-MODE` para poder reproducir un reintento exitoso después de un rechazo. |
| RF-09 / RN-15 (reintento tras un rechazo) | Tesorería responde `REJECTED` en `GET /pay/{reference}` para una referencia rechazada, y la referencia no cambia al reintentar. | En un ciclo nuevo abierto por el operador (mensaje sin intentos), `REJECTED` se toma como "no se pagó" y se paga con la misma referencia. Con un intento ya enviado en el ciclo, `REJECTED` sigue siendo un rechazo definitivo. |
| RF-09 / RN-18 (clave en el frontend) | No se define cuándo cambia la clave de Reintentar y Cerrar. | Una clave por acción y negociación, creada antes del primer envío y guardada en memoria. Ante falla de red, 5xx o 401 se conserva; ante el éxito o un rechazo de negocio se descarta. |
| RF-06 (cancelar) | No se definen la ruta, las respuestas ni qué pasa si el desembolso empieza mientras tanto. | `POST /negotiations/{id}/cancel` (200), solo para el proveedor dueño; un operador recibe 403 exista o no la negociación, y una ajena responde el mismo 404 que una inexistente. El estado cambia con un `UPDATE` condicional desde `CONFIRMED`: si el worker ya la pasó a `DISBURSING`, la cancelación recibe 409 `InvalidTransition` (el enunciado lo llama `TRANSITION_NOT_ALLOWED`; se mantuvo el código que ya usaban confirmar, reintentar y cerrar). Si gana la cancelación, el mensaje del outbox queda procesado y el worker no paga. |
| RF-06 / RN-19 (`allowedActions`) | No se define cómo sabe el frontend qué acciones mostrar. | `GET /negotiations/{id}` devuelve `allowedActions`, calculadas con la máquina de estados (RN-13) a partir del estado mostrado y el rol del token. El botón Cancelar depende solo de ese campo. |
| RF-06 / RN-18 (clave en el frontend) | No se define cuándo cambia la clave de Cancelar. | Se crea al abrir el diálogo de confirmación y se reusa en cada reintento mientras sigue abierto (falla de red, 5xx o 401). Al volver a abrirlo se crea otra; no hay doble efecto porque la segunda cancelación encuentra la negociación en `CANCELLED` y recibe 409. |
| RN-13 (reintentos agotados) | `DISBURSEMENT_FAILED` "por reintentos agotados", pero un intento puede quedar desconocido. | Pasa a `DISBURSEMENT_FAILED` solo cuando el resultado es conocido: el último intento fue un error temporal, o tesorería confirma que no hay pago (404). |
| RN-20 (eventos del desembolso) | No se define qué se registra durante el desembolso además de los cambios de estado. | Cada intento (`PAYMENT_ATTEMPTED`), error temporal (`PAYMENT_TRANSIENT_ERROR`), resultado desconocido (`PAYMENT_RESULT_UNKNOWN`) y consulta respondida (`PAYMENT_STATUS_CHECKED`) queda en `NegotiationEvents` con estado anterior y nuevo `DISBURSING`, actor `SYSTEM` y la correlación de la confirmación. Una consulta sin respuesta solo queda en los logs y en `OutboxMessages.LastError`, para no llenar la línea de tiempo si tesorería pasa mucho tiempo caída. Los eventos usan el reloj del negocio, como la cotización y la confirmación. |
| RF-10 (`X-TREASURER-MODE`) | No se define cómo elegir el comportamiento de la tesorería por escenario. | `POST /confirm_quote` acepta la cabecera, la guarda en `OutboxMessages.TreasurerMode` y el worker la reenvía a tesorería. No forma parte del contenido que compara la idempotencia: repetir la clave con otro modo devuelve la respuesta guardada. |
| RF-F1 (ingreso) | El enunciado pide un "mecanismo simple, a su elección" y no define cómo se autentican los usuarios. | `POST /signin` recibe solo el `username`; si existe en la tabla `Users` se emite un JWT firmado con su rol. No hay contraseña para mantener el flujo del demo sencillo. |
| RN-19 (`/health`) | No se define qué es "saludable". | Saludable = el backend logra conectarse a la base de datos (200 `OK`); si no puede o tarda más de 3 s, responde 503 `Unhealthy`. `/health` y `/signin` son públicas; las demás rutas exigen un JWT válido. |
| RN-08 (negociación activa) | No se define qué es una negociación activa. | Activa = `QUOTED`, `CONFIRMED`, `DISBURSING` o `DISBURSEMENT_FAILED` (`Negotiation.IsActive`). Los estados finales (`DISBURSED`, `CANCELLED`, `CLOSED`, `EXPIRED`) no retienen la factura. |
| RN-08 (motivos) | No se define si se informa un solo motivo o todos. | `GET /invoices` devuelve todos los motivos que apliquen, en el orden de la tabla de códigos. |
| RN-18 (formato de la clave) | No se define el formato de `Idempotency-Key`. | Debe ser un UUID. Sin cabecera, vacía, repetida o con otro formato: 400 (`MissingIdempotencyKey` o `InvalidIdempotencyKey`). La clave es única por usuario: dos usuarios pueden usar el mismo valor sin chocar. |
| RN-18 ("mismo contenido") | No se define qué hace que dos solicitudes sean iguales. | Se comparan el método y la ruta (`POST /negotiations`). La misma clave en otra ruta responde 422 `IdempotencyKeyReused`. El cuerpo todavía no se compara (ver Limitaciones). |
| RN-18 (respuestas de error) | No se define si un error también se repite. | Si la operación responde 4xx o 5xx, sus cambios se deshacen y se guarda el error: repetir la clave devuelve el mismo error. Si la operación falla con una excepción inesperada, no se guarda nada y la clave se puede reintentar. |
| RN-18 (vigencia) | Solo se pide un mínimo de 24 horas. | La clave vale exactamente 24 horas, contadas desde `CreatedAt` con el reloj de la base. Si se repite después, el servicio borra el registro vencido y ejecuta la operación como una solicitud nueva. |
| RF-02 (identificador de factura) | No se define con qué identificador el cliente pide las facturas. | Con el código de la factura (`"INV-001"`), que es único. Así cada línea de la respuesta, también una inexistente, se identifica por el código que envió el cliente. |
| RF-02 (motivos por factura) | La respuesta pedida muestra un código y un mensaje de error por factura. | Una factura puede fallar por varios motivos a la vez; se devuelven todos en `errors`, como en `GET /invoices`. |
| RN-09 (varios pagadores) | Una negociación tiene un solo pagador, pero el enunciado solo exige que las facturas sean del mismo proveedor. | Todas las facturas del lote deben ser del mismo pagador; la que no lo sea falla con `PAYER_MISMATCH`. |
| RN-10 (cambio de día hábil) | No se define a qué hora cambia el día hábil. | Cambia cuando cambia la fecha valor: a la medianoche (hora del negocio) siguiente a la fecha valor. A las 23:55 de un día hábil la cotización vence a las 00:00; un sábado a las 23:59 la fecha valor sigue siendo el lunes, así que solo aplican los 15 minutos. |
| RN-10 (cotización vencida) | Aún no hay un proceso que pase las cotizaciones vencidas a `EXPIRED`. | Una cotización `QUOTED` con `ExpiresAt` pasado deja de retener sus facturas: se pueden volver a cotizar y `GET /invoices` las muestra elegibles. |
| RN-10 (estado en la lista) | No hay un proceso que pase las cotizaciones vencidas a `EXPIRED`, pero el proveedor debe verlas vencidas. | `GET /negotiations` muestra `EXPIRED` cuando una negociación sigue en `QUOTED` y su `expiresAt` ya pasó (`Negotiation.DisplayStatusAt`), con el mismo criterio que la retención de facturas. El estado guardado no cambia. |
| RF-05 (paginación) | No se definen parámetros, tamaño de página ni orden. | `page` desde 1 y `pageSize` de 1 a 100 (20 por defecto); un valor fuera de rango o que no es entero responde 400 `InvalidPagination` en lugar de ajustarse en silencio. Orden: `id` descendente, que sigue el orden de creación sin depender del reloj del negocio. La respuesta incluye `totalItems` y `totalPages`. |
| RF-08 (filtro por estado) | No se define si el filtro usa el estado guardado o el mostrado, ni qué hacer con un estado desconocido. | Se filtra por el estado mostrado (`Negotiation.HasDisplayStatusAt`, la misma regla que `DisplayStatusAt`): una `QUOTED` vencida aparece en `EXPIRED` y no en `QUOTED`. El filtro va antes de paginar. Un `status` que no es el nombre exacto de un estado (minúsculas, números u otro texto) responde 400 `InvalidStatus`; en blanco equivale a no filtrar, como `page` y `pageSize`. El alcance sigue saliendo del token: el proveedor que envía `status` solo filtra lo suyo. El frontend muestra el selector solo al operador. |
| RF-05 / RF-F5 (operadores) | No se define si el operador puede ver la lista de negociaciones. | El operador ve las negociaciones de todos los proveedores; la lista incluye el nombre del proveedor (`supplier`) y el frontend muestra la columna Proveedor solo a operadores. |
| RF-F5 (actualización sin recargar) | No se define el mecanismo para que el estado se actualice sin recargar. | Polling cada 3 segundos (`POLL_INTERVAL_MS` en `/frontend/src/app/core/negotiations.ts`). La lista consulta siempre la página visible; el detalle deja de consultar al llegar a un estado final (`DISBURSED`, `CANCELLED`, `CLOSED`, `EXPIRED`) o si responde 404. Una consulta no empieza mientras la anterior siga en curso. |
| RF-F5 (horas) | No se define en qué zona horaria se muestran las fechas. | Se muestran tal como las entrega el backend (hora del negocio), sin convertir a la zona del navegador. |
| RF-04 (acceso) | No se define quién puede consultar el detalle ni qué responder con una negociación ajena. | Un operador consulta cualquier negociación; un proveedor solo las que creó. Una negociación ajena y una inexistente responden el mismo 404 `NegotiationNotFound`, para no revelar que existe. |
| RF-04 (orden de la línea de tiempo) | No se define en qué orden se muestran los eventos. | Del más reciente al más antiguo, por `Id` descendente. |
| RN-08 (cotizaciones paralelas) | No se define qué pasa si dos cotizaciones piden la misma factura a la vez. | `QuoteService` bloquea las facturas del lote (`SELECT ... FOR UPDATE`) hasta confirmar: la segunda cotización espera y luego falla con `IN_ACTIVE_NEGOTIATION`. |
| RF-03 (código de éxito) | No se define qué responde la confirmación si el desembolso es asíncrono. | `202 Accepted`: la confirmación ya está hecha, pero el desembolso queda pendiente en el outbox. |
| RF-03 (identificador) | No se define cómo el cliente indica qué cotización confirma. | Con el `negotiationId` devuelto por `POST /quote_invoices`, en el cuerpo. |
| RN-11 (cotización vencida o confirmada) | No se definen los códigos de error al confirmar. | Ya confirmada (u otro estado que no sea `QUOTED`): 409 `InvalidTransition`. Vencida: 409 `QuoteExpired`; además del `expiresAt` guardado, se rechaza si la fecha valor de hoy ya no es la de la cotización. Cupo insuficiente: 422 `InsufficientQuota`. |
| RN-14 (facturas reservadas) | No se define cómo queda una factura reservada. | Pasa a `NEGOTIATED` al confirmar, además de quedar retenida por la negociación activa. Una cancelación futura deberá devolverla a `AVAILABLE`. |
| RN-18 (contenido en la confirmación) | "Mismo contenido" no está definido. | En `POST /confirm_quote` se compara el `negotiationId` además del método y la ruta: la misma clave con otra negociación responde 422 `IdempotencyKeyReused`. |
| RN-20 (movimientos de cupo) | No se define dónde queda el registro de un movimiento de cupo. | Tabla `QuotaMovements`, solo inserciones: pagador, negociación, tipo (`RESERVE`, `RELEASE`, `CONSUME`), monto positivo, actor, hora y correlación. Al confirmar se registra un `RESERVE` con la misma correlación que el evento y el mensaje del outbox. |
| RN-20 (correlación) | No se define de dónde sale el identificador de correlación. | Es el trace id W3C de la solicitud HTTP (respeta la cabecera `traceparent` si el cliente la envía). La creación de la cotización se registra como un cambio de estado sin estado anterior (`FromStatus` nulo) hacia `QUOTED`. |
| RF-F3 (vigencia restante) | No se define con qué reloj la calcula el frontend; el reloj del negocio puede no coincidir con el del navegador. | El backend devuelve `quotedAt` junto a `expiresAt`. El frontend toma su diferencia como vigencia y le resta el tiempo transcurrido desde que recibió la respuesta. |
| RF-F3 / RN-18 (clave en el frontend) | No se define cuándo el cliente genera una clave nueva. | El modal de cotización genera una clave al abrirse y otra para cada reintento después de un error con respuesta. Solo reusa la clave si el intento anterior no obtuvo respuesta (error de red), porque no se sabe si el backend lo procesó. |
| RF-F4 / RN-18 (clave de la confirmación) | No se define cómo evita el frontend el doble envío ni cuándo cambia la clave. | Una clave por confirmación (`crypto.randomUUID()`), creada antes del primer envío y guardada en `sessionStorage` como `confirm:{negotiationId}`. Ante falla de red, 5xx o `REQUEST_IN_PROGRESS` (también 401) se conserva y el reintento usa la misma; ante el éxito o un rechazo de negocio (409, 404, 422) se borra. El botón Confirmar está deshabilitado mientras la solicitud está en curso y solo lo ve un proveedor (modal de cotización, columna de acciones de la lista y resumen del detalle). |
| RF-F4 (recarga) | No se define qué hacer si se recarga la página con una confirmación sin respuesta. | Al cargar la aplicación, por cada clave guardada se consulta primero `GET /negotiations/{id}`. Si ya no está en `QUOTED` se borra la clave y se va al detalle; si responde 404 se borra la clave; si sigue en `QUOTED` se conserva para que el siguiente clic la reuse. No se reenvía la confirmación sin que el proveedor lo pida. |
| RN-19 (operador en endpoints compartidos) | No se define si basta con el rol del token o si se valida al usuario. | En los endpoints que comparten ambos roles (`GET /negotiations`, `GET /negotiations/{id}`, `GET /available_quota`) se valida al usuario contra `Users` en ambos roles: el proveedor por su código de proveedor y el operador por su nombre de usuario con rol `OPERATOR`. Un token firmado para un usuario inexistente, con un rol que no coincide o con un rol desconocido responde 403 `UnauthorizedUser`. |
| RF-07 (quién consulta el cupo) | No se define qué rol consulta el cupo. | Proveedor y operador ven los mismos totales del pagador (límite, reservado, utilizado, disponible), sin detalle de otros proveedores. La respuesta no incluye nombres, solo el código del pagador y los montos. |
| RF-07 (formato de montos) | No se define cómo viajan los montos del cupo. | Como texto con 2 decimales (`"50000.00"`), para que el frontend los muestre sin recalcular ni perder precisión. Las demás rutas siguen enviando números JSON. |
| RF-07 (qué pagador) | Una sola respuesta, pero la tabla admite varios pagadores. | Se devuelve el único pagador del sistema (el primero por `Id`). |
| RF-F6 (dónde se ve el cupo) | Solo se pide que el cupo esté visible en el flujo. | Barra fija debajo de la barra de título y debajo del título de cada modal. Muestra los campos según el ancho disponible (container queries), con el cupo disponible primero y siempre visible; los que no caben pasan a una sección plegable. Se vuelve a consultar al confirmar una cotización y si el backend responde `InsufficientQuota`. |
| Reloj del negocio | "La hora debe poder fijarse por configuración" no dice si el reloj queda detenido. | `Business__StartTime` fija la hora inicial y el reloj avanza desde ahí en tiempo real, para que las cotizaciones puedan vencer (ES-12). Los tokens JWT usan la hora real, no la del negocio. |

## Limitaciones
 
- RN-18: en `POST /quote_invoices` la idempotencia compara método y ruta, no el cuerpo. Repetir una clave con otras facturas devuelve la cotización anterior en lugar de un error. `POST /confirm_quote` sí compara su contenido (`negotiationId`).
- RF-09: en un ciclo abierto por el operador después de un rechazo, si un intento queda con resultado desconocido y tesorería no lo registró, la consulta responde `REJECTED` (el rechazo anterior) y la negociación vuelve a `DISBURSEMENT_FAILED` aunque queden intentos. Es seguro (no paga dos veces) y el operador puede reintentar de nuevo.
- RF-09: en el frontend la clave de Reintentar y Cerrar vive en memoria y se pierde al recargar. No hay doble efecto: la segunda acción encuentra la negociación en otro estado y recibe 409, pero el operador ve ese error en lugar de la respuesta original.
- RF-09: el evento y el movimiento del operador registran el rol (`OPERATOR`) como actor, no el usuario concreto, igual que los del proveedor.
- RF-06: `allowedActions` solo viene en el detalle; la lista no lo trae, así que Cancelar no está en la tabla de negociaciones, y Confirmar, Reintentar y Cerrar se siguen mostrando según el rol y el estado en el frontend (el backend igual valida). Si se cierra el diálogo tras una falla de red y la cancelación sí se procesó, al volver a intentarlo el proveedor ve el 409 en lugar de la respuesta original.
- RN-15: el pago único depende de que la reserva del mensaje (`Disbursement:LockDuration`, 60 s) no venza durante una consulta y un pago (hasta 2 × `RequestTimeout`, 20 s); el backend no inicia si no la supera 3 veces. Si un proceso se congelara más que eso en medio de un POST, otro podría consultar antes de que tesorería registre el pago y pagar de nuevo. Tesorería no deduplica por referencia, así que no hay una segunda barrera.
- RN-17: un 404 de `GET /pay/{reference}` se toma como "no se pagó". Con una tesorería real que tardara en registrar un pago más que el tiempo de espera más la espera entre intentos, el reintento podría pagar dos veces.
- `OutboxMessages.LockedUntil` es una columna de texto (ISO 8601 UTC) y se compara con `::timestamptz`; no tiene índice ni tipo de fecha. Tampoco hay un índice sobre los mensajes pendientes (`ProcessedAt IS NULL`, `NextAttemptAt`): con una cola grande la consulta que toma mensajes recorre la tabla.
- La tesorería simulada carga el mismo `.env` que el backend, así que su contenedor también recibe `Jwt__Secret` y la contraseña de PostgreSQL aunque no los use. En un despliegue real cada servicio tendría sus propios secretos.
- RN-17: si tesorería no responde nunca, la negociación se queda en `DISBURSING` y el worker la consulta cada 5 s indefinidamente; no hay alarma ni límite.
- RN-20: como `NegotiationEvents`, `QuotaMovements` solo recibe inserciones desde el código; la base no impide `UPDATE` ni `DELETE`.
- RF-F3: si el backend repite una cotización por idempotencia, devuelve el `quotedAt` original y el frontend cuenta la vigencia desde que recibe la repetición; puede mostrar hasta el tiempo transcurrido entre ambas solicitudes de más.
- RF-F4: el backend no responde hoy `REQUEST_IN_PROGRESS` (una solicitud paralela con la misma clave espera y recibe la respuesta guardada); el frontend lo trata como reintentable por si cambia. La clave vive en `sessionStorage`: se pierde al cerrar la pestaña y no se comparte entre pestañas, así que confirmar la misma cotización desde dos pestañas usa dos claves (el backend responde `InvalidTransition` a la segunda).
- RF-F3: el frontend no limita el lote a 50 facturas; si se seleccionan más, el modal muestra el error `InvalidBatchSize` del backend.
- Un registro de idempotencia vencido solo se borra cuando alguien vuelve a usar su clave; los que nunca se repiten quedan en la tabla, que crece con cada escritura.
- RF-05: `GET /negotiations` usa paginación por desplazamiento (`OFFSET`): si se crea una cotización mientras el cliente recorre las páginas, los elementos se corren y puede ver uno repetido. Tampoco hay un índice compuesto `(SupplierId, Id)` para la lista del proveedor (la del operador usa la llave primaria); con muchas negociaciones por proveedor convendría agregarlo. Lo mismo para RF-08: no hay índice sobre `Status`, así que el filtro por estado recorre las negociaciones en orden de `Id`.
- Reloj del negocio: al reiniciar el backend vuelve a `Business__StartTime`, pero `QuotedAt` y `ExpiresAt` guardados no cambian. Una cotización hecha antes del reinicio puede quedar con un vencimiento en el "futuro" y retener sus facturas, y mostrarse `QUOTED`, por tanto tiempo como llevaba corriendo el backend al cotizarla. La lista ya no depende de ese reloj para su orden.
- RF-F5: el polling cada 3 segundos sigue corriendo aunque la pestaña esté en segundo plano, y en la lista mueve una página aunque todas sus negociaciones estén en estados finales. Con muchos usuarios conviene pausarlo con la pestaña oculta o pasar a notificaciones del servidor (SSE/WebSocket).
- RN-20: `NegotiationEvents` solo recibe inserciones desde el código, pero la base todavía no impide `UPDATE` ni `DELETE` sobre la tabla.
- RF-07: `GET /available_quota` asume un solo pagador; con varios devuelve solo el primero por `Id`.
- RF-F6: la barra de cupo se refresca al entrar, al confirmar, al cerrar (RF-09) o cancelar (RF-06) una negociación y con el botón Reintentar tras un error; no se actualiza sola si el cupo cambia por otra sesión o por el desembolso.
- El worker de desembolsos y el API estan agrupados en un solo backend; no requiere otro comando de inicio ni un servicio de mensajeria pero si el backend falla, ambos componentes estaran fuera de servicio.

## Problemas frecuentes

| Síntoma | Solución |
|---|---|
| [Puerto ocupado] | [ ] |
