using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Application.Features.Notificaciones;
using KARider.Application.Features.Viajes;
using KARider.Domain.Common;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Application;

/// <summary>
/// Cada fase usa su propio AppDbContext (como ocurriría entre peticiones HTTP reales): evita que el
/// proveedor InMemory confunda el seguimiento de cambios al reutilizar un mismo contexto ya rastreado.
/// </summary>
public sealed class ViajeServiceTests
{
    private readonly string _baseDatos = Guid.NewGuid().ToString();
    private Guid _conductorId;
    private Guid _pasajeroId;
    private Guid _otroUsuarioId;

    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_baseDatos)
        .Options);

    private async Task<Guid> SembrarViajeAsync(int asientos = 3, int? asientosReservados = null, string[]? paradas = null)
    {
        await using var db = NuevoContexto();
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
        db.PuntosEncuentro.AddRange(
            new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "Caseta principal", Activo = true },
            new PuntoEncuentro { Id = 2, Nombre = "Plaza Juárez", Descripcion = "Centro de Tula", Activo = true });

        // ObtenerDetalleAsync incluye Conductor.Carrera (relación requerida): sin un Usuario real,
        // el proveedor InMemory descarta la fila del viaje por completo al hacer el Include.
        var conductor = Usuario.Crear("Conductor de prueba", "22300001", "7731234567", "conductor@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        db.Usuarios.Add(conductor);
        _conductorId = conductor.Id;

        var vehiculo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);

        var viaje = Viaje.Crear(
            _conductorId, vehiculo, 1, "Pachuca", null, null,
            DateTimeOffset.UtcNow.AddHours(2), asientos, 160m, "Nota original", paradas ?? [],
            publicar: true, DateTimeOffset.UtcNow).Value;
        db.Viajes.Add(viaje);

        if (asientosReservados is { } reservados)
        {
            var pasajero = Usuario.Crear("Pasajero de prueba", "22300002", "7731234568", "pasajero@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
            db.Usuarios.Add(pasajero);
            _pasajeroId = pasajero.Id;
            var reserva = Reserva.Crear(viaje, pasajero.Id, reservados, DateTimeOffset.UtcNow).Value;
            db.Reservas.Add(reserva);
        }

        await db.SaveChangesAsync();
        return viaje.Id;
    }

    /// <summary>HU-19: solo el conductor y su vehículo, más un tercer usuario activo ajeno al viaje
    /// (para comprobar a quién le llega el aviso de viaje nuevo sin publicar uno con SembrarViajeAsync).</summary>
    private async Task SembrarConductorYOtroUsuarioAsync()
    {
        await using var db = NuevoContexto();
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "Caseta principal", Activo = true });

        var conductor = Usuario.Crear("Conductor de prueba", "22300001", "7731234567", "conductor@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        db.Usuarios.Add(conductor);
        _conductorId = conductor.Id;

        var vehiculo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);

        var otro = Usuario.Crear("Otro usuario activo", "22300003", "7731234569", "otro@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(otro);
        _otroUsuarioId = otro.Id;

        await db.SaveChangesAsync();
    }

    private static PublicarViajeRequest PublicarRequest(bool publicar = true) =>
        new(null, 1, "Pachuca", null, null, DateTimeOffset.UtcNow.AddHours(2), 3, 160m, "Nota", [], publicar);

    private async Task<Result<ViajeDetalleDto>> PublicarAsync(PublicarViajeRequest request, Guid? conductorId = null)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.PublicarAsync(conductorId ?? _conductorId, request, default);
    }

    private async Task<Result<ViajeDetalleDto>> EditarAsync(Guid viajeId, EditarViajeRequest request, Guid? conductorId = null)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.EditarAsync(conductorId ?? _conductorId, viajeId, request, default);
    }

    private async Task<Result<ViajeDetalleDto>> CambiarEstadoAsync(
        Guid viajeId, EstadoViaje estado, Guid? conductorId = null, string? mensaje = null)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.CambiarEstadoAsync(conductorId ?? _conductorId, viajeId, new CambiarEstadoViajeRequest(estado, mensaje), default);
    }

    private async Task<PagedResult<ViajeResumenDto>> BuscarAsync(BuscarViajesQuery query)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.BuscarAsync(query, default);
    }

    private async Task<PagedResult<ViajeResumenDto>> ListarPublicadosAsync(Guid conductorId, MisViajesQuery query)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.ListarPublicadosAsync(conductorId, query, default);
    }

    private async Task<Result<ViajeDetalleDto>> ObtenerDetalleAsync(Guid viajeId, Guid usuarioId)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.ObtenerDetalleAsync(viajeId, usuarioId, default);
    }

    private async Task<Result> ActualizarUbicacionAsync(Guid conductorId, Guid viajeId, UbicacionRequest request)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.ActualizarUbicacionAsync(conductorId, viajeId, request, default);
    }

    private async Task<Result<UbicacionDto>> ObtenerUbicacionAsync(Guid usuarioId, Guid viajeId)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.ObtenerUbicacionAsync(usuarioId, viajeId, default);
    }

    private async Task<Result<ResumenAporteDto>> ObtenerResumenAporteAsync(Guid usuarioId, Guid viajeId)
    {
        await using var db = NuevoContexto();
        var notificador = new Notificador(db, new PushFalso(), NullLogger<Notificador>.Instance);
        var viajes = new ViajeService(db, notificador, Options.Create(new InstitucionOptions()), TimeProvider.System);
        return await viajes.ObtenerResumenAporteAsync(usuarioId, viajeId, default);
    }

    private static EditarViajeRequest Request(
        int puntoEncuentroId = 2,
        string destino = "Centro de Tula",
        int asientos = 3,
        decimal gastoTotal = 200m,
        string? notas = "Nota actualizada",
        string[]? paradas = null,
        string? mensajeAviso = null) =>
        new(puntoEncuentroId, destino, null, null, DateTimeOffset.UtcNow.AddHours(3), asientos, gastoTotal, notas,
            paradas ?? [], mensajeAviso);

    [Fact]
    public async Task Editar_sin_mandar_paradas_las_deja_vacias_en_vez_de_fallar()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3);

        var resultado = await EditarAsync(viajeId, Request() with { Paradas = null });

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Empty(resultado.Value.Paradas);
    }

    [Fact]
    public async Task Editar_con_un_mensaje_de_aviso_lo_manda_tal_cual_en_la_notificacion()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 2);

        await EditarAsync(viajeId, Request() with { MensajeAviso = "  Cambió el punto de encuentro.  " });

        await using var db = NuevoContexto();
        Assert.Contains(db.Notificaciones, n => n.UsuarioId == _pasajeroId
            && n.Mensaje == "Cambió el punto de encuentro.");
    }

    [Fact]
    public async Task Editar_actualiza_todos_los_campos_y_notifica_al_pasajero_con_reserva()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 2);

        var resultado = await EditarAsync(viajeId, Request(asientos: 3));

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        await using var db = NuevoContexto();
        var actualizado = await db.Viajes.FirstAsync(v => v.Id == viajeId);
        Assert.Equal(2, actualizado.PuntoEncuentroId);
        Assert.Equal("Centro de Tula", actualizado.Destino);
        Assert.Equal(200m, actualizado.GastoTotal);
        Assert.Equal("Nota actualizada", actualizado.Notas);
        Assert.Equal(3, actualizado.AsientosOfrecidos);
        Assert.Equal(1, actualizado.AsientosDisponibles);
        Assert.Equal(1, actualizado.NumeroEdiciones);

        Assert.Contains(db.Notificaciones, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ViajeActualizado);
    }

    [Fact]
    public async Task Editar_con_menos_asientos_que_los_reservados_falla_y_no_guarda_cambios()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 2);

        var resultado = await EditarAsync(viajeId, Request(asientos: 1));

        Assert.Equal("VIAJE_ASIENTOS_INSUFICIENTES", resultado.Error.Code);
        await using var db = NuevoContexto();
        Assert.Equal("Pachuca", (await db.Viajes.FirstAsync(v => v.Id == viajeId)).Destino);
    }

    [Fact]
    public async Task Editar_un_viaje_ajeno_devuelve_prohibido()
    {
        var viajeId = await SembrarViajeAsync();

        var resultado = await EditarAsync(viajeId, Request(), conductorId: Guid.NewGuid());

        Assert.Equal("VIAJE_NO_ES_PROPIETARIO", resultado.Error.Code);
    }

    [Fact]
    public async Task Completar_viaje_notifica_al_pasajero_y_tambien_invita_al_conductor_a_calificar()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 2);

        var enCurso = await CambiarEstadoAsync(viajeId, EstadoViaje.EnCurso);
        Assert.True(enCurso.IsSuccess, enCurso.IsFailure ? enCurso.Error.Code : "");

        var completado = await CambiarEstadoAsync(viajeId, EstadoViaje.Completado);
        Assert.True(completado.IsSuccess, completado.IsFailure ? completado.Error.Code : "");

        await using var db = NuevoContexto();
        Assert.Contains(db.Notificaciones, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ViajeCompletado);
        Assert.Contains(db.Notificaciones, n => n.UsuarioId == _conductorId && n.Tipo == TipoNotificacion.ViajeCompletado);
    }

    [Fact]
    public async Task Completar_viaje_sin_pasajeros_no_notifica_al_conductor()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3);

        await CambiarEstadoAsync(viajeId, EstadoViaje.EnCurso);
        await CambiarEstadoAsync(viajeId, EstadoViaje.Completado);

        await using var db = NuevoContexto();
        Assert.DoesNotContain(db.Notificaciones, n => n.UsuarioId == _conductorId);
    }

    [Fact]
    public async Task Cancelar_con_un_mensaje_del_conductor_lo_agrega_a_la_notificacion()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);

        await CambiarEstadoAsync(viajeId, EstadoViaje.Cancelado, mensaje: "Se ponchó una llanta.");

        await using var db = NuevoContexto();
        Assert.Contains(db.Notificaciones, n => n.UsuarioId == _pasajeroId
            && n.Mensaje.Contains("Mensaje del conductor: Se ponchó una llanta."));
    }

    [Fact]
    public async Task Cancelar_viaje_notifica_al_pasajero_que_tenia_una_reserva_activa()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);

        var resultado = await CambiarEstadoAsync(viajeId, EstadoViaje.Cancelado);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        await using var db = NuevoContexto();
        Assert.Contains(db.Notificaciones, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ViajeCancelado
                                                && n.Mensaje.Contains("canceló el viaje"));
    }

    /// <summary>
    /// HU-07 confirma toda reserva al crearse, así que hoy nunca queda Pendiente cuando el viaje avanza
    /// de estado; esta prueba fuerza ese estado por reflexión para verificar que, si una futura revisión
    /// manual del conductor la reintrodujera, el viaje expira esa reserva y avisa correctamente.
    /// </summary>
    [Fact]
    public async Task Iniciar_un_viaje_con_una_reserva_pendiente_la_expira_y_avisa_que_no_se_confirmo()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);
        await using (var db = NuevoContexto())
        {
            var reserva = await db.Reservas.SingleAsync(r => r.ViajeId == viajeId);
            typeof(Reserva).GetProperty(nameof(Reserva.Estado))!.SetValue(reserva, EstadoReserva.Pendiente);
            await db.SaveChangesAsync();
        }

        var resultado = await CambiarEstadoAsync(viajeId, EstadoViaje.EnCurso);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        await using var verificar = NuevoContexto();
        Assert.Equal(EstadoReserva.Rechazada, (await verificar.Reservas.SingleAsync(r => r.ViajeId == viajeId)).Estado);
        Assert.Contains(verificar.Notificaciones, n => n.UsuarioId == _pasajeroId && n.Tipo == TipoNotificacion.ReservaRechazada
                                                        && n.Mensaje.Contains("salió sin confirmar tu solicitud"));
    }

    [Fact]
    public async Task Publicar_un_viaje_nuevo_notifica_a_los_demas_usuarios_activos()
    {
        await SembrarConductorYOtroUsuarioAsync();

        var resultado = await PublicarAsync(PublicarRequest(publicar: true));

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        await using var db = NuevoContexto();
        Assert.Contains(
            db.Notificaciones,
            n => n.UsuarioId == _otroUsuarioId && n.Tipo == TipoNotificacion.NuevoViajeDisponible);
        Assert.DoesNotContain(db.Notificaciones, n => n.UsuarioId == _conductorId);
    }

    [Fact]
    public async Task Publicar_como_borrador_no_notifica_a_nadie()
    {
        await SembrarConductorYOtroUsuarioAsync();

        var resultado = await PublicarAsync(PublicarRequest(publicar: false));

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        await using var db = NuevoContexto();
        Assert.Empty(db.Notificaciones);
    }

    [Fact]
    public async Task Publicar_un_borrador_existente_notifica_a_los_demas_usuarios_activos()
    {
        await SembrarConductorYOtroUsuarioAsync();
        var borrador = await PublicarAsync(PublicarRequest(publicar: false));

        var resultado = await CambiarEstadoAsync(borrador.Value.Id, EstadoViaje.Programado);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        await using var db = NuevoContexto();
        Assert.Contains(
            db.Notificaciones,
            n => n.UsuarioId == _otroUsuarioId && n.Tipo == TipoNotificacion.NuevoViajeDisponible);
    }

    [Fact]
    public async Task Buscar_filtra_por_destino_punto_y_fecha_y_ordena_por_menor_aporte()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3);
        await using (var db = NuevoContexto())
        {
            var viaje = await db.Viajes.FirstAsync(v => v.Id == viajeId);
            var fechaSalida = viaje.FechaSalida;

            var resultado = await BuscarAsync(new BuscarViajesQuery(Destino: "pachuca"));
            Assert.Equal(1, resultado.Total);

            Assert.Equal(0, (await BuscarAsync(new BuscarViajesQuery(Destino: "tula"))).Total);
            Assert.Equal(1, (await BuscarAsync(new BuscarViajesQuery(PuntoEncuentroId: 1))).Total);
            Assert.Equal(0, (await BuscarAsync(new BuscarViajesQuery(PuntoEncuentroId: 2))).Total);
            Assert.Equal(1, (await BuscarAsync(new BuscarViajesQuery(Fecha: DateOnly.FromDateTime(fechaSalida.UtcDateTime)))).Total);
            Assert.Equal(1, (await BuscarAsync(new BuscarViajesQuery(Orden: OrdenViajes.MenorAporte))).Total);
            Assert.Equal(1, (await BuscarAsync(new BuscarViajesQuery(Orden: OrdenViajes.Calificacion))).Total);
        }
    }

    [Fact]
    public async Task Buscar_no_incluye_viajes_sin_cupo_ni_borradores_ni_ya_iniciados()
    {
        var lleno = await SembrarViajeAsync(asientos: 1, asientosReservados: 1);
        await using var db = NuevoContexto();
        var vehiculo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);
        var borrador = Viaje.Crear(
            _conductorId, vehiculo, 1, "Otro destino", null, null,
            DateTimeOffset.UtcNow.AddHours(2), 3, 160m, "Nota", [], publicar: false, DateTimeOffset.UtcNow).Value;
        db.Viajes.Add(borrador);
        await db.SaveChangesAsync();

        var resultado = await BuscarAsync(new BuscarViajesQuery());

        Assert.DoesNotContain(resultado.Items, v => v.Id == lleno);
        Assert.DoesNotContain(resultado.Items, v => v.Id == borrador.Id);
    }

    [Fact]
    public async Task ListarPublicados_filtra_los_viajes_del_conductor_por_estado()
    {
        var viajeId = await SembrarViajeAsync();

        var programados = await ListarPublicadosAsync(_conductorId, new MisViajesQuery(EstadoViaje.Programado));
        var completados = await ListarPublicadosAsync(_conductorId, new MisViajesQuery(EstadoViaje.Completado));

        Assert.Contains(programados.Items, v => v.Id == viajeId);
        Assert.Empty(completados.Items);
    }

    [Fact]
    public async Task ObtenerDetalle_de_un_viaje_inexistente_falla()
    {
        var resultado = await ObtenerDetalleAsync(Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerDetalle_de_un_borrador_ajeno_se_trata_como_inexistente()
    {
        await SembrarConductorYOtroUsuarioAsync();
        var borrador = await PublicarAsync(PublicarRequest(publicar: false));

        var resultado = await ObtenerDetalleAsync(borrador.Value.Id, _otroUsuarioId);

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerDetalle_oculta_el_telefono_del_conductor_sin_reserva_confirmada()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3);
        await using var db = NuevoContexto();
        var pasajero = Usuario.Crear("Otro pasajero", "22300099", "7731234599", "otro2@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(pasajero);
        await db.SaveChangesAsync();

        var resultado = await ObtenerDetalleAsync(viajeId, pasajero.Id);

        Assert.True(resultado.IsSuccess);
        Assert.Null(resultado.Value.Conductor.Telefono);
    }

    [Fact]
    public async Task ObtenerDetalle_el_propietario_ve_las_solicitudes_de_reserva()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);

        var comoConductor = await ObtenerDetalleAsync(viajeId, _conductorId);
        var comoPasajero = await ObtenerDetalleAsync(viajeId, _pasajeroId);

        Assert.True(comoConductor.IsSuccess);
        Assert.NotNull(comoConductor.Value.Solicitudes);
        Assert.Single(comoConductor.Value.Solicitudes!);
        Assert.Null(comoPasajero.Value.Solicitudes);
        Assert.NotNull(comoPasajero.Value.MiReserva);
    }

    [Fact]
    public async Task ObtenerDetalle_no_comparte_el_telefono_del_pasajero_con_la_reserva_cancelada()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);
        Guid otroPasajeroId;
        await using (var db = NuevoContexto())
        {
            var otro = Usuario.Crear("Otro pasajero", "22300099", "7731234599", "otro99@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
            db.Usuarios.Add(otro);
            otroPasajeroId = otro.Id;
            var viaje = await db.Viajes.Include(v => v.Reservas).FirstAsync(v => v.Id == viajeId);
            var reservaCancelada = Reserva.Crear(viaje, otro.Id, 1, DateTimeOffset.UtcNow).Value;
            db.Reservas.Add(reservaCancelada);
            await db.SaveChangesAsync();
            Assert.True(reservaCancelada.Cancelar(viaje, DateTimeOffset.UtcNow).IsSuccess);
            await db.SaveChangesAsync();
        }

        var resultado = await ObtenerDetalleAsync(viajeId, _conductorId);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        var solicitudCancelada = resultado.Value.Solicitudes!.Single(s => s.Pasajero.Id == otroPasajeroId);
        Assert.Null(solicitudCancelada.Pasajero.Telefono);
        var solicitudConfirmada = resultado.Value.Solicitudes!.Single(s => s.Pasajero.Id == _pasajeroId);
        Assert.NotNull(solicitudConfirmada.Pasajero.Telefono);

        // Desde el otro lado: quien tiene la reserva cancelada tampoco ve el teléfono del conductor.
        var comoPasajeroCancelado = await ObtenerDetalleAsync(viajeId, otroPasajeroId);
        Assert.Null(comoPasajeroCancelado.Value.Conductor.Telefono);
    }

    [Fact]
    public async Task ObtenerDetalle_incluye_las_paradas_intermedias()
    {
        var viajeId = await SembrarViajeAsync(paradas: ["Plaza Juárez"]);

        var resultado = await ObtenerDetalleAsync(viajeId, _conductorId);

        Assert.True(resultado.IsSuccess);
        var parada = Assert.Single(resultado.Value.Paradas);
        Assert.Equal("Plaza Juárez", parada.Nombre);
    }

    [Fact]
    public async Task Publicar_con_un_conductor_inexistente_o_inactivo_falla()
    {
        var resultado = await PublicarAsync(PublicarRequest(), conductorId: Guid.NewGuid());

        Assert.Equal("USUARIO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Publicar_siendo_pasajero_sin_vehiculo_no_esta_autorizado()
    {
        await using var db = NuevoContexto();
        var pasajero = Usuario.Crear("Pasajero sin auto", "22300050", "7731234550", "pasajero50@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        db.Usuarios.Add(pasajero);
        await db.SaveChangesAsync();

        var resultado = await PublicarAsync(PublicarRequest(), conductorId: pasajero.Id);

        Assert.Equal("AUTH_ROL_NO_AUTORIZADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Publicar_sin_indicar_vehiculo_y_sin_vehiculos_activos_falla()
    {
        await using var db = NuevoContexto();
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "", Activo = true });
        var conductor = Usuario.Crear("Conductor sin auto activo", "22300051", "7731234551", "conductor51@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        db.Usuarios.Add(conductor);
        await db.SaveChangesAsync();

        var resultado = await PublicarAsync(PublicarRequest(), conductorId: conductor.Id);

        Assert.Equal("VEHICULO_NO_REGISTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Publicar_indicando_un_vehiculo_que_no_le_pertenece_falla()
    {
        await SembrarConductorYOtroUsuarioAsync();

        var resultado = await PublicarAsync(
            PublicarRequest() with { VehiculoId = Guid.NewGuid() }, conductorId: _conductorId);

        Assert.Equal("VEHICULO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Publicar_con_un_punto_de_encuentro_invalido_falla()
    {
        await SembrarConductorYOtroUsuarioAsync();

        var resultado = await PublicarAsync(PublicarRequest() with { PuntoEncuentroId = 999 });

        Assert.Equal("VIAJE_PUNTO_ENCUENTRO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task Publicar_con_una_fecha_de_salida_ya_pasada_falla()
    {
        await SembrarConductorYOtroUsuarioAsync();

        var resultado = await PublicarAsync(PublicarRequest() with { FechaSalida = DateTimeOffset.UtcNow.AddHours(-1) });

        Assert.Equal("VIAJE_FECHA_PASADA", resultado.Error.Code);
    }

    [Fact]
    public async Task Publicar_sin_mandar_paradas_las_deja_vacias_en_vez_de_fallar()
    {
        await SembrarConductorYOtroUsuarioAsync();

        var resultado = await PublicarAsync(PublicarRequest() with { Paradas = null });

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Empty(resultado.Value.Paradas);
    }

    [Fact]
    public async Task Editar_un_viaje_inexistente_falla()
    {
        var resultado = await EditarAsync(Guid.NewGuid(), Request());

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Editar_con_un_punto_de_encuentro_invalido_falla()
    {
        var viajeId = await SembrarViajeAsync();

        var resultado = await EditarAsync(viajeId, Request(puntoEncuentroId: 999));

        Assert.Equal("VIAJE_PUNTO_ENCUENTRO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task CambiarEstado_de_un_viaje_inexistente_falla()
    {
        var resultado = await CambiarEstadoAsync(Guid.NewGuid(), EstadoViaje.EnCurso);

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task CambiarEstado_un_viaje_ajeno_falla()
    {
        var viajeId = await SembrarViajeAsync();

        var resultado = await CambiarEstadoAsync(viajeId, EstadoViaje.EnCurso, conductorId: Guid.NewGuid());

        Assert.Equal("VIAJE_NO_ES_PROPIETARIO", resultado.Error.Code);
    }

    [Fact]
    public async Task CambiarEstado_una_transicion_invalida_falla()
    {
        var viajeId = await SembrarViajeAsync();

        var resultado = await CambiarEstadoAsync(viajeId, EstadoViaje.Completado);

        Assert.Equal("VIAJE_TRANSICION_INVALIDA", resultado.Error.Code);
    }

    [Fact]
    public async Task ActualizarUbicacion_de_un_viaje_inexistente_o_ajeno_falla()
    {
        var viajeId = await SembrarViajeAsync();

        var inexistente = await ActualizarUbicacionAsync(_conductorId, Guid.NewGuid(), new UbicacionRequest(20.05, -99.3));
        var ajeno = await ActualizarUbicacionAsync(Guid.NewGuid(), viajeId, new UbicacionRequest(20.05, -99.3));

        Assert.Equal("VIAJE_NO_ENCONTRADO", inexistente.Error.Code);
        Assert.Equal("VIAJE_NO_ES_PROPIETARIO", ajeno.Error.Code);
    }

    [Fact]
    public async Task ActualizarUbicacion_de_un_viaje_cancelado_falla()
    {
        var viajeId = await SembrarViajeAsync();
        await CambiarEstadoAsync(viajeId, EstadoViaje.Cancelado);

        var resultado = await ActualizarUbicacionAsync(_conductorId, viajeId, new UbicacionRequest(20.05, -99.3));

        Assert.Equal("VIAJE_UBICACION_NO_PERMITIDA", resultado.Error.Code);
    }

    [Fact]
    public async Task ActualizarUbicacion_guarda_las_coordenadas()
    {
        var viajeId = await SembrarViajeAsync();
        await CambiarEstadoAsync(viajeId, EstadoViaje.EnCurso);

        var resultado = await ActualizarUbicacionAsync(_conductorId, viajeId, new UbicacionRequest(20.05, -99.3));

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        await using var db = NuevoContexto();
        var viaje = await db.Viajes.FirstAsync(v => v.Id == viajeId);
        Assert.Equal(20.05, viaje.UbicacionLatitud);
        Assert.Equal(-99.3, viaje.UbicacionLongitud);
    }

    [Fact]
    public async Task ObtenerUbicacion_de_un_viaje_inexistente_falla()
    {
        var resultado = await ObtenerUbicacionAsync(_conductorId, Guid.NewGuid());

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerUbicacion_sin_haber_participado_en_el_viaje_falla()
    {
        var viajeId = await SembrarViajeAsync();

        var resultado = await ObtenerUbicacionAsync(Guid.NewGuid(), viajeId);

        Assert.Equal("VIAJE_ACCESO_DENEGADO", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerUbicacion_sin_que_el_conductor_la_haya_compartido_aun_falla()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);

        var resultado = await ObtenerUbicacionAsync(_pasajeroId, viajeId);

        Assert.Equal("VIAJE_UBICACION_NO_DISPONIBLE", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerUbicacion_devuelve_las_coordenadas_compartidas_por_el_conductor()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);
        await CambiarEstadoAsync(viajeId, EstadoViaje.EnCurso);
        await ActualizarUbicacionAsync(_conductorId, viajeId, new UbicacionRequest(20.05, -99.3));

        var resultado = await ObtenerUbicacionAsync(_pasajeroId, viajeId);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal(20.05, resultado.Value.Latitud);
    }

    [Fact]
    public async Task ObtenerResumenAporte_de_un_viaje_inexistente_falla()
    {
        var resultado = await ObtenerResumenAporteAsync(_conductorId, Guid.NewGuid());

        Assert.Equal("VIAJE_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerResumenAporte_sin_haber_participado_en_el_viaje_falla()
    {
        var viajeId = await SembrarViajeAsync();

        var resultado = await ObtenerResumenAporteAsync(Guid.NewGuid(), viajeId);

        Assert.Equal("VIAJE_ACCESO_DENEGADO", resultado.Error.Code);
    }

    [Fact]
    public async Task ObtenerResumenAporte_reparte_el_gasto_solo_entre_las_reservas_confirmadas()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 2);

        var resultado = await ObtenerResumenAporteAsync(_conductorId, viajeId);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal(1, resultado.Value.PasajerosConfirmados);
        Assert.Equal(2, resultado.Value.AsientosConfirmados);
        Assert.Equal(0, resultado.Value.AportesPagados);
    }

    [Fact]
    public async Task ObtenerResumenAporte_sin_reservas_confirmadas_usa_el_aporte_publicado()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3);

        var resultado = await ObtenerResumenAporteAsync(_conductorId, viajeId);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal(0, resultado.Value.AsientosConfirmados);
        await using var db = NuevoContexto();
        var viaje = await db.Viajes.FirstAsync(v => v.Id == viajeId);
        Assert.Equal(viaje.AportePorAsiento, resultado.Value.AportePorAsiento);
    }

    [Fact]
    public async Task ObtenerResumenAporte_no_cuenta_las_reservas_canceladas()
    {
        var viajeId = await SembrarViajeAsync(asientos: 3, asientosReservados: 1);
        await using (var db = NuevoContexto())
        {
            var viaje = await db.Viajes.Include(v => v.Reservas).FirstAsync(v => v.Id == viajeId);
            var activa = viaje.Reservas.Single();
            Assert.True(activa.Cancelar(viaje, DateTimeOffset.UtcNow).IsSuccess);
            await db.SaveChangesAsync();
        }

        var resultado = await ObtenerResumenAporteAsync(_conductorId, viajeId);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal(0, resultado.Value.PasajerosConfirmados);
        Assert.Equal(0, resultado.Value.AsientosConfirmados);
    }

    private sealed class PushFalso : IPushSender
    {
        public string? PublicKey => null;

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyCollection<SuscripcionPush> suscripciones, PushMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
