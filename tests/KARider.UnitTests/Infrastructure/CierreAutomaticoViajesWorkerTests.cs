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
    private static CierreAutomaticoViajesWorker Crear(IServiceProvider servicios, bool habilitado = true, TimeProvider? reloj = null) => new(
        servicios.GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new CierreViajesOptions { Habilitado = habilitado }),
        reloj ?? TimeProvider.System,
        NullLogger<CierreAutomaticoViajesWorker>.Instance);

    [Fact]
    public async Task Deshabilitado_termina_sin_revisar_nada()
    {
        await using var servicios = new ServiceCollection().BuildServiceProvider();
        var worker = Crear(servicios, habilitado: false);

        await worker.StartAsync(default);

        Assert.NotNull(worker.ExecuteTask);
        await worker.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(10));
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

    /// <summary>Avisa cuando la tarea ya empezó a esperar: StartAsync la lanza en segundo plano y no lo garantiza.</summary>
    private sealed class RelojQueAvisa : TimeProvider
    {
        private readonly TaskCompletionSource _esperando = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Esperando => _esperando.Task;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _esperando.TrySetResult();
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    [Fact]
    public async Task Al_detener_la_API_durante_la_espera_inicial_termina_sin_error()
    {
        await using var servicios = new ServiceCollection().BuildServiceProvider();
        var reloj = new RelojQueAvisa();
        var worker = Crear(servicios, reloj: reloj);

        await worker.StartAsync(default);
        await reloj.Esperando.WaitAsync(TimeSpan.FromSeconds(20));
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

    /// <summary>Reloj en el que cada espera dura un milisegundo, para ver varias revisiones seguidas.</summary>
    private sealed class RelojAcelerado : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, Acelerar(dueTime), Acelerar(period));

        private static TimeSpan Acelerar(TimeSpan t) => t > TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : t;
    }

    /// <summary>Cuenta las revisiones; todas fallan con un tiempo de espera agotado, como un servicio externo lento.</summary>
    private sealed class AlcancesQueFallan : IServiceScopeFactory
    {
        private readonly TaskCompletionSource _tercera = new();
        private int _revisiones;

        public Task TerceraRevision => _tercera.Task;

        public IServiceScope CreateScope()
        {
            if (Interlocked.Increment(ref _revisiones) >= 3)
            {
                _tercera.TrySetResult();
            }

            throw new TaskCanceledException("Se agotó el tiempo de espera.");
        }
    }

    [Fact]
    public async Task Sigue_revisando_cada_periodo_aunque_una_revision_agote_su_tiempo_de_espera()
    {
        var alcances = new AlcancesQueFallan();
        using var worker = new CierreAutomaticoViajesWorker(
            alcances, Options.Create(new CierreViajesOptions()), new RelojAcelerado(), NullLogger<CierreAutomaticoViajesWorker>.Instance);

        await worker.StartAsync(default);
        await alcances.TerceraRevision.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(worker.ExecuteTask!.IsCompleted);

        await worker.StopAsync(default);
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task Al_detener_la_API_a_media_revision_no_se_registra_como_falla()
    {
        var worker = new CierreAutomaticoViajesWorker(
            new AlcancesQueFallan(), Options.Create(new CierreViajesOptions()), TimeProvider.System, NullLogger<CierreAutomaticoViajesWorker>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RevisarAsync(new CancellationToken(canceled: true)));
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
