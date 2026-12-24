using Microsoft.Extensions.Options;

namespace ProntoPago.Backend.Workers;

/// <summary>
/// RF-10: proceso en segundo plano que atiende la cola de desembolsos con <see cref="DisbursementProcessor"/>.
/// Si una vuelta tomo mensajes, sigue de inmediato; si no, espera <see cref="DisbursementOptions.PollInterval"/>.
/// Varias instancias del backend pueden correrlo a la vez: SKIP LOCKED y la reserva de cada mensaje evitan que dos
/// procesen el mismo.
/// </summary>
public class DisbursementWorker(
    IServiceScopeFactory scopes, IOptions<DisbursementOptions> options, ILogger<DisbursementWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Worker de desembolsos desactivado (Disbursement:Enabled=false)");
            return;
        }

        logger.LogInformation("Worker de desembolsos iniciado contra {TreasurerUrl}", options.Value.TreasurerUrl);

        while (!stoppingToken.IsCancellationRequested)
        {
            var claimed = 0;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<DisbursementProcessor>();
                claimed = await processor.ProcessPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Por ejemplo, la base no responde al tomar mensajes. Se reintenta en la siguiente vuelta.
                logger.LogError(ex, "Fallo una vuelta del worker de desembolsos");
            }

            if (claimed > 0)
                continue;

            try
            {
                await Task.Delay(options.Value.PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
