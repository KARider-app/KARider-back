using System.Data;
using KARider.Infrastructure.Persistence;
using NpgsqlTypes;

namespace KARider.UnitTests.Infrastructure;

/// <summary>
/// T-13: comandos y lectura de resultados de las funciones almacenadas, sin base de datos. La ejecución real
/// contra PostgreSQL se comprueba en el workflow «Migraciones de BD».
/// </summary>
public sealed class ReportesPostgresTests
{
    [Fact]
    public void El_reporte_por_destino_llama_a_la_funcion_con_parametros_en_UTC()
    {
        var desde = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(-6));
        var hasta = desde.AddDays(30);

        using var comando = ReportesPostgres.ComandoViajesPorDestino(desde, hasta);

        Assert.Contains("FROM fn_reporte_viajes_por_destino(@desde, @hasta)", comando.CommandText);
        Assert.Equal(NpgsqlDbType.TimestampTz, comando.Parameters["desde"].NpgsqlDbType);
        Assert.Equal(TimeSpan.Zero, ((DateTimeOffset)comando.Parameters["desde"].Value!).Offset);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 0, 0, TimeSpan.Zero), comando.Parameters["desde"].Value);
        Assert.Equal(hasta.ToUniversalTime(), comando.Parameters["hasta"].Value);
    }

    [Fact]
    public void El_ranking_llama_a_la_funcion_con_el_limite_como_parametro()
    {
        using var comando = ReportesPostgres.ComandoConductoresDestacados(7);

        Assert.Contains("FROM fn_ranking_conductores(@limite)", comando.CommandText);
        Assert.Equal(NpgsqlDbType.Integer, comando.Parameters["limite"].NpgsqlDbType);
        Assert.Equal(7, comando.Parameters["limite"].Value);
    }

    [Fact]
    public async Task Lee_las_filas_del_reporte_por_destino()
    {
        var tabla = new DataTable();
        foreach (var (nombre, tipo) in new[]
                 {
                     ("destino", typeof(string)), ("viajes_publicados", typeof(int)), ("viajes_completados", typeof(int)),
                     ("viajes_cancelados", typeof(int)), ("asientos_ofrecidos", typeof(int)),
                     ("asientos_reservados", typeof(int)), ("ocupacion_porcentaje", typeof(decimal)),
                 })
        {
            tabla.Columns.Add(nombre, tipo);
        }

        tabla.Rows.Add("Tula Centro", 2, 1, 0, 6, 2, 33.3m);
        tabla.Rows.Add("Pachuca", 1, 0, 1, 2, 0, DBNull.Value);

        await using var lector = tabla.CreateDataReader();
        var filas = await ReportesPostgres.LeerTodasAsync(lector, ReportesPostgres.LeerViajesPorDestino, default);

        Assert.Equal(2, filas.Count);
        Assert.Equal(new("Tula Centro", 2, 1, 0, 6, 2, 33.3m), filas[0]);
        Assert.Equal(0m, filas[1].OcupacionPorcentaje);
    }

    [Fact]
    public async Task Lee_las_filas_del_ranking_de_conductores()
    {
        var id = Guid.NewGuid();
        var tabla = new DataTable();
        tabla.Columns.Add("conductor_id", typeof(Guid));
        tabla.Columns.Add("nombre_completo", typeof(string));
        tabla.Columns.Add("viajes_completados", typeof(int));
        tabla.Columns.Add("pasajeros_llevados", typeof(int));
        tabla.Columns.Add("calificacion_promedio", typeof(decimal));
        tabla.Columns.Add("total_calificaciones", typeof(int));
        tabla.Rows.Add(id, "Ana Conductora", 1, 2, 4.5m, 2);

        await using var lector = tabla.CreateDataReader();
        var filas = await ReportesPostgres.LeerTodasAsync(lector, ReportesPostgres.LeerConductorDestacado, default);

        Assert.Equal(new(id, "Ana Conductora", 1, 2, 4.5m, 2), Assert.Single(filas));
    }
}
