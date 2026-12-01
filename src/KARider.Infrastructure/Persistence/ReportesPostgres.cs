using System.Data;
using System.Data.Common;
using KARider.Application.Abstractions;
using KARider.Application.Features.Reportes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace KARider.Infrastructure.Persistence;

/// <summary>
/// T-13: llama a las funciones almacenadas de PostgreSQL (migración Sprint5_ProcedimientosAlmacenados) con la
/// misma conexión del <see cref="AppDbContext"/>. Los parámetros siempre van como parámetros de Npgsql, nunca
/// concatenados en el texto SQL.
/// </summary>
public sealed class ReportesPostgres(AppDbContext db) : IReportesBaseDatos
{
    public Task<IReadOnlyList<ViajesPorDestinoDto>> ViajesPorDestinoAsync(DateTimeOffset desde, DateTimeOffset hasta, CancellationToken cancellationToken = default) =>
        ConsultarAsync(ComandoViajesPorDestino(desde, hasta), LeerViajesPorDestino, cancellationToken);

    public Task<IReadOnlyList<ConductorDestacadoDto>> ConductoresDestacadosAsync(int limite, CancellationToken cancellationToken = default) =>
        ConsultarAsync(ComandoConductoresDestacados(limite), LeerConductorDestacado, cancellationToken);

    public static NpgsqlCommand ComandoViajesPorDestino(DateTimeOffset desde, DateTimeOffset hasta)
    {
        var comando = new NpgsqlCommand(
            "SELECT destino, viajes_publicados, viajes_completados, viajes_cancelados, asientos_ofrecidos, " +
            "asientos_reservados, ocupacion_porcentaje FROM fn_reporte_viajes_por_destino(@desde, @hasta)");
        comando.Parameters.Add(new NpgsqlParameter("desde", NpgsqlDbType.TimestampTz) { Value = desde.ToUniversalTime() });
        comando.Parameters.Add(new NpgsqlParameter("hasta", NpgsqlDbType.TimestampTz) { Value = hasta.ToUniversalTime() });
        return comando;
    }

    public static NpgsqlCommand ComandoConductoresDestacados(int limite)
    {
        var comando = new NpgsqlCommand(
            "SELECT conductor_id, nombre_completo, viajes_completados, pasajeros_llevados, calificacion_promedio, " +
            "total_calificaciones FROM fn_ranking_conductores(@limite)");
        comando.Parameters.Add(new NpgsqlParameter("limite", NpgsqlDbType.Integer) { Value = limite });
        return comando;
    }

    public static ViajesPorDestinoDto LeerViajesPorDestino(DbDataReader fila) => new(
        fila.GetString(0),
        fila.GetInt32(1),
        fila.GetInt32(2),
        fila.GetInt32(3),
        fila.GetInt32(4),
        fila.GetInt32(5),
        fila.IsDBNull(6) ? 0m : fila.GetDecimal(6));

    public static ConductorDestacadoDto LeerConductorDestacado(DbDataReader fila) => new(
        fila.GetGuid(0),
        fila.GetString(1),
        fila.GetInt32(2),
        fila.GetInt32(3),
        fila.GetDecimal(4),
        fila.GetInt32(5));

    /// <summary>Lee todas las filas de un resultado con la función de lectura indicada.</summary>
    public static async Task<IReadOnlyList<T>> LeerTodasAsync<T>(DbDataReader lector, Func<DbDataReader, T> leer, CancellationToken ct)
    {
        var filas = new List<T>();
        while (await lector.ReadAsync(ct))
        {
            filas.Add(leer(lector));
        }

        return filas;
    }

    private async Task<IReadOnlyList<T>> ConsultarAsync<T>(NpgsqlCommand comando, Func<DbDataReader, T> leer, CancellationToken ct)
    {
        var conexion = (NpgsqlConnection)db.Database.GetDbConnection();
        var abrir = conexion.State != ConnectionState.Open;
        if (abrir)
        {
            await conexion.OpenAsync(ct);
        }

        try
        {
            await using (comando)
            {
                comando.Connection = conexion;
                await using var lector = await comando.ExecuteReaderAsync(ct);
                return await LeerTodasAsync(lector, leer, ct);
            }
        }
        finally
        {
            if (abrir)
            {
                await conexion.CloseAsync();
            }
        }
    }
}
