using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Application.Features.Calificaciones;
using KARider.Application.Features.Notificaciones;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KARider.UnitTests.Application;

/// <summary>
/// Cada fase usa su propio AppDbContext (como ocurriría entre peticiones HTTP reales): evita que el
/// proveedor InMemory confunda el seguimiento de cambios al reutilizar un mismo contexto ya rastreado.
/// </summary>
public sealed class CalificacionServiceTests
{
    private readonly string _baseDatos = Guid.NewGuid().ToString();
    private Guid _conductorId;
    private Guid _pasajeroId;
    private Guid _otroUsuarioId;

    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_baseDatos)
        .Options);

    private CalificacionService Servicio(AppDbContext db) =>
        new(db, new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance));

    /// <summary>Un viaje Completado con una reserva Completada del pasajero de prueba.</summary>
    private async Task<Guid> SembrarViajeCompletadoAsync()
    {
        await using var db = NuevoContexto();
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "", Activo = true });

        var conductor = Usuario.Crear("Conductor de prueba", "22300001", "7731234567", "conductor@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        db.Usuarios.Add(conductor);
        _conductorId = conductor.Id;

        var pasajero = Usuario.Crear("Pasajero de prueba", "22300002", "7731234568", "pasajero@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(pasajero);
        _pasajeroId = pasajero.Id;

        var otro = Usuario.Crear("Otro usuario", "22300003", "7731234569", "otro@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(otro);
        _otroUsuarioId = otro.Id;

        var vehiculo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);

        var ahora = DateTimeOffset.UtcNow;
        var viaje = Viaje.Crear(
            _conductorId, vehiculo, 1, "Pachuca", null, null,
            ahora.AddHours(2), 3, 160m, "Nota", [], publicar: true, ahora).Value;
        db.Viajes.Add(viaje);
        var reserva = Reserva.Crear(viaje, _pasajeroId, 1, ahora).Value;
        db.Reservas.Add(reserva);
        await db.SaveChangesAsync();

        viaje.CambiarEstado(EstadoViaje.EnCurso, ahora);
        viaje.CambiarEstado(EstadoViaje.Completado, ahora);
        await db.SaveChangesAsync();

        return viaje.Id;
    }

    private CalificarRequest Request(Guid viajeId, Guid evaluadoId, int estrellas = 5, IReadOnlyList<string>? etiquetas = null, string? comentario = "Muy buena experiencia.") =>
        new(viajeId, evaluadoId, estrellas, etiquetas ?? ["Puntual"], comentario);

    [Fact]
    public async Task Calificar_sin_etiquetas_ni_comentario_no_falla()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(
            _pasajeroId, Request(viajeId, _conductorId, comentario: null) with { Etiquetas = null }, default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Empty(resultado.Value.Etiquetas);
        Assert.Null(resultado.Value.Comentario);
    }

    [Fact]
    public async Task Calificar_un_viaje_inexistente_falla()
    {
        await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(_pasajeroId, Request(Guid.NewGuid(), _conductorId), default);

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Calificar_un_viaje_que_no_esta_completado_falla()
    {
        await using var db = NuevoContexto();
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "", Activo = true });
        var conductor = Usuario.Crear("Conductor", "22300001", "7731234567", "conductor@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        db.Usuarios.Add(conductor);
        var vehiculo = Vehiculo.Crear(conductor.Id, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);
        var viaje = Viaje.Crear(
            conductor.Id, vehiculo, 1, "Pachuca", null, null,
            DateTimeOffset.UtcNow.AddHours(2), 3, 160m, "Nota", [], publicar: true, DateTimeOffset.UtcNow).Value;
        db.Viajes.Add(viaje);
        await db.SaveChangesAsync();

        var resultado = await Servicio(db).CalificarAsync(conductor.Id, Request(viaje.Id, Guid.NewGuid()), default);

        Assert.Equal("CALIFICACION_VIAJE_NO_COMPLETADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Calificar_sin_haber_participado_en_el_viaje_falla()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(_otroUsuarioId, Request(viajeId, _conductorId), default);

        Assert.Equal("CALIFICACION_NO_PARTICIPANTE", resultado.Error.Code);
    }

    [Fact]
    public async Task Calificarse_a_si_mismo_falla()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(_conductorId, Request(viajeId, _conductorId), default);

        Assert.Equal("CALIFICACION_AUTOEVALUACION", resultado.Error.Code);
    }

    [Fact]
    public async Task Calificar_con_estrellas_fuera_de_rango_falla()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(
            _pasajeroId, Request(viajeId, _conductorId, estrellas: 10), default);

        Assert.Equal("CALIFICACION_ESTRELLAS_INVALIDAS", resultado.Error.Code);
    }

    [Fact]
    public async Task El_conductor_no_puede_calificar_a_alguien_que_no_fue_su_pasajero()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(_conductorId, Request(viajeId, _otroUsuarioId), default);

        Assert.Equal("CALIFICACION_EVALUADO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task El_pasajero_no_puede_calificar_a_alguien_que_no_fue_el_conductor()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(_pasajeroId, Request(viajeId, _otroUsuarioId), default);

        Assert.Equal("CALIFICACION_EVALUADO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task No_se_puede_calificar_dos_veces_al_mismo_companero_del_mismo_viaje()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using (var db = NuevoContexto())
        {
            await Servicio(db).CalificarAsync(_pasajeroId, Request(viajeId, _conductorId), default);
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).CalificarAsync(_pasajeroId, Request(viajeId, _conductorId), default);

        Assert.Equal("CALIFICACION_DUPLICADA", resultado.Error.Code);
    }

    [Fact]
    public async Task El_pasajero_califica_al_conductor_y_actualiza_su_promedio()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(
            _pasajeroId, Request(viajeId, _conductorId, estrellas: 4, etiquetas: ["Puntual", "Manejo seguro"]), default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal(Rol.Conductor, resultado.Value.RolEvaluado);
        Assert.Equal(4, resultado.Value.Estrellas);
        await using var verificacion = NuevoContexto();
        var conductor = await verificacion.Usuarios.FirstAsync(u => u.Id == _conductorId);
        Assert.Equal(1, conductor.TotalCalificaciones);
        Assert.Equal(4m, conductor.CalificacionPromedio);
        Assert.Contains(verificacion.Notificaciones, n => n.UsuarioId == _conductorId && n.Tipo == TipoNotificacion.CalificacionRecibida);
    }

    [Fact]
    public async Task El_conductor_califica_a_su_pasajero()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CalificarAsync(_conductorId, Request(viajeId, _pasajeroId, estrellas: 5), default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal(Rol.Pasajero, resultado.Value.RolEvaluado);
    }

    [Fact]
    public async Task ObtenerReputacion_de_un_usuario_inexistente_falla()
    {
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).ObtenerReputacionAsync(Guid.NewGuid(), new PaginacionQuery(), default);

        Assert.Equal("USUARIO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerReputacion_devuelve_promedio_etiquetas_y_resenas()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using (var db = NuevoContexto())
        {
            await Servicio(db).CalificarAsync(
                _pasajeroId, Request(viajeId, _conductorId, estrellas: 5, etiquetas: ["Puntual", "Manejo seguro"]), default);
        }

        await using var verificacion = NuevoContexto();
        var resultado = await Servicio(verificacion).ObtenerReputacionAsync(_conductorId, new PaginacionQuery(), default);

        Assert.True(resultado.IsSuccess);
        Assert.Equal(5m, resultado.Value.Promedio);
        Assert.Equal(1, resultado.Value.TotalCalificaciones);
        Assert.Equal(1, resultado.Value.Resenas.Total);
        Assert.Contains(resultado.Value.Etiquetas, e => e.Etiqueta == "Puntual" && e.Total == 1);
    }

    [Fact]
    public async Task ObtenerPendientes_lista_a_quienes_aun_no_se_ha_calificado_en_ambos_roles()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using var db = NuevoContexto();

        var pendientesConductor = await Servicio(db).ObtenerPendientesAsync(_conductorId, default);
        var pendientesPasajero = await Servicio(db).ObtenerPendientesAsync(_pasajeroId, default);

        Assert.Contains(pendientesConductor, p => p.EvaluadoId == _pasajeroId && p.RolEvaluado == Rol.Pasajero);
        Assert.Contains(pendientesPasajero, p => p.EvaluadoId == _conductorId && p.RolEvaluado == Rol.Conductor);
    }

    [Fact]
    public async Task ObtenerPendientes_no_repite_a_quien_ya_se_califico()
    {
        var viajeId = await SembrarViajeCompletadoAsync();
        await using (var db = NuevoContexto())
        {
            await Servicio(db).CalificarAsync(_pasajeroId, Request(viajeId, _conductorId), default);
        }

        await using var verificacion = NuevoContexto();
        var pendientes = await Servicio(verificacion).ObtenerPendientesAsync(_pasajeroId, default);

        Assert.DoesNotContain(pendientes, p => p.EvaluadoId == _conductorId);
    }

    private sealed class PushFalso : IPushSender
    {
        public string? PublicKey => null;

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyCollection<SuscripcionPush> suscripciones, PushMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
