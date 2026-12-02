using KARider.Application.Abstractions;
using KARider.Application.Features.Notificaciones;
using KARider.Application.Features.Reservas;
using KARider.Domain.Common;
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
public sealed class ReservaServiceTests
{
    private readonly string _baseDatos = Guid.NewGuid().ToString();
    private Guid _conductorId;
    private Guid _pasajeroId;
    private Guid _otroUsuarioId;

    private bool _catalogosListos;

    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_baseDatos)
        .Options);

    /// <summary>Carrera, punto de encuentro y los tres usuarios de prueba (una sola vez por base de datos).</summary>
    private async Task AsegurarCatalogosAsync()
    {
        if (_catalogosListos)
        {
            return;
        }

        await using var db = NuevoContexto();
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "Caseta principal", Activo = true });

        var conductor = Usuario.Crear("Conductor de prueba", "22300001", "7731234567", "conductor@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        db.Usuarios.Add(conductor);
        _conductorId = conductor.Id;

        var pasajero = Usuario.Crear("Pasajero de prueba", "22300002", "7731234568", "pasajero@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(pasajero);
        _pasajeroId = pasajero.Id;

        var otro = Usuario.Crear("Otro pasajero", "22300003", "7731234569", "otro@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(otro);
        _otroUsuarioId = otro.Id;

        await db.SaveChangesAsync();
        _catalogosListos = true;
    }

    /// <summary>Un viaje Programado con cupo, listo para recibir reservas.</summary>
    private async Task<Guid> SembrarViajeDisponibleAsync(int asientos = 3)
    {
        await AsegurarCatalogosAsync();
        await using var db = NuevoContexto();

        var vehiculo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);

        var viaje = Viaje.Crear(
            _conductorId, vehiculo, 1, "Pachuca", null, null,
            DateTimeOffset.UtcNow.AddHours(2), asientos, 160m, "Nota", [],
            publicar: true, DateTimeOffset.UtcNow).Value;
        db.Viajes.Add(viaje);

        await db.SaveChangesAsync();
        return viaje.Id;
    }

    private ReservaService Servicio(AppDbContext db) =>
        new(db, new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance), TimeProvider.System);

    private async Task<Result<ReservaDto>> CrearAsync(Guid viajeId, int asientos = 1, Guid? pasajeroId = null)
    {
        await using var db = NuevoContexto();
        return await Servicio(db).CrearAsync(pasajeroId ?? _pasajeroId, viajeId, new CrearReservaRequest(asientos), default);
    }

    /// <summary>Crea una reserva real (vía el servicio) y devuelve su id, para las pruebas de las demás acciones.</summary>
    private async Task<Guid> SembrarReservaAsync(Guid viajeId, int asientos = 1, Guid? pasajeroId = null)
    {
        var resultado = await CrearAsync(viajeId, asientos, pasajeroId);
        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        return resultado.Value.Id;
    }

    [Fact]
    public async Task Crear_con_pasajero_inexistente_o_inactivo_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();

        var resultado = await CrearAsync(viajeId, pasajeroId: Guid.NewGuid());

        Assert.Equal("USUARIO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Crear_en_un_viaje_inexistente_falla()
    {
        await SembrarViajeDisponibleAsync();

        var resultado = await CrearAsync(Guid.NewGuid());

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Crear_en_un_viaje_que_sigue_en_borrador_falla()
    {
        await using var db = NuevoContexto();
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "", Activo = true });
        var conductor = Usuario.Crear("Conductor", "22300001", "7731234567", "conductor@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        db.Usuarios.Add(conductor);
        var pasajero = Usuario.Crear("Pasajero", "22300002", "7731234568", "pasajero@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(pasajero);
        var vehiculo = Vehiculo.Crear(conductor.Id, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);
        var borrador = Viaje.Crear(
            conductor.Id, vehiculo, 1, "Pachuca", null, null,
            DateTimeOffset.UtcNow.AddHours(2), 3, 160m, "Nota", [],
            publicar: false, DateTimeOffset.UtcNow).Value;
        db.Viajes.Add(borrador);
        await db.SaveChangesAsync();

        var resultado = await CrearAsync(borrador.Id, pasajeroId: pasajero.Id);

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Crear_su_propio_viaje_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();

        var resultado = await CrearAsync(viajeId, pasajeroId: _conductorId);

        Assert.Equal("RESERVA_VIAJE_PROPIO", resultado.Error.Code);
    }

    [Fact]
    public async Task Crear_sin_cupo_suficiente_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync(asientos: 1);

        var resultado = await CrearAsync(viajeId, asientos: 2);

        Assert.Equal("VIAJE_SIN_CUPO", resultado.Error.Code);
    }

    [Fact]
    public async Task Crear_con_una_reserva_activa_previa_la_rechaza_como_duplicada()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        await SembrarReservaAsync(viajeId);

        var resultado = await CrearAsync(viajeId);

        Assert.Equal("RESERVA_DUPLICADA", resultado.Error.Code);
    }

    [Fact]
    public async Task Crear_descuenta_el_cupo_y_notifica_al_conductor()
    {
        var viajeId = await SembrarViajeDisponibleAsync(asientos: 3);

        var resultado = await CrearAsync(viajeId, asientos: 2);

        Assert.True(resultado.IsSuccess);
        Assert.Equal(EstadoReserva.Confirmada, resultado.Value.Estado);
        Assert.Equal(2, resultado.Value.Asientos);
        await using var db = NuevoContexto();
        var viaje = await db.Viajes.FirstAsync(v => v.Id == viajeId);
        Assert.Equal(1, viaje.AsientosDisponibles);
        Assert.Contains(db.Notificaciones, n => n.UsuarioId == _conductorId && n.Tipo == TipoNotificacion.ReservaSolicitada);
    }

    [Fact]
    public async Task Aceptar_una_reserva_inexistente_falla()
    {
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).AceptarAsync(Guid.NewGuid(), Guid.NewGuid(), default);

        Assert.Equal("RESERVA_NO_ENCONTRADA", resultado.Error.Code);
    }

    [Fact]
    public async Task Aceptar_sin_ser_el_conductor_del_viaje_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).AceptarAsync(_otroUsuarioId, reservaId, default);

        Assert.Equal("VIAJE_NO_ES_PROPIETARIO", resultado.Error.Code);
    }

    [Fact]
    public async Task Aceptar_una_reserva_ya_confirmada_falla()
    {
        // HU-07: toda reserva nace Confirmada; Aceptar solo tiene efecto sobre una Pendiente.
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).AceptarAsync(_conductorId, reservaId, default);

        Assert.Equal("RESERVA_ESTADO_INVALIDO", resultado.Error.Code);
    }

    /// <summary>
    /// HU-07 confirma toda reserva automáticamente al crearse, así que hoy nunca queda Pendiente; estas
    /// pruebas fuerzan ese estado por reflexión para verificar que Aceptar/Rechazar sí la resuelven
    /// correctamente si una futura revisión manual del conductor la reintrodujera.
    /// </summary>
    private static void ForzarPendiente(Reserva reserva) =>
        typeof(Reserva).GetProperty(nameof(Reserva.Estado))!.SetValue(reserva, EstadoReserva.Pendiente);

    [Fact]
    public async Task Aceptar_una_reserva_pendiente_la_confirma_y_notifica_al_pasajero()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);
        await using (var db = NuevoContexto())
        {
            ForzarPendiente(await db.Reservas.SingleAsync(r => r.Id == reservaId));
            await db.SaveChangesAsync();
        }

        await using var servicio = NuevoContexto();
        var resultado = await Servicio(servicio).AceptarAsync(_conductorId, reservaId, default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal("Confirmada", resultado.Value.Estado.ToString());
        await using var verificar = NuevoContexto();
        Assert.Contains(verificar.Notificaciones, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ReservaConfirmada);
    }

    [Fact]
    public async Task Rechazar_una_reserva_pendiente_la_rechaza_libera_el_asiento_y_notifica_al_pasajero()
    {
        var viajeId = await SembrarViajeDisponibleAsync(asientos: 3);
        var reservaId = await SembrarReservaAsync(viajeId, asientos: 2);
        await using (var db = NuevoContexto())
        {
            ForzarPendiente(await db.Reservas.SingleAsync(r => r.Id == reservaId));
            await db.SaveChangesAsync();
        }

        await using var servicio = NuevoContexto();
        var resultado = await Servicio(servicio).RechazarAsync(_conductorId, reservaId, default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal("Rechazada", resultado.Value.Estado.ToString());
        await using var verificar = NuevoContexto();
        Assert.Equal(3, (await verificar.Viajes.SingleAsync(v => v.Id == viajeId)).AsientosDisponibles);
        Assert.Contains(verificar.Notificaciones, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ReservaRechazada);
    }

    [Fact]
    public async Task Rechazar_una_reserva_inexistente_falla()
    {
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).RechazarAsync(Guid.NewGuid(), Guid.NewGuid(), default);

        Assert.Equal("RESERVA_NO_ENCONTRADA", resultado.Error.Code);
    }

    [Fact]
    public async Task Rechazar_sin_ser_el_conductor_del_viaje_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).RechazarAsync(_otroUsuarioId, reservaId, default);

        Assert.Equal("VIAJE_NO_ES_PROPIETARIO", resultado.Error.Code);
    }

    [Fact]
    public async Task Rechazar_una_reserva_ya_confirmada_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).RechazarAsync(_conductorId, reservaId, default);

        Assert.Equal("RESERVA_ESTADO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task Cancelar_una_reserva_inexistente_falla()
    {
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).CancelarAsync(Guid.NewGuid(), Guid.NewGuid(), default);

        Assert.Equal("RESERVA_NO_ENCONTRADA", resultado.Error.Code);
    }

    [Fact]
    public async Task Cancelar_la_reserva_de_otro_pasajero_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).CancelarAsync(_otroUsuarioId, reservaId, default);

        Assert.Equal("RESERVA_ACCESO_DENEGADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Cancelar_libera_el_cupo_y_notifica_al_conductor()
    {
        var viajeId = await SembrarViajeDisponibleAsync(asientos: 3);
        var reservaId = await SembrarReservaAsync(viajeId, asientos: 2);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).CancelarAsync(_pasajeroId, reservaId, default);

        Assert.True(resultado.IsSuccess);
        Assert.Equal(EstadoReserva.Cancelada, resultado.Value.Estado);
        await using var verificacion = NuevoContexto();
        var viaje = await verificacion.Viajes.FirstAsync(v => v.Id == viajeId);
        Assert.Equal(3, viaje.AsientosDisponibles);
        Assert.Contains(verificacion.Notificaciones, n => n.UsuarioId == _conductorId && n.Tipo == TipoNotificacion.ReservaCancelada);
    }

    [Fact]
    public async Task Cancelar_una_reserva_ya_cancelada_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);
        await using (var db = NuevoContexto())
        {
            await Servicio(db).CancelarAsync(_pasajeroId, reservaId, default);
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).CancelarAsync(_pasajeroId, reservaId, default);

        Assert.Equal("RESERVA_ESTADO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task MarcarAportePagado_sin_ser_el_conductor_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).MarcarAportePagadoAsync(_otroUsuarioId, reservaId, default);

        Assert.Equal("VIAJE_NO_ES_PROPIETARIO", resultado.Error.Code);
    }

    [Fact]
    public async Task MarcarAportePagado_en_una_reserva_confirmada_la_marca_como_pagada()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).MarcarAportePagadoAsync(_conductorId, reservaId, default);

        Assert.True(resultado.IsSuccess);
        Assert.True(resultado.Value.AportePagado);
    }

    [Fact]
    public async Task MarcarAportePagado_en_una_reserva_cancelada_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);
        await using (var db = NuevoContexto())
        {
            await Servicio(db).CancelarAsync(_pasajeroId, reservaId, default);
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).MarcarAportePagadoAsync(_conductorId, reservaId, default);

        Assert.Equal("RESERVA_ESTADO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task ListarMias_devuelve_solo_las_reservas_del_pasajero_mas_recientes_primero()
    {
        var viaje1 = await SembrarViajeDisponibleAsync(asientos: 3);
        var reserva1 = await SembrarReservaAsync(viaje1, asientos: 1);
        var viaje2 = await SembrarViajeDisponibleAsync(asientos: 3);
        var reserva2 = await SembrarReservaAsync(viaje2, asientos: 1);

        await using var db = NuevoContexto();
        var pagina = await Servicio(db).ListarMiasAsync(_pasajeroId, new MisReservasQuery(), default);

        Assert.Equal(2, pagina.Total);
        Assert.Equal([reserva2, reserva1], pagina.Items.Select(r => r.Id));
    }

    [Fact]
    public async Task ListarMias_filtra_por_estado()
    {
        var viaje1 = await SembrarViajeDisponibleAsync(asientos: 3);
        var reservaCancelada = await SembrarReservaAsync(viaje1, asientos: 1);
        await using (var db = NuevoContexto())
        {
            await Servicio(db).CancelarAsync(_pasajeroId, reservaCancelada, default);
        }
        var viaje2 = await SembrarViajeDisponibleAsync(asientos: 3);
        await SembrarReservaAsync(viaje2, asientos: 1);

        await using var verificacion = NuevoContexto();
        var pagina = await Servicio(verificacion).ListarMiasAsync(
            _pasajeroId, new MisReservasQuery(EstadoReserva.Cancelada), default);

        Assert.Equal(1, pagina.Total);
        Assert.Equal(reservaCancelada, pagina.Items[0].Id);
    }

    [Fact]
    public async Task Obtener_una_reserva_inexistente_falla()
    {
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).ObtenerAsync(Guid.NewGuid(), Guid.NewGuid(), default);

        Assert.Equal("RESERVA_NO_ENCONTRADA", resultado.Error.Code);
    }

    [Fact]
    public async Task Obtener_sin_ser_el_pasajero_ni_el_conductor_falla()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).ObtenerAsync(_otroUsuarioId, reservaId, default);

        Assert.Equal("RESERVA_ACCESO_DENEGADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Obtener_como_conductor_tambien_funciona()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);

        await using var db = NuevoContexto();
        var resultado = await Servicio(db).ObtenerAsync(_conductorId, reservaId, default);

        Assert.True(resultado.IsSuccess);
        Assert.Equal(reservaId, resultado.Value.Id);
    }

    [Fact]
    public async Task Obtener_una_reserva_que_ya_no_esta_confirmada_oculta_el_telefono_y_las_placas()
    {
        var viajeId = await SembrarViajeDisponibleAsync();
        var reservaId = await SembrarReservaAsync(viajeId);
        await using (var db = NuevoContexto())
        {
            await Servicio(db).CancelarAsync(_pasajeroId, reservaId, default);
        }

        await using var verificacion = NuevoContexto();
        var resultado = await Servicio(verificacion).ObtenerAsync(_pasajeroId, reservaId, default);

        Assert.True(resultado.IsSuccess);
        Assert.Null(resultado.Value.Viaje.Conductor.Telefono);
        Assert.Null(resultado.Value.Viaje.Placas);
    }

    private sealed class PushFalso : IPushSender
    {
        public string? PublicKey => null;

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyCollection<SuscripcionPush> suscripciones, PushMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
