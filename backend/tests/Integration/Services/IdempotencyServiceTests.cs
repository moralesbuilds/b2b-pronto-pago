using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;
using ProntoPago.Backend.Entities;
using ProntoPago.Backend.Services;

namespace ProntoPago.Backend.Tests.Integration.Services;

/// <summary>
/// RN-18 / RN-15: pruebas del servicio de idempotencia.
/// Usan el PostgreSQL del contenedor porque el servicio depende de ON CONFLICT, savepoints y bloqueos reales.
/// La operacion de prueba inserta un pagador para comprobar si sus cambios se confirmaron o se deshicieron.
/// </summary>
public class IdempotencyServiceTests(ProntoPagoWebApplicationFactory factory) : BaseIntegrationTests(factory)
{
    private const string Path = "/negotiations";

    private long _userId;
    private long _otherUserId;

    public override async Task InitializeAsync()
    {
        await Factory.ResetDatabaseAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = await db.Users.OrderBy(u => u.Id).Select(u => u.Id).Take(2).ToListAsync();
        _userId = users[0];
        _otherUserId = users[1];
    }

    [Fact]
    public async Task ExecuteAsync_WithoutHeader_Returns400AndDoesNotRunOperation()
    {
        var calls = 0;

        var result = await ExecuteAsync(key: null, _userId, CountingOperation(() => calls++));

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result));
        Assert.Equal("MissingIdempotencyKey", ErrorOf(result).Code);
        Assert.Equal(0, calls);
        Assert.Equal(0, await CountRecordsAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-es-un-uuid")]
    public async Task ExecuteAsync_WithBlankOrInvalidHeader_Returns400(string key)
    {
        var result = await ExecuteAsync(key, _userId, CountingOperation(() => { }));

        Assert.Equal(StatusCodes.Status400BadRequest, StatusOf(result));
        Assert.Contains(ErrorOf(result).Code, new[] { "MissingIdempotencyKey", "InvalidIdempotencyKey" });
        Assert.Equal(0, await CountRecordsAsync());
    }

    [Fact]
    public async Task ExecuteAsync_FirstRequest_RunsOperationAndStoresResponse()
    {
        var key = Guid.NewGuid();

        var result = await ExecuteAsync(key.ToString(), _userId, InsertPayerOperation("P-901", StatusCodes.Status201Created));

        Assert.Equal(StatusCodes.Status201Created, StatusOf(result));
        Assert.Equal("""{"payer":"P-901"}""", BodyOf(result));
        Assert.True(await PayerExistsAsync("P-901"));

        var record = await FindRecordAsync(key, _userId);
        Assert.NotNull(record);
        Assert.Equal($"POST {Path}", record.RequestPath);
        Assert.Equal(StatusCodes.Status201Created, record.StatusCode);
        Assert.Equal("""{"payer":"P-901"}""", record.ResponseBody);
    }

    [Fact]
    public async Task ExecuteAsync_SameKeySameRequest_ReturnsStoredResponseWithoutRunningAgain()
    {
        var key = Guid.NewGuid().ToString();
        var calls = 0;
        var operation = CountingOperation(() => calls++, StatusCodes.Status201Created);

        var first = await ExecuteAsync(key, _userId, operation);
        var (second, context) = await ExecuteWithContextAsync(key, _userId, operation);

        Assert.Equal(1, calls);
        Assert.Equal(StatusOf(first), StatusOf(second));
        Assert.Equal(BodyOf(first), BodyOf(second));
        Assert.Equal("true", context.Response.Headers[IdempotencyService.ReplayedHeaderName]);
    }

    [Fact]
    public async Task ExecuteAsync_SameKeyDifferentRequest_Returns422()
    {
        var key = Guid.NewGuid().ToString();
        var calls = 0;

        await ExecuteAsync(key, _userId, CountingOperation(() => calls++));
        var result = await ExecuteAsync(key, _userId, CountingOperation(() => calls++), path: "/negotiations/1/cancel");

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, StatusOf(result));
        Assert.Equal("IdempotencyKeyReused", ErrorOf(result).Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExecuteAsync_SameKeyDifferentUser_RunsIndependently()
    {
        var key = Guid.NewGuid();
        var calls = 0;
        var operation = CountingOperation(() => calls++);

        await ExecuteAsync(key.ToString(), _userId, operation);
        var result = await ExecuteAsync(key.ToString(), _otherUserId, operation);

        Assert.Equal(StatusCodes.Status200OK, StatusOf(result));
        Assert.Equal(2, calls);
        Assert.NotNull(await FindRecordAsync(key, _userId));
        Assert.NotNull(await FindRecordAsync(key, _otherUserId));
    }

    [Fact]
    public async Task ExecuteAsync_OperationReturnsError_RollsBackToSavepointAndStoresError()
    {
        var key = Guid.NewGuid();
        var calls = 0;
        Func<AppDbContext, CancellationToken, Task<IdempotentResult>> operation = async (db, ct) =>
        {
            calls++;
            db.Payers.Add(new Payer { Code = "P-902", LimitQuota = 1000m });
            await db.SaveChangesAsync(ct);
            return new IdempotentResult(StatusCodes.Status409Conflict, new ErrorResponse("QuotaExceeded", "Sin cupo"));
        };

        var first = await ExecuteAsync(key.ToString(), _userId, operation);
        var second = await ExecuteAsync(key.ToString(), _userId, operation);

        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(first));
        Assert.False(await PayerExistsAsync("P-902"));

        var record = await FindRecordAsync(key, _userId);
        Assert.NotNull(record);
        Assert.Equal(StatusCodes.Status409Conflict, record.StatusCode);

        // La repeticion devuelve el mismo error sin volver a ejecutar la operacion.
        Assert.Equal(1, calls);
        Assert.Equal(StatusCodes.Status409Conflict, StatusOf(second));
        Assert.Equal(BodyOf(first), BodyOf(second));
    }

    [Fact]
    public async Task ExecuteAsync_OperationThrows_RollsBackEverythingAndAllowsRetry()
    {
        var key = Guid.NewGuid();
        Func<AppDbContext, CancellationToken, Task<IdempotentResult>> failing = async (db, ct) =>
        {
            db.Payers.Add(new Payer { Code = "P-903", LimitQuota = 1000m });
            await db.SaveChangesAsync(ct);
            throw new InvalidOperationException("fallo inesperado");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecuteAsync(key.ToString(), _userId, failing));

        Assert.False(await PayerExistsAsync("P-903"));
        Assert.Null(await FindRecordAsync(key, _userId));

        // Sin registro guardado, el reintento con la misma clave se ejecuta normalmente.
        var retry = await ExecuteAsync(key.ToString(), _userId, InsertPayerOperation("P-903", StatusCodes.Status201Created));

        Assert.Equal(StatusCodes.Status201Created, StatusOf(retry));
        Assert.True(await PayerExistsAsync("P-903"));
    }

    [Fact]
    public async Task ExecuteAsync_KeyOlderThanRetention_DeletesRecordAndRunsAgain()
    {
        var key = Guid.NewGuid();
        await InsertRecordAsync(key, _userId, createdAgo: TimeSpan.FromHours(25), path: "/otra-ruta");

        var result = await ExecuteAsync(key.ToString(), _userId, InsertPayerOperation("P-905", StatusCodes.Status201Created));

        Assert.Equal(StatusCodes.Status201Created, StatusOf(result));
        Assert.True(await PayerExistsAsync("P-905"));

        var record = await FindRecordAsync(key, _userId);
        Assert.NotNull(record);
        Assert.Equal($"POST {Path}", record.RequestPath);
        Assert.Equal("""{"payer":"P-905"}""", record.ResponseBody);
        Assert.True(record.CreatedAt > DateTimeOffset.UtcNow.AddHours(-1));
    }

    [Fact]
    public async Task ExecuteAsync_KeyWithinRetention_ReturnsStoredResponse()
    {
        var key = Guid.NewGuid();
        await InsertRecordAsync(key, _userId, createdAgo: TimeSpan.FromHours(23), path: Path);
        var calls = 0;

        var result = await ExecuteAsync(key.ToString(), _userId, CountingOperation(() => calls++));

        Assert.Equal(0, calls);
        Assert.Equal(StatusCodes.Status201Created, StatusOf(result));
        Assert.Equal("""{"stored":true}""", BodyOf(result));
    }

    [Fact]
    public async Task ExecuteAsync_ExpiredKeyOfAnotherUser_IsNotDeleted()
    {
        var key = Guid.NewGuid();
        await InsertRecordAsync(key, _otherUserId, createdAgo: TimeSpan.FromHours(25), path: Path);

        await ExecuteAsync(key.ToString(), _userId, CountingOperation(() => { }));

        Assert.NotNull(await FindRecordAsync(key, _otherUserId));
    }

    [Fact]
    public async Task ExecuteAsync_ParallelRequestsWithSameKey_RunOperationOnce()
    {
        var key = Guid.NewGuid().ToString();
        var calls = 0;
        Func<AppDbContext, CancellationToken, Task<IdempotentResult>> operation = async (db, ct) =>
        {
            Interlocked.Increment(ref calls);
            // Mantiene la transaccion abierta para que las demas solicitudes lleguen mientras corre.
            await Task.Delay(300, ct);
            db.Payers.Add(new Payer { Code = "P-904", LimitQuota = 1000m });
            await db.SaveChangesAsync(ct);
            return new IdempotentResult(StatusCodes.Status201Created, new { Payer = "P-904" });
        };

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ExecuteAsync(key, _userId, operation)));

        Assert.Equal(1, calls);
        Assert.All(results, r => Assert.Equal(StatusCodes.Status201Created, StatusOf(r)));
        Assert.All(results, r => Assert.Equal("""{"payer":"P-904"}""", BodyOf(r)));
        Assert.Equal(1, await CountRecordsAsync());
    }

    // ---- Utilidades ----

    private static Func<AppDbContext, CancellationToken, Task<IdempotentResult>> CountingOperation(
        Action onCall, int statusCode = StatusCodes.Status200OK) =>
        (_, _) =>
        {
            onCall();
            return Task.FromResult(new IdempotentResult(statusCode, new { Ok = true }));
        };

    private static Func<AppDbContext, CancellationToken, Task<IdempotentResult>> InsertPayerOperation(string code, int statusCode) =>
        async (db, ct) =>
        {
            db.Payers.Add(new Payer { Code = code, LimitQuota = 1000m });
            await db.SaveChangesAsync(ct);
            return new IdempotentResult(statusCode, new { Payer = code });
        };

    private async Task<IResult> ExecuteAsync(
        string? key, long userId, Func<AppDbContext, CancellationToken, Task<IdempotentResult>> operation, string path = Path) =>
        (await ExecuteWithContextAsync(key, userId, operation, path)).Result;

    /// <summary>
    /// Cada llamada usa su propio scope, como una solicitud HTTP distinta (DbContext y conexion propios).
    /// </summary>
    private async Task<(IResult Result, HttpContext Context)> ExecuteWithContextAsync(
        string? key, long userId, Func<AppDbContext, CancellationToken, Task<IdempotentResult>> operation, string path = Path)
    {
        using var scope = Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IdempotencyService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = path;
        if (key is not null)
            context.Request.Headers[IdempotencyService.HeaderName] = key;

        var result = await service.ExecuteAsync(context.Request, userId, ct => operation(db, ct), CancellationToken.None);
        return (result, context);
    }

    private static int? StatusOf(IResult result) =>
        Assert.IsType<IStatusCodeHttpResult>(result, exactMatch: false).StatusCode;

    private static string? BodyOf(IResult result) =>
        Assert.IsType<ContentHttpResult>(result).ResponseContent;

    private static ErrorResponse ErrorOf(IResult result) =>
        Assert.IsType<IValueHttpResult<ErrorResponse>>(result, exactMatch: false).Value!;

    private async Task<IdempotencyRecord?> FindRecordAsync(Guid key, long userId)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(r => r.Key == key && r.UserId == userId);
    }

    /// <summary>
    /// Guarda un registro con una antiguedad dada, como si la solicitud original hubiera llegado hace ese tiempo.
    /// </summary>
    private async Task InsertRecordAsync(Guid key, long userId, TimeSpan createdAgo, string path)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            Key = key,
            UserId = userId,
            RequestPath = $"POST {path}",
            StatusCode = StatusCodes.Status201Created,
            ResponseBody = """{"stored":true}""",
            CreatedAt = DateTimeOffset.UtcNow - createdAgo,
        });
        await db.SaveChangesAsync();
    }

    private async Task<int> CountRecordsAsync()
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.IdempotencyRecords.CountAsync();
    }

    private async Task<bool> PayerExistsAsync(string code)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Payers.AnyAsync(p => p.Code == code);
    }
}
