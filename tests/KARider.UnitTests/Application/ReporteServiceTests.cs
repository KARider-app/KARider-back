using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Application.Features.Reportes;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Application;

/// <summary>T-13: validación y normalización de los parámetros de los reportes.</summary>
public sealed class ReporteServiceTests
{
    // 30/11/2026 20:00 en la Ciudad de México (UTC-6).
    private static readonly DateTimeOffset Ahora = new(2026, 12, 1, 2, 0, 0, TimeSpan.Zero);

    private sealed class ReportesFalsos : IReportesBaseDatos
    {
        public (DateTimeOffset Desde, DateTimeOffset Hasta)? Rango { get; private set; }

        public int? Limite { get; private set; }

        public Task<IReadOnlyList<ViajesPorDestinoDto>> ViajesPorDestinoAsync(DateTimeOffset desde, DateTimeOffset hasta, CancellationToken cancellationToken = default)
        {
            Rango = (desde, hasta);
            IReadOnlyList<ViajesPorDestinoDto> filas = [new("Tula Centro", 2, 1, 0, 6, 2, 33.3m)];
            return Task.FromResult(filas);
        }

        public Task<IReadOnlyList<ConductorDestacadoDto>> ConductoresDestacadosAsync(int limite, CancellationToken cancellationToken = default)
        {
            Limite = limite;
            IReadOnlyList<ConductorDestacadoDto> filas = [];
            return Task.FromResult(filas);
        }
    }

    private readonly ReportesFalsos _reportes = new();

    private ReporteService Servicio() =>
        new(_reportes, Options.Create(new InstitucionOptions()), new RelojFijo(Ahora));

    [Fact]
    public async Task Sin_fechas_usa_los_ultimos_30_dias_completos_en_hora_de_Mexico()
    {
        var resultado = await Servicio().ViajesPorDestinoAsync(null, null, default);

        Assert.True(resultado.IsSuccess);
        Assert.Equal("Tula Centro", Assert.Single(resultado.Value).Destino);
        // Del 01/11 a las 00:00 al 01/12 a las 00:00, hora de la Ciudad de México (06:00 UTC).
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 0, 0, TimeSpan.Zero), _reportes.Rango!.Value.Desde);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), _reportes.Rango.Value.Hasta);
    }

    [Fact]
    public async Task Con_fechas_incluye_el_dia_final_completo()
    {
        await Servicio().ViajesPorDestinoAsync(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), default);

        Assert.Equal(new DateTimeOffset(2026, 10, 1, 6, 0, 0, TimeSpan.Zero), _reportes.Rango!.Value.Desde);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 6, 0, 0, TimeSpan.Zero), _reportes.Rango.Value.Hasta);
    }

    [Fact]
    public async Task Rechaza_una_fecha_inicial_posterior_a_la_final_sin_consultar()
    {
        var resultado = await Servicio().ViajesPorDestinoAsync(new DateOnly(2026, 11, 30), new DateOnly(2026, 11, 1), default);

        Assert.Equal("REPORTE_RANGO_INVALIDO", resultado.Error.Code);
        Assert.Null(_reportes.Rango);
    }

    [Fact]
    public async Task Rechaza_rangos_de_mas_de_366_dias()
    {
        var resultado = await Servicio().ViajesPorDestinoAsync(new DateOnly(2025, 1, 1), new DateOnly(2026, 11, 30), default);

        Assert.Equal("REPORTE_RANGO_DEMASIADO_LARGO", resultado.Error.Code);
        Assert.Null(_reportes.Rango);
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(5, 5)]
    [InlineData(0, 1)]
    [InlineData(500, 50)]
    public async Task El_limite_de_conductores_queda_entre_1_y_50(int? pedido, int esperado)
    {
        await Servicio().ConductoresDestacadosAsync(pedido, default);

        Assert.Equal(esperado, _reportes.Limite);
    }
}
