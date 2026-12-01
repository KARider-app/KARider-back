using KARider.API.Common;
using KARider.Application.Features.Reportes;
using Microsoft.AspNetCore.Mvc;

namespace KARider.API.Controllers;

/// <summary>
/// T-13: reportes calculados por funciones almacenadas de PostgreSQL. Solo datos agregados; requiere sesión
/// de un usuario con correo verificado (política por defecto).
/// </summary>
[Route("api/v1/reportes")]
public sealed class ReportesController(ReporteService reportes) : ApiControllerBase
{
    /// <summary>
    /// Viajes por destino (fn_reporte_viajes_por_destino). Fechas opcionales (AAAA-MM-DD); sin ellas,
    /// los últimos 30 días. Máximo 366 días.
    /// </summary>
    [HttpGet("viajes-por-destino")]
    [ProducesResponseType<IReadOnlyList<ViajesPorDestinoDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> ViajesPorDestino([FromQuery] DateOnly? desde, [FromQuery] DateOnly? hasta, CancellationToken ct) =>
        FromResult(await reportes.ViajesPorDestinoAsync(desde, hasta, ct));

    /// <summary>Conductores destacados (fn_ranking_conductores). Límite de 1 a 50; 10 por defecto.</summary>
    [HttpGet("conductores-destacados")]
    [ProducesResponseType<IReadOnlyList<ConductorDestacadoDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ConductoresDestacados([FromQuery] int? limite, CancellationToken ct) =>
        Ok(await reportes.ConductoresDestacadosAsync(limite, ct));
}
