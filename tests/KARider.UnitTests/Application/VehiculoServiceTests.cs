using KARider.Application.Features.Auth;
using KARider.Application.Features.Vehiculos;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KARider.UnitTests.Application;

/// <summary>
/// Cada fase usa su propio AppDbContext (como ocurriría entre peticiones HTTP reales): evita que el
/// proveedor InMemory confunda el seguimiento de cambios al reutilizar un mismo contexto ya rastreado.
/// </summary>
public sealed class VehiculoServiceTests
{
    private readonly string _baseDatos = Guid.NewGuid().ToString();
    private Guid _conductorId;

    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_baseDatos)
        .Options);

    private VehiculoService Servicio(AppDbContext db) => new(db);

    private static VehiculoRequest Request(
        string modelo = "Nissan Versa", string color = "Azul", int anio = 2022, string placas = "HNX-421-C", int capacidad = 4) =>
        new(modelo, color, anio, placas, capacidad);

    private async Task SembrarConductorAsync(Rol rol = Rol.Pasajero)
    {
        await using var db = NuevoContexto();
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "ISC" });
        var usuario = Usuario.Crear("Conductor de prueba", "22300001", "7731234567", "conductor@uttt.edu.mx", "hash", rol, 1, 1);
        db.Usuarios.Add(usuario);
        _conductorId = usuario.Id;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Listar_solo_incluye_los_vehiculos_activos_del_usuario_por_antiguedad()
    {
        await SembrarConductorAsync(Rol.Conductor);
        await using (var db = NuevoContexto())
        {
            var viejo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
            db.Vehiculos.Add(viejo);
            await db.SaveChangesAsync();
            // CreadoEn lo sella AppDbContext con DateTimeOffset.UtcNow: una pequeña espera evita que
            // dos vehículos creados en la misma prueba queden con la misma marca de tiempo.
            await Task.Delay(15);
            var nuevo = Vehiculo.Crear(_conductorId, "Chevrolet Aveo", "Gris", 2020, "HKL-100-A", 4);
            db.Vehiculos.Add(nuevo);
            var eliminado = Vehiculo.Crear(_conductorId, "Viejo", "Rojo", 2010, "ABC-000-X", 4);
            eliminado.Desactivar();
            db.Vehiculos.Add(eliminado);
            await db.SaveChangesAsync();
        }

        await using var verificacion = NuevoContexto();
        var vehiculos = await Servicio(verificacion).ListarAsync(_conductorId, default);

        Assert.Equal(["HNX-421-C", "HKL-100-A"], vehiculos.Select(v => v.Placas));
    }

    [Fact]
    public async Task Registrar_con_un_usuario_inexistente_falla()
    {
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).RegistrarAsync(Guid.NewGuid(), Request(), default);

        Assert.Equal("USUARIO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Registrar_con_placas_ya_activas_falla()
    {
        await SembrarConductorAsync();
        await using (var db = NuevoContexto())
        {
            await Servicio(db).RegistrarAsync(_conductorId, Request(placas: "hnx421bcd"), default);
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).RegistrarAsync(_conductorId, Request(placas: "HNX421BCD"), default);

        Assert.Equal("VEHICULO_PLACAS_DUPLICADAS", resultado.Error.Code);
    }

    [Fact]
    public async Task Registrar_un_vehiculo_promueve_al_pasajero_a_conductor()
    {
        await SembrarConductorAsync(Rol.Pasajero);
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).RegistrarAsync(_conductorId, Request(), default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal("HNX-421-C", resultado.Value.Placas);
        await using var verificacion = NuevoContexto();
        Assert.Equal(Rol.Conductor, (await verificacion.Usuarios.FirstAsync(u => u.Id == _conductorId)).Rol);
    }

    [Fact]
    public async Task Actualizar_un_vehiculo_inexistente_o_ajeno_falla()
    {
        await SembrarConductorAsync(Rol.Conductor);
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).ActualizarAsync(_conductorId, Guid.NewGuid(), Request(), default);

        Assert.Equal("VEHICULO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Actualizar_con_placas_que_ya_usa_otro_vehiculo_activo_falla()
    {
        await SembrarConductorAsync(Rol.Conductor);
        Guid vehiculoId;
        await using (var db = NuevoContexto())
        {
            var registrado = await Servicio(db).RegistrarAsync(_conductorId, Request(placas: "AAA-111-A"), default);
            vehiculoId = registrado.Value.Id;
            await Servicio(db).RegistrarAsync(_conductorId, Request(placas: "BBB-222-B"), default);
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).ActualizarAsync(_conductorId, vehiculoId, Request(placas: "BBB-222-B"), default);

        Assert.Equal("VEHICULO_PLACAS_DUPLICADAS", resultado.Error.Code);
    }

    [Fact]
    public async Task Actualizar_con_menos_capacidad_que_un_viaje_activo_ya_publicado_falla()
    {
        await SembrarConductorAsync(Rol.Conductor);
        await using var db = NuevoContexto();
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "", Activo = true });
        var vehiculo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);
        var viaje = Viaje.Crear(
            _conductorId, vehiculo, 1, "Pachuca", null, null,
            DateTimeOffset.UtcNow.AddHours(2), 4, 160m, "Nota", [], publicar: true, DateTimeOffset.UtcNow).Value;
        db.Viajes.Add(viaje);
        await db.SaveChangesAsync();

        var resultado = await Servicio(db).ActualizarAsync(_conductorId, vehiculo.Id, Request(capacidad: 2), default);

        Assert.Equal("VEHICULO_CAPACIDAD_INSUFICIENTE", resultado.Error.Code);
    }

    [Fact]
    public async Task Actualizar_guarda_los_nuevos_datos()
    {
        await SembrarConductorAsync(Rol.Conductor);
        Guid vehiculoId;
        await using (var db = NuevoContexto())
        {
            var registrado = await Servicio(db).RegistrarAsync(_conductorId, Request(), default);
            vehiculoId = registrado.Value.Id;
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).ActualizarAsync(
            _conductorId, vehiculoId, Request(modelo: "Versa Actualizado", color: "Gris"), default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.Equal("Versa Actualizado", resultado.Value.Modelo);
        Assert.Equal("Gris", resultado.Value.Color);
    }

    [Fact]
    public async Task Eliminar_un_vehiculo_inexistente_o_ajeno_falla()
    {
        await SembrarConductorAsync(Rol.Conductor);
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).EliminarAsync(_conductorId, Guid.NewGuid(), default);

        Assert.Equal("VEHICULO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Eliminar_un_vehiculo_con_viajes_activos_falla()
    {
        await SembrarConductorAsync(Rol.Conductor);
        await using var db = NuevoContexto();
        db.PuntosEncuentro.Add(new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "", Activo = true });
        var vehiculo = Vehiculo.Crear(_conductorId, "Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        db.Vehiculos.Add(vehiculo);
        var viaje = Viaje.Crear(
            _conductorId, vehiculo, 1, "Pachuca", null, null,
            DateTimeOffset.UtcNow.AddHours(2), 4, 160m, "Nota", [], publicar: true, DateTimeOffset.UtcNow).Value;
        db.Viajes.Add(viaje);
        await db.SaveChangesAsync();

        var resultado = await Servicio(db).EliminarAsync(_conductorId, vehiculo.Id, default);

        Assert.Equal("VEHICULO_CON_VIAJES_ACTIVOS", resultado.Error.Code);
    }

    [Fact]
    public async Task Eliminar_desactiva_el_vehiculo_sin_viajes_activos()
    {
        await SembrarConductorAsync(Rol.Conductor);
        Guid vehiculoId;
        await using (var db = NuevoContexto())
        {
            var registrado = await Servicio(db).RegistrarAsync(_conductorId, Request(), default);
            vehiculoId = registrado.Value.Id;
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).EliminarAsync(_conductorId, vehiculoId, default);

        Assert.True(resultado.IsSuccess);
        await using var verificacion = NuevoContexto();
        Assert.False((await verificacion.Vehiculos.FirstAsync(v => v.Id == vehiculoId)).Activo);
    }
}
