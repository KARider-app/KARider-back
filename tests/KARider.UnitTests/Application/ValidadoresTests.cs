using KARider.Application.Common;
using KARider.Application.Features.Auth;
using KARider.Application.Features.Calificaciones;
using KARider.Application.Features.Notificaciones;
using KARider.Application.Features.Perfil;
using KARider.Application.Features.Viajes;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Application;

public sealed class ValidadoresTests
{
    private static readonly IOptions<InstitucionOptions> Institucion = Options.Create(new InstitucionOptions());

    private static RegistroRequest RegistroValido(string correo = "ana.lopez@uttt.edu.mx", string password = "Karider#2026") =>
        new(Rol.Pasajero, "María José Hernández García Castro López", "22300631", "7731234567", 1, 3, correo, password, password, null);

    [Fact]
    public void Registro_valido_no_tiene_errores()
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido());
        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void Registro_rechaza_correos_fuera_del_dominio_institucional()
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido("ana@gmail.com"));

        var error = Assert.Single(resultado.Errors, e => e.PropertyName == nameof(RegistroRequest.CorreoInstitucional));
        Assert.Contains("@uttt.edu.mx", error.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("corta1!", "al menos 8 caracteres")]
    [InlineData("sinmayuscula1!", "mayúscula")]
    [InlineData("SinNumero!!", "número")]
    [InlineData("SinEspecial123", "carácter especial")]
    [InlineData("Karider#2026Karider#2026Karider", "30 caracteres")] // 31 caracteres
    public void Registro_exige_password_segura_con_mensaje_especifico(string password, string mensaje)
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido(password: password));
        Assert.Contains(resultado.Errors, e => e.ErrorMessage.Contains(mensaje, StringComparison.Ordinal));
    }

    [Fact]
    public void Registro_como_conductor_exige_vehiculo()
    {
        var request = RegistroValido() with { Rol = Rol.Conductor };
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(RegistroRequest.Vehiculo));
    }

    [Theory]
    [InlineData("Ana López")] // nombre corto
    [InlineData("María José Hernández García Castro López Ramírez")] // 49 letras
    [InlineData("Ana Sofía Ximena Guadalupe Hernández Gutiérrez de la Fuentes")] // exactamente 60
    public void Registro_acepta_nombres_de_cualquier_longitud_hasta_60_letras(string nombre)
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido() with { NombreCompleto = nombre });

        Assert.DoesNotContain(resultado.Errors, e => e.PropertyName == nameof(RegistroRequest.NombreCompleto));
    }

    [Fact]
    public void Registro_rechaza_nombre_de_mas_de_60_letras_con_mensaje_claro()
    {
        var nombre = "Ana Sofía Ximena Guadalupe Hernández Gutiérrez de la Fuente Ruiz"; // 64 letras
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido() with { NombreCompleto = nombre });

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(RegistroRequest.NombreCompleto) && e.ErrorMessage.Contains("60"));
    }

    [Theory]
    [InlineData("")] // vacío
    [InlineData("Ana María López #2")] // tiene caracteres que no son letras/espacios
    [InlineData("Ana María López 2")] // tiene números
    public void Registro_rechaza_nombre_completo_fuera_de_las_reglas(string nombre)
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido() with { NombreCompleto = nombre });

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(RegistroRequest.NombreCompleto));
    }

    [Theory]
    [InlineData("2230063")] // 7 dígitos
    [InlineData("223006311")] // 9 dígitos
    [InlineData("2230063A")] // contiene una letra
    public void Registro_rechaza_matricula_que_no_sean_exactamente_8_digitos(string matricula)
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido() with { Matricula = matricula });

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(RegistroRequest.Matricula));
    }

    [Theory]
    [InlineData("773123456")] // 9 dígitos
    [InlineData("77312345678")] // 11 dígitos
    [InlineData("773123A567")] // contiene una letra
    [InlineData("773 123 4567")] // tiene espacios
    public void Registro_rechaza_telefono_que_no_sean_exactamente_10_digitos(string telefono)
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido() with { Telefono = telefono });

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(RegistroRequest.Telefono));
    }

    [Theory]
    [InlineData("Nissan Versa 2024")] // contiene números
    [InlineData("Un Modelo Demasiado Largo Para Entrar")] // más de 20 caracteres
    public void Vehiculo_rechaza_modelo_fuera_de_las_reglas(string modelo)
    {
        var request = new VehiculoRequest(modelo, "Azul", 2022, "HNX421BCD", 4);
        var resultado = new VehiculoRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(VehiculoRequest.Modelo));
    }

    [Fact]
    public void Registro_acepta_password_de_exactamente_30_caracteres()
    {
        var password = "Karider#2026Karider#2026Karide"; // 30 caracteres
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido(password: password));

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void Login_sigue_aceptando_contrasenas_largas_de_cuentas_anteriores()
    {
        var request = new LoginRequest("ana.lopez@uttt.edu.mx", new string('K', 40) + "#1a", null, false);
        var resultado = new LoginRequestValidator(Institucion).Validate(request);

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Theory]
    [InlineData("Gris Oxford")]
    [InlineData("Azul Marino")]
    [InlineData("Rojo Cereza Mat")] // exactamente 15 caracteres
    public void Vehiculo_acepta_color_solo_con_letras_hasta_15_caracteres(string color)
    {
        var request = new VehiculoRequest("Nissan Versa", color, 2022, "HNX421BCD", 4);
        var resultado = new VehiculoRequestValidator(TimeProvider.System).Validate(request);

        Assert.DoesNotContain(resultado.Errors, e => e.PropertyName == nameof(VehiculoRequest.Color));
    }

    [Theory]
    [InlineData("Azul 2")] // tiene un número
    [InlineData("Gris-Plata")] // tiene un guion
    [InlineData("Rojo!")] // tiene un símbolo
    [InlineData("Rojo Cereza Mate")] // 16 caracteres
    [InlineData("")] // vacío
    public void Vehiculo_rechaza_color_con_numeros_simbolos_o_mas_de_15_caracteres(string color)
    {
        var request = new VehiculoRequest("Nissan Versa", color, 2022, "HNX421BCD", 4);
        var resultado = new VehiculoRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(VehiculoRequest.Color));
    }

    [Theory]
    [InlineData(202)] // 3 dígitos
    [InlineData(20190)] // 5 dígitos
    [InlineData(-2019)] // negativo
    [InlineData(1985)] // 4 dígitos pero anterior a 1990
    public void Vehiculo_rechaza_anio_que_no_sea_de_4_digitos_y_en_rango(int anio)
    {
        var request = new VehiculoRequest("Nissan Versa", "Azul", anio, "HNX421BCD", 4);
        var resultado = new VehiculoRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(VehiculoRequest.Anio));
    }

    [Fact]
    public void Vehiculo_con_anio_de_3_o_5_digitos_explica_que_son_4_digitos()
    {
        var request = new VehiculoRequest("Nissan Versa", "Azul", 20190, "HNX421BCD", 4);
        var resultado = new VehiculoRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(VehiculoRequest.Anio) && e.ErrorMessage.Contains("4 dígitos"));
    }

    [Theory]
    [InlineData("HNX421BC")] // 8 caracteres
    [InlineData("HNX421BCDE")] // 10 caracteres
    [InlineData("HNX-421-C")] // tiene guiones
    public void Vehiculo_rechaza_placas_que_no_sean_exactamente_9_alfanumericos(string placas)
    {
        var request = new VehiculoRequest("Nissan Versa", "Azul", 2022, placas, 4);
        var resultado = new VehiculoRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(VehiculoRequest.Placas));
    }

    [Fact]
    public void Publicar_viaje_valida_asientos_gasto_y_paradas()
    {
        var request = new PublicarViajeRequest(
            null, 1, "Pachuca", null, null, DateTimeOffset.UtcNow.AddHours(2),
            Asientos: 6, GastoTotal: 0, Notas: null, Paradas: ["a", "b", "c", "d", "e", "f"]);

        var resultado = new PublicarViajeRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(PublicarViajeRequest.Asientos));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(PublicarViajeRequest.GastoTotal));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(PublicarViajeRequest.Paradas));
    }

    [Fact]
    public void Editar_viaje_valido_no_tiene_errores()
    {
        var request = new EditarViajeRequest(
            1, "Centro de Tula", null, null, DateTimeOffset.UtcNow.AddHours(3),
            3, 200m, "Nota", ["Plaza Galerías"], null);

        var resultado = new EditarViajeRequestValidator(TimeProvider.System).Validate(request);

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void Editar_viaje_comparte_las_reglas_de_ruta_y_gastos_con_publicar()
    {
        var request = new EditarViajeRequest(
            1, "Centro de Tula", null, null, DateTimeOffset.UtcNow.AddHours(3),
            6, 0, null, ["a", "b", "c", "d", "e", "f"], null);

        var resultado = new EditarViajeRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(EditarViajeRequest.Asientos));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(EditarViajeRequest.GastoTotal));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(EditarViajeRequest.Paradas));
    }

    [Fact]
    public void Editar_viaje_rechaza_fecha_pasada_y_mensaje_de_aviso_demasiado_largo()
    {
        var request = new EditarViajeRequest(
            1, "Centro de Tula", null, null, DateTimeOffset.UtcNow.AddMinutes(-5),
            3, 200m, null, [], new string('a', 301));

        var resultado = new EditarViajeRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(EditarViajeRequest.FechaSalida));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(EditarViajeRequest.MensajeAviso));
    }

    [Fact]
    public void Publicar_viaje_exige_mandar_latitud_y_longitud_juntas_o_ninguna()
    {
        var request = new PublicarViajeRequest(
            null, 1, "Pachuca", 20.05, null, DateTimeOffset.UtcNow.AddHours(2), 3, 160m, null, []);

        var resultado = new PublicarViajeRequestValidator(TimeProvider.System).Validate(request);

        Assert.Contains(resultado.Errors, e => e.PropertyName == "DestinoLatitud");
    }

    [Fact]
    public void CambiarEstadoViaje_no_permite_regresar_a_borrador_ni_un_estado_invalido()
    {
        var aBorrador = new CambiarEstadoViajeRequestValidator().Validate(new CambiarEstadoViajeRequest(EstadoViaje.Borrador, null));
        var invalido = new CambiarEstadoViajeRequestValidator().Validate(new CambiarEstadoViajeRequest((EstadoViaje)99, null));
        var valido = new CambiarEstadoViajeRequestValidator().Validate(new CambiarEstadoViajeRequest(EstadoViaje.EnCurso, "Mensaje"));

        Assert.False(aBorrador.IsValid);
        Assert.False(invalido.IsValid);
        Assert.True(valido.IsValid);
    }

    [Fact]
    public void Ubicacion_exige_coordenadas_validas()
    {
        var resultado = new UbicacionRequestValidator().Validate(new UbicacionRequest(999, -99.34));

        Assert.False(resultado.IsValid);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(1, null)]
    [InlineData(null, OrdenViajes.MenorAporte)]
    public void BuscarViajes_con_filtros_validos_no_tiene_errores(int? puntoEncuentroId, OrdenViajes? orden)
    {
        var request = new BuscarViajesQuery(
            "Pachuca", puntoEncuentroId, null, orden ?? OrdenViajes.Horario);

        var resultado = new BuscarViajesQueryValidator().Validate(request);

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void BuscarViajes_rechaza_un_punto_de_encuentro_invalido()
    {
        var resultado = new BuscarViajesQueryValidator().Validate(new BuscarViajesQuery(PuntoEncuentroId: 0));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(BuscarViajesQuery.PuntoEncuentroId));
    }

    [Fact]
    public void MisViajes_rechaza_un_estado_invalido()
    {
        var resultado = new MisViajesQueryValidator().Validate(new MisViajesQuery((EstadoViaje)99));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(MisViajesQuery.Estado));
    }

    [Fact]
    public void VerificarCorreo_exige_correo_institucional_y_codigo_de_6_digitos()
    {
        var resultado = new VerificarCorreoRequestValidator(Institucion).Validate(
            new VerificarCorreoRequest("ana@gmail.com", "12a456"));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(VerificarCorreoRequest.CorreoInstitucional));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(VerificarCorreoRequest.Codigo));
    }

    [Fact]
    public void CorreoRequest_exige_un_correo_institucional_valido()
    {
        var resultado = new CorreoRequestValidator(Institucion).Validate(new CorreoRequest("ana@gmail.com"));

        Assert.False(resultado.IsValid);
    }

    [Fact]
    public void Login_rechaza_un_correo_fuera_del_dominio_y_un_rol_invalido()
    {
        var resultado = new LoginRequestValidator(Institucion).Validate(
            new LoginRequest("ana@gmail.com", "Clave#2026", (Rol)99, false));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(LoginRequest.CorreoInstitucional));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(LoginRequest.Rol));
    }

    [Fact]
    public void RefreshRequest_exige_un_token_no_vacio()
    {
        var vacio = new RefreshRequestValidator().Validate(new RefreshRequest(""));
        var demasiadoLargo = new RefreshRequestValidator().Validate(new RefreshRequest(new string('a', 201)));
        var valido = new RefreshRequestValidator().Validate(new RefreshRequest("un-token-valido"));

        Assert.False(vacio.IsValid);
        Assert.False(demasiadoLargo.IsValid);
        Assert.True(valido.IsValid);
    }

    [Fact]
    public void RestablecerPassword_exige_codigo_password_segura_y_confirmacion_igual()
    {
        var resultado = new RestablecerPasswordRequestValidator(Institucion).Validate(
            new RestablecerPasswordRequest("ana@uttt.edu.mx", "000000", "Karider#2026", "Otra#2026"));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(RestablecerPasswordRequest.ConfirmarPassword));
    }

    [Fact]
    public void CambiarPassword_exige_que_la_nueva_sea_diferente_a_la_actual()
    {
        var resultado = new CambiarPasswordRequestValidator().Validate(
            new CambiarPasswordRequest("Karider#2026", "Karider#2026", "Karider#2026"));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(CambiarPasswordRequest.NuevaPassword));
    }

    [Fact]
    public void ActualizarPerfil_valido_no_tiene_errores()
    {
        var resultado = new ActualizarPerfilRequestValidator().Validate(
            new ActualizarPerfilRequest("7731234567", 5, "https://ejemplo.com/foto.png"));

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void ActualizarPerfil_rechaza_cuatrimestre_fuera_de_rango_y_foto_no_https()
    {
        var resultado = new ActualizarPerfilRequestValidator().Validate(
            new ActualizarPerfilRequest("7731234567", 12, "http://ejemplo.com/foto.png"));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(ActualizarPerfilRequest.Cuatrimestre));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(ActualizarPerfilRequest.FotoUrl));
    }

    [Fact]
    public void ActualizarPerfil_rechaza_una_foto_que_no_es_una_url_valida()
    {
        var resultado = new ActualizarPerfilRequestValidator().Validate(
            new ActualizarPerfilRequest("7731234567", 5, "no-es-una-url"));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(ActualizarPerfilRequest.FotoUrl));
    }

    [Fact]
    public void ActualizarPerfil_sin_foto_no_valida_la_url()
    {
        var resultado = new ActualizarPerfilRequestValidator().Validate(
            new ActualizarPerfilRequest("7731234567", null, null));

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void HistorialQuery_rechaza_un_filtro_de_rol_invalido()
    {
        var resultado = new HistorialQueryValidator().Validate(new HistorialQuery((FiltroRolHistorial)99));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(HistorialQuery.Rol));
    }

    [Fact]
    public void NotificacionesQuery_valida_la_paginacion()
    {
        var resultado = new NotificacionesQueryValidator().Validate(new NotificacionesQuery(false, 0, 20));

        Assert.False(resultado.IsValid);
    }

    [Fact]
    public void SuscripcionPush_exige_un_endpoint_https_y_claves_no_vacias()
    {
        var resultado = new SuscripcionPushRequestValidator().Validate(
            new SuscripcionPushRequest("http://push.ejemplo/abc", "", ""));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(SuscripcionPushRequest.Endpoint));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(SuscripcionPushRequest.P256dh));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(SuscripcionPushRequest.Auth));
    }

    [Fact]
    public void SuscripcionPush_valida_no_tiene_errores()
    {
        var resultado = new SuscripcionPushRequestValidator().Validate(
            new SuscripcionPushRequest("https://push.ejemplo/abc", "clave-p256dh", "clave-auth"));

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void CancelarSuscripcionPush_exige_un_endpoint()
    {
        var resultado = new CancelarSuscripcionPushRequestValidator().Validate(new CancelarSuscripcionPushRequest(""));

        Assert.False(resultado.IsValid);
    }

    [Fact]
    public void Calificar_valido_no_tiene_errores()
    {
        var resultado = new CalificarRequestValidator().Validate(
            new CalificarRequest(Guid.NewGuid(), Guid.NewGuid(), 5, ["Puntual"], "Muy buen viaje"));

        Assert.True(resultado.IsValid, string.Join(" | ", resultado.Errors));
    }

    [Fact]
    public void Calificar_rechaza_estrellas_fuera_de_rango_y_comentario_demasiado_largo()
    {
        var resultado = new CalificarRequestValidator().Validate(
            new CalificarRequest(Guid.NewGuid(), Guid.NewGuid(), 6, null, new string('a', 501)));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(CalificarRequest.Estrellas));
        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(CalificarRequest.Comentario));
    }

    [Fact]
    public void Calificar_rechaza_una_etiqueta_fuera_del_catalogo()
    {
        var resultado = new CalificarRequestValidator().Validate(
            new CalificarRequest(Guid.NewGuid(), Guid.NewGuid(), 5, ["Etiqueta inventada"], null));

        Assert.Contains(resultado.Errors, e => e.PropertyName == "Etiquetas[0]");
    }

    [Fact]
    public void Calificar_rechaza_mas_etiquetas_de_las_que_existen_en_el_catalogo()
    {
        var masDeLasDisponibles = Enumerable.Repeat("Puntual", EtiquetasCalificacion.Todas.Count + 1).ToList();

        var resultado = new CalificarRequestValidator().Validate(
            new CalificarRequest(Guid.NewGuid(), Guid.NewGuid(), 5, masDeLasDisponibles, null));

        Assert.Contains(resultado.Errors, e => e.PropertyName == nameof(CalificarRequest.Etiquetas));
    }

    [Theory]
    [InlineData(Rol.Pasajero, true)]
    [InlineData(Rol.Conductor, true)]
    [InlineData(Rol.Administrador, false)]
    [InlineData((Rol)0, false)]
    public void Nadie_se_puede_registrar_como_administrador(Rol rol, bool permitido)
    {
        var resultado = new RegistroRequestValidator(Institucion, TimeProvider.System).Validate(RegistroValido() with { Rol = rol });

        Assert.Equal(permitido, resultado.Errors.All(e => e.PropertyName != nameof(RegistroRequest.Rol)));
    }

    [Theory]
    [InlineData("https://push.ejemplo/abc", true)]
    [InlineData("http://push.ejemplo/abc", false)]
    [InlineData("/ruta/relativa?", false)]
    [InlineData("no es una dirección", false)]
    public void La_suscripcion_push_exige_una_direccion_https(string endpoint, bool valida) =>
        Assert.Equal(valida, new KARider.Application.Features.Notificaciones.SuscripcionPushRequestValidator()
            .Validate(new KARider.Application.Features.Notificaciones.SuscripcionPushRequest(endpoint, "clave", "auth")).IsValid);
}
