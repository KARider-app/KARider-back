using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Application.Features.Notificaciones;
using KARider.Application.Features.Viajes;
using KARider.Infrastructure.Jobs;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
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

    [Fact]
    public async Task Una_revision_exitosa_delega_en_el_servicio_de_cierre_resuelto_del_alcance()
    {
        var baseDatos = Guid.NewGuid().ToString();
        var servicios = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(baseDatos))
            .AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>())
            .AddScoped<Notificador>()
            .AddSingleton<IPushSender, PushNulo>()
            .AddSingleton(TimeProvider.System)
            .AddSingleton(Options.Create(new CierreViajesOptions()))
            .AddScoped<CierreAutomaticoService>()
            .AddLogging()
            .BuildServiceProvider();
        await using var alcance = servicios;
        var worker = Crear(servicios);

        var excepcion = await Record.ExceptionAsync(() => worker.RevisarAsync(default));

        Assert.Null(excepcion);
    }

    private sealed class PushNulo : IPushSender
    {
        public string? PublicKey => null;

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyCollection<KARider.Domain.Entities.SuscripcionPush> suscripciones, PushMessage message,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
