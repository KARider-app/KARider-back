using KARider.Application.Common;
using KARider.Application.Features.Viajes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KARider.Infrastructure.Jobs;

/// <summary>
/// HU-25: cada <see cref="CierreViajesOptions.MinutosEntreRevisiones"/> minutos cierra los viajes que el
/// conductor nunca terminó (ver <see cref="CierreAutomaticoService"/>). Un error en una revisión se registra
/// y no detiene las siguientes.
/// </summary>
public sealed class CierreAutomaticoViajesWorker(
    IServiceScopeFactory scopes,
    IOptions<CierreViajesOptions> opciones,
    TimeProvider time,
    ILogger<CierreAutomaticoViajesWorker> logger) : BackgroundService
{
    /// <summary>Espera al arrancar, para no competir con las migraciones y el calentamiento de la API.</summary>
    public static readonly TimeSpan EsperaInicial = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!opciones.Value.Habilitado)
        {
            logger.LogInformation("El cierre automático de viajes está deshabilitado (CierreViajes:Habilitado).");
            return;
        }

        try
        {
            await Task.Delay(EsperaInicial, time, stoppingToken);
            using var temporizador = new PeriodicTimer(TimeSpan.FromMinutes(opciones.Value.MinutosEntreRevisiones), time);
            do
            {
                await RevisarAsync(stoppingToken);
            }
            while (await temporizador.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // La API se está deteniendo.
        }
    }

    /// <summary>Una revisión, con su propio alcance de servicios (DbContext nuevo).</summary>
    public async Task RevisarAsync(CancellationToken ct)
    {
        try
        {
            await using var alcance = scopes.CreateAsyncScope();
            var servicio = alcance.ServiceProvider.GetRequiredService<CierreAutomaticoService>();
            await servicio.CerrarVencidosAsync(ct);
        }
#pragma warning disable CA1031 // Una revisión fallida (p. ej. base de datos caída) no debe detener las siguientes
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Falló el cierre automático de viajes; se reintentará en la siguiente revisión.");
        }
    }
}
