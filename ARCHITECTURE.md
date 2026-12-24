# Arquitectura

La solucion implementada es un sola aplicacion en .NET con un frontend en Angular. En un solo proceso se aloja el API, que atiende a los usuarios proveedores y operadores, y un background worker que ejecuta los desembolsos en segundo plano. Las negociaciones, facturas, cupos y mensajes pendientes viven en una misma base de datos PostgreSQL, de modo que confirmar una negociacion y programar su pago ocurre en una sola transaccion. La tesoreria se simula con un adaptador y un almacen propio en un proceso aparte, como si fuera un sistema externo.


El diseño protege las dos garantias del negocio:
* **El cupo nunca queda negativo**, porque la reserva es atomica y la base de datos rechaza cualquier exceso.
* **Cada negociacion se paga como maximo una sola vez**, porque todos los intentos usan la misma referencia de pago y, si tesoreria no responde, el sistema consulta el estado real antes de reintentar.


## Vista 1: Lo que corre localmente

### Diagrama de componentes y subcomponentes implementados localmente:
```mermaid
flowchart LR
    U["Navegador (Angular)"] -->|"HTTP + JWT"| API
    subgraph BE["Backend (.NET)"]
        API["API (ASP.NET Core)"]
        W["Worker (BackgroundService)"]
    end
    subgraph PG["PostgreSQL"]
        N[("Negociaciones, cupo y facturas")]
        O[("Mensajes")]
    end
    subgraph TS["Tesorería simulada"]
        T["Adaptador"]
        R[("Almacén de pagos [SQLite]")]
    end
    API -->|"misma transacción"| N
    API -->|"pone pendientes"| O
    W -->|"toma pendientes (SKIP LOCKED)"| O
    W -->|"actualiza estado y cupo"| N
    W -->|"pagar / consultar por referencia"| T
    T --> R
```

| Componente | Responsabilidad | Ubicación en el código |
|---|---|---|
| Frontend | Permite a los usuarios proveedores listar las facturas disponibles, listar y visualizar negociaciones, y ver el cupo disponible en el flujo de manera visual | /frontend |
| API | Permite a los usuarios proveedores y operadores acceder a la funcionalidad de facturas, negociaciones y cotizaciones | /backend/src/Endpoints |
| Negociaciones, cupos y facturas | Guarda la informacion requerida para que los usuarios lleven a cabo sus transacciones | /backend/src/Entities, /backend/src/Data |
| Tabla outbox | Guarda los mensajes de desembolso en la misma transacción que la confirmación | /backend/src/Entities/OutboxMessage.cs, /backend/src/Services/ConfirmQuoteService.cs |
| Worker | Toma mensajes, llama a tesorería, reintenta y resuelve resultados desconocidos (`DisbursementWorker`, `DisbursementProcessor`, `TreasurerClient`) | /backend/src/Workers |
| Tesorería simulada | Adaptador que paga y consulta por referencia. Es el único componente que lee y escribe su almacén, separado de la base del negocio | /backend/treasurer |

## Reglas de negocio y dónde se cumplen

| Regla | Resumen | Implementación | Protección en la base | Prueba |
|---|---|---|---|---|
| RN-01 | Solo USD, 2 decimales, aritmética decimal exacta. Descuento y comisión se redondean una vez por factura (mitad hacia arriba); los totales suman valores ya redondeados | Montos como `decimal`. `QuoteCalculator.RoundMoney` (`/backend/src/Services`) redondea a 2 decimales con `MidpointRounding.AwayFromZero` una vez por factura; `QuoteService` suma los valores ya redondeados para los totales | Todas las columnas de dinero son `NUMERIC(18, 2)`; `CK_Negotiations_TotalNet` exige `TotalNet = TotalAmount − TotalDiscount − TotalCommission` | `QuoteCalculatorTests`, `QuoteInvoicesEndpointTests` |
| RN-02 | Fecha valor: hoy si es día hábil; si no, el siguiente día hábil (lunes a viernes, sin festivos del Anexo A) | `BusinessCalendar.ValueDateFor` sobre `IBusinessClock.Today` (`/backend/src/Services`); hora inicial y festivos por configuración (`Business__*`) | `Negotiations.ValueDate DATE NOT NULL` | `BusinessCalendarTests`, `BusinessClockTests` |
| RN-03 | Plazo = días calendario entre la fecha valor y el vencimiento | `BusinessCalendar.TermDays` (`/backend/src/Services`) | `NegotiationInvoices.TermDays INTEGER NOT NULL` | `BusinessCalendarTests` |
| RN-08 | Factura elegible: `AVAILABLE`, del proveedor, plazo entre 10 y 120 días, monto ≥ 100,00 y sin negociación activa | `InvoiceEligibility.Evaluate` (`/backend/src/Services`); `GET /invoices` y `POST /quote_invoices` filtran por el proveedor del token. Una negociación retiene sus facturas según `Negotiation.HoldsInvoicesAt`: activa y, si está en `QUOTED`, con la cotización vigente | `CK_Invoices_Status` | `InvoiceEligibilityTests`, `InvoicesEndpointTests`, `QuoteInvoicesEndpointTests` |
| RN-04 | Tasa anual según el plazo (tabla del Anexo A), aplicada a la factura completa | `QuoteCalculator.AnnualRateFor` (`/backend/src/Services`) | `NegotiationInvoices.AnnualRate NUMERIC(9, 6)` guarda la tasa usada como fracción (0.125000 = 12,5 %) | `QuoteCalculatorTests` |
| RN-05 | Descuento = valor × tasa × plazo / 360 | `QuoteCalculator.Calculate` (`/backend/src/Services`) | `NegotiationInvoices.Discount NUMERIC(18, 2) NOT NULL` | `QuoteCalculatorTests` |
| RN-06 | Comisión = el mayor entre 2,00 y valor × 0,5 % | `QuoteCalculator.Calculate` (`/backend/src/Services`) | `NegotiationInvoices.Commission NUMERIC(18, 2) NOT NULL` | `QuoteCalculatorTests` |
| RN-07 | Neto = valor − descuento − comisión; es lo que se paga al proveedor y debe ser mayor que 0 | `QuoteCalculator.Calculate`; `QuoteService` rechaza la factura con `NET_NOT_POSITIVE` si el neto no es positivo. El frontend muestra el neto guardado como "Neto a recibir" en la lista y el detalle de negociaciones, sin recalcularlo. El desembolso (`DisbursementProcessor`, `/backend/src/Workers`) envía a tesorería `Negotiations.TotalNet`, el neto guardado al cotizar | `CK_Negotiations_TotalNet_Positive` (`TotalNet > 0`) y `CK_Negotiations_TotalNet` | `QuoteCalculatorTests`, `DisbursementProcessorTests` |
| RN-09 | De 1 a 50 facturas del mismo proveedor, sin repetidas. Todo o nada: si una falla se rechaza el lote y se explica cada factura | `POST /quote_invoices` responde 400 `InvalidBatchSize` fuera de 1 a 50. `QuoteService` evalúa cada factura (`INVOICE_NOT_FOUND`, `DUPLICATE_INVOICE`, `PAYER_MISMATCH` y los motivos de RN-08); si alguna falla responde 422 `"result": "failed"` y no guarda nada. Bloquea las facturas del lote con `SELECT ... FOR UPDATE` para que dos cotizaciones paralelas no tomen la misma factura | `PK_NegotiationInvoices (NegotiationId, InvoiceId)` | `QuoteInvoicesEndpointTests` |
| RN-10 | Cotizar no reserva nada. La cotización se guarda y vence a los 15 minutos o al cambiar el día hábil | `QuoteService` guarda la negociación en `QUOTED` sin tocar el cupo ni el estado de las facturas. `QuoteService.ExpiresAt` = el menor entre ahora + 15 min y la medianoche (hora del negocio) siguiente a la fecha valor. La respuesta incluye `quotedAt` y `expiresAt`; el modal de cotización del frontend (`/frontend/src/app/pages/quote-dialog.ts`) muestra la vigencia restante a partir de su diferencia. Una cotización vencida deja de retener sus facturas (`Negotiation.HoldsInvoicesAt`) aunque siga en `QUOTED`, y `GET /negotiations` y `GET /negotiations/{id}` la muestran como `EXPIRED` (`Negotiation.DisplayStatusAt`) sin cambiar el estado guardado. El filtro `status` de `GET /negotiations` (RF-08) usa el mismo criterio en SQL (`Negotiation.HasDisplayStatusAt`): una vencida entra en `EXPIRED` y no en `QUOTED`. Las páginas de negociaciones del frontend consultan cada 3 s, así que una cotización pasa a "Vencido" sin recargar | `Negotiations.ExpiresAt TIMESTAMPTZ NOT NULL` | `QuoteExpirationTests`, `QuoteInvoicesEndpointTests`, `InvoicesEndpointTests`, `NegotiationsTests`, `NegotiationsEndpointTests`, `NegotiationDetailEndpointTests` |
| RN-11 | Confirmar revalida todo y, en una sola operación atómica, reserva el cupo y las facturas con los valores de la cotización | `POST /confirm_quote` → `ConfirmQuoteService` (`/backend/src/Services`), dentro de la transacción de `IdempotencyService`: bloquea la negociación (`FOR UPDATE`), verifica estado y vigencia, bloquea sus facturas ordenadas por `Id` (`FOR UPDATE`, mismo orden que la cotización para evitar interbloqueos), revalida RN-08 y el pagador, reserva el cupo y, en el mismo `SaveChanges`, pasa a `CONFIRMED`, marca las facturas `NEGOTIATED` y agrega el movimiento de cupo y el mensaje `DISBURSE_NEGOTIATION` al outbox. Usa los montos guardados en `NegotiationInvoices`; no recalcula. Si una factura falla responde 422 `"result": "failed"` con el motivo de cada una y no cambia nada | `CK_Invoices_Status`, FK `OutboxMessages.NegotiationId` | `ConfirmQuoteEndpointTests` |
| RN-12 | Se reserva la suma del valor de las facturas (no del neto). Disponible = límite − reservado − utilizado, nunca negativo, ni con confirmaciones simultáneas | `ConfirmQuoteService` reserva con un `UPDATE "Payers" ... WHERE "LimitQuota" - "ReservedQuota" - "UsedQuota" >= monto` (sin locks en memoria): una confirmación paralela espera el bloqueo de la fila y PostgreSQL vuelve a evaluar la condición con el cupo ya descontado. Si no alcanza responde 422 `InsufficientQuota`. `GET /available_quota` (RF-07) calcula el disponible en el backend como límite − reservado − utilizado, con piso 0, y lo envía como texto con 2 decimales; el frontend solo le da formato. Al cancelar (RF-06) o cerrar (RF-09) se libera exactamente esa misma suma, tomada de `NegotiationInvoices.Amount` (`NegotiationRelease`) | `CK_Payers_QuotaWithinLimit` (`ReservedQuota + UsedQuota <= LimitQuota`), `CK_Payers_ReservedQuota`, `CK_Payers_UsedQuota` | `ConfirmQuoteEndpointTests` (incluye confirmaciones simultáneas que superan el cupo), `AvailableQuotaEndpointTests`, `CancelNegotiationEndpointTests` |
| RN-13 (parte) | `QUOTED → CONFIRMED` y `CONFIRMED → CANCELLED` las hace el proveedor; `CONFIRMED → DISBURSING`, `DISBURSING → DISBURSED` (tesorería confirma) y `DISBURSING → DISBURSEMENT_FAILED` (reintentos agotados o rechazo definitivo) las hace el sistema; `DISBURSEMENT_FAILED → DISBURSING` (reintentar) y `DISBURSEMENT_FAILED → CLOSED` (cerrar) las hace el operador; las transiciones no permitidas se rechazan sin cambiar nada | `NegotiationStateMachine.CanTransition` antes de tocar nada; si no está permitida responde 409 `InvalidTransition` y la transacción se deshace hasta el savepoint. Un operador recibe 403. Una cotización vencida responde 409 `QuoteExpired`. Las transiciones del desembolso las ejecuta `DisbursementProcessor` con actor `SYSTEM` mediante `Negotiation.TransitionTo`, cada una en una transacción corta con la negociación bloqueada (`FOR UPDATE`). Pasa a `DISBURSEMENT_FAILED` solo con un resultado conocido: rechazo definitivo (POST 4xx o GET `REJECTED`) o intentos agotados con el último error temporal o con tesorería confirmando que no hay pago (GET 404). Un mensaje cuya negociación no está en `CONFIRMED` ni `DISBURSING` se marca procesado sin efectos. Las del operador (RF-09: `POST /negotiations/{id}/retry` y `POST /negotiations/{id}/close`) las ejecuta `DisbursementRecoveryService` (`/backend/src/Services`) con un `UPDATE` condicional (`WHERE "Status" = 'DISBURSEMENT_FAILED'`); si no afecta filas responde 404 `NegotiationNotFound` (no existe) o 409 `InvalidTransition` (otro estado) y no cambia nada. El `UPDATE` bloquea la fila: dos acciones paralelas sobre la misma negociación se ordenan y solo una gana. La cancelación del proveedor (RF-06: `POST /negotiations/{id}/cancel`) la ejecuta `CancelNegotiationService` con el mismo patrón (`WHERE "SupplierId" = proveedor AND "Status" = 'CONFIRMED'`): si no afecta filas responde 404 `NegotiationNotFound` (no existe o es ajena) o 409 `InvalidTransition` (otro estado, p. ej. el desembolso ya la pasó a `DISBURSING`). El worker y la cancelación bloquean la misma fila de la negociación, así que solo uno gana: si gana la cancelación, el worker encuentra `CANCELLED` y no paga. `GET /negotiations/{id}` expone `allowedActions`, calculadas con `NegotiationStateMachine.AllowedActions` a partir del estado mostrado y el rol | `CK_Negotiations_Status` | `NegotiationsTests`, `ConfirmQuoteEndpointTests`, `DisbursementProcessorTests`, `DisbursementRecoveryEndpointTests`, `CancelNegotiationEndpointTests` |
| RN-14 | En `CONFIRMED`, `DISBURSING` y `DISBURSEMENT_FAILED` el cupo y las facturas quedan reservados. En `DISBURSED` el cupo pasa a utilizado y las facturas a `NEGOTIATED`. En `CANCELLED` y `CLOSED` se libera todo | Al confirmar, las facturas pasan a `NEGOTIATED` y la negociación activa las retiene (`Negotiation.HoldsInvoicesAt`); el cupo queda en `Payers.ReservedQuota`. `DISBURSING` y `DISBURSEMENT_FAILED` no tocan cupo ni facturas. Al pasar a `DISBURSED`, `DisbursementProcessor` bloquea las facturas por `Id` y luego el pagador (mismo orden que la confirmación), deja las facturas en `NEGOTIATED` y mueve la suma del valor de las facturas de `ReservedQuota` a `UsedQuota` con un `UPDATE` condicional (`ReservedQuota >= monto`), con su movimiento `CONSUME`. Reintentar (`DISBURSEMENT_FAILED → DISBURSING`) no mueve cupo. Al cancelar (`CancelNegotiationService`) y al cerrar (`DisbursementRecoveryService.CloseAsync`), `NegotiationRelease.ReleaseAsync` bloquea las facturas por `Id` y luego el pagador (mismo orden), deja las facturas en `AVAILABLE` (una negociación `CANCELLED` o `CLOSED` ya no las retiene) y resta la suma del valor de las facturas de `ReservedQuota` con un `UPDATE` condicional (`ReservedQuota >= monto`), con su movimiento `RELEASE`, todo en una transacción. Al cancelar, en esa misma transacción el mensaje `DISBURSE_NEGOTIATION` pendiente se marca procesado (y se le quita la reserva), así que el desembolso no ocurre | `CK_Invoices_Status`, `CK_Payers_ReservedQuota`, `CK_Payers_QuotaWithinLimit` | `ConfirmQuoteEndpointTests`, `DisbursementProcessorTests`, `DisbursementRecoveryEndpointTests`, `CancelNegotiationEndpointTests` |
| RN-18 | Toda escritura exige la cabecera `Idempotency-Key`. Misma clave y misma solicitud: misma respuesta sin efectos nuevos, también en paralelo. Misma clave y otra solicitud: error. Sin clave: error. Vigencia mínima de 24 horas | `IdempotencyService.ExecuteAsync` (`/backend/src/Services`): sin clave o si no es un UUID responde 400; reserva la clave con `INSERT ... ON CONFLICT DO NOTHING` dentro de la transacción de la operación, crea un savepoint, ejecuta la operación y guarda su respuesta. Una solicitud paralela con la misma clave espera el commit de la primera y recibe la respuesta guardada (cabecera `Idempotent-Replayed: true`). Otra solicitud (método y ruta) con la misma clave: 422 `IdempotencyKeyReused`. Si la operación responde 4xx/5xx se deshacen sus cambios hasta el savepoint y se guarda el error; si lanza una excepción se deshace todo y la clave se puede reintentar. Vigencia de 24 horas (`IdempotencyService.RetentionPeriod`): al reusar una clave con un registro más antiguo, el servicio lo borra en la misma transacción y ejecuta la operación como nueva. Lo usan `POST /quote_invoices`, `POST /confirm_quote`, `POST /negotiations/{id}/retry`, `POST /negotiations/{id}/close` y `POST /negotiations/{id}/cancel` (en estas tres la ruta ya identifica la negociación y la acción: la misma clave en la otra acción responde 422 `IdempotencyKeyReused`); en `POST /confirm_quote` el contenido (`negotiationId`) también se compara: la misma clave con otra negociación responde 422 `IdempotencyKeyReused`. El frontend envía la clave desde `QuoteService` y `ConfirmService` (`/frontend/src/app/core`); `ConfirmService` crea una clave por confirmación antes del primer envío, la guarda en `sessionStorage` (`confirm:{negotiationId}`), la reusa tras falla de red, 5xx o `REQUEST_IN_PROGRESS` y la borra ante el éxito o un rechazo de negocio. Mientras hay una solicitud en curso el botón Confirmar está deshabilitado y no se envía otra. `RecoveryService` hace lo mismo para Reintentar y Cerrar, con una clave por acción y negociación guardada en memoria. Para Cancelar, `CancelDialog` (`/frontend/src/app/pages`) crea la clave al abrir la confirmación y la reusa en cada reintento mientras sigue abierta | Tabla `IdempotencyRecords` con `PRIMARY KEY (Key, UserId)`: la clave es única por usuario | `IdempotencyServiceTests`, `ConfirmQuoteEndpointTests`, `DisbursementRecoveryEndpointTests`, `CancelNegotiationEndpointTests` |
| RN-15 | El pago de una negociación ocurre como máximo una vez, aunque haya reintentos, mensajes repetidos o respuestas perdidas | `IdempotencyService` evita que la misma confirmación se ejecute dos veces (un solo mensaje en el outbox). `DisbursementWorker` (`/backend/src/Workers`) toma mensajes con `FOR UPDATE SKIP LOCKED` y los reserva por `Disbursement:LockDuration` (`OutboxMessages.LockedUntil`, que también es la marca de la reserva: solo quien la tiene puede cambiar el mensaje). La referencia de pago (`Negotiations.DisbursementReference`, `NEG-{id}-{guid}`) se guarda en la misma transacción que pasa a `DISBURSING`, antes del primer POST, y nunca cambia. Cada POST se registra como intento (`PAYMENT_ATTEMPTED`, `OutboxMessages.Attempts`) antes de enviarlo. Ninguna transacción queda abierta durante una llamada HTTP. Si al tomar el mensaje la negociación ya estaba en `DISBURSING`, primero se consulta `GET /pay/{reference}` y solo se paga si tesorería responde 404, o `REJECTED` cuando el mensaje aún no tiene intentos (el rechazo es de un ciclo anterior: el operador reintentó tras un rechazo definitivo). El reintento del operador (RF-09) agrega un mensaje nuevo y conserva la referencia, así que pasa por esa misma consulta: si tesorería ya registra el pago, pasa a `DISBURSED` sin otro POST. Con la negociación bloqueada solo actúa el mensaje pendiente más antiguo de esa negociación; uno repetido se marca procesado sin efectos | `IX_Negotiations_DisbursementReference` (único), `PK_IdempotencyRecords` | `IdempotencyServiceTests`, `DisbursementProcessorTests` (incluye dos mensajes repetidos procesados en paralelo y el reintento del operador tras un rechazo) |
| RN-16 | Hasta 3 intentos por ciclo, con espera creciente (configurable). Un rechazo definitivo no se reintenta | `DisbursementOptions.MaxAttempts` (3), `RetryBaseDelay` (2 s) y `RetryBackoffFactor` (2): tras el intento n se espera base × factor^(n−1) (`OutboxMessages.NextAttemptAt`). Los GET no cuentan como intento. `TreasurerClient` trata 503, 429 y 408 como error temporal (`PAYMENT_TRANSIENT_ERROR`) y 422 u otro 4xx como rechazo definitivo, que pasa a `DISBURSEMENT_FAILED` sin reintentar. El reintento del operador (RF-09) es manual: inserta un mensaje nuevo con `Attempts = 0`, que abre un ciclo nuevo de hasta 3 intentos | `OutboxMessages.Attempts` | `TreasurerClientTests`, `DisbursementProcessorTests` |
| RN-17 | Si tesorería no responde, el resultado es desconocido; antes de reintentar hay que averiguar el estado real | Tiempo agotado (`Disbursement:RequestTimeout`), conexión cortada o un 5xx distinto de 503 son resultado desconocido: se registra `PAYMENT_RESULT_UNKNOWN`, la negociación sigue en `DISBURSING` y el mensaje se reprograma. Al retomarlo se consulta `GET /pay/{reference}` (`PAYMENT_STATUS_CHECKED`): `PAID` → `DISBURSED`; `REJECTED` → `DISBURSEMENT_FAILED` (salvo en un ciclo sin intentos abierto por el operador, donde se paga: ver RN-15); 404 → nuevo POST con la misma referencia (o `DISBURSEMENT_FAILED` si ya no quedan intentos). Si la consulta tampoco responde, sigue en `DISBURSING` y se programa otra consulta tras `Disbursement:StatusCheckDelay`; nunca pasa a `DISBURSEMENT_FAILED` con un resultado desconocido | — | `TreasurerClientTests`, `DisbursementProcessorTests` |
| RN-19 | JWT obligatorio salvo `/health` y `/signin`. Un proveedor solo ve lo suyo; el backend decide la autorización y el cliente envía solo identificadores | Las rutas usan `RequireAuthorization()`. `Endpoints.ResolveSupplierAsync` (`/backend/src/Endpoints`) toma el proveedor del token y responde 403 `UnauthorizedUser` a un operador. `GET /invoices` y `POST /quote_invoices` filtran por ese proveedor. Los endpoints que comparten ambos roles (`GET /negotiations`, `GET /negotiations/{id}`, `GET /available_quota`) validan al usuario con `Endpoints.ResolveUserAsync`: un proveedor debe existir con su código de proveedor y un operador con su nombre de usuario y rol `OPERATOR` en `Users`; cualquier otro caso (usuario inexistente, rol que no coincide o desconocido) responde 403 `UnauthorizedUser`. `GET /negotiations` y `GET /negotiations/{id}` dejan ver cualquier negociación a un operador y solo las propias a un proveedor; el filtro `status` de la lista (RF-08) se suma a ese alcance y no lo reemplaza; el frontend solo oculta la columna Proveedor y el selector de estado a un proveedor, sin decidir qué datos ve; una ajena y una inexistente responden el mismo 404 `NegotiationNotFound`. `GET /available_quota` muestra a ambos solo los totales del pagador, sin detalle por proveedor. Las acciones del operador (RF-09) validan con `Endpoints.ResolveOperatorAsync` antes de buscar la negociación: un proveedor recibe el mismo 403 `UnauthorizedUser` exista o no; el frontend solo muestra los botones a un operador y en `DISBURSEMENT_FAILED`. La cancelación (RF-06) valida con `Endpoints.ResolveSupplierAsync` (un operador recibe 403 exista o no la negociación) y filtra por el proveedor del token en el `UPDATE` (una ajena y una inexistente responden el mismo 404); el frontend muestra el botón solo si `allowedActions` del detalle incluye `CANCEL` | FK `SupplierId` hacia `Users` en `Invoices` y `Negotiations` | `InvoicesEndpointTests`, `QuoteInvoicesEndpointTests`, `NegotiationsEndpointTests`, `NegotiationDetailEndpointTests`, `AvailableQuotaEndpointTests`, `SharedEndpointsAuthorizationTests`, `DisbursementRecoveryEndpointTests`, `CancelNegotiationEndpointTests` |
| RN-20 | Cada cambio de estado y cada movimiento de cupo deja un registro que no se edita ni se borra: quién, cuándo, de qué a qué estado y un identificador de correlación | `Negotiation.RecordQuoted` (creación: de ningún estado a `QUOTED`) y `Negotiation.TransitionTo` agregan un `NegotiationEvent` con actor, hora, estados y `CorrelationId`. Cada movimiento de cupo agrega un `QuotaMovement` (pagador, negociación, `RESERVE`/`RELEASE`/`CONSUME`, monto, actor, hora y `CorrelationId`); al confirmar, el evento, el movimiento y el mensaje del outbox comparten la correlación. La API usa como correlación el trace id W3C de la solicitud (`Activity.Current.TraceId`). El desembolso propaga la correlación del mensaje del outbox a sus eventos (`TransitionTo` y `Negotiation.RecordPaymentEvent`, actor `SYSTEM`) y al movimiento `CONSUME`, y después de confirmar cada transacción escribe en los logs cada evento y movimiento (quién, cuándo, de qué a qué estado, correlación); todos los logs del proceso llevan `CorrelationId`, `NegotiationId` y `OutboxMessageId` en su scope. Las acciones del operador (RF-09) agregan su evento `STATUS_CHANGED` (actor `OPERATOR`) y, al cerrar, el movimiento `RELEASE`, con la correlación de la solicitud; al reintentar, el mensaje nuevo del outbox lleva esa misma correlación y el desembolso la propaga. La cancelación (RF-06) agrega su evento `STATUS_CHANGED` (`CONFIRMED → CANCELLED`, actor `SUPPLIER`) y el movimiento `RELEASE` con la correlación de la solicitud. `GET /negotiations/{id}` (RF-04) expone la bitácora como línea de tiempo, del evento más reciente al más antiguo (`Id` descendente), sin modificarla | Tablas `NegotiationEvents` (`FromStatus` nulo solo en la creación; `CorrelationId TEXT NOT NULL`) y `QuotaMovements` (`CK_QuotaMovements_Amount_Positive`, `CK_QuotaMovements_MovementType`). Pendiente: impedir `UPDATE`/`DELETE` en la base | `NegotiationsTests`, `QuoteInvoicesEndpointTests`, `NegotiationDetailEndpointTests`, `ConfirmQuoteEndpointTests`, `DisbursementProcessorTests`, `DisbursementRecoveryEndpointTests`, `CancelNegotiationEndpointTests` |
| Cupo | El cupo del pagador nunca queda negativo | Reserva atómica al confirmar con `UPDATE` condicional (ver RN-12). Consumo atómico al desembolsar (ver RN-14). Liberación atómica al cancelar y al cerrar con `UPDATE` condicional (`ReservedQuota >= monto`, ver RN-14) | `CK_Payers_ReservedQuota`, `CK_Payers_UsedQuota` (`>= 0`) y `CK_Payers_QuotaWithinLimit` (`ReservedQuota + UsedQuota <= LimitQuota`) | `ConfirmQuoteEndpointTests`, `DisbursementProcessorTests`, `DisbursementRecoveryEndpointTests`, `CancelNegotiationEndpointTests` |

## Vista 2: Operaciones en AWS

### Servicios elegidos
| Necesidad | Servicio | Por qué | Alternativa descartada y motivo |
|---|---|---|---|
| Cómputo | Elastic Container Service | Permite correr servicios de API en contenedores de manera rapida en especial con CI/CD y con poca configuracion manual | EC2: requiere instalacion y manejo manual de servidores |
| Datos | [ ] | [ ] | [ ] |
| Mensajería | [ ] | [ ] | [ ] |
| Secretos | [ ] | [ ] | [ ] |
| Observabilidad | [ ] | [ ] | [ ] |

### Cómo opera
| Tema | Cómo se resuelve |
|---|---|
| Despliegue | [Pipeline, migraciones, reversión] |
| Comunicación entre componentes | [ ] |
| Datos | [Respaldo, alta disponibilidad, cifrado] |
| Flujo síncrono y asíncrono | [Qué espera el usuario y qué no] |
| Reintentos y duplicados | [ ] |
| Fallas parciales | [ ] |
| Seguridad y secretos | [Red, permisos mínimos, rotación] |
| Observabilidad | [Métricas clave y qué dispara una alarma] |
| Escalabilidad | [Qué escala, con qué señal y cuál es el límite] |
| Trazabilidad | [ ] |

### Diferencias entre local y AWS
 
| Aspecto | Local | AWS | Qué cambia en el código |
|---|---|---|---|

## Fallas y respuesta
 
<!-- Mínimo 5. "Evidencia" es la prueba o el escenario que lo demuestra. -->
 
| Falla | Cómo se detecta | Qué hace la solución | Estado final | Evidencia |
|---|---|---|---|---|

## Decisiones

1. **La base de datos y cómo garantiza la atomicidad de la reserva y la unicidad de las negociaciones.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
2. **El mecanismo de idempotencia y cuánto tiempo guarda las claves.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
3. **Cómo protege el cupo contra concurrencia y qué pasa con varias instancias.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
4. **Cómo asegura que el pago ocurra una sola vez y cómo resuelve el resultado desconocido.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
5. **Qué pasa si el sistema se reinicia a mitad de un desembolso.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
6. **Qué ocurre si cambia la tasa entre cotizar y confirmar.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
7. **A qué hora cambia el día hábil y qué se hace con una cotización de las 23:59.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
8. **Qué servicios de AWS elegiría y cuáles descartaría.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
