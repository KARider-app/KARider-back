using System.Net;
using System.Net.Http.Json;
using System.Text;
using KARider.Application.Abstractions;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Security;
using KARider.UnitTests.Application;
using KARider.UnitTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Api;

/// <summary>Seguridad HTTP, errores con formato estándar, salud, CORS y documentación.</summary>
[Collection(ColeccionApi.Nombre)]
public sealed class ApiErroresTests(ApiFixture fixture)
{
    private static StringContent Json(string texto) => new(texto, Encoding.UTF8, "application/json");

    private static Usuario UsuarioSinVerificar() =>
        Usuario.Crear("Sin Verificar", "22300099", "7731234567", "sin.verificar@uttt.edu.mx", "hash", Rol.Pasajero, 1, 1);

    [PostgresFact]
    public async Task Los_datos_invalidos_se_explican_campo_por_campo()
    {
        using var cliente = fixture.Api.CrearCliente();

        var problema = await (await cliente.PostAsJsonAsync("/api/v1/auth/login", new { correoInstitucional = "ana@gmail.com", password = "" }))
            .ErrorAsync(HttpStatusCode.BadRequest, "VALIDACION_FALLIDA");

        Assert.True(problema.GetProperty("errors").TryGetProperty("password", out _));
        Assert.Equal("Solicitud inválida", problema.Texto("title"));
        Assert.Equal("POST /api/v1/auth/login", problema.Texto("instance"));
    }

    [PostgresTheory]
    [InlineData("", "body")]
    [InlineData("{no es json", "body")]
    [InlineData("""{"correoInstitucional":"a@uttt.edu.mx","password":"x","recordarme":"tal vez"}""", "recordarme")]
    public async Task Un_cuerpo_que_no_se_puede_leer_da_un_error_claro(string cuerpo, string campo)
    {
        using var cliente = fixture.Api.CrearCliente();

        var problema = await (await cliente.PostAsync("/api/v1/auth/login", Json(cuerpo))).ErrorAsync(HttpStatusCode.BadRequest, "SOLICITUD_MAL_FORMADA");

        Assert.Contains(campo, problema.GetProperty("errors").EnumerateObject().Select(e => e.Name));
    }

    [PostgresFact]
    public async Task Un_parametro_de_la_direccion_con_otro_tipo_tambien_se_explica()
    {
        var cuenta = await fixture.CrearCuentaAsync();

        var problema = await (await cuenta.Cliente.GetAsync("/api/v1/reservas?pagina=dos")).ErrorAsync(HttpStatusCode.BadRequest, "SOLICITUD_MAL_FORMADA");
        Assert.Contains("pagina", problema.GetProperty("errors").EnumerateObject().Select(e => e.Name));

        await (await cuenta.Cliente.GetAsync("/api/v1/reservas?pagina=0")).ErrorAsync(HttpStatusCode.BadRequest, "VALIDACION_FALLIDA");
    }

    [PostgresFact]
    public async Task Las_respuestas_de_error_sin_cuerpo_tambien_llevan_codigo()
    {
        var cuenta = await fixture.CrearCuentaAsync();

        await (await cuenta.Cliente.GetAsync("/api/v1/no-existe")).ErrorAsync(HttpStatusCode.NotFound, "RECURSO_NO_ENCONTRADO");
        await (await cuenta.Cliente.DeleteAsync("/api/v1/perfil")).ErrorAsync(HttpStatusCode.MethodNotAllowed, "METODO_NO_PERMITIDO");
        await (await cuenta.Cliente.PutAsync("/api/v1/perfil", new StringContent("hola", Encoding.UTF8, "text/plain")))
            .ErrorAsync(HttpStatusCode.UnsupportedMediaType, "TIPO_CONTENIDO_NO_SOPORTADO");
    }

    [PostgresFact]
    public async Task Distingue_entre_no_tener_sesion_un_token_falso_y_uno_vencido()
    {
        using var sinSesion = fixture.Api.CrearCliente();
        await (await sinSesion.GetAsync("/api/v1/perfil")).ErrorAsync(HttpStatusCode.Unauthorized, "AUTH_TOKEN_REQUERIDO");

        using var falso = fixture.Api.CrearCliente("no.es.un-token");
        await (await falso.GetAsync("/api/v1/perfil")).ErrorAsync(HttpStatusCode.Unauthorized, "AUTH_TOKEN_INVALIDO");

        var opciones = fixture.Api.Services.GetRequiredService<IOptions<JwtOptions>>();
        var viejo = new JwtTokenService(opciones, new RelojFijo(DateTimeOffset.UtcNow.AddDays(-1))).CreateAccessToken(UsuarioSinVerificar());
        using var vencido = fixture.Api.CrearCliente(viejo.Token);
        await (await vencido.GetAsync("/api/v1/perfil")).ErrorAsync(HttpStatusCode.Unauthorized, "AUTH_TOKEN_EXPIRADO");
    }

    [PostgresFact]
    public async Task Con_el_correo_sin_verificar_no_se_puede_usar_la_API()
    {
        var token = fixture.Api.Services.GetRequiredService<ITokenService>().CreateAccessToken(UsuarioSinVerificar());
        using var cliente = fixture.Api.CrearCliente(token.Token);

        await (await cliente.GetAsync("/api/v1/perfil")).ErrorAsync(HttpStatusCode.Forbidden, "AUTH_CORREO_NO_VERIFICADO");
    }

    [PostgresFact]
    public async Task Demasiados_intentos_de_inicio_de_sesion_desde_la_misma_IP_se_frenan()
    {
        using var cliente = fixture.Api.CrearCliente();
        HttpResponseMessage ultima = null!;
        for (var i = 0; i < 11; i++)
        {
            ultima = await cliente.PostAsJsonAsync("/api/v1/auth/reenviar-codigo", new { correoInstitucional = "nadie@uttt.edu.mx" });
        }

        await ultima.ErrorAsync(HttpStatusCode.TooManyRequests, "LIMITE_SOLICITUDES_EXCEDIDO");
        Assert.InRange(ultima.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
    }

    [PostgresFact]
    public async Task Sin_direccion_IP_conocida_el_limite_se_comparte()
    {
        // Una petición sin X-Forwarded-For en el servidor de pruebas no tiene dirección IP.
        using var cliente = fixture.Api.CrearCliente();
        cliente.DefaultRequestHeaders.Remove("X-Forwarded-For");

        await (await cliente.PostAsJsonAsync("/api/v1/auth/reenviar-codigo", new { correoInstitucional = "nadie@uttt.edu.mx" })).LeerAsync(HttpStatusCode.Accepted);
        await (await cliente.PostAsJsonAsync("/api/v1/auth/login", new { correoInstitucional = "nadie@uttt.edu.mx", password = "x", recordarme = false }))
            .ErrorAsync(HttpStatusCode.Unauthorized, "AUTH_CREDENCIALES_INVALIDAS");
    }

    [PostgresFact]
    public async Task Responde_si_esta_viva_y_si_la_base_de_datos_contesta()
    {
        using var cliente = fixture.Api.CrearCliente();
        Assert.Equal("Healthy", (await (await cliente.GetAsync("/health/live")).LeerAsync()).Texto("estado"));
        var lista = await (await cliente.GetAsync("/health/ready")).LeerAsync();
        Assert.Equal("Healthy", lista.GetProperty("componentes").Texto("postgresql"));
    }

    [PostgresFact]
    public async Task Manda_encabezados_de_seguridad_y_los_datos_personales_no_se_guardan_en_cache()
    {
        var cuenta = await fixture.CrearCuentaAsync();
        var perfil = await cuenta.Cliente.GetAsync("/api/v1/perfil");
        Assert.Equal("nosniff", perfil.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("default-src 'none'", perfil.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.True(perfil.Headers.CacheControl!.NoStore);

        using var anonimo = fixture.Api.CrearCliente();
        var catalogo = await anonimo.GetAsync("/api/v1/catalogos/carreras");
        Assert.False(catalogo.Headers.CacheControl?.NoStore ?? false);

        // Un error ya trae su propio Cache-Control: se respeta.
        var error = await cuenta.Cliente.GetAsync("/api/v1/no-existe");
        Assert.NotNull(error.Headers.CacheControl);
    }

    [PostgresFact]
    public async Task Fuera_de_desarrollo_solo_el_frontend_configurado_puede_llamar_a_la_API_y_todo_va_por_HTTPS()
    {
        using var cliente = fixture.Api.CrearCliente();
        Assert.Equal("https://karider.ejemplo", await OrigenPermitidoAsync(cliente, "https://karider.ejemplo"));
        Assert.Null(await OrigenPermitidoAsync(cliente, "http://localhost:5173"));
        // Sin sesión no se revela qué rutas existen: la documentación está apagada y responde 401.
        Assert.Equal(HttpStatusCode.Unauthorized, (await cliente.GetAsync("/swagger/index.html")).StatusCode);
    }

    [PostgresFact]
    public async Task En_desarrollo_hay_documentacion_y_se_acepta_cualquier_puerto_de_localhost()
    {
        await using var api = new ApiDePrueba("Development", fixture.Conexion, fixture.Correos,
            ("Cors:AllowedOrigins:0", "https://karider.ejemplo"),
            ("Database:AplicarMigracionesAlIniciar", "true"),
            ("Rendimiento:MinWorkerThreads", "0"),
            ("APPLICATIONINSIGHTS_CONNECTION_STRING", "InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint=https://localhost:1/"));
        using var cliente = api.CrearCliente();

        Assert.Equal("http://localhost:5199", await OrigenPermitidoAsync(cliente, "http://localhost:5199"));
        Assert.Equal("https://karider.ejemplo", await OrigenPermitidoAsync(cliente, "https://karider.ejemplo"));
        Assert.Null(await OrigenPermitidoAsync(cliente, "https://otro-sitio.ejemplo"));
        Assert.Null(await OrigenPermitidoAsync(cliente, "no es una direccion"));

        var documento = await (await cliente.GetAsync("/openapi/v1.json")).LeerAsync();
        Assert.Equal("KARider API", documento.GetProperty("info").Texto("title"));
        Assert.True(documento.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _));
        var pagina = await cliente.GetAsync("/swagger/index.html");
        Assert.Contains("KARider API", await pagina.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False(pagina.Headers.Contains("Content-Security-Policy"));
    }

    /// <summary>Origen que la API autoriza en una petición previa de CORS, o null si no lo autoriza.</summary>
    private static async Task<string?> OrigenPermitidoAsync(HttpClient cliente, string origen)
    {
        using var previa = new HttpRequestMessage(HttpMethod.Options, "/api/v1/viajes");
        previa.Headers.TryAddWithoutValidation("Origin", origen);
        previa.Headers.Add("Access-Control-Request-Method", "GET");
        var respuesta = await cliente.SendAsync(previa);
        return respuesta.Headers.TryGetValues("Access-Control-Allow-Origin", out var valores) ? valores.Single() : null;
    }
}
