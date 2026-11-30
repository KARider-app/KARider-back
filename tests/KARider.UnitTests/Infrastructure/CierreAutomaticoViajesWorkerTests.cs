using KARider.Application.Common;
using KARider.Infrastructure.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Infrastructure;

/// <summary>HU-25: la tarea periódica que dispara el cierre automático de viajes.</summary>
public sealed class CierreAutomaticoViajesWorkerTests
{
    private static CierreAutomaticoViajesWorker Crear(IServiceProvider servicios, bool habilitado = true) => new(
        servicios.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new CierreViajesOptions { Habilitado = habilitado }),
        TimeProvider.System,
        NullLogger<CierreAutomaticoViajesWorker>.Instance);

    [Fact]
    public async Task Deshabilitado_termina_sin_revisar_nada()
    {
        await using var servicios = new ServiceCollection().BuildServiceProvider();
        var worker = Crear(servicios, habilitado: false);

        await worker.StartAsync(default);

        Assert.NotNull(worker.ExecuteTask);
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
        await worker.StopAsync(default);
    }

    [Fact]
    public async Task Si_una_revision_falla_no_lanza_la_excepcion_para_seguir_con_las_siguientes()
    {
        // Sin el servicio registrado, resolverlo falla: la revisión debe registrar el error y seguir.
        await using var servicios = new ServiceCollection().BuildServiceProvider();
        var worker = Crear(servicios);

        var excepcion = await Record.ExceptionAsync(() => worker.RevisarAsync(default));

        Assert.Null(excepcion);
    }

    [Fact]
    public async Task Al_detener_la_API_durante_la_espera_inicial_termina_sin_error()
    {
        await using var servicios = new ServiceCollection().BuildServiceProvider();
        var worker = Crear(servicios);

        await worker.StartAsync(default);
        await worker.StopAsync(default);

        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
    }
}
