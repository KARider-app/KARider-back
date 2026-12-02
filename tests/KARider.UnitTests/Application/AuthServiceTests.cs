using System.Text.RegularExpressions;
using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Application.Features.Auth;
using KARider.Domain.Common;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using KARider.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Application;

public sealed partial class AuthServiceTests : IDisposable
{
    private const string Password = "Karider#2026";
    private const string Correo = "carlos.mendoza@uttt.edu.mx";

    private readonly AppDbContext _db;
    private readonly CorreoFalso _correo = new();
    private readonly AuthService _auth;

    public AuthServiceTests()
    {
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        _db.Carreras.Add(new Carrera { Id = 1, Nombre = "IDGS" });
        _db.SaveChanges();

        var hashing = Options.Create(new HashingOptions { Pepper = new string('p', 32) });
        var jwt = Options.Create(new JwtOptions { SigningKey = new string('k', 32) });

        _auth = new AuthService(
            _db,
            new PasswordHasherAdapter(),
            new HmacSecretHasher(hashing),
            new JwtTokenService(jwt, TimeProvider.System),
            _correo,
            Options.Create(new SeguridadOptions { MaxIntentosFallidos = 3, SegundosEntreCodigos = 10 }),
            TimeProvider.System,
            NullLogger<AuthService>.Instance);
    }

    private static RegistroRequest Registro(string correo = Correo, string matricula = "22300630") =>
        new(Rol.Pasajero, "Carlos Mendoza", matricula, "7731234567", 1, 7, correo, Password, Password, null);

    [Fact]
    public async Task Registro_duplicado_devuelve_error_especifico()
    {
        Assert.True((await _auth.RegistrarAsync(Registro(), default)).IsSuccess);

        var correoDuplicado = await _auth.RegistrarAsync(Registro(matricula: "22300999"), default);
        var matriculaDuplicada = await _auth.RegistrarAsync(Registro(correo: "otro@uttt.edu.mx"), default);

        Assert.Equal("USUARIO_CORREO_DUPLICADO", correoDuplicado.Error.Code);
        Assert.Equal("USUARIO_MATRICULA_DUPLICADA", matriculaDuplicada.Error.Code);
    }

    /// <summary>
    /// Hash en el mismo formato V3 de <see cref="Microsoft.AspNetCore.Identity.PasswordHasher{TUser}"/>, pero
    /// con muchas menos iteraciones que las que usa hoy el adaptador (100,000): sirve para simular una cuenta
    /// con un hash viejo (p. ej. migrada) que debe renovarse sola al iniciar sesión correctamente.
    /// </summary>
    private static string HashLegado(string password)
    {
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        const int iteraciones = 1;
        var subkey = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            System.Text.Encoding.UTF8.GetBytes(password), salt, iteraciones,
            System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        var bytes = new byte[13 + salt.Length + subkey.Length];
        bytes[0] = 0x01;
        void EscribirBigEndian(int offset, uint valor)
        {
            bytes[offset] = (byte)(valor >> 24);
            bytes[offset + 1] = (byte)(valor >> 16);
            bytes[offset + 2] = (byte)(valor >> 8);
            bytes[offset + 3] = (byte)valor;
        }
        EscribirBigEndian(1, 1); // KeyDerivationPrf.HMACSHA256
        EscribirBigEndian(5, iteraciones);
        EscribirBigEndian(9, (uint)salt.Length);
        Buffer.BlockCopy(salt, 0, bytes, 13, salt.Length);
        Buffer.BlockCopy(subkey, 0, bytes, 13 + salt.Length, subkey.Length);
        return Convert.ToBase64String(bytes);
    }

    [Fact]
    public async Task Login_con_un_hash_de_contrasena_antiguo_lo_renueva_sin_que_la_persona_note_nada()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var usuario = await _db.Usuarios.FirstAsync(u => u.CorreoInstitucional == Correo);
        var hashViejo = HashLegado(Password);
        usuario.GetType().GetProperty(nameof(Usuario.PasswordHash))!.SetValue(usuario, hashViejo);
        await _db.SaveChangesAsync();

        var resultado = await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        var actualizado = await _db.Usuarios.FirstAsync(u => u.CorreoInstitucional == Correo);
        Assert.NotEqual(hashViejo, actualizado.PasswordHash);
    }

    [Fact]
    public async Task Login_requiere_correo_verificado_y_despues_emite_tokens()
    {
        await _auth.RegistrarAsync(Registro(), default);
        var login = new LoginRequest(Correo, Password, null, false);

        Assert.Equal("AUTH_CORREO_NO_VERIFICADO", (await _auth.LoginAsync(login, "127.0.0.1", default)).Error.Code);

        var verificado = await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        Assert.True(verificado.IsSuccess);

        var sesion = await _auth.LoginAsync(login, "127.0.0.1", default);
        Assert.True(sesion.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(sesion.Value.AccessToken));
        Assert.Equal("Bearer", sesion.Value.TokenType);

        // Solo se guarda el hash del refresh token.
        Assert.DoesNotContain(_db.RefreshTokens, t => t.TokenHash == sesion.Value.RefreshToken);
    }

    [Fact]
    public async Task Codigo_incorrecto_y_conductor_sin_vehiculo_tienen_codigos_propios()
    {
        await _auth.RegistrarAsync(Registro(), default);

        var codigoMalo = await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, "000000"), default);
        Assert.Equal(_correo.UltimoCodigo == "000000" ? "AUTH_CORREO_YA_VERIFICADO" : "AUTH_CODIGO_INVALIDO", codigoMalo.Error.Code);

        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var comoConductor = await _auth.LoginAsync(new LoginRequest(Correo, Password, Rol.Conductor, false), null, default);
        Assert.Equal("AUTH_ROL_NO_AUTORIZADO", comoConductor.Error.Code);
    }

    [Fact]
    public async Task Intentos_fallidos_bloquean_la_cuenta()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var incorrecto = new LoginRequest(Correo, "Incorrecta#1", null, false);

        Assert.Equal("AUTH_CREDENCIALES_INVALIDAS", (await _auth.LoginAsync(incorrecto, null, default)).Error.Code);
        Assert.Equal("AUTH_CREDENCIALES_INVALIDAS", (await _auth.LoginAsync(incorrecto, null, default)).Error.Code);
        Assert.Equal("AUTH_CUENTA_BLOQUEADA", (await _auth.LoginAsync(incorrecto, null, default)).Error.Code);

        // Ni siquiera la contraseña correcta entra mientras dure el bloqueo.
        var correcto = await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default);
        Assert.Equal("AUTH_CUENTA_BLOQUEADA", correcto.Error.Code);
    }

    [Fact]
    public async Task Reutilizar_un_refresh_token_rotado_revoca_todas_las_sesiones()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var sesion = (await _auth.LoginAsync(new LoginRequest(Correo, Password, null, true), null, default)).Value;

        var rotada = await _auth.RefrescarAsync(new RefreshRequest(sesion.RefreshToken), null, default);
        Assert.True(rotada.IsSuccess);

        var reutilizada = await _auth.RefrescarAsync(new RefreshRequest(sesion.RefreshToken), null, default);
        Assert.Equal("AUTH_REFRESH_TOKEN_INVALIDO", reutilizada.Error.Code);

        var despues = await _auth.RefrescarAsync(new RefreshRequest(rotada.Value.RefreshToken), null, default);
        Assert.Equal("AUTH_REFRESH_TOKEN_INVALIDO", despues.Error.Code);
    }

    [Fact]
    public async Task Registro_de_un_conductor_sin_vehiculo_falla()
    {
        var sinVehiculo = Registro() with { Rol = Rol.Conductor };

        var resultado = await _auth.RegistrarAsync(sinVehiculo, default);

        Assert.Equal("VEHICULO_REQUERIDO_CONDUCTOR", resultado.Error.Code);
    }

    [Fact]
    public async Task Registro_con_una_carrera_invalida_falla()
    {
        var resultado = await _auth.RegistrarAsync(Registro() with { CarreraId = 999 }, default);

        Assert.Equal("USUARIO_CARRERA_INVALIDA", resultado.Error.Code);
    }

    [Fact]
    public async Task Registro_de_conductor_con_placas_ya_activas_falla()
    {
        var vehiculo = new VehiculoRequest("Nissan Versa", "Azul", 2022, "HNX-421-C", 4);
        await _auth.RegistrarAsync(Registro() with { Rol = Rol.Conductor, Vehiculo = vehiculo }, default);

        var resultado = await _auth.RegistrarAsync(
            Registro(correo: "otro@uttt.edu.mx", matricula: "22300999") with { Rol = Rol.Conductor, Vehiculo = vehiculo },
            default);

        Assert.Equal("VEHICULO_PLACAS_DUPLICADAS", resultado.Error.Code);
    }

    [Fact]
    public async Task VerificarCorreo_despues_de_varios_intentos_fallidos_bloquea_el_codigo()
    {
        await _auth.RegistrarAsync(Registro(), default);

        Result<MensajeResponse> ultimo = null!;
        for (var i = 0; i < 5; i++)
        {
            ultimo = await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, "000000"), default);
        }

        Assert.Equal("AUTH_CODIGO_INTENTOS_EXCEDIDOS", ultimo.Error.Code);
    }

    [Fact]
    public async Task ReenviarCodigo_para_un_correo_ya_verificado_no_manda_nada_pero_responde_igual()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        _correo.Reiniciar();

        var resultado = await _auth.ReenviarCodigoVerificacionAsync(new CorreoRequest(Correo), default);

        Assert.True(resultado.IsSuccess);
        Assert.Null(_correo.UltimoCodigo);
    }

    [Fact]
    public async Task ReenviarCodigo_para_un_correo_inexistente_no_revela_nada()
    {
        var resultado = await _auth.ReenviarCodigoVerificacionAsync(new CorreoRequest("nadie@uttt.edu.mx"), default);

        Assert.True(resultado.IsSuccess);
        Assert.Null(_correo.UltimoCodigo);
    }

    [Fact]
    public async Task ReenviarCodigo_respeta_el_tiempo_minimo_entre_envios()
    {
        await _auth.RegistrarAsync(Registro(), default);
        var primerCodigo = _correo.UltimoCodigo;
        _correo.Reiniciar();

        await _auth.ReenviarCodigoVerificacionAsync(new CorreoRequest(Correo), default);

        Assert.Null(_correo.UltimoCodigo);
        Assert.NotNull(primerCodigo);
    }

    [Fact]
    public async Task ReenviarCodigo_pasado_el_tiempo_minimo_envia_uno_nuevo()
    {
        await _auth.RegistrarAsync(Registro(), default);
        var primerCodigo = _correo.UltimoCodigo;
        _correo.Reiniciar();

        // SegundosEntreCodigos = 10 en este fixture: esperamos un poco más para que ya no se considere "reciente".
        await Task.Delay(TimeSpan.FromSeconds(11));
        await _auth.ReenviarCodigoVerificacionAsync(new CorreoRequest(Correo), default);

        Assert.NotNull(_correo.UltimoCodigo);
        Assert.NotEqual(primerCodigo, _correo.UltimoCodigo);
    }

    [Fact]
    public async Task Logout_revoca_el_refresh_token_de_la_sesion()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var sesion = (await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default)).Value;
        var usuarioId = sesion.Usuario.Id;

        await _auth.LogoutAsync(usuarioId, new RefreshRequest(sesion.RefreshToken), default);

        var reutilizado = await _auth.RefrescarAsync(new RefreshRequest(sesion.RefreshToken), null, default);
        Assert.Equal("AUTH_REFRESH_TOKEN_INVALIDO", reutilizado.Error.Code);
    }

    [Fact]
    public async Task Logout_con_un_token_que_no_existe_no_falla()
    {
        var resultado = await _auth.LogoutAsync(Guid.NewGuid(), new RefreshRequest("lo-que-sea"), default);

        Assert.True(resultado.IsSuccess);
    }

    [Fact]
    public async Task SolicitarRestablecimiento_para_un_correo_inexistente_no_revela_nada()
    {
        var resultado = await _auth.SolicitarRestablecimientoAsync(new CorreoRequest("nadie@uttt.edu.mx"), default);

        Assert.True(resultado.IsSuccess);
        Assert.Null(_correo.UltimoCodigo);
    }

    [Fact]
    public async Task RestablecerPassword_con_un_correo_inexistente_falla()
    {
        var resultado = await _auth.RestablecerPasswordAsync(
            new RestablecerPasswordRequest("nadie@uttt.edu.mx", "123456", "Nueva#2026", "Nueva#2026"), default);

        Assert.Equal("AUTH_CODIGO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task RestablecerPassword_con_un_codigo_invalido_falla()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        await _auth.SolicitarRestablecimientoAsync(new CorreoRequest(Correo), default);

        var resultado = await _auth.RestablecerPasswordAsync(
            new RestablecerPasswordRequest(Correo, "000000", "Nueva#2026", "Nueva#2026"), default);

        Assert.Equal("AUTH_CODIGO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task RestablecerPassword_permite_iniciar_sesion_con_la_nueva_contrasena_y_cierra_las_sesiones_anteriores()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var sesionAnterior = (await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default)).Value;

        await _auth.SolicitarRestablecimientoAsync(new CorreoRequest(Correo), default);
        var restablecido = await _auth.RestablecerPasswordAsync(
            new RestablecerPasswordRequest(Correo, _correo.UltimoCodigo!, "Nueva#2026", "Nueva#2026"), default);
        Assert.True(restablecido.IsSuccess, restablecido.IsFailure ? restablecido.Error.Code : "");

        var conPasswordVieja = await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default);
        Assert.Equal("AUTH_CREDENCIALES_INVALIDAS", conPasswordVieja.Error.Code);

        var conPasswordNueva = await _auth.LoginAsync(new LoginRequest(Correo, "Nueva#2026", null, false), null, default);
        Assert.True(conPasswordNueva.IsSuccess);

        var sesionAnteriorRevocada = await _auth.RefrescarAsync(new RefreshRequest(sesionAnterior.RefreshToken), null, default);
        Assert.Equal("AUTH_REFRESH_TOKEN_INVALIDO", sesionAnteriorRevocada.Error.Code);
    }

    [Fact]
    public async Task CambiarPassword_de_un_usuario_inexistente_falla()
    {
        var resultado = await _auth.CambiarPasswordAsync(
            Guid.NewGuid(), new CambiarPasswordRequest(Password, "Nueva#2026", "Nueva#2026"), default);

        Assert.Equal("USUARIO_NO_ENCONTRADO", resultado.Error.Code);
    }

    [Fact]
    public async Task CambiarPassword_con_la_contrasena_actual_incorrecta_falla()
    {
        var registro = await _auth.RegistrarAsync(Registro(), default);

        var resultado = await _auth.CambiarPasswordAsync(
            registro.Value.UsuarioId, new CambiarPasswordRequest("Incorrecta#1", "Nueva#2026", "Nueva#2026"), default);

        Assert.Equal("AUTH_PASSWORD_ACTUAL_INCORRECTA", resultado.Error.Code);
    }

    [Fact]
    public async Task CambiarPassword_actualiza_la_contrasena_y_cierra_las_demas_sesiones()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var sesion = (await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default)).Value;

        var resultado = await _auth.CambiarPasswordAsync(
            sesion.Usuario.Id, new CambiarPasswordRequest(Password, "Nueva#2026", "Nueva#2026"), default);

        Assert.True(resultado.IsSuccess);
        var sesionRevocada = await _auth.RefrescarAsync(new RefreshRequest(sesion.RefreshToken), null, default);
        Assert.Equal("AUTH_REFRESH_TOKEN_INVALIDO", sesionRevocada.Error.Code);
        var conPasswordNueva = await _auth.LoginAsync(new LoginRequest(Correo, "Nueva#2026", null, false), null, default);
        Assert.True(conPasswordNueva.IsSuccess);
    }

    [Fact]
    public async Task VerificarCorreo_con_un_correo_que_no_existe_no_revela_nada()
    {
        var resultado = await _auth.VerificarCorreoAsync(new VerificarCorreoRequest("nadie@uttt.edu.mx", "123456"), default);

        Assert.Equal("AUTH_CODIGO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task VerificarCorreo_ya_verificado_lo_avisa_de_forma_confiable()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);

        var resultado = await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, "000000"), default);

        Assert.Equal("AUTH_CORREO_YA_VERIFICADO", resultado.Error.Code);
    }

    [Fact]
    public async Task Login_con_un_correo_que_no_existe_falla()
    {
        var resultado = await _auth.LoginAsync(new LoginRequest("nadie@uttt.edu.mx", Password, null, false), "127.0.0.1", default);

        Assert.Equal("AUTH_CREDENCIALES_INVALIDAS", resultado.Error.Code);
    }

    [Fact]
    public async Task Login_con_la_cuenta_desactivada_falla()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        (await _db.Usuarios.FirstAsync(u => u.CorreoInstitucional == Correo)).Desactivar();
        await _db.SaveChangesAsync();

        var resultado = await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default);

        Assert.Equal("AUTH_CUENTA_INACTIVA", resultado.Error.Code);
    }

    [Fact]
    public async Task Refrescar_con_un_token_desconocido_falla()
    {
        var resultado = await _auth.RefrescarAsync(new RefreshRequest("token-que-no-existe"), null, default);

        Assert.Equal("AUTH_REFRESH_TOKEN_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task Refrescar_con_la_cuenta_desactivada_falla()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);
        var sesion = (await _auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default)).Value;
        (await _db.Usuarios.FirstAsync(u => u.CorreoInstitucional == Correo)).Desactivar();
        await _db.SaveChangesAsync();

        var resultado = await _auth.RefrescarAsync(new RefreshRequest(sesion.RefreshToken), null, default);

        Assert.Equal("AUTH_CUENTA_INACTIVA", resultado.Error.Code);
    }

    [Fact]
    public async Task RestablecerPassword_sin_haber_solicitado_un_codigo_antes_falla()
    {
        await _auth.RegistrarAsync(Registro(), default);
        await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);

        var resultado = await _auth.RestablecerPasswordAsync(
            new RestablecerPasswordRequest(Correo, "123456", "Nueva#2026", "Nueva#2026"), default);

        Assert.Equal("AUTH_CODIGO_INVALIDO", resultado.Error.Code);
    }

    [Fact]
    public async Task RestablecerPassword_antes_de_verificar_el_correo_tambien_lo_verifica()
    {
        await _auth.RegistrarAsync(Registro(), default);
        _correo.Reiniciar();
        await _auth.SolicitarRestablecimientoAsync(new CorreoRequest(Correo), default);

        var resultado = await _auth.RestablecerPasswordAsync(
            new RestablecerPasswordRequest(Correo, _correo.UltimoCodigo!, "Nueva#2026", "Nueva#2026"), default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        Assert.True((await _db.Usuarios.FirstAsync(u => u.CorreoInstitucional == Correo)).CorreoVerificado);
    }

    [Fact]
    public async Task VerificarCorreo_con_el_limite_de_intentos_ya_alcanzado_lo_rechaza_sin_volver_a_verificar()
    {
        await _auth.RegistrarAsync(Registro(), default);
        for (var i = 0; i < 5; i++)
        {
            await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, "000000"), default);
        }

        var unaVezMas = await _auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, _correo.UltimoCodigo!), default);

        Assert.Equal("AUTH_CODIGO_INTENTOS_EXCEDIDOS", unaVezMas.Error.Code);
    }

    [Fact]
    public async Task Si_el_envio_del_correo_falla_el_registro_no_se_interrumpe()
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "IDGS" });
        db.SaveChanges();
        var hashing = Options.Create(new HashingOptions { Pepper = new string('p', 32) });
        var jwt = Options.Create(new JwtOptions { SigningKey = new string('k', 32) });
        var auth = new AuthService(
            db,
            new PasswordHasherAdapter(),
            new HmacSecretHasher(hashing),
            new JwtTokenService(jwt, TimeProvider.System),
            new CorreoQueFalla(),
            Options.Create(new SeguridadOptions { MaxIntentosFallidos = 3, SegundosEntreCodigos = 10 }),
            TimeProvider.System,
            NullLogger<AuthService>.Instance);

        var resultado = await auth.RegistrarAsync(Registro(), default);

        Assert.True(resultado.IsSuccess, resultado.IsFailure ? resultado.Error.Code : "");
        db.Dispose();
    }

    [Fact]
    public async Task Refrescar_con_un_token_vencido_por_el_tiempo_falla()
    {
        var reloj = new RelojAjustable(DateTimeOffset.UtcNow);
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "IDGS" });
        db.SaveChanges();
        var hashing = Options.Create(new HashingOptions { Pepper = new string('p', 32) });
        var jwt = Options.Create(new JwtOptions { SigningKey = new string('k', 32) });
        var correo = new CorreoFalso();
        var auth = new AuthService(
            db,
            new PasswordHasherAdapter(),
            new HmacSecretHasher(hashing),
            new JwtTokenService(jwt, reloj),
            correo,
            Options.Create(new SeguridadOptions { MaxIntentosFallidos = 3, SegundosEntreCodigos = 10, DiasRefreshToken = 1 }),
            reloj,
            NullLogger<AuthService>.Instance);

        await auth.RegistrarAsync(Registro(), default);
        await auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, correo.UltimoCodigo!), default);
        var sesion = (await auth.LoginAsync(new LoginRequest(Correo, Password, null, false), null, default)).Value;

        reloj.Avanzar(TimeSpan.FromDays(2));
        var resultado = await auth.RefrescarAsync(new RefreshRequest(sesion.RefreshToken), null, default);

        Assert.Equal("AUTH_REFRESH_TOKEN_INVALIDO", resultado.Error.Code);
        db.Dispose();
    }

    [Fact]
    public async Task Verificar_con_un_codigo_vencido_por_el_tiempo_falla()
    {
        var reloj = new RelojAjustable(DateTimeOffset.UtcNow);
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.Carreras.Add(new Carrera { Id = 1, Nombre = "IDGS" });
        db.SaveChanges();
        var hashing = Options.Create(new HashingOptions { Pepper = new string('p', 32) });
        var jwt = Options.Create(new JwtOptions { SigningKey = new string('k', 32) });
        var correo = new CorreoFalso();
        var auth = new AuthService(
            db,
            new PasswordHasherAdapter(),
            new HmacSecretHasher(hashing),
            new JwtTokenService(jwt, reloj),
            correo,
            Options.Create(new SeguridadOptions { MaxIntentosFallidos = 3, SegundosEntreCodigos = 10, MinutosExpiracionCodigo = 15 }),
            reloj,
            NullLogger<AuthService>.Instance);

        await auth.RegistrarAsync(Registro(), default);
        var codigo = correo.UltimoCodigo!;

        reloj.Avanzar(TimeSpan.FromMinutes(16));
        var resultado = await auth.VerificarCorreoAsync(new VerificarCorreoRequest(Correo, codigo), default);

        Assert.Equal("AUTH_CODIGO_EXPIRADO", resultado.Error.Code);
        db.Dispose();
    }

    private sealed class RelojAjustable(DateTimeOffset inicio) : TimeProvider
    {
        private DateTimeOffset _ahora = inicio;

        public void Avanzar(TimeSpan tiempo) => _ahora += tiempo;

        public override DateTimeOffset GetUtcNow() => _ahora;
    }

    public void Dispose() => _db.Dispose();

    private sealed partial class CorreoFalso : IEmailSender
    {
        public string? UltimoCodigo { get; private set; }

        /// <summary>Permite comprobar que un siguiente paso NO vuelve a enviar un correo.</summary>
        public void Reiniciar() => UltimoCodigo = null;

        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            UltimoCodigo = CodigoRegex().Match(htmlBody).Groups[1].Value;
            return Task.CompletedTask;
        }

        [GeneratedRegex(@"letter-spacing:8px;color:#0284C7"">(\d{6})<")]
        private static partial Regex CodigoRegex();
    }

    /// <summary>Simula un proveedor de correo caído: el envío de código nunca debe tumbar el registro.</summary>
    private sealed class CorreoQueFalla : IEmailSender
    {
        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("SMTP no disponible (simulado).");
    }
}
