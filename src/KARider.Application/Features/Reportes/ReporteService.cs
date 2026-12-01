using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Domain.Common;
using Microsoft.Extensions.Options;

namespace KARider.Application.Features.Reportes;

/// <summary>Viajes publicados en un destino dentro del rango del reporte.</summary>
public sealed record ViajesPorDestinoDto(
    string Destino,
    int ViajesPublicados,
    int ViajesCompletados,
    int ViajesCancelados,
    int AsientosOfrecidos,
    int AsientosReservados,
    decimal OcupacionPorcentaje);

/// <summary>Conductor con más viajes completados y mejor calificación.</summary>
public sealed record ConductorDestacadoDto(
    Guid ConductorId,
    string NombreCompleto,
    int ViajesCompletados,
    int PasajerosLlevados,
    decimal CalificacionPromedio,
    int TotalCalificaciones);

/// <summary>
/// T-13: reportes que calcula PostgreSQL con funciones almacenadas (fn_reporte_viajes_por_destino y
/// fn_ranking_conductores). Aquí solo se validan y normalizan los parámetros; la consulta la hace
/// Infrastructure a través de <see cref="IReportesBaseDatos"/>.
/// </summary>
public sealed class ReporteService(
    IReportesBaseDatos reportes,
    IOptions<InstitucionOptions> institucion,
    TimeProvider time)
{
    public const int DiasPorDefecto = 30;
    public const int MaximoDias = 366;
    public const int ConductoresPorDefecto = 10;
    public const int MaximoConductores = 50;

    /// <summary>
    /// Viajes por destino entre <paramref name="desde"/> y <paramref name="hasta"/> (días completos, en la zona
    /// horaria de la institución). Sin fechas, los últimos 30 días hasta hoy.
    /// </summary>
    public async Task<Result<IReadOnlyList<ViajesPorDestinoDto>>> ViajesPorDestinoAsync(DateOnly? desde, DateOnly? hasta, CancellationToken ct)
    {
        var zona = TimeZoneInfo.FindSystemTimeZoneById(institucion.Value.ZonaHoraria);
        var hoy = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zona).DateTime);
        var fin = hasta ?? hoy;
        var inicio = desde ?? fin.AddDays(-(DiasPorDefecto - 1));

        if (inicio > fin)
        {
            return Error.Validation("REPORTE_RANGO_INVALIDO", "La fecha inicial no puede ser posterior a la fecha final.");
        }

        if (fin.DayNumber - inicio.DayNumber + 1 > MaximoDias)
        {
            return Error.Validation("REPORTE_RANGO_DEMASIADO_LARGO", $"El reporte abarca como máximo {MaximoDias} días.");
        }

        var filas = await reportes.ViajesPorDestinoAsync(InicioDelDia(inicio, zona), InicioDelDia(fin.AddDays(1), zona), ct);
        return Result.Success(filas);
    }

    /// <summary>Ranking de conductores; el límite se ajusta entre 1 y 50 (10 si no se indica).</summary>
    public Task<IReadOnlyList<ConductorDestacadoDto>> ConductoresDestacadosAsync(int? limite, CancellationToken ct) =>
        reportes.ConductoresDestacadosAsync(Math.Clamp(limite ?? ConductoresPorDefecto, 1, MaximoConductores), ct);

    private static DateTimeOffset InicioDelDia(DateOnly fecha, TimeZoneInfo zona)
    {
        var local = fecha.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, zona.GetUtcOffset(local)).ToUniversalTime();
    }
}
