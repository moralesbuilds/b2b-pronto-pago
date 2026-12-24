using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using ProntoPago.Backend.Auth;
using ProntoPago.Backend.Services;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;
using ProntoPago.Backend.Workers;

namespace ProntoPago.Backend.Endpoints;

public static class Endpoints
{
    /// <summary>
    /// Tiempo maximo que se espera la conexion con la base de datos antes de declarar el servicio no saludable.
    /// </summary>
    private static readonly TimeSpan HealthCheckTimeout = TimeSpan.FromSeconds(3);

    public static void MapProntoPagoApi(this IEndpointRouteBuilder app)
    {
        // RN-19: /health esta exenta de autenticacion.
        app.MapGet("/health", HealthCheckAsync).WithName("HealthCheck").AllowAnonymous();

        // RF-F1: ingreso simple solo con el nombre de usuario (sin contrasena, es un demo).
        app.MapPost("/signin", SignInAsync).WithName("SignIn").AllowAnonymous();

        // RF-01: facturas del proveedor autenticado con su elegibilidad (RN-08).
        app.MapGet("/invoices", ListInvoicesAsync).WithName("ListInvoices").RequireAuthorization();

        // RF-02: cotizar un lote de facturas. Es una escritura: exige Idempotency-Key (RN-18).
        app.MapPost("/quote_invoices", QuoteInvoicesAsync).WithName("QuoteInvoices").RequireAuthorization();

        // RF-03: confirmar una cotizacion. Reserva cupo y facturas y programa el desembolso sin esperarlo (RN-11).
        app.MapPost("/confirm_quote", ConfirmQuoteAsync).WithName("ConfirmQuote").RequireAuthorization();

        // RF-05: negociaciones (las del proveedor autenticado o, para un operador, las de todos), paginadas.
        // RF-08: filtro opcional por estado (status).
        app.MapGet("/negotiations", ListNegotiationsAsync).WithName("ListNegotiations").RequireAuthorization();

        // RF-04: detalle de una negociacion con su línea de tiempo de estados (RN-20).
        app.MapGet("/negotiations/{negotiationId:long}", GetNegotiationAsync).WithName("GetNegotiation")
            .RequireAuthorization();

        // RF-07: cupo del pagador (límite, reservado, utilizado y disponible). Es una lectura: sin Idempotency-Key.
        // RN-19: lo consultan ambos roles; ResolveUserAsync valida al usuario y rechaza cualquier otro rol con 403.
        app.MapGet("/available_quota", GetAvailableQuotaAsync).WithName("GetAvailableQuota").RequireAuthorization();

        // RF-09: el operador reintenta o cierra una negociacion en DISBURSEMENT_FAILED. Escrituras: exigen
        // Idempotency-Key (RN-18). Solo para operadores (RN-19).
        app.MapPost("/negotiations/{negotiationId:long}/retry", RetryDisbursementAsync).WithName("RetryDisbursement")
            .RequireAuthorization();
        app.MapPost("/negotiations/{negotiationId:long}/close", CloseNegotiationAsync).WithName("CloseNegotiation")
            .RequireAuthorization();

        // RF-06: el proveedor cancela una negociacion suya en CONFIRMED y libera todo (RN-14). Escritura: exige
        // Idempotency-Key (RN-18). Solo para proveedores (RN-19).
        app.MapPost("/negotiations/{negotiationId:long}/cancel", CancelNegotiationAsync).WithName("CancelNegotiation")
            .RequireAuthorization();
    }

    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 100;

    /// <summary>
    /// Saludable (200 "OK") si el backend logra conectarse con la base de datos;
    /// no saludable (503 "Unhealthy") si no puede o si se agota el tiempo de espera.
    /// </summary>
    private static async Task<IResult> HealthCheckAsync(AppDbContext db, ILogger<AppDbContext> logger, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HealthCheckTimeout);

        try
        {
            if (await db.Database.CanConnectAsync(timeout.Token))
                return Results.Text("OK");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Health check: fallo la conexion con la base de datos");
        }

        return Results.Text("Unhealthy", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// 200 con un token JWT firmado si el usuario existe; 401 "InvalidCredentials" si no existe,
    /// si el nombre está en blanco o si el cuerpo esta vacio o no es JSON válido.
    /// </summary>
    private static async Task<IResult> SignInAsync(HttpRequest request, AppDbContext db, TokenService tokens, CancellationToken ct)
    {
        // El cuerpo se lee a mano para responder 401 (y no 400/415) cuando falta o no es JSON válido.
        SignInRequest? body;
        try
        {
            body = await request.ReadFromJsonAsync<SignInRequest>(ct);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            body = null;
        }

        var username = body?.Username?.Trim();
        if (string.IsNullOrEmpty(username))
            return InvalidCredentials();

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Username == username, ct);
        if (user is null)
            return InvalidCredentials();

        return Results.Ok(new SignInResponse(tokens.CreateToken(user)));
    }

    /// <summary>
    /// 200 con las facturas del proveedor autenticado, la fecha valor (RN-02), el plazo (RN-03) y la elegibilidad (RN-08).
    /// 403 "UnauthorizedUser" si quien consulta no es un proveedor. Sin token válido el middleware responde 401.
    /// </summary>
    private static async Task<IResult> ListInvoicesAsync(
        ClaimsPrincipal principal, AppDbContext db, IBusinessClock clock, BusinessCalendar calendar, CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveSupplierAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        var now = clock.Now;
        var valueDate = calendar.ValueDateFor(DateOnly.FromDateTime(now.DateTime));

        var invoices = await db.Invoices.AsNoTracking()
            .Where(i => i.SupplierId == supplierId)
            .OrderBy(i => i.Id)
            .ToListAsync(ct);

        // Facturas retenidas por una negociacion activa del proveedor; una cotizacion vencida ya no las retiene.
        var inActiveNegotiation = (await db.Negotiations.AsNoTracking()
            .Where(n => n.SupplierId == supplierId)
            .Where(Negotiation.HoldsInvoicesAt(now))
            .SelectMany(n => n.Invoices.Select(ni => ni.InvoiceId))
            .ToListAsync(ct))
            .ToHashSet();

        var items = invoices.Select(invoice =>
        {
            var result = InvoiceEligibility.Evaluate(invoice, valueDate, inActiveNegotiation.Contains(invoice.Id));
            return new InvoiceItem(invoice.Id, invoice.Code, invoice.Amount, invoice.DueDate, invoice.Status.ToString(),
                result.TermDays, result.Eligible, result.Reasons);
        }).ToList();

        return Results.Ok(new InvoiceListResponse(valueDate, items));
    }

    /// <summary>
    /// RF-02: cotiza un lote de facturas del proveedor autenticado.
    /// <list type="bullet">
    /// <item>201 "ok": todas las facturas son válidas; se guarda la negociacion en QUOTED con su evento (RN-20).</item>
    /// <item>422 "failed": alguna factura falla; se explica cada una y no se guarda nada (RN-09).</item>
    /// <item>400 "InvalidRequest" / "InvalidBatchSize": cuerpo inválido o lote fuera de 1 a 50 facturas.</item>
    /// <item>400 / 422 de <see cref="IdempotencyService"/>: falta la Idempotency-Key o se reuso en otra ruta.</item>
    /// <item>403 "UnauthorizedUser": quien cotiza no es un proveedor. Sin token válido el middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> QuoteInvoicesAsync(
        HttpRequest request, ClaimsPrincipal principal, AppDbContext db, IdempotencyService idempotency, QuoteService quotes,
        CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveSupplierAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        QuoteInvoicesRequest? body;
        try
        {
            body = await request.ReadFromJsonAsync<QuoteInvoicesRequest>(ct);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            body = null;
        }

        if (body?.Invoices is null || body.Invoices.Any(string.IsNullOrWhiteSpace))
            return Results.BadRequest(new ErrorResponse("InvalidRequest",
                "El cuerpo debe ser { \"invoices\": [\"<codigo de factura>\", ...] } sin codigos vacios"));

        if (body.Invoices.Count is 0 or > QuoteService.MaxInvoicesPerBatch)
            return Results.BadRequest(new ErrorResponse("InvalidBatchSize",
                $"El lote debe tener de 1 a {QuoteService.MaxInvoicesPerBatch} facturas"));

        var codes = body.Invoices.Select(code => code!.Trim()).ToList();
        var correlationId = CorrelationIdOf(request);

        return await idempotency.ExecuteAsync(request, supplierId,
            token => quotes.QuoteAsync(supplierId, codes, correlationId, token), ct);
    }

    /// <summary>
    /// RF-03: confirma una cotizacion del proveedor autenticado. Responde sin esperar el desembolso.
    /// <list type="bullet">
    /// <item>202 "ok": negociacion CONFIRMED, cupo y facturas reservados y desembolso programado en el outbox.</item>
    /// <item>422 "failed": alguna factura ya no es valida; se explica cada una y no se reserva nada (RN-09, RN-11).</item>
    /// <item>422 "InsufficientQuota": el cupo disponible del pagador no alcanza (RN-12).</item>
    /// <item>409 "InvalidTransition": la negociacion no esta en QUOTED (RN-13). 409 "QuoteExpired": vencio (RN-10).</item>
    /// <item>404 "NegotiationNotFound": no existe o es de otro proveedor (misma respuesta en ambos casos).</item>
    /// <item>400 "InvalidRequest": cuerpo invalido. 400 / 422 de <see cref="IdempotencyService"/>: falta la
    /// Idempotency-Key o se reuso con otra ruta u otra negociacion.</item>
    /// <item>400 "InvalidTreasurerMode": la cabecera X-TREASURER-MODE no es un modo de la tesoreria simulada.</item>
    /// <item>403 "UnauthorizedUser": quien confirma no es un proveedor. Sin token valido el middleware responde 401.</item>
    /// </list>
    /// La cabecera opcional X-TREASURER-MODE se guarda con el mensaje del outbox y el proceso de desembolso la reenvia
    /// a tesoreria.
    /// </summary>
    private static async Task<IResult> ConfirmQuoteAsync(
        HttpRequest request, ClaimsPrincipal principal, AppDbContext db, IdempotencyService idempotency,
        ConfirmQuoteService confirmations, CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveSupplierAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        ConfirmQuoteRequest? body;
        try
        {
            body = await request.ReadFromJsonAsync<ConfirmQuoteRequest>(ct);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            body = null;
        }

        if (body?.NegotiationId is not > 0)
            return Results.BadRequest(new ErrorResponse("InvalidRequest",
                "El cuerpo debe ser { \"negotiationId\": <id de la cotizacion> } con un entero mayor que 0"));

        if (!TreasurerModes.TryParse(request.Headers[TreasurerModes.HeaderName], out var treasurerMode))
            return Results.BadRequest(new ErrorResponse("InvalidTreasurerMode",
                $"{TreasurerModes.HeaderName} debe ser uno de: {string.Join(", ", TreasurerModes.Allowed)}"));

        var negotiationId = body.NegotiationId.Value;
        var correlationId = CorrelationIdOf(request);

        // RN-18: la misma clave con otra negociacion es otro contenido: se rechaza en lugar de repetir la respuesta.
        return await idempotency.ExecuteAsync(request, supplierId,
            token => confirmations.ConfirmAsync(supplierId, negotiationId, correlationId, token, treasurerMode), ct,
            requestContent: $"negotiationId={negotiationId}");
    }

    /// <summary>
    /// RF-09: el operador reintenta el desembolso de una negociacion en DISBURSEMENT_FAILED. Responde sin esperar el pago.
    /// <list type="bullet">
    /// <item>202: negociacion en DISBURSING y desembolso programado en el outbox (ciclo nuevo de intentos, RN-16).
    /// La referencia de pago no cambia (RN-15).</item>
    /// <item>409 "InvalidTransition": la negociacion no esta en DISBURSEMENT_FAILED (RN-13); no se cambia nada.</item>
    /// <item>404 "NegotiationNotFound": la negociacion no existe.</item>
    /// <item>400 / 422 de <see cref="IdempotencyService"/>: falta la Idempotency-Key o se reuso con otra solicitud.</item>
    /// <item>400 "InvalidTreasurerMode": la cabecera X-TREASURER-MODE no es un modo de la tesoreria simulada.</item>
    /// <item>403 "UnauthorizedUser": quien reintenta no es un operador, exista o no la negociacion. Sin token valido el
    /// middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> RetryDisbursementAsync(
        long negotiationId, HttpRequest request, ClaimsPrincipal principal, AppDbContext db,
        IdempotencyService idempotency, DisbursementRecoveryService recovery, CancellationToken ct)
    {
        var (operatorId, forbidden) = await ResolveOperatorAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        if (!TreasurerModes.TryParse(request.Headers[TreasurerModes.HeaderName], out var treasurerMode))
            return Results.BadRequest(new ErrorResponse("InvalidTreasurerMode",
                $"{TreasurerModes.HeaderName} debe ser uno de: {string.Join(", ", TreasurerModes.Allowed)}"));

        var correlationId = CorrelationIdOf(request);

        // RN-18: la ruta ya identifica la negociacion; la misma clave en otra ruta es otro contenido.
        return await idempotency.ExecuteAsync(request, operatorId,
            token => recovery.RetryAsync(negotiationId, correlationId, token, treasurerMode), ct);
    }

    /// <summary>
    /// RF-09: el operador cierra una negociacion en DISBURSEMENT_FAILED y libera todo (RN-14).
    /// <list type="bullet">
    /// <item>200: negociacion CLOSED, facturas en AVAILABLE y cupo liberado (movimiento RELEASE, RN-20).</item>
    /// <item>409 "InvalidTransition": la negociacion no esta en DISBURSEMENT_FAILED (RN-13); no se cambia nada.</item>
    /// <item>404 "NegotiationNotFound": la negociacion no existe.</item>
    /// <item>400 / 422 de <see cref="IdempotencyService"/>: falta la Idempotency-Key o se reuso con otra solicitud.</item>
    /// <item>403 "UnauthorizedUser": quien cierra no es un operador, exista o no la negociacion. Sin token valido el
    /// middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> CloseNegotiationAsync(
        long negotiationId, HttpRequest request, ClaimsPrincipal principal, AppDbContext db,
        IdempotencyService idempotency, DisbursementRecoveryService recovery, CancellationToken ct)
    {
        var (operatorId, forbidden) = await ResolveOperatorAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        var correlationId = CorrelationIdOf(request);

        return await idempotency.ExecuteAsync(request, operatorId,
            token => recovery.CloseAsync(negotiationId, correlationId, token), ct);
    }

    /// <summary>
    /// RF-06: el proveedor cancela una negociacion suya en CONFIRMED, antes de que empiece el desembolso.
    /// <list type="bullet">
    /// <item>200: negociacion CANCELLED, facturas en AVAILABLE, cupo liberado (movimiento RELEASE, RN-20) y el
    /// desembolso programado descartado.</item>
    /// <item>409 "InvalidTransition": la negociacion no esta en CONFIRMED (p. ej. el desembolso ya comenzo, RN-13);
    /// no se cambia nada.</item>
    /// <item>404 "NegotiationNotFound": no existe o es de otro proveedor (misma respuesta en ambos casos, RN-19).</item>
    /// <item>400 / 422 de <see cref="IdempotencyService"/>: falta la Idempotency-Key o se reuso con otra solicitud.</item>
    /// <item>403 "UnauthorizedUser": quien cancela no es un proveedor, exista o no la negociacion. Sin token valido el
    /// middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> CancelNegotiationAsync(
        long negotiationId, HttpRequest request, ClaimsPrincipal principal, AppDbContext db,
        IdempotencyService idempotency, CancelNegotiationService cancellations, CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveSupplierAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        var correlationId = CorrelationIdOf(request);

        // RN-18: la ruta ya identifica la negociacion; la misma clave en otra ruta es otro contenido.
        return await idempotency.ExecuteAsync(request, supplierId,
            token => cancellations.CancelAsync(supplierId, negotiationId, correlationId, token), ct);
    }

    /// <summary>
    /// RN-20: la traza W3C de la solicitud (respeta la cabecera traceparent) une los eventos con los logs.
    /// </summary>
    private static string CorrelationIdOf(HttpRequest request) =>
        Activity.Current?.TraceId.ToHexString() ?? request.HttpContext.TraceIdentifier;

    /// <summary>
    /// RF-05: negociaciones de la más reciente a la más antigua por orden de creación (Id descendente). No se ordena
    /// por QuotedAt porque está en hora del negocio y ese reloj retrocede al reiniciar el backend: una cotización
    /// nueva quedaría debajo de otras más viejas. Un proveedor ve solo las suyas; un operador, las de todos los
    /// proveedores (RN-19). Cada elemento trae el nombre del proveedor.
    /// RF-08: status (opcional) filtra por el estado mostrado (RN-10): una QUOTED vencida entra en EXPIRED y no en
    /// QUOTED. El filtro se aplica antes de paginar, asi que totalItems y totalPages cuentan solo lo filtrado.
    /// <list type="bullet">
    /// <item>200 con la página pedida; una página después de la última viene sin elementos.</item>
    /// <item>400 "InvalidPagination": page no es un entero desde 1 o pageSize no es un entero de 1 a 100.</item>
    /// <item>400 "InvalidStatus": status no es uno de los estados de RN-13 escrito tal cual (en mayusculas).</item>
    /// <item>403 "UnauthorizedUser": el usuario del token no es un operador ni un proveedor registrado. Sin token válido el middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> ListNegotiationsAsync(
        ClaimsPrincipal principal, AppDbContext db, IBusinessClock clock, string? page, string? pageSize,
        string? status, CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveUserAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        var query = db.Negotiations.AsNoTracking();
        if (supplierId is not null)
            query = query.Where(n => n.SupplierId == supplierId);

        // Se leen como texto para responder con ErrorResponse (y no con el 400 vacio del enlace de parametros).
        if (!TryParsePositive(page, 1, out var pageNumber) ||
            !TryParsePositive(pageSize, DefaultPageSize, out var size) || size > MaxPageSize)
            return Results.BadRequest(new ErrorResponse("InvalidPagination",
                $"page debe ser un entero desde 1 y pageSize un entero de 1 a {MaxPageSize}"));

        if (!TryParseStatus(status, out var statusFilter))
            return Results.BadRequest(new ErrorResponse("InvalidStatus",
                $"status debe ser uno de: {string.Join(", ", Enum.GetNames<NegotiationStatus>())}"));

        var now = clock.Now;
        if (statusFilter is not null)
            query = query.Where(Negotiation.HasDisplayStatusAt(statusFilter.Value, now));

        var totalItems = await query.CountAsync(ct);
        var rows = await query
            .Join(db.Users, n => n.SupplierId, u => u.Id, (n, u) => new { Negotiation = n, Supplier = u.Name })
            .OrderByDescending(r => r.Negotiation.Id)
            .Skip((int)Math.Min((long)(pageNumber - 1) * size, int.MaxValue))
            .Take(size)
            .ToListAsync(ct);

        var items = rows.Select(r =>
        {
            var n = r.Negotiation;
            return new NegotiationItem(
            n.Id,
            r.Supplier,
            Negotiation.DisplayStatusAt(n.Status, n.ExpiresAt, now).ToString(),
            n.ValueDate,
            n.TotalAmount,
            n.TotalDiscount,
            n.TotalCommission,
            n.TotalNet,
            n.QuotedAt.ToOffset(now.Offset),
            n.ExpiresAt.ToOffset(now.Offset));
        }).ToList();

        var totalPages = (int)Math.Ceiling(totalItems / (double)size);
        return Results.Ok(new NegotiationListResponse(pageNumber, size, totalItems, totalPages, items));
    }

    /// <summary>
    /// RF-04: detalle de una negociacion con sus facturas (montos y tasas guardados al cotizar) y su línea de tiempo
    /// (RN-20), del evento más reciente al más antiguo (Id descendente). allowedActions: las acciones que el usuario
    /// puede pedir en el estado mostrado, según su rol (RN-13, RN-19); el endpoint de cada acción vuelve a validarla.
    /// <list type="bullet">
    /// <item>200 con el detalle. Un operador puede consultar cualquier negociacion; un proveedor solo las suyas (RN-19).</item>
    /// <item>404 "NegotiationNotFound": no existe o es de otro proveedor (misma respuesta en ambos casos).</item>
    /// <item>403 "UnauthorizedUser": el usuario del token no es un operador ni un proveedor registrado. Sin token válido el middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> GetNegotiationAsync(
        long negotiationId, ClaimsPrincipal principal, AppDbContext db, IBusinessClock clock, CancellationToken ct)
    {
        var (supplierId, forbidden) = await ResolveUserAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        var query = db.Negotiations.AsNoTracking().Where(n => n.Id == negotiationId);
        if (supplierId is not null)
            query = query.Where(n => n.SupplierId == supplierId);

        var negotiation = await query
            .Include(n => n.Invoices.OrderBy(ni => ni.InvoiceId)).ThenInclude(ni => ni.Invoice)
            .Include(n => n.Events.OrderByDescending(e => e.Id))
            .AsSplitQuery()
            .SingleOrDefaultAsync(ct);

        if (negotiation is null)
            return Results.NotFound(new ErrorResponse("NegotiationNotFound", "La negociacion no existe"));

        var now = clock.Now;
        var offset = now.Offset;
        var status = Negotiation.DisplayStatusAt(negotiation.Status, negotiation.ExpiresAt, now);
        var actor = supplierId is null ? NegotiationActor.OPERATOR : NegotiationActor.SUPPLIER;

        return Results.Ok(new NegotiationDetailResponse(
            negotiation.Id,
            status.ToString(),
            negotiation.Payer,
            negotiation.ValueDate,
            negotiation.TotalAmount,
            negotiation.TotalDiscount,
            negotiation.TotalCommission,
            negotiation.TotalNet,
            negotiation.QuotedAt.ToOffset(offset),
            negotiation.ExpiresAt.ToOffset(offset),
            [.. negotiation.Invoices.Select(ni => new NegotiationInvoiceDetail(
                ni.Invoice.Code, ni.Amount, ni.Invoice.DueDate, ni.TermDays, ni.AnnualRate, ni.Discount,
                ni.Commission, ni.Net))],
            [.. negotiation.Events.Select(e => new NegotiationEventDetail(
                e.Id, e.EventType.ToString(), e.FromStatus?.ToString(), e.ToStatus.ToString(), e.Actor,
                e.OccurredAt.ToOffset(offset), e.CorrelationId))],
            [.. NegotiationStateMachine.AllowedActions(status, actor).Select(a => a.ToString())]));
    }

    /// <summary>
    /// RF-07: cupo del unico pagador del sistema (el primero por Id). Proveedor y operador ven los mismos totales del
    /// pagador, sin detalle por proveedor (RN-19). Los montos se formatean en el backend con 2 decimales (RN-01) y el
    /// disponible es limite − reservado − utilizado, nunca negativo (RN-12).
    /// <list type="bullet">
    /// <item>200 con el cupo.</item>
    /// <item>404 "PayerNotFound": no hay pagadores registrados.</item>
    /// <item>403 "UnauthorizedUser": el usuario del token no es un operador ni un proveedor registrado. Sin token valido el middleware responde 401.</item>
    /// </list>
    /// </summary>
    private static async Task<IResult> GetAvailableQuotaAsync(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var (_, forbidden) = await ResolveUserAsync(principal, db, ct);
        if (forbidden is not null)
            return forbidden;

        var payer = await db.Payers.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(ct);
        if (payer is null)
            return Results.NotFound(new ErrorResponse("PayerNotFound", "No hay un pagador registrado"));

        var available = Math.Max(0m, payer.LimitQuota - payer.ReservedQuota - payer.UsedQuota);

        return Results.Ok(new AvailableQuotaResponse(
            payer.Code,
            Money(payer.LimitQuota),
            Money(payer.ReservedQuota),
            Money(payer.UsedQuota),
            Money(available)));
    }

    /// <summary>
    /// RN-01: USD con 2 decimales, punto decimal y sin separador de miles (p. ej. "50000.00").
    /// </summary>
    private static string Money(decimal amount) =>
        QuoteCalculator.RoundMoney(amount).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// RF-08: sin valor (o en blanco) no filtra. Si no, exige el nombre exacto de un estado de RN-13; no acepta
    /// minusculas ni numeros (Enum.TryParse aceptaria "1" como CONFIRMED).
    /// </summary>
    private static bool TryParseStatus(string? raw, out NegotiationStatus? status)
    {
        status = null;
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        if (!Enum.GetNames<NegotiationStatus>().Contains(raw))
            return false;

        status = Enum.Parse<NegotiationStatus>(raw);
        return true;
    }

    /// <summary>
    /// Sin valor (o en blanco) toma <paramref name="defaultValue"/>; si no, exige un entero mayor que 0.
    /// </summary>
    private static bool TryParsePositive(string? raw, int defaultValue, out int value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = defaultValue;
            return true;
        }

        return int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out value) && value > 0;
    }

    /// <summary>
    /// RN-19: valida al usuario del token en los endpoints que comparten ambos roles. Un proveedor se resuelve con
    /// <see cref="ResolveSupplierAsync"/> y devuelve su Users.Id para filtrar lo suyo. Un operador debe existir en
    /// Users con ese nombre de usuario y rol OPERATOR; devuelve SupplierId nulo (ve todo). Cualquier otro caso: 403.
    /// </summary>
    private static async Task<(long? SupplierId, IResult? Forbidden)> ResolveUserAsync(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        switch (principal.FindFirstValue(AppClaims.Role))
        {
            case nameof(UserRole.SUPPLIER):
                var (supplierId, forbidden) = await ResolveSupplierAsync(principal, db, ct);
                return forbidden is null ? (supplierId, null) : (null, forbidden);

            case nameof(UserRole.OPERATOR):
                var username = principal.Identity?.Name;
                var isOperator = !string.IsNullOrEmpty(username) && await db.Users.AsNoTracking()
                    .AnyAsync(u => u.Username == username && u.Role == UserRole.OPERATOR, ct);
                return isOperator
                    ? (null, null)
                    : (null, GetUnauthorizedUserResponse("El usuario no esta registrado como operador"));

            default:
                return (null, GetUnauthorizedUserResponse("El usuario no tiene un rol valido"));
        }
    }

    /// <summary>
    /// RN-19: el proveedor se toma del token, nunca de la solicitud. Devuelve su Users. Id, o un 403 si quien
    /// llama no es un proveedor o su codigo no corresponde a un usuario proveedor.
    /// </summary>
    private static async Task<(long SupplierId, IResult? Forbidden)> ResolveSupplierAsync(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (principal.FindFirstValue(AppClaims.Role) != nameof(UserRole.SUPPLIER))
            return (0, GetUnauthorizedUserResponse("No puede acceder a esta funcionalidad como Operador"));

        var providerCode = principal.FindFirstValue(AppClaims.SupplierId);
        var supplierId = await db.Users.AsNoTracking()
            .Where(u => u.Provider == providerCode && u.Role == UserRole.SUPPLIER)
            .Select(u => (long?)u.Id)
            .SingleOrDefaultAsync(ct);

        return supplierId is { } id
            ? (id, null)
            : (0, GetUnauthorizedUserResponse("El usuario no esta asociado a un proveedor"));
    }

    /// <summary>
    /// RN-19: solo un operador registrado (Users con ese nombre de usuario y rol OPERATOR). Devuelve su Users.Id, que
    /// identifica sus Idempotency-Key, o un 403 en cualquier otro caso. Se valida antes de buscar la negociacion, asi un
    /// proveedor recibe el mismo 403 exista o no.
    /// </summary>
    private static async Task<(long OperatorId, IResult? Forbidden)> ResolveOperatorAsync(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (principal.FindFirstValue(AppClaims.Role) != nameof(UserRole.OPERATOR))
            return (0, GetUnauthorizedUserResponse("Solo un operador puede acceder a esta funcionalidad"));

        var username = principal.Identity?.Name;
        var operatorId = string.IsNullOrEmpty(username)
            ? null
            : await db.Users.AsNoTracking()
                .Where(u => u.Username == username && u.Role == UserRole.OPERATOR)
                .Select(u => (long?)u.Id)
                .SingleOrDefaultAsync(ct);

        return operatorId is { } id
            ? (id, null)
            : (0, GetUnauthorizedUserResponse("El usuario no esta registrado como operador"));
    }

    private static IResult GetUnauthorizedUserResponse(string message) =>
        Results.Json(new ErrorResponse("UnauthorizedUser", message), statusCode: StatusCodes.Status403Forbidden);

    private static IResult InvalidCredentials() =>
        Results.Json(new ErrorResponse("InvalidCredentials", "Credenciales invalidas"),
            statusCode: StatusCodes.Status401Unauthorized);
}
