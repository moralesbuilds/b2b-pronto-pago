using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using ProntoPago.Backend.Workers;

namespace ProntoPago.Backend.Tests.Unit.Workers;

/// <summary>
/// RN-16 / RN-17: como se interpreta cada respuesta de tesoreria. Un rechazo definitivo no se reintenta; un error
/// temporal si; sin respuesta (o con una respuesta ambigua) el resultado es desconocido.
/// </summary>
public class TreasurerClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return await respond(request);
        }
    }

    private static (TreasurerClient Client, StubHandler Handler) Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond,
        TimeSpan? timeout = null)
    {
        var handler = new StubHandler(respond);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://treasurer.test/"), Timeout = timeout ?? TimeSpan.FromSeconds(5) };
        return (new TreasurerClient(http, NullLogger<TreasurerClient>.Instance), handler);
    }

    private static Func<HttpRequestMessage, Task<HttpResponseMessage>> Respond(HttpStatusCode status, string? json = null) =>
        _ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(json ?? "{}", Encoding.UTF8, "application/json"),
        });

    [Theory]
    [InlineData(HttpStatusCode.OK, PayOutcome.Paid)]
    [InlineData(HttpStatusCode.UnprocessableEntity, PayOutcome.Rejected)]
    [InlineData(HttpStatusCode.BadRequest, PayOutcome.Rejected)]
    [InlineData(HttpStatusCode.ServiceUnavailable, PayOutcome.TransientError)]
    [InlineData(HttpStatusCode.TooManyRequests, PayOutcome.TransientError)]
    [InlineData(HttpStatusCode.InternalServerError, PayOutcome.Unknown)]
    [InlineData(HttpStatusCode.GatewayTimeout, PayOutcome.Unknown)]
    public async Task Pay_MapsStatusCode(HttpStatusCode status, PayOutcome expected)
    {
        var (client, _) = Create(Respond(status));

        var result = await client.PayAsync("NEG-1-x", 10m, null, CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task Pay_SendsReferenceAmountAndMode()
    {
        var (client, handler) = Create(Respond(HttpStatusCode.OK));

        await client.PayAsync("NEG-7-abc", 1980.92m, "TRANSIENT_ERROR", CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://treasurer.test/pay", request.RequestUri!.ToString());
        Assert.Equal("TRANSIENT_ERROR", request.Headers.GetValues(TreasurerModes.HeaderName).Single());
        Assert.Contains("\"reference\":\"NEG-7-abc\"", handler.Bodies[0]);
        Assert.Contains("\"amount\":1980.92", handler.Bodies[0]);
    }

    [Fact]
    public async Task Pay_WithoutMode_DoesNotSendHeader()
    {
        var (client, handler) = Create(Respond(HttpStatusCode.OK));

        await client.PayAsync("NEG-7-abc", 1m, null, CancellationToken.None);

        Assert.False(handler.Requests.Single().Headers.Contains(TreasurerModes.HeaderName));
    }

    [Fact]
    public async Task Pay_ConnectionDropped_IsUnknown()
    {
        var (client, _) = Create(_ => throw new HttpRequestException("connection reset"));

        var result = await client.PayAsync("NEG-1-x", 10m, null, CancellationToken.None);

        Assert.Equal(PayOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Pay_Timeout_IsUnknown()
    {
        var (client, _) = Create(async r =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }, timeout: TimeSpan.FromMilliseconds(50));

        var result = await client.PayAsync("NEG-1-x", 10m, null, CancellationToken.None);

        Assert.Equal(PayOutcome.Unknown, result.Outcome);
    }

    [Fact]
    public async Task Pay_ProcessCancelled_Propagates()
    {
        var (client, _) = Create(async r =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.PayAsync("NEG-1-x", 10m, null, cts.Token));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"reference":"R","status":"PAID","executions":1,"totalPaid":10}""", PaymentLookupOutcome.Paid, 1)]
    [InlineData(HttpStatusCode.OK, """{"reference":"R","status":"PAID","executions":2,"totalPaid":20}""", PaymentLookupOutcome.Paid, 2)]
    [InlineData(HttpStatusCode.OK, """{"reference":"R","status":"REJECTED","executions":0,"totalPaid":0}""", PaymentLookupOutcome.Rejected, 0)]
    [InlineData(HttpStatusCode.NotFound, """{"code":"PaymentNotFound"}""", PaymentLookupOutcome.NotFound, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{}", PaymentLookupOutcome.Unknown, 0)]
    [InlineData(HttpStatusCode.OK, "no es json", PaymentLookupOutcome.Unknown, 0)]
    public async Task GetPayment_MapsResponse(HttpStatusCode status, string body, PaymentLookupOutcome expected, int executions)
    {
        var (client, handler) = Create(Respond(status, body));

        var result = await client.GetPaymentAsync("NEG-1-x", "OK", CancellationToken.None);

        Assert.Equal((expected, executions), (result.Outcome, result.Executions));
        var request = handler.Requests.Single();
        Assert.Equal("http://treasurer.test/pay/NEG-1-x", request.RequestUri!.ToString());
        Assert.Equal("OK", request.Headers.GetValues(TreasurerModes.HeaderName).Single());
    }

    [Fact]
    public async Task GetPayment_NoResponse_IsUnknown()
    {
        var (client, _) = Create(_ => throw new HttpRequestException("refused"));

        var result = await client.GetPaymentAsync("NEG-1-x", null, CancellationToken.None);

        Assert.Equal(PaymentLookupOutcome.Unknown, result.Outcome);
    }

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("", true, null)]
    [InlineData("  ", true, null)]
    [InlineData("OK", true, "OK")]
    [InlineData("timeout_after_success", true, "TIMEOUT_AFTER_SUCCESS")]
    [InlineData(" PERMANENT_REJECTION ", true, "PERMANENT_REJECTION")]
    [InlineData("BROKEN", false, null)]
    public void TreasurerModes_Parse(string? header, bool valid, string? expected)
    {
        var values = header is null ? StringValues.Empty : new StringValues(header);

        Assert.Equal(valid, TreasurerModes.TryParse(values, out var mode));
        Assert.Equal(expected, mode);
    }

    [Fact]
    public void TreasurerModes_RepeatedHeader_IsInvalid() =>
        Assert.False(TreasurerModes.TryParse(new StringValues(["OK", "OK"]), out _));

    [Fact]
    public void RetryDelay_GrowsByFactor()
    {
        var options = new DisbursementOptions { RetryBaseDelay = TimeSpan.FromSeconds(2), RetryBackoffFactor = 2 };

        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8)],
            new[] { 1, 2, 3 }.Select(options.RetryDelayFor));
    }

    [Fact]
    public void LockDuration_MustCoverStatusCheckAndPayment()
    {
        Assert.True(new DisbursementOptions().IsLockLongEnough());
        Assert.False(new DisbursementOptions { RequestTimeout = TimeSpan.FromSeconds(30), LockDuration = TimeSpan.FromSeconds(60) }
            .IsLockLongEnough());
    }
}
