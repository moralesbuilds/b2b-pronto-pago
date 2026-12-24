using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ProntoPago.Backend.Contracts;
using ProntoPago.Backend.Data;

namespace ProntoPago.Backend.Services;

/// <summary>
/// Resultado de la operacion concreta que envuelve <see cref="IdempotencyService"/>: codigo HTTP y cuerpo a serializar como JSON.
/// </summary>
public record IdempotentResult(int StatusCode, object? Body = null)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;
}

/// <summary>
/// RN-18 / RN-15: ejecuta una escritura como maximo una vez por (Idempotency-Key, usuario).
/// <para>
/// Flujo: válida la cabecera, abre una transaccion, reserva la clave con INSERT ... ON CONFLICT DO NOTHING,
/// crea un savepoint, ejecuta la operacion y guarda su respuesta en la misma transaccion.
/// Una solicitud paralela con la misma clave queda bloqueada en el INSERT hasta que la primera confirma,
/// y luego recibe la respuesta guardada sin ejecutar la operacion.
/// </para>
/// <list type="bullet">
/// <item>Respuesta 2xx: se confirman los cambios de la operacion y el registro.</item>
/// <item>Respuesta de error (4xx/5xx): se deshacen los cambios hasta el savepoint y se confirma solo el registro;
/// repetir la clave devuelve el mismo error.</item>
/// <item>Excepcion: se deshace toda la transaccion (también el registro), para que el cliente pueda reintentar con la misma clave.</item>
/// </list>
/// Un registro con mas de <see cref="RetentionPeriod"/> se borra al volver a usar su clave, que queda libre para una ejecucion nueva.
/// </summary>
public class IdempotencyService(AppDbContext db)
{
    public const string HeaderName = "Idempotency-Key";

    /// <summary>
    /// Cabecera que marca una respuesta devuelta desde un registro guardado en lugar de una ejecucion nueva.
    /// </summary>
    public const string ReplayedHeaderName = "Idempotent-Replayed";

    /// <summary>
    /// RN-18: vigencia de una clave. Pasado este tiempo, repetirla ejecuta la operacion de nuevo.
    /// </summary>
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromHours(24);

    private const string OperationSavepoint = "idempotent_operation";

    /// <param name="request">Solicitud HTTP: de ella se toman la cabecera, el metodo y la ruta.</param>
    /// <param name="userId">Usuario autenticado (Users.Id). La clave es unica por usuario.</param>
    /// <param name="operation">Escritura concreta. Debe usar el mismo <see cref="AppDbContext"/> (scoped) para quedar dentro de la transaccion.</param>
    /// <param name="requestContent">Contenido que identifica la solicitud ademas del metodo y la ruta (p. ej. "negotiationId=5").
    /// Con la misma clave y otro contenido se responde 422 <c>IdempotencyKeyReused</c>. Nulo: solo se comparan metodo y ruta.</param>
    public async Task<IResult> ExecuteAsync(
        HttpRequest request, long userId, Func<CancellationToken, Task<IdempotentResult>> operation, CancellationToken ct,
        string? requestContent = null)
    {
        if (!TryReadKey(request, out var key, out var invalidKey))
            return invalidKey;

        var requestPath = requestContent is null
            ? $"{request.Method} {request.Path}"
            : $"{request.Method} {request.Path} {requestContent}";

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Borra el registro vencido de esta clave. Se compara con now() de la base, el mismo reloj que llena CreatedAt.
        // Si dos solicitudes llegan a la vez con una clave vencida, la segunda espera el bloqueo de la fila,
        // no encuentra nada que borrar y en el INSERT choca con el registro nuevo de la primera.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "IdempotencyRecords"
            WHERE "Key" = {key} AND "UserId" = {userId} AND "CreatedAt" < now() - {RetentionPeriod}
            """, ct);

        // Reserva la clave. StatusCode y ResponseBody quedan provisionales hasta conocer la respuesta;
        // nadie los ve porque el registro solo es visible cuando la transaccion confirma.
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "IdempotencyRecords" ("Key", "UserId", "RequestPath", "StatusCode", "ResponseBody")
            VALUES ({key}, {userId}, {requestPath}, 0, '')
            ON CONFLICT ("Key", "UserId") DO NOTHING
            """, ct);

        if (inserted == 0)
        {
            var existing = await db.IdempotencyRecords.AsNoTracking()
                .SingleAsync(r => r.Key == key && r.UserId == userId, ct);
            await transaction.RollbackAsync(ct);

            if (existing.RequestPath != requestPath)
                return Results.Json(
                    new ErrorResponse("IdempotencyKeyReused", "La Idempotency-Key ya se uso con una solicitud diferente"),
                    statusCode: StatusCodes.Status422UnprocessableEntity);

            request.HttpContext.Response.Headers[ReplayedHeaderName] = "true";
            return ToResult(existing.StatusCode, existing.ResponseBody);
        }

        await transaction.CreateSavepointAsync(OperationSavepoint, ct);

        IdempotentResult result;
        try
        {
            result = await operation(ct);
        }
        catch
        {
            // Al salir, el using descarta la transaccion completa: no queda registro y la clave se puede reintentar.
            db.ChangeTracker.Clear();
            throw;
        }

        if (!result.IsSuccess)
        {
            await transaction.RollbackToSavepointAsync(OperationSavepoint, ct);
            // Lo que la operacion dejo en memoria ya no existe en la base de datos.
            db.ChangeTracker.Clear();
        }

        var body = result.Body is null ? string.Empty : JsonSerializer.Serialize(result.Body, JsonSerializerOptions.Web);

        await db.IdempotencyRecords
            .Where(ir => ir.Key == key && ir.UserId == userId)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(ir => ir.StatusCode, result.StatusCode)
                .SetProperty(ir => ir.ResponseBody, body), ct);

        await transaction.CommitAsync(ct);

        return ToResult(result.StatusCode, body);
    }

    private static bool TryReadKey(HttpRequest request, out Guid key, out IResult error)
    {
        key = Guid.Empty;
        error = Results.Empty;

        var values = request.Headers[HeaderName];
        if (values.Count == 0 || string.IsNullOrWhiteSpace(values[0]))
        {
            error = BadRequest("MissingIdempotencyKey", $"La cabecera {HeaderName} es obligatoria");
            return false;
        }

        if (values.Count > 1 || !Guid.TryParse(values[0], out key))
        {
            error = BadRequest("InvalidIdempotencyKey", $"La cabecera {HeaderName} debe ser un UUID");
            return false;
        }

        return true;
    }

    private static IResult BadRequest(string code, string message) =>
        Results.Json(new ErrorResponse(code, message), statusCode: StatusCodes.Status400BadRequest);

    /// <summary>
    /// Ejecucion nueva y repeticion responden con el mismo texto JSON, byte a byte.
    /// </summary>
    private static IResult ToResult(int statusCode, string body) =>
        body.Length == 0
            ? Results.StatusCode(statusCode)
            : Results.Content(body, "application/json", Encoding.UTF8, statusCode);
}
