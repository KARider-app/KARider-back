using KARider.Application.Common;

namespace KARider.UnitTests.Application;

public sealed class PaginacionTests
{
    [Theory]
    [InlineData(0, 20, 0)]
    [InlineData(10, 20, 1)]
    [InlineData(20, 20, 1)]
    [InlineData(21, 20, 2)]
    public void TotalPaginas_redondea_hacia_arriba(int total, int tamanoPagina, int esperado)
    {
        var pagina = new PagedResult<int>([], 1, tamanoPagina, total);

        Assert.Equal(esperado, pagina.TotalPaginas);
    }

    [Fact]
    public void TotalPaginas_con_tamano_cero_no_revienta()
    {
        var pagina = new PagedResult<int>([], 1, 0, 10);

        Assert.Equal(0, pagina.TotalPaginas);
    }

    [Fact]
    public void TieneSiguiente_es_falso_en_la_ultima_pagina()
    {
        var ultima = new PagedResult<int>([], 2, 20, 21);
        var intermedia = new PagedResult<int>([], 1, 20, 21);

        Assert.False(ultima.TieneSiguiente);
        Assert.True(intermedia.TieneSiguiente);
    }

    [Fact]
    public void La_pagina_y_el_tamano_deben_estar_en_rangos_validos()
    {
        var validador = new PaginacionQueryValidator();

        Assert.True(validador.Validate(new PaginacionQuery(1, 20)).IsValid);
        Assert.False(validador.Validate(new PaginacionQuery(0, 20)).IsValid);
        Assert.False(validador.Validate(new PaginacionQuery(1, 0)).IsValid);
        Assert.False(validador.Validate(new PaginacionQuery(1, PaginacionExtensions.TamanoMaximo + 1)).IsValid);
    }
}
