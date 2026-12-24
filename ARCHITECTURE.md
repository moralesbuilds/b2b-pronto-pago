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
| Worker | Toma mensajes, llama a tesorería, reintenta y resuelve resultados desconocidos | /backend/src/Workers |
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
| RN-07 | Neto = valor − descuento − comisión; es lo que se paga al proveedor y debe ser mayor que 0 | `QuoteCalculator.Calculate`; `QuoteService` rechaza la factura con `NET_NOT_POSITIVE` si el neto no es positivo. El frontend muestra el neto guardado como "Neto a recibir" en la lista y el detalle de negociaciones, sin recalcularlo | `CK_Negotiations_TotalNet_Positive` (`TotalNet > 0`) y `CK_Negotiations_TotalNet` | `QuoteCalculatorTests` |
| RN-09 | De 1 a 50 facturas del mismo proveedor, sin repetidas. Todo o nada: si una falla se rechaza el lote y se explica cada factura | `POST /quote_invoices` responde 400 `InvalidBatchSize` fuera de 1 a 50. `QuoteService` evalúa cada factura (`INVOICE_NOT_FOUND`, `DUPLICATE_INVOICE`, `PAYER_MISMATCH` y los motivos de RN-08); si alguna falla responde 422 `"result": "failed"` y no guarda nada. Bloquea las facturas del lote con `SELECT ... FOR UPDATE` para que dos cotizaciones paralelas no tomen la misma factura | `PK_NegotiationInvoices (NegotiationId, InvoiceId)` | `QuoteInvoicesEndpointTests` |
| RN-10 | Cotizar no reserva nada. La cotización se guarda y vence a los 15 minutos o al cambiar el día hábil | `QuoteService` guarda la negociación en `QUOTED` sin tocar el cupo ni el estado de las facturas. `QuoteService.ExpiresAt` = el menor entre ahora + 15 min y la medianoche (hora del negocio) siguiente a la fecha valor. La respuesta incluye `quotedAt` y `expiresAt`; el modal de cotización del frontend (`/frontend/src/app/pages/quote-dialog.ts`) muestra la vigencia restante a partir de su diferencia. Una cotización vencida deja de retener sus facturas (`Negotiation.HoldsInvoicesAt`) aunque siga en `QUOTED`, y `GET /negotiations` y `GET /negotiations/{id}` la muestran como `EXPIRED` (`Negotiation.DisplayStatusAt`) sin cambiar el estado guardado. Las páginas de negociaciones del frontend consultan cada 3 s, así que una cotización pasa a "Vencido" sin recargar | `Negotiations.ExpiresAt TIMESTAMPTZ NOT NULL` | `QuoteExpirationTests`, `QuoteInvoicesEndpointTests`, `InvoicesEndpointTests`, `NegotiationsTests`, `NegotiationsEndpointTests`, `NegotiationDetailEndpointTests` |
| RN-11 | Confirmar revalida todo y, en una sola operación atómica, reserva el cupo y las facturas con los valores de la cotización | `POST /confirm_quote` → `ConfirmQuoteService` (`/backend/src/Services`), dentro de la transacción de `IdempotencyService`: bloquea la negociación (`FOR UPDATE`), verifica estado y vigencia, bloquea sus facturas ordenadas por `Id` (`FOR UPDATE`, mismo orden que la cotización para evitar interbloqueos), revalida RN-08 y el pagador, reserva el cupo y, en el mismo `SaveChanges`, pasa a `CONFIRMED`, marca las facturas `NEGOTIATED` y agrega el movimiento de cupo y el mensaje `DISBURSE_NEGOTIATION` al outbox. Usa los montos guardados en `NegotiationInvoices`; no recalcula. Si una factura falla responde 422 `"result": "failed"` con el motivo de cada una y no cambia nada | `CK_Invoices_Status`, FK `OutboxMessages.NegotiationId` | `ConfirmQuoteEndpointTests` |
| RN-12 | Se reserva la suma del valor de las facturas (no del neto). Disponible = límite − reservado − utilizado, nunca negativo, ni con confirmaciones simultáneas | `ConfirmQuoteService` reserva con un `UPDATE "Payers" ... WHERE "LimitQuota" - "ReservedQuota" - "UsedQuota" >= monto` (sin locks en memoria): una confirmación paralela espera el bloqueo de la fila y PostgreSQL vuelve a evaluar la condición con el cupo ya descontado. Si no alcanza responde 422 `InsufficientQuota`. `GET /available_quota` (RF-07) calcula el disponible en el backend como límite − reservado − utilizado, con piso 0, y lo envía como texto con 2 decimales; el frontend solo le da formato | `CK_Payers_QuotaWithinLimit` (`ReservedQuota + UsedQuota <= LimitQuota`), `CK_Payers_ReservedQuota`, `CK_Payers_UsedQuota` | `ConfirmQuoteEndpointTests` (incluye confirmaciones simultáneas que superan el cupo), `AvailableQuotaEndpointTests` |
| RN-13 (parte) | `QUOTED → CONFIRMED` la hace el proveedor; las transiciones no permitidas se rechazan sin cambiar nada | `NegotiationStateMachine.CanTransition` antes de tocar nada; si no está permitida responde 409 `InvalidTransition` y la transacción se deshace hasta el savepoint. Un operador recibe 403. Una cotización vencida responde 409 `QuoteExpired` | `CK_Negotiations_Status` | `NegotiationsTests`, `ConfirmQuoteEndpointTests` |
| RN-14 (parte) | En `CONFIRMED` el cupo y las facturas quedan reservados | Las facturas pasan a `NEGOTIATED` y la negociación activa las retiene (`Negotiation.HoldsInvoicesAt`); el cupo queda en `Payers.ReservedQuota` | `CK_Invoices_Status` | `ConfirmQuoteEndpointTests` |
| RN-18 | Toda escritura exige la cabecera `Idempotency-Key`. Misma clave y misma solicitud: misma respuesta sin efectos nuevos, también en paralelo. Misma clave y otra solicitud: error. Sin clave: error. Vigencia mínima de 24 horas | `IdempotencyService.ExecuteAsync` (`/backend/src/Services`): sin clave o si no es un UUID responde 400; reserva la clave con `INSERT ... ON CONFLICT DO NOTHING` dentro de la transacción de la operación, crea un savepoint, ejecuta la operación y guarda su respuesta. Una solicitud paralela con la misma clave espera el commit de la primera y recibe la respuesta guardada (cabecera `Idempotent-Replayed: true`). Otra solicitud (método y ruta) con la misma clave: 422 `IdempotencyKeyReused`. Si la operación responde 4xx/5xx se deshacen sus cambios hasta el savepoint y se guarda el error; si lanza una excepción se deshace todo y la clave se puede reintentar. Vigencia de 24 horas (`IdempotencyService.RetentionPeriod`): al reusar una clave con un registro más antiguo, el servicio lo borra en la misma transacción y ejecuta la operación como nueva. Lo usan `POST /quote_invoices` y `POST /confirm_quote`; en `POST /confirm_quote` el contenido (`negotiationId`) también se compara: la misma clave con otra negociación responde 422 `IdempotencyKeyReused`. El frontend envía la clave desde `QuoteService` y `ConfirmService` (`/frontend/src/app/core`); `ConfirmService` crea una clave por confirmación antes del primer envío, la guarda en `sessionStorage` (`confirm:{negotiationId}`), la reusa tras falla de red, 5xx o `REQUEST_IN_PROGRESS` y la borra ante el éxito o un rechazo de negocio. Mientras hay una solicitud en curso el botón Confirmar está deshabilitado y no se envía otra | Tabla `IdempotencyRecords` con `PRIMARY KEY (Key, UserId)`: la clave es única por usuario | `IdempotencyServiceTests`, `ConfirmQuoteEndpointTests` |
| RN-15 | El pago de una negociación ocurre como máximo una vez, aunque haya reintentos, mensajes repetidos o respuestas perdidas | Parcial: `IdempotencyService` evita que la misma solicitud de escritura se ejecute dos veces. Pendiente el desembolso (outbox, worker y consulta por referencia) | `PK_IdempotencyRecords` | `IdempotencyServiceTests` (solo la parte de idempotencia) |
| RN-19 | JWT obligatorio salvo `/health` y `/signin`. Un proveedor solo ve lo suyo; el backend decide la autorización y el cliente envía solo identificadores | Las rutas usan `RequireAuthorization()`. `Endpoints.ResolveSupplierAsync` (`/backend/src/Endpoints`) toma el proveedor del token y responde 403 `UnauthorizedUser` a un operador. `GET /invoices` y `POST /quote_invoices` filtran por ese proveedor. Los endpoints que comparten ambos roles (`GET /negotiations`, `GET /negotiations/{id}`, `GET /available_quota`) validan al usuario con `Endpoints.ResolveUserAsync`: un proveedor debe existir con su código de proveedor y un operador con su nombre de usuario y rol `OPERATOR` en `Users`; cualquier otro caso (usuario inexistente, rol que no coincide o desconocido) responde 403 `UnauthorizedUser`. `GET /negotiations` y `GET /negotiations/{id}` dejan ver cualquier negociación a un operador y solo las propias a un proveedor; el frontend solo oculta la columna Proveedor a un proveedor, sin decidir qué datos ve; una ajena y una inexistente responden el mismo 404 `NegotiationNotFound`. `GET /available_quota` muestra a ambos solo los totales del pagador, sin detalle por proveedor | FK `SupplierId` hacia `Users` en `Invoices` y `Negotiations` | `InvoicesEndpointTests`, `QuoteInvoicesEndpointTests`, `NegotiationsEndpointTests`, `NegotiationDetailEndpointTests`, `AvailableQuotaEndpointTests`, `SharedEndpointsAuthorizationTests` |
| RN-20 | Cada cambio de estado y cada movimiento de cupo deja un registro que no se edita ni se borra: quién, cuándo, de qué a qué estado y un identificador de correlación | `Negotiation.RecordQuoted` (creación: de ningún estado a `QUOTED`) y `Negotiation.TransitionTo` agregan un `NegotiationEvent` con actor, hora, estados y `CorrelationId`. Cada movimiento de cupo agrega un `QuotaMovement` (pagador, negociación, `RESERVE`/`RELEASE`/`CONSUME`, monto, actor, hora y `CorrelationId`); al confirmar, el evento, el movimiento y el mensaje del outbox comparten la correlación. La API usa como correlación el trace id W3C de la solicitud (`Activity.Current.TraceId`). `GET /negotiations/{id}` (RF-04) expone la bitácora como línea de tiempo, del evento más reciente al más antiguo (`Id` descendente), sin modificarla | Tablas `NegotiationEvents` (`FromStatus` nulo solo en la creación; `CorrelationId TEXT NOT NULL`) y `QuotaMovements` (`CK_QuotaMovements_Amount_Positive`, `CK_QuotaMovements_MovementType`). Pendiente: impedir `UPDATE`/`DELETE` en la base | `NegotiationsTests`, `QuoteInvoicesEndpointTests`, `NegotiationDetailEndpointTests`, `ConfirmQuoteEndpointTests` |
| Cupo | El cupo del pagador nunca queda negativo | Reserva atómica al confirmar con `UPDATE` condicional (ver RN-12). Liberación y consumo: pendientes (worker de desembolso y cancelación) | `CK_Payers_ReservedQuota`, `CK_Payers_UsedQuota` (`>= 0`) y `CK_Payers_QuotaWithinLimit` (`ReservedQuota + UsedQuota <= LimitQuota`) | `ConfirmQuoteEndpointTests` |

## Vista 2: Operaciones en AWS

### Servicios elegidos
| Necesidad | Servicio | Por qué | Alternativa descartada y motivo |
|---|---|---|---|
| Cómputo | [ ] | [ ] | [ ] |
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
