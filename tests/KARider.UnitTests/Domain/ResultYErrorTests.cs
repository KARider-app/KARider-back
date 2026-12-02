using KARider.Domain.Common;

namespace KARider.UnitTests.Domain;

public sealed class ResultYErrorTests
{
    [Fact]
    public void Acceder_al_valor_de_un_resultado_fallido_lanza_una_excepcion()
    {
        Result<string> resultado = Error.Validation("X", "mensaje");

        Assert.Throws<InvalidOperationException>(() => resultado.Value);
    }

    [Fact]
    public void Un_error_puede_llevar_detalles_de_validacion_por_campo()
    {
        var error = Error.Validation("ERROR_VALIDACION", "Hay campos inválidos.") with
        {
            Details = new Dictionary<string, string[]> { ["Correo"] = ["Formato inválido."] },
        };

        Assert.Equal(["Formato inválido."], error.Details!["Correo"]);
    }
}
