using KARider.Domain.Common;
using KARider.Domain.Entities;
using KARider.Domain.Enums;

namespace KARider.UnitTests.Domain;

public sealed class UsuarioYCalificacionTests
{
    private static Usuario CrearUsuario() =>
        Usuario.Crear("Valeria Gómez", "22300001", "7731234567", " Valeria.Gomez@UTTT.edu.mx ", "hash", Rol.Pasajero, 1, 5);

    [Fact]
    public void Correo_se_normaliza_en_minusculas_sin_espacios() =>
        Assert.Equal("valeria.gomez@uttt.edu.mx", CrearUsuario().CorreoInstitucional);

    [Fact]
    public void Cuenta_se_bloquea_al_alcanzar_el_maximo_de_intentos()
    {
        var usuario = CrearUsuario();
        var ahora = DateTimeOffset.UtcNow;

        for (var i = 0; i < 4; i++)
        {
            usuario.RegistrarIntentoFallido(ahora, 5, TimeSpan.FromMinutes(15));
        }

        Assert.False(usuario.EstaBloqueado(ahora));
        usuario.RegistrarIntentoFallido(ahora, 5, TimeSpan.FromMinutes(15));
        Assert.True(usuario.EstaBloqueado(ahora));
        Assert.False(usuario.EstaBloqueado(ahora.AddMinutes(16)));
    }

    [Fact]
    public void Cambiar_password_rota_el_security_stamp()
    {
        var usuario = CrearUsuario();
        var stamp = usuario.SecurityStamp;
        usuario.CambiarPassword("nuevo");
        Assert.NotEqual(stamp, usuario.SecurityStamp);
    }

    [Fact]
    public void Promedio_de_calificaciones_se_actualiza_incrementalmente()
    {
        var usuario = CrearUsuario();
        usuario.AplicarCalificacion(5);
        usuario.AplicarCalificacion(4);
        usuario.AplicarCalificacion(5);

        Assert.Equal(3, usuario.TotalCalificaciones);
        Assert.Equal(4.67m, usuario.CalificacionPromedio);
    }

    [Fact]
    public void Registrar_vehiculo_convierte_al_pasajero_en_conductor()
    {
        var usuario = CrearUsuario();
        usuario.AgregarVehiculo(Vehiculo.Crear(usuario.Id, "VW Jetta", "Gris", 2020, "ABC-123", 4));
        Assert.Equal(Rol.Conductor, usuario.Rol);
    }

    [Fact]
    public void Calificacion_rechaza_autoevaluacion_y_etiquetas_fuera_de_catalogo()
    {
        var id = Guid.NewGuid();
        Assert.Equal("CALIFICACION_AUTOEVALUACION",
            Calificacion.Crear(Guid.NewGuid(), id, id, Rol.Conductor, 5, null, []).Error.Code);
        Assert.Equal("CALIFICACION_ETIQUETA_INVALIDA",
            Calificacion.Crear(Guid.NewGuid(), id, Guid.NewGuid(), Rol.Conductor, 5, null, ["Grosero"]).Error.Code);
        Assert.Equal("CALIFICACION_ESTRELLAS_INVALIDAS",
            Calificacion.Crear(Guid.NewGuid(), id, Guid.NewGuid(), Rol.Conductor, 6, null, []).Error.Code);
    }

    [Fact]
    public void Calificacion_normaliza_etiquetas_al_nombre_canonico()
    {
        var resultado = Calificacion.Crear(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Rol.Conductor, 5, "  Excelente  ", ["puntual", "PUNTUAL", "manejo seguro"]);

        Assert.True(resultado.IsSuccess);
        Assert.Equal(["Puntual", "Manejo seguro"], resultado.Value.Etiquetas);
        Assert.Equal("Excelente", resultado.Value.Comentario);
    }

    [Fact]
    public void Un_resultado_fallido_no_tiene_valor()
    {
        Result<int> fallo = Error.NotFound("X", "No está");

        Assert.Throws<InvalidOperationException>(() => fallo.Value);
    }

    [Fact]
    public void El_bloqueo_por_intentos_fallidos_termina_solo()
    {
        var ahora = DateTimeOffset.UtcNow;
        var usuario = Usuario.Crear("Ana", "22300001", "7731234567", "a@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);
        Assert.False(usuario.EstaBloqueado(ahora));

        usuario.RegistrarIntentoFallido(ahora, 1, TimeSpan.FromMinutes(15));

        Assert.True(usuario.EstaBloqueado(ahora.AddMinutes(14)));
        Assert.False(usuario.EstaBloqueado(ahora.AddMinutes(16)));
        Assert.Empty(usuario.Vehiculos);
    }

    [Fact]
    public void Un_refresh_token_deja_de_servir_al_vencer_o_al_revocarlo_y_conserva_la_primera_revocacion()
    {
        var ahora = DateTimeOffset.UtcNow;
        var token = RefreshToken.Crear(Guid.NewGuid(), "hash", ahora.AddDays(7), null, recordarme: false);
        Assert.True(token.EstaActivo(ahora));
        Assert.False(token.EstaActivo(ahora.AddDays(8)));

        token.Revocar(ahora);
        token.Revocar(ahora.AddHours(1));

        Assert.False(token.EstaActivo(ahora));
        Assert.Equal(ahora, token.RevocadoEn);
    }

    [Fact]
    public void Un_codigo_de_verificacion_se_usa_una_sola_vez()
    {
        var codigo = CodigoVerificacion.Crear(Guid.NewGuid(), PropositoCodigo.VerificarCorreo, "hash", DateTimeOffset.UtcNow.AddMinutes(15));
        Assert.False(codigo.EstaUsado);

        codigo.MarcarUsado(DateTimeOffset.UtcNow);

        Assert.True(codigo.EstaUsado);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  Muy puntual ", "Muy puntual")]
    public void El_comentario_de_una_calificacion_es_opcional(string? comentario, string? esperado)
    {
        var calificacion = Calificacion.Crear(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Rol.Conductor, 5, comentario, []);

        Assert.Equal(esperado, calificacion.Value.Comentario);
    }
}
