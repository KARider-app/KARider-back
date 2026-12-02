using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KARider.UnitTests.Infrastructure;

/// <summary>
/// Prueba que solo corre si hay un PostgreSQL de pruebas en la variable de entorno KARIDER_PRUEBAS_PG
/// (en CI lo crea el workflow; en local, un contenedor de Docker). Nunca debe apuntar a Neon.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "KARIDER_PRUEBAS_PG";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Sin PostgreSQL de pruebas ({Variable}).";
        }
    }
}

/// <summary>Igual que <see cref="PostgresFactAttribute"/>, para pruebas con varios casos.</summary>
public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        Skip = new PostgresFactAttribute().Skip;
    }
}

/// <summary>
/// T-13: los procedimientos almacenados y las funciones contra PostgreSQL real, con las migraciones aplicadas igual
/// que en producción. Cada prueba usa sus propios datos (identificadores nuevos), así que no chocan entre sí.
/// </summary>
public sealed class ReportesPostgresIntegracionTests : IAsyncLifetime
{
    private readonly Guid _conductorId = Guid.NewGuid();
    private readonly Guid _pasajeroId = Guid.NewGuid();
    private readonly Guid _viajeCompletadoId = Guid.NewGuid();
    private readonly string _destino = "Destino prueba " + Guid.NewGuid().ToString("N")[..8];
    private AppDbContext? _db;

    private AppDbContext Db => _db ?? throw new InvalidOperationException("Sin base de datos de pruebas.");

    public async Task InitializeAsync()
    {
        var conexion = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(conexion))
        {
            return;
        }

        // Las mismas opciones que la API (snake_case y la tabla de historial de migraciones).
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(conexion, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            .Options);
        await _db.Database.MigrateAsync();
        await SembrarAsync();
    }

    public async Task DisposeAsync()
    {
        if (_db is not null)
        {
            await _db.DisposeAsync();
        }
    }

    private async Task SembrarAsync()
    {
        // Matrículas distintas por prueba (1xxxxxxx el conductor y 2xxxxxxx el pasajero).
        var sufijo = Random.Shared.Next(0, 10_000_000).ToString("D7", System.Globalization.CultureInfo.InvariantCulture);
        var matriculaConductor = "1" + sufijo;
        var vehiculoId = Guid.NewGuid();
        var viajeProgramadoId = Guid.NewGuid();
        var correoConductor = $"c{sufijo}@uttt.edu.mx";
        var correoPasajero = $"p{sufijo}@uttt.edu.mx";
        var matriculaPasajero = "2" + sufijo;

        await Db.Database.ExecuteSqlAsync($"""
            INSERT INTO usuarios (id, nombre_completo, matricula, telefono, correo_institucional, password_hash, rol, carrera_id,
                                  correo_verificado, activo, calificacion_promedio, total_calificaciones, intentos_fallidos,
                                  security_stamp, creado_en)
            VALUES ({_conductorId}, 'Conductora de prueba', {matriculaConductor}, '7730000000', {correoConductor}, 'x', 'Conductor', 1,
                    true, true, 4.50, 2, 0, 's', now()),
                   ({_pasajeroId}, 'Pasajero de prueba', {matriculaPasajero}, '7730000001', {correoPasajero}, 'x', 'Pasajero', 1,
                    true, true, 0, 0, 0, 's', now())
            """);
        await Db.Database.ExecuteSqlAsync($"""
            INSERT INTO vehiculos (id, conductor_id, modelo, color, anio, placas, capacidad, verificado, activo, creado_en)
            VALUES ({vehiculoId}, {_conductorId}, 'Versa', 'Azul', 2022, {"P" + sufijo}, 4, false, true, now())
            """);
        await Db.Database.ExecuteSqlAsync($"""
            INSERT INTO viajes (id, conductor_id, vehiculo_id, punto_encuentro_id, destino, fecha_salida, asientos_ofrecidos,
                                asientos_disponibles, gasto_total, aporte_por_asiento, estado, ubicacion_latitud,
                                ubicacion_longitud, ubicacion_actualizada_en, creado_en)
            VALUES ({_viajeCompletadoId}, {_conductorId}, {vehiculoId}, 1, {_destino}, now() - interval '1 day', 3, 1, 150, 50,
                    'Completado', 20.05, -99.34, now(), now()),
                   ({viajeProgramadoId}, {_conductorId}, {vehiculoId}, 1, {_destino}, now() + interval '1 day', 3, 3, 150, 50,
                    'Programado', NULL, NULL, NULL, now())
            """);
        await Db.Database.ExecuteSqlAsync($"""
            INSERT INTO reservas (id, viaje_id, pasajero_id, asientos, monto_aporte, folio, estado, aporte_pagado, creado_en)
            VALUES ({Guid.NewGuid()}, {_viajeCompletadoId}, {_pasajeroId}, 2, 100, {"KAR-T13-" + sufijo}, 'Completada', true, now())
            """);
    }

    [PostgresFact]
    public async Task El_reporte_por_destino_resume_los_viajes_del_rango()
    {
        var reportes = new ReportesPostgres(Db);

        var filas = await reportes.ViajesPorDestinoAsync(DateTimeOffset.UtcNow.AddDays(-7), DateTimeOffset.UtcNow.AddDays(7));

        var destino = Assert.Single(filas, f => f.Destino == _destino);
        Assert.Equal(2, destino.ViajesPublicados);
        Assert.Equal(1, destino.ViajesCompletados);
        Assert.Equal(0, destino.ViajesCancelados);
        Assert.Equal(6, destino.AsientosOfrecidos);
        Assert.Equal(2, destino.AsientosReservados);
        Assert.Equal(33.3m, destino.OcupacionPorcentaje);
    }

    [PostgresFact]
    public async Task El_ranking_incluye_al_conductor_con_sus_pasajeros()
    {
        var reportes = new ReportesPostgres(Db);

        var filas = await reportes.ConductoresDestacadosAsync(50);

        var conductora = Assert.Single(filas, f => f.ConductorId == _conductorId);
        Assert.Equal("Conductora de prueba", conductora.NombreCompleto);
        Assert.Equal(1, conductora.ViajesCompletados);
        Assert.Equal(2, conductora.PasajerosLlevados);
        Assert.Equal(4.50m, conductora.CalificacionPromedio);
    }

    [PostgresFact]
    public async Task El_procedimiento_borra_la_ubicacion_de_los_viajes_cerrados()
    {
        await Db.Database.ExecuteSqlRawAsync("CALL sp_limpiar_ubicaciones_viajes_cerrados()");

        var conUbicacion = await Db.Database
            .SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM viajes WHERE id = {_viajeCompletadoId} AND ubicacion_latitud IS NOT NULL")
            .SingleAsync();
        Assert.Equal(0, conUbicacion);
    }

    [PostgresFact]
    public async Task El_procedimiento_de_depuracion_rechaza_dias_invalidos_con_un_mensaje_claro()
    {
        var error = await Assert.ThrowsAsync<PostgresException>(
            () => Db.Database.ExecuteSqlRawAsync("CALL sp_depurar_registros_expirados(0)"));

        Assert.Equal(PostgresErrorCodes.InvalidParameterValue, error.SqlState);
        Assert.Contains("p_dias debe ser al menos 1", error.MessageText);
    }

    [PostgresFact]
    public async Task Las_funciones_de_resumen_devuelven_los_datos_del_viaje_y_del_usuario()
    {
        var monto = await Db.Database
            .SqlQuery<decimal>($"SELECT monto_comprometido AS \"Value\" FROM fn_resumen_aportes_viaje({_viajeCompletadoId})")
            .SingleAsync();
        var viajesPasajero = await Db.Database
            .SqlQuery<int>($"SELECT viajes_como_pasajero AS \"Value\" FROM fn_estadisticas_usuario({_pasajeroId})")
            .SingleAsync();

        Assert.Equal(100m, monto);
        Assert.Equal(1, viajesPasajero);
    }

    [PostgresFact]
    public async Task Si_la_conexion_ya_estaba_abierta_la_deja_abierta()
    {
        await Db.Database.OpenConnectionAsync();

        Assert.NotEmpty(await new ReportesPostgres(Db).ConductoresDestacadosAsync(50));

        Assert.Equal(System.Data.ConnectionState.Open, Db.Database.GetDbConnection().State);
    }

    [PostgresFact]
    public async Task Las_relaciones_de_las_tablas_se_pueden_recorrer_desde_el_codigo()
    {
        var calificacion = Calificacion.Crear(_viajeCompletadoId, _pasajeroId, _conductorId, Rol.Conductor, 5, null, []).Value;
        Db.Calificaciones.Add(calificacion);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var leida = await Db.Calificaciones
            .Include(c => c.Viaje).Include(c => c.Evaluador).Include(c => c.Evaluado).ThenInclude(u => u!.Vehiculos)
            .SingleAsync(c => c.Id == calificacion.Id);

        Assert.Equal(_destino, leida.Viaje!.Destino);
        Assert.Equal("Pasajero de prueba", leida.Evaluador!.NombreCompleto);
        Assert.Equal(_conductorId, Assert.Single(leida.Evaluado!.Vehiculos).Conductor!.Id);
        Assert.Equal(0, await Db.ParadasViaje.CountAsync(p => p.ViajeId == _viajeCompletadoId));
    }
}
