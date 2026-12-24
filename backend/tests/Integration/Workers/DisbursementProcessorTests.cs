using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;
using ProntoPago.Backend.Workers;

namespace ProntoPago.Backend.Tests.Integration.Workers;

/// <summary>
/// RF-10 / RN-07 / RN-13 a RN-17 / RN-20: proceso de desembolso contra una tesoreria simulada en memoria. Las
/// negociaciones se cotizan y confirman por HTTP; el procesador se ejecuta a mano (el worker esta apagado en pruebas).
/// Las esperas entre reintentos se configuran en 0 para no depender del tiempo.
/// </summary>
public class DisbursementProcessorTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private record QuoteResponse(string Result, long? NegotiationId);
    private record ErrorResponse(string Code, string Message);

    /// <summary>Lo que hace la tesoreria simulada ante un POST /pay.</summary>
    private enum Treasury
    {
        Pay,
        Reject,
        Transient,

        /// <summary>Paga, pero la respuesta no llega.</summary>
        PaidNoResponse,

        /// <summary>No paga y la respuesta no llega.</summary>
        NoResponseNotPaid,
    }

    /// <summary>
    /// Tesoreria en memoria con el mismo contrato que la real: no deduplica por referencia, asi que un pago doble se ve
    /// en <see cref="Executions"/>.
    /// </summary>
    private sealed class FakeTreasurer : ITreasurerClient
    {
        private readonly Lock _gate = new();

        public Queue<Treasury> Script { get; } = new();

        /// <summary>Si hay elementos, la siguiente consulta no obtiene respuesta.</summary>
        public int LookupsWithoutResponse { get; set; }

        public List<(string Reference, decimal Amount, string? Mode)> Payments { get; } = [];
        public List<(string Reference, string? Mode)> Lookups { get; } = [];
        public Dictionary<string, int> Executions { get; } = [];
        public HashSet<string> Rejected { get; } = [];

        public Task<PayResult> PayAsync(string reference, decimal amount, string? mode, CancellationToken ct)
        {
            lock (_gate)
            {
                Payments.Add((reference, amount, mode));
                var step = Script.Count > 0 ? Script.Dequeue() : Treasury.Pay;
                switch (step)
                {
                    case Treasury.Pay:
                        Executions[reference] = Executions.GetValueOrDefault(reference) + 1;
                        return Task.FromResult(new PayResult(PayOutcome.Paid, "200"));
                    case Treasury.PaidNoResponse:
                        Executions[reference] = Executions.GetValueOrDefault(reference) + 1;
                        return Task.FromResult(new PayResult(PayOutcome.Unknown, "timeout"));
                    case Treasury.NoResponseNotPaid:
                        return Task.FromResult(new PayResult(PayOutcome.Unknown, "timeout"));
                    case Treasury.Transient:
                        return Task.FromResult(new PayResult(PayOutcome.TransientError, "503"));
                    default:
                        Rejected.Add(reference);
                        return Task.FromResult(new PayResult(PayOutcome.Rejected, "422"));
                }
            }
        }

        public Task<PaymentLookup> GetPaymentAsync(string reference, string? mode, CancellationToken ct)
        {
            lock (_gate)
            {
                Lookups.Add((reference, mode));
                if (LookupsWithoutResponse > 0)
                {
                    LookupsWithoutResponse--;
                    return Task.FromResult(new PaymentLookup(PaymentLookupOutcome.Unknown, 0, "timeout"));
                }

                if (Executions.TryGetValue(reference, out var executions))
                    return Task.FromResult(new PaymentLookup(PaymentLookupOutcome.Paid, executions, "PAID"));
                if (Rejected.Contains(reference))
                    return Task.FromResult(new PaymentLookup(PaymentLookupOutcome.Rejected, 0, "REJECTED"));
                return Task.FromResult(new PaymentLookup(PaymentLookupOutcome.NotFound, 0, "404"));
            }
        }
    }

    private readonly FakeTreasurer _treasurer = new();

    public override async Task InitializeAsync()
    {
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var supplierId = (await db.Users.SingleAsync(u => u.Provider == "S-001")).Id;

        db.Payers.Add(new Payer { Code = "P-001", LimitQuota = 50000m });
        // Vencen a 30 dias de la fecha valor 2026-03-02: tasa 9 %, comision 0,5 %.
        db.Invoices.AddRange(
            new Invoice { Payer = "P-001", SupplierId = supplierId, Code = "D-101", Amount = 1000.00m, DueDate = new(2026, 4, 1), Status = InvoiceStatus.AVAILABLE },
            new Invoice { Payer = "P-001", SupplierId = supplierId, Code = "D-102", Amount = 1006.00m, DueDate = new(2026, 4, 1), Status = InvoiceStatus.AVAILABLE });
        await db.SaveChangesAsync();

        await SignInAsync("proveedor1@demo.test");
    }

    [Fact]
    public async Task Ok_PaysNetOnce_ConsumesQuotaAndRecordsTimeline()
    {
        var negotiationId = await QuoteAndConfirmAsync();

        await RunUntilIdleAsync();

        var (reference, amount, mode) = Assert.Single(_treasurer.Payments);
        Assert.Equal(1980.92m, amount); // RN-07: el neto, no el valor de las facturas
        Assert.Null(mode);
        Assert.Empty(_treasurer.Lookups); // recien confirmada: no hace falta consultar antes del primer pago

        await WithDbAsync(async db =>
        {
            var negotiation = await db.Negotiations.AsNoTracking().Include(n => n.Events).SingleAsync(n => n.Id == negotiationId);
            Assert.Equal(NegotiationStatus.DISBURSED, negotiation.Status);
            Assert.Equal(reference, negotiation.DisbursementReference);

            var confirmCorrelation = negotiation.Events.Single(e => e.ToStatus == NegotiationStatus.CONFIRMED).CorrelationId;
            var workerEvents = negotiation.Events.OrderBy(e => e.Id).SkipWhile(e => e.ToStatus != NegotiationStatus.DISBURSING).ToList();
            Assert.Equal(
            [
                (NegotiationEventType.STATUS_CHANGED, (NegotiationStatus?)NegotiationStatus.CONFIRMED, NegotiationStatus.DISBURSING),
                (NegotiationEventType.PAYMENT_ATTEMPTED, NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSING),
                (NegotiationEventType.STATUS_CHANGED, NegotiationStatus.DISBURSING, NegotiationStatus.DISBURSED),
            ], workerEvents.Select(e => (e.EventType, e.FromStatus, e.ToStatus)));
            // RN-20: quien y correlacion; el proceso propaga la de la confirmacion.
            Assert.All(workerEvents, e => Assert.Equal(("SYSTEM", confirmCorrelation), (e.Actor, e.CorrelationId)));

            // RN-14: el cupo pasa de reservado a utilizado; las facturas quedan NEGOTIATED.
            var payer = await db.Payers.AsNoTracking().SingleAsync(p => p.Code == "P-001");
            Assert.Equal((0m, 2006.00m), (payer.ReservedQuota, payer.UsedQuota));
            Assert.All(await db.Invoices.AsNoTracking().ToListAsync(), i => Assert.Equal(InvoiceStatus.NEGOTIATED, i.Status));

            var consume = Assert.Single(await db.QuotaMovements.AsNoTracking().Where(m => m.MovementType == QuotaMovementType.CONSUME).ToListAsync());
            Assert.Equal((negotiationId, 2006.00m, "SYSTEM", confirmCorrelation),
                (consume.NegotiationId, consume.Amount, consume.Actor, consume.CorrelationId));

            var message = await db.OutboxMessages.AsNoTracking().SingleAsync();
            Assert.Equal(1, message.Attempts);
            Assert.NotNull(message.ProcessedAt);
            Assert.Null(message.LockedUntil);
        });
    }

    [Fact]
    public async Task TransientErrorsThenOk_RetriesWithSameReferenceAndDisburses()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.Transient);
        _treasurer.Script.Enqueue(Treasury.Transient);

        await RunUntilIdleAsync();

        Assert.Equal(3, _treasurer.Payments.Count);
        Assert.Single(_treasurer.Payments.Select(p => p.Reference).Distinct());
        Assert.Equal(1, _treasurer.Executions.Values.Single());
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
        await AssertEventCountAsync(negotiationId, NegotiationEventType.PAYMENT_ATTEMPTED, 3);
        await AssertEventCountAsync(negotiationId, NegotiationEventType.PAYMENT_TRANSIENT_ERROR, 2);
        await WithDbAsync(async db => Assert.Equal(3, (await db.OutboxMessages.AsNoTracking().SingleAsync()).Attempts));
    }

    [Fact]
    public async Task TransientErrorsExhausted_FailsAfterThreeAttemptsAndKeepsReservation()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        for (var i = 0; i < 5; i++)
            _treasurer.Script.Enqueue(Treasury.Transient);

        await RunUntilIdleAsync();

        Assert.Equal(3, _treasurer.Payments.Count); // RN-16: hasta 3 intentos por ciclo
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);
        await AssertReservationKeptAsync();
        await WithDbAsync(async db =>
        {
            var message = await db.OutboxMessages.AsNoTracking().SingleAsync();
            Assert.NotNull(message.ProcessedAt);
            Assert.Contains("Reintentos agotados", message.LastError);
        });
    }

    [Fact]
    public async Task PermanentRejection_FailsWithoutRetrying()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.Reject);

        await RunUntilIdleAsync();

        Assert.Single(_treasurer.Payments); // RN-16: un rechazo definitivo no se reintenta
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);
        await AssertReservationKeptAsync();
    }

    [Fact]
    public async Task OperatorRetryAfterRejection_ChecksStatusAndPaysOnceWithSameReference()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.Reject);
        await RunUntilIdleAsync();
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);

        // RF-09: el operador reintenta; el siguiente POST se paga.
        Assert.Equal(HttpStatusCode.Accepted, (await OperatorRetryAsync(negotiationId)).StatusCode);
        await RunUntilIdleAsync();

        // RN-15: misma referencia y un solo pago. Antes de pagar se consulto (REJECTED del ciclo anterior).
        Assert.Equal(2, _treasurer.Payments.Count);
        Assert.Single(_treasurer.Payments.Select(p => p.Reference).Distinct());
        Assert.Single(_treasurer.Lookups);
        Assert.Equal(1, _treasurer.Executions.Values.Single());
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
        await WithDbAsync(async db =>
        {
            var payer = await db.Payers.AsNoTracking().SingleAsync();
            Assert.Equal((0m, 2006.00m), (payer.ReservedQuota, payer.UsedQuota));
            Assert.Equal(2, await db.OutboxMessages.CountAsync(m => m.ProcessedAt != null));
        });
    }

    [Fact]
    public async Task OperatorRetryAfterExhaustedRetries_GetsANewCycleOfThreeAttempts()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        for (var i = 0; i < 6; i++)
            _treasurer.Script.Enqueue(Treasury.Transient);
        await RunUntilIdleAsync();
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);

        Assert.Equal(HttpStatusCode.Accepted, (await OperatorRetryAsync(negotiationId)).StatusCode);
        await RunUntilIdleAsync();

        // RN-16: hasta 3 intentos por ciclo; el reintento del operador abre un ciclo nuevo.
        Assert.Equal(6, _treasurer.Payments.Count);
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);
        await AssertReservationKeptAsync();
    }

    [Fact]
    public async Task OperatorRetryWhenTreasurerAlreadyPaid_DisbursesWithoutPayingAgain()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.Reject);
        await RunUntilIdleAsync();
        // Tesoreria registra un pago de la referencia aunque el proceso vio el rechazo (p. ej. conciliacion tardia).
        var reference = _treasurer.Payments.Single().Reference;
        _treasurer.Executions[reference] = 1;

        Assert.Equal(HttpStatusCode.Accepted, (await OperatorRetryAsync(negotiationId)).StatusCode);
        await RunUntilIdleAsync();

        // RN-15: la consulta encuentra el pago y no se envia otro POST.
        Assert.Single(_treasurer.Payments);
        Assert.Equal(1, _treasurer.Executions[reference]);
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
    }

    [Fact]
    public async Task PaidWithoutResponse_ChecksStatusBeforeRetryingAndPaysOnce()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.PaidNoResponse);

        await RunUntilIdleAsync();

        // RN-15 / RN-17: tras el resultado desconocido se consulta y no se vuelve a pagar.
        Assert.Single(_treasurer.Payments);
        Assert.Single(_treasurer.Lookups);
        Assert.Equal(1, _treasurer.Executions.Values.Single());
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
        await AssertEventCountAsync(negotiationId, NegotiationEventType.PAYMENT_RESULT_UNKNOWN, 1);
        await AssertEventCountAsync(negotiationId, NegotiationEventType.PAYMENT_STATUS_CHECKED, 1);
    }

    [Fact]
    public async Task UnknownResultAndStatusCheckWithoutResponse_StaysDisbursingUntilTreasurerAnswers()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.PaidNoResponse);
        _treasurer.LookupsWithoutResponse = 2;
        var processor = CreateProcessor();

        await processor.ProcessPendingAsync(CancellationToken.None); // POST sin respuesta
        await processor.ProcessPendingAsync(CancellationToken.None); // GET sin respuesta
        await processor.ProcessPendingAsync(CancellationToken.None); // GET sin respuesta

        // RN-17: nunca pasa a DISBURSEMENT_FAILED con un resultado desconocido, y no vuelve a pagar a ciegas.
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSING);
        Assert.Single(_treasurer.Payments);
        await AssertReservationKeptAsync();
        await WithDbAsync(async db =>
        {
            var message = await db.OutboxMessages.AsNoTracking().SingleAsync();
            Assert.Null(message.ProcessedAt);
            Assert.Null(message.LockedUntil);
            Assert.Equal(1, message.Attempts); // los GET no cuentan como intento
        });

        await processor.ProcessPendingAsync(CancellationToken.None); // GET responde PAID

        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
        Assert.Single(_treasurer.Payments);
    }

    [Fact]
    public async Task UnknownResultNotPaid_RetriesWithSameReferenceAfterStatusCheck()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.NoResponseNotPaid);

        await RunUntilIdleAsync();

        Assert.Equal(2, _treasurer.Payments.Count);
        Assert.Single(_treasurer.Payments.Select(p => p.Reference).Distinct());
        Assert.Single(_treasurer.Lookups);
        Assert.Equal(1, _treasurer.Executions.Values.Single());
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
    }

    [Fact]
    public async Task UnknownOnLastAttemptThenNotFound_FailsWithKnownResult()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        _treasurer.Script.Enqueue(Treasury.Transient);
        _treasurer.Script.Enqueue(Treasury.Transient);
        _treasurer.Script.Enqueue(Treasury.NoResponseNotPaid);

        await RunUntilIdleAsync();

        // El tercer intento quedo desconocido; solo cuando tesoreria confirma que no pago pasa a fallido.
        Assert.Equal(3, _treasurer.Payments.Count);
        Assert.Equal(3, _treasurer.Lookups.Count);
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSEMENT_FAILED);
        await AssertReservationKeptAsync();
    }

    [Fact]
    public async Task DuplicateMessagesProcessedInParallel_PayOnce()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        await WithDbAsync(async db =>
        {
            var original = await db.OutboxMessages.AsNoTracking().SingleAsync();
            db.OutboxMessages.Add(new OutboxMessage
            {
                MessageType = OutboxMessageType.DISBURSE_NEGOTIATION,
                NegotiationId = negotiationId,
                CorrelationId = original.CorrelationId,
            });
            await db.SaveChangesAsync();
        });

        // Cada procesador toma un mensaje distinto (lote de 1) y corren a la vez.
        var first = CreateProcessor(batchSize: 1);
        var second = CreateProcessor(batchSize: 1);
        await Task.WhenAll(first.ProcessPendingAsync(CancellationToken.None), second.ProcessPendingAsync(CancellationToken.None));
        await RunUntilIdleAsync();

        Assert.Single(_treasurer.Payments); // RN-15
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
        await WithDbAsync(async db =>
        {
            var messages = await db.OutboxMessages.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
            Assert.All(messages, m => Assert.NotNull(m.ProcessedAt));
            Assert.StartsWith("Sin efectos", messages[1].LastError);
            var payer = await db.Payers.AsNoTracking().SingleAsync();
            Assert.Equal((0m, 2006.00m), (payer.ReservedQuota, payer.UsedQuota));
        });
    }

    [Fact]
    public async Task MessageAfterDisbursed_IsProcessedWithoutEffects()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        await RunUntilIdleAsync();
        await WithDbAsync(async db =>
        {
            db.OutboxMessages.Add(new OutboxMessage
            {
                MessageType = OutboxMessageType.DISBURSE_NEGOTIATION, NegotiationId = negotiationId, CorrelationId = "repetido",
            });
            await db.SaveChangesAsync();
        });

        await RunUntilIdleAsync();

        Assert.Single(_treasurer.Payments);
        await WithDbAsync(async db =>
        {
            var repeated = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.CorrelationId == "repetido");
            Assert.NotNull(repeated.ProcessedAt);
            Assert.Contains("DISBURSED", repeated.LastError);
            Assert.Equal(0, repeated.Attempts);
        });
    }

    [Fact]
    public async Task MessageForQuotedNegotiation_IsProcessedWithoutEffects()
    {
        var negotiationId = await QuoteAsync();
        await WithDbAsync(async db =>
        {
            db.OutboxMessages.Add(new OutboxMessage
            {
                MessageType = OutboxMessageType.DISBURSE_NEGOTIATION, NegotiationId = negotiationId, CorrelationId = "c",
            });
            await db.SaveChangesAsync();
        });

        await RunUntilIdleAsync();

        Assert.Empty(_treasurer.Payments);
        Assert.Empty(_treasurer.Lookups);
        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
        await WithDbAsync(async db => Assert.NotNull((await db.OutboxMessages.AsNoTracking().SingleAsync()).ProcessedAt));
    }

    [Fact]
    public async Task MessageLockedByAnotherProcess_IsNotTakenUntilLockExpires()
    {
        var negotiationId = await QuoteAndConfirmAsync();
        await SetLockedUntilAsync(DateTimeOffset.UtcNow.AddMinutes(5));

        Assert.Equal(0, await CreateProcessor().ProcessPendingAsync(CancellationToken.None));
        Assert.Empty(_treasurer.Payments);

        await SetLockedUntilAsync(DateTimeOffset.UtcNow.AddSeconds(-1));
        await RunUntilIdleAsync();

        Assert.Single(_treasurer.Payments);
        await AssertStatusAsync(negotiationId, NegotiationStatus.DISBURSED);
    }

    [Fact]
    public async Task TreasurerModeHeader_IsStoredWithMessageAndForwarded()
    {
        var negotiationId = await QuoteAsync();
        var response = await ConfirmAsync(negotiationId, "timeout_after_success");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        _treasurer.Script.Enqueue(Treasury.PaidNoResponse);

        await RunUntilIdleAsync();

        await WithDbAsync(async db =>
            Assert.Equal("TIMEOUT_AFTER_SUCCESS", (await db.OutboxMessages.AsNoTracking().SingleAsync()).TreasurerMode));
        Assert.Equal("TIMEOUT_AFTER_SUCCESS", Assert.Single(_treasurer.Payments).Mode);
        Assert.Equal("TIMEOUT_AFTER_SUCCESS", Assert.Single(_treasurer.Lookups).Mode);
    }

    [Fact]
    public async Task InvalidTreasurerModeHeader_Returns400AndConfirmsNothing()
    {
        var negotiationId = await QuoteAsync();

        var response = await ConfirmAsync(negotiationId, "BROKEN");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidTreasurerMode", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.Code);
        await AssertStatusAsync(negotiationId, NegotiationStatus.QUOTED);
        await WithDbAsync(async db => Assert.Empty(await db.OutboxMessages.ToListAsync()));
    }

    private DisbursementProcessor CreateProcessor(int batchSize = 10) =>
        ActivatorUtilities.CreateInstance<DisbursementProcessor>(Factory.Services, _treasurer,
            Options.Create(new DisbursementOptions
            {
                RetryBaseDelay = TimeSpan.Zero,
                StatusCheckDelay = TimeSpan.Zero,
                BatchSize = batchSize,
            }));

    /// <summary>Procesa hasta que no quedan mensajes listos (con tope, por si algo quedara en un ciclo).</summary>
    private async Task RunUntilIdleAsync()
    {
        var processor = CreateProcessor();
        for (var i = 0; i < 20; i++)
        {
            if (await processor.ProcessPendingAsync(CancellationToken.None) == 0)
                return;
        }

        Assert.Fail("El procesador no termino de atender la cola");
    }

    private async Task<long> QuoteAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/quote_invoices")
        {
            Content = JsonContent.Create(new { invoices = new[] { "D-101", "D-102" } }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!.NegotiationId!.Value;
    }

    private async Task<HttpResponseMessage> ConfirmAsync(long negotiationId, string? treasurerMode = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/confirm_quote") { Content = JsonContent.Create(new { negotiationId }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (treasurerMode is not null)
            request.Headers.Add(TreasurerModes.HeaderName, treasurerMode);
        return await Client.SendAsync(request);
    }

    private async Task<long> QuoteAndConfirmAsync()
    {
        var negotiationId = await QuoteAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await ConfirmAsync(negotiationId)).StatusCode);
        return negotiationId;
    }

    /// <summary>RF-09: reintento del operador. Deja la sesion como operador.</summary>
    private async Task<HttpResponseMessage> OperatorRetryAsync(long negotiationId)
    {
        await SignInAsync("operador@demo.test");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/negotiations/{negotiationId}/retry");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await Client.SendAsync(request);
    }

    private async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        using var scope = Factory.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task AssertStatusAsync(long negotiationId, NegotiationStatus expected) =>
        WithDbAsync(async db => Assert.Equal(expected,
            (await db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiationId)).Status));

    private Task AssertEventCountAsync(long negotiationId, NegotiationEventType type, int expected) =>
        WithDbAsync(async db => Assert.Equal(expected,
            await db.NegotiationEvents.CountAsync(e => e.NegotiationId == negotiationId && e.EventType == type)));

    /// <summary>RN-14: en DISBURSING y DISBURSEMENT_FAILED el cupo y las facturas siguen reservados.</summary>
    private Task AssertReservationKeptAsync() =>
        WithDbAsync(async db =>
        {
            var payer = await db.Payers.AsNoTracking().SingleAsync();
            Assert.Equal((2006.00m, 0m), (payer.ReservedQuota, payer.UsedQuota));
            Assert.All(await db.Invoices.AsNoTracking().ToListAsync(), i => Assert.Equal(InvoiceStatus.NEGOTIATED, i.Status));
            Assert.Empty(await db.QuotaMovements.Where(m => m.MovementType != QuotaMovementType.RESERVE).ToListAsync());
        });

    private Task SetLockedUntilAsync(DateTimeOffset until) =>
        WithDbAsync(db => db.OutboxMessages.ExecuteUpdateAsync(s =>
            s.SetProperty(m => m.LockedUntil, until.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'"))));
}
