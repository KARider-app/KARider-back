using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Application.Features.Notificaciones;
using KARider.Application.Features.Viajes;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Application;

/// <summary>Reloj que siempre marca la misma hora.</summary>
internal sealed class RelojFijo(DateTimeOffset ahora) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => ahora;
}

/// <summary>HU-25: cierre automático de los viajes que el conductor nunca terminó.</summary>
public sealed class CierreAutomaticoServiceTests
{
    private readonly string _baseDatos = Guid.NewGuid().ToString();
    private readonly DateTimeOffset _creado = DateTimeOffset.UtcNow;
    private Guid _conductorId;
    private Guid _pasajeroId;

    /// <summary>Todos los viajes sembrados salen una hora después de crearse.</summary>
    private DateTimeOffset Salida => _creado.AddHours(1);

    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_baseDatos)
        .Options);

    private CierreAutomaticoService Servicio(AppDbContext db, DateTimeOffset ahora, int maximo = 100) => new(
        db,
        new Notificador(db, new PushNulo(), NullLogger<Notificador>.Instance),
        new RelojFijo(ahora),
        Options.Create(new CierreViajesOptions { MaximoPorRevision = maximo }),
        NullLogger<CierreAutomaticoService>.Instance);

    /// <summary>Siembra un viaje en el estado pedido, con un pasajero confirmado si se indica.</summary>
    private async Task<Guid> SembrarViajeAsync(EstadoViaje estado, bool conPasajero = true, int minutosDespues = 0)
    {
        await using var db = NuevoContexto();
        if (_conductorId == Guid.Empty)
        {
            db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
            db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "Caseta", Activo = true });
            var conductor = Usuario.Crear("Conductor", "22300001", "7731234567", "c@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
            var pasajero = Usuario.Crear("Pasajero", "22300002", "7731234568", "p@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
            db.Usuarios.AddRange(conductor, pasajero);
            _conductorId = conductor.Id;
            _pasajeroId = pasajero.Id;
        }

        var vehiculo = Vehiculo.Crear(_conductorId, "Versa", "Azul", 2022, $"HNX-{Random.Shared.Next(100, 999)}-C", 4);
        db.Vehiculos.Add(vehiculo);
        var viaje = Viaje.Crear(_conductorId, vehiculo, 1, "Tula Centro", null, null,
            Salida.AddMinutes(minutosDespues), 3, 150m, null, [], publicar: estado != EstadoViaje.Borrador, _creado).Value;
        db.Viajes.Add(viaje);

        if (conPasajero && estado != EstadoViaje.Borrador)
        {
            db.Reservas.Add(Reserva.Crear(viaje, _pasajeroId, 1, _creado).Value);
        }

        if (estado is EstadoViaje.EnCurso or EstadoViaje.Completado)
        {
            Assert.True(viaje.CambiarEstado(EstadoViaje.EnCurso, _creado).IsSuccess);
        }

        if (estado is EstadoViaje.Completado or EstadoViaje.Cancelado)
        {
            Assert.True(viaje.CambiarEstado(estado, _creado).IsSuccess);
        }

        await db.SaveChangesAsync();
        return viaje.Id;
    }

    [Fact]
    public async Task Un_viaje_en_curso_que_nadie_finalizo_se_completa_y_ya_se_puede_calificar()
    {
        var id = await SembrarViajeAsync(EstadoViaje.EnCurso);

        await using (var db = NuevoContexto())
        {
            var resultado = await Servicio(db, Salida.AddHours(6).AddMinutes(1)).CerrarVencidosAsync(default);
            Assert.Equal(new ResultadoCierre(1, 0), resultado);
        }

        await using var verificar = NuevoContexto();
        var viaje = await verificar.Viajes.Include(v => v.Reservas).SingleAsync(v => v.Id == id);
        Assert.Equal(EstadoViaje.Completado, viaje.Estado);
        Assert.Equal(EstadoReserva.Completada, Assert.Single(viaje.Reservas).Estado);
        Assert.Null(viaje.UbicacionLatitud);

        var avisos = await verificar.Notificaciones.ToListAsync();
        Assert.Contains(avisos, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ViajeCompletado
                                     && n.Mensaje.Contains("¡Califica a tu conductor!"));
        Assert.Contains(avisos, n => n.UsuarioId == _conductorId && n.Titulo == "Viaje concluido automáticamente"
                                     && n.Mensaje.Contains("¡Califica a tus pasajeros!"));
    }

    [Fact]
    public async Task Un_viaje_en_curso_sin_pasajeros_se_completa_y_solo_avisa_al_conductor()
    {
        await SembrarViajeAsync(EstadoViaje.EnCurso, conPasajero: false);

        await using (var db = NuevoContexto())
        {
            await Servicio(db, Salida.AddHours(7)).CerrarVencidosAsync(default);
        }

        await using var verificar = NuevoContexto();
        var aviso = Assert.Single(await verificar.Notificaciones.ToListAsync());
        Assert.Equal(_conductorId, aviso.UsuarioId);
        Assert.DoesNotContain("Califica", aviso.Mensaje);
    }

    [Fact]
    public async Task Un_viaje_programado_que_nunca_se_inicio_se_cancela_con_sus_reservas()
    {
        var id = await SembrarViajeAsync(EstadoViaje.Programado);

        await using (var db = NuevoContexto())
        {
            var resultado = await Servicio(db, Salida.AddHours(3).AddMinutes(1)).CerrarVencidosAsync(default);
            Assert.Equal(new ResultadoCierre(0, 1), resultado);
        }

        await using var verificar = NuevoContexto();
        var viaje = await verificar.Viajes.Include(v => v.Reservas).SingleAsync(v => v.Id == id);
        Assert.Equal(EstadoViaje.Cancelado, viaje.Estado);
        Assert.Equal(EstadoReserva.Cancelada, Assert.Single(viaje.Reservas).Estado);

        var avisos = await verificar.Notificaciones.ToListAsync();
        Assert.Contains(avisos, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ViajeCancelado
                                     && n.Mensaje.Contains("se canceló automáticamente"));
        Assert.Contains(avisos, n => n.UsuarioId == _conductorId && n.Titulo == "Viaje cancelado automáticamente");
    }

    [Fact]
    public async Task Respeta_los_margenes_y_no_toca_viajes_cerrados_ni_borradores()
    {
        var enCurso = await SembrarViajeAsync(EstadoViaje.EnCurso);
        var programado = await SembrarViajeAsync(EstadoViaje.Programado);
        await SembrarViajeAsync(EstadoViaje.Completado);
        await SembrarViajeAsync(EstadoViaje.Cancelado);
        await SembrarViajeAsync(EstadoViaje.Borrador);

        // 2 h 59 min después de la salida: aún no vence ninguno de los dos márgenes (3 h y 6 h).
        await using (var db = NuevoContexto())
        {
            var resultado = await Servicio(db, Salida.AddHours(3).AddMinutes(-1)).CerrarVencidosAsync(default);
            Assert.Equal(0, resultado.Total);
        }

        // 5 h después: el programado ya se cancela, el que va en curso todavía no se completa.
        await using (var db = NuevoContexto())
        {
            Assert.Equal(new ResultadoCierre(0, 1), await Servicio(db, Salida.AddHours(5)).CerrarVencidosAsync(default));
        }

        await using var verificar = NuevoContexto();
        Assert.Equal(EstadoViaje.EnCurso, (await verificar.Viajes.SingleAsync(v => v.Id == enCurso)).Estado);
        Assert.Equal(EstadoViaje.Cancelado, (await verificar.Viajes.SingleAsync(v => v.Id == programado)).Estado);
        Assert.Equal(1, await verificar.Viajes.CountAsync(v => v.Estado == EstadoViaje.Borrador));
        Assert.Equal(1, await verificar.Viajes.CountAsync(v => v.Estado == EstadoViaje.Completado));
    }

    [Fact]
    public async Task Cierra_como_maximo_los_configurados_por_revision_empezando_por_los_mas_viejos()
    {
        var primero = await SembrarViajeAsync(EstadoViaje.Programado, minutosDespues: 0);
        var segundo = await SembrarViajeAsync(EstadoViaje.Programado, minutosDespues: 10);
        var tercero = await SembrarViajeAsync(EstadoViaje.Programado, minutosDespues: 20);

        await using (var db = NuevoContexto())
        {
            Assert.Equal(2, (await Servicio(db, Salida.AddHours(10), maximo: 2).CerrarVencidosAsync(default)).Total);
        }

        await using var verificar = NuevoContexto();
        Assert.Equal(EstadoViaje.Cancelado, (await verificar.Viajes.SingleAsync(v => v.Id == primero)).Estado);
        Assert.Equal(EstadoViaje.Cancelado, (await verificar.Viajes.SingleAsync(v => v.Id == segundo)).Estado);
        Assert.Equal(EstadoViaje.Programado, (await verificar.Viajes.SingleAsync(v => v.Id == tercero)).Estado);
    }

    [Fact]
    public async Task Sin_viajes_vencidos_no_guarda_ni_notifica()
    {
        await SembrarViajeAsync(EstadoViaje.Programado);
        await using var db = NuevoContexto();

        var resultado = await Servicio(db, Salida).CerrarVencidosAsync(default);

        Assert.Equal(0, resultado.Total);
        Assert.Empty(await db.Notificaciones.ToListAsync());
    }

    private sealed class PushNulo : IPushSender
    {
        public string? PublicKey => null;

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyCollection<SuscripcionPush> suscripciones, PushMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<string>>([]);
    }

    [Fact]
    public async Task Una_solicitud_que_nadie_atendio_se_rechaza_al_completar_el_viaje()
    {
        await SembrarViajeAsync(EstadoViaje.EnCurso);
        await using (var db = NuevoContexto())
        {
            var reserva = await db.Reservas.SingleAsync();
            db.Entry(reserva).Property(r => r.Estado).CurrentValue = EstadoReserva.Pendiente;
            await db.SaveChangesAsync();
        }

        await using var contexto = NuevoContexto();
        await Servicio(contexto, Salida.AddHours(7)).CerrarVencidosAsync(default);

        Assert.Equal(EstadoReserva.Rechazada, (await contexto.Reservas.SingleAsync()).Estado);
        Assert.Contains(contexto.Notificaciones, n => n.Tipo == TipoNotificacion.ReservaRechazada && n.UsuarioId == _pasajeroId);
        Assert.DoesNotContain(contexto.Notificaciones, n => n.Mensaje.Contains("Califica a tus pasajeros", StringComparison.Ordinal));
    }
}
