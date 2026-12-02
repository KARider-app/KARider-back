using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using KARider.API.Common;
using KARider.API.Extensions;
using KARider.Domain.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.OpenApi.Models;
using Npgsql;

namespace KARider.UnitTests.Api;

/// <summary>Piezas de la API que se prueban solas, sin levantar el servidor ni la base de datos.</summary>
public sealed class ComponentesApiTests
{
    private sealed class Entorno(string nombre) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "KARider.UnitTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    /// <summary>Simula una respuesta que ya empezó a enviarse: sus encabezados no se pueden cambiar.</summary>
    private sealed class RespuestaIniciada : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private static DefaultHttpContext Contexto(bool iniciada = false)
    {
        var contexto = new DefaultHttpContext();
        if (iniciada)
        {
            contexto.Features.Set<IHttpResponseFeature>(new RespuestaIniciada());
        }

        contexto.Request.Method = "GET";
        contexto.Request.Path = "/api/v1/prueba";
        contexto.Response.Body = new MemoryStream();
        return contexto;
    }

    private static JsonElement Cuerpo(HttpContext contexto)
    {
        contexto.Response.Body.Position = 0;
        return JsonDocument.Parse(contexto.Response.Body).RootElement.Clone();
    }

    // ------------------------------------------------------------------ Errores no controlados

    private static DbUpdateException ErrorPostgres(string estado, string? restriccion = null) =>
        new("falló", new PostgresException("mensaje", "ERROR", "ERROR", estado, constraintName: restriccion));

    public static TheoryData<Exception, int, string> Excepciones => new()
    {
        { new DbUpdateConcurrencyException("x"), 409, "CONCURRENCIA_CONFLICTO" },
        { ErrorPostgres(PostgresErrorCodes.UniqueViolation, "ix_usuarios_matricula"), 409, "USUARIO_MATRICULA_DUPLICADA" },
        { ErrorPostgres(PostgresErrorCodes.UniqueViolation, "ix_desconocido"), 409, "REGISTRO_DUPLICADO" },
        { ErrorPostgres(PostgresErrorCodes.UniqueViolation), 409, "REGISTRO_DUPLICADO" },
        { ErrorPostgres(PostgresErrorCodes.ForeignKeyViolation), 409, "REFERENCIA_INVALIDA" },
        { ErrorPostgres(PostgresErrorCodes.CheckViolation), 422, "RESTRICCION_DATOS_VIOLADA" },
        { ErrorPostgres(PostgresErrorCodes.DiskFull), 500, "ERROR_INTERNO" },
        { new DbUpdateException("sin causa"), 500, "ERROR_INTERNO" },
        { new NpgsqlException("sin conexión"), 503, "BASE_DATOS_NO_DISPONIBLE" },
        { new RetryLimitExceededException("reintentos"), 503, "BASE_DATOS_NO_DISPONIBLE" },
        { new TimeoutException(), 503, "BASE_DATOS_NO_DISPONIBLE" },
        { new BadHttpRequestException("grande", 413), 413, "CARGA_DEMASIADO_GRANDE" },
        { new BadHttpRequestException("mal", 400), 400, "SOLICITUD_MAL_FORMADA" },
        { new UnauthorizedAccessException(), 401, "AUTH_TOKEN_INVALIDO" },
        { new InvalidOperationException("secreto interno"), 500, "ERROR_INTERNO" },
        { new OperationCanceledException("tiempo agotado"), 500, "ERROR_INTERNO" },
    };

    [Theory]
    [MemberData(nameof(Excepciones))]
    public async Task Cada_excepcion_se_traduce_a_su_codigo_sin_mostrar_detalles_internos(Exception excepcion, int estado, string codigo)
    {
        var contexto = Contexto();
        var manejador = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance, new Entorno(Environments.Production));

        Assert.True(await manejador.TryHandleAsync(contexto, excepcion, default));

        var problema = Cuerpo(contexto);
        Assert.Equal(estado, contexto.Response.StatusCode);
        Assert.Equal(codigo, problema.Texto("code"));
        Assert.False(problema.TryGetProperty("detalleTecnico", out _));
    }

    [Fact]
    public async Task En_desarrollo_el_error_incluye_el_detalle_tecnico()
    {
        var contexto = Contexto();
        var manejador = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance, new Entorno(Environments.Development));

        await manejador.TryHandleAsync(contexto, new InvalidOperationException("causa"), default);

        Assert.Contains("causa", Cuerpo(contexto).Texto("detalleTecnico"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Si_el_cliente_se_desconecta_no_hay_a_quien_responder()
    {
        var contexto = Contexto();
        contexto.RequestAborted = new CancellationToken(canceled: true);
        var manejador = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance, new Entorno(Environments.Production));

        Assert.True(await manejador.TryHandleAsync(contexto, new OperationCanceledException(), default));

        Assert.Equal(499, contexto.Response.StatusCode);
        Assert.Equal(0, contexto.Response.Body.Length);
    }

    [Fact]
    public async Task Una_respuesta_que_ya_empezo_a_enviarse_no_se_modifica()
    {
        var contexto = Contexto(iniciada: true);
        var manejador = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance, new Entorno(Environments.Production));

        Assert.False(await manejador.TryHandleAsync(contexto, new InvalidOperationException(), default));
        await ApiProblems.WriteAsync(contexto, 400, "X", "x");

        Assert.Equal(0, contexto.Response.Body.Length);
    }

    // ------------------------------------------------------------------ Formato de los errores

    [Theory]
    [InlineData(ErrorType.Validation, 400, "Solicitud inválida")]
    [InlineData(ErrorType.Unauthorized, 401, "No autenticado")]
    [InlineData(ErrorType.Forbidden, 403, "Acceso denegado")]
    [InlineData(ErrorType.NotFound, 404, "Recurso no encontrado")]
    [InlineData(ErrorType.Conflict, 409, "Conflicto")]
    [InlineData(ErrorType.BusinessRule, 422, "Regla de negocio incumplida")]
    [InlineData(ErrorType.Locked, 423, "Recurso bloqueado")]
    [InlineData(ErrorType.TooManyRequests, 429, "Demasiadas solicitudes")]
    [InlineData((ErrorType)99, 400, "Solicitud inválida")]
    public void Cada_tipo_de_error_del_dominio_tiene_su_estado_HTTP(ErrorType tipo, int estado, string titulo)
    {
        var problema = ApiProblems.FromError(Contexto(), new Error("CODIGO", "Mensaje", tipo));

        Assert.Equal(estado, problema.Status);
        Assert.Equal(titulo, problema.Title);
        Assert.Equal("urn:karider:error:codigo", problema.Type);
    }

    [Fact]
    public void Los_errores_por_campo_del_dominio_llegan_en_errors()
    {
        var error = Error.Validation("CODIGO", "Mensaje") with { Details = new Dictionary<string, string[]> { ["campo"] = ["Falta"] } };

        var problema = Assert.IsType<ValidationProblemDetails>(ApiProblems.FromError(Contexto(), error));

        Assert.Equal(["Falta"], problema.Errors["campo"]);
    }

    [Theory]
    [InlineData(401, "AUTH_TOKEN_REQUERIDO", "No autenticado")]
    [InlineData(403, "AUTH_PERMISO_DENEGADO", "Acceso denegado")]
    [InlineData(404, "RECURSO_NO_ENCONTRADO", "Recurso no encontrado")]
    [InlineData(405, "METODO_NO_PERMITIDO", "Método no permitido")]
    [InlineData(413, "ERROR_HTTP", "Contenido demasiado grande")]
    [InlineData(415, "TIPO_CONTENIDO_NO_SOPORTADO", "Tipo de contenido no soportado")]
    [InlineData(418, "ERROR_HTTP", "Error")]
    [InlineData(502, "ERROR_HTTP", "Error del servidor")]
    [InlineData(503, "ERROR_HTTP", "Servicio no disponible")]
    public async Task Una_respuesta_sin_cuerpo_se_completa_con_su_codigo(int estado, string codigo, string titulo)
    {
        var contexto = Contexto();
        contexto.Response.StatusCode = estado;

        await PipelineExtensions.EscribirErrorSinCuerpoAsync(new StatusCodeContext(contexto, new StatusCodePagesOptions(), _ => Task.CompletedTask));

        var problema = Cuerpo(contexto);
        Assert.Equal(codigo, problema.Texto("code"));
        Assert.Equal(titulo, problema.Texto("title"));
    }

    // ------------------------------------------------------------------ Controladores

    private sealed class ControladorDePrueba : ApiControllerBase
    {
        public ControladorDePrueba() => ControllerContext = new ControllerContext { HttpContext = Contexto() };

        public Guid Usuario => UsuarioId;

        public string? Ip => IpCliente;

        public IActionResult[] De(Result<string> r) => [FromResult(r), AcceptedFromResult(r), CreatedFromResult(r, v => "/" + v)];

        public IActionResult De(Result r) => FromResult(r);
    }

    [Fact]
    public void Un_resultado_correcto_o_fallido_se_convierte_en_la_respuesta_HTTP_que_toca()
    {
        var controlador = new ControladorDePrueba();

        Assert.Collection(controlador.De("valor"),
            r => Assert.IsType<OkObjectResult>(r),
            r => Assert.IsType<AcceptedResult>(r),
            r => Assert.Equal("/valor", Assert.IsType<CreatedResult>(r).Location));
        Assert.IsType<NoContentResult>(controlador.De(Result.Success()));

        Result<string> fallo = Error.NotFound("X", "No está");
        Assert.All([.. controlador.De(fallo), controlador.De(Result.Failure(fallo.Error))],
            r => Assert.Equal(404, Assert.IsType<ObjectResult>(r).StatusCode));
    }

    [Fact]
    public void El_usuario_y_su_direccion_salen_de_la_peticion()
    {
        var controlador = new ControladorDePrueba();
        Assert.Null(controlador.Ip);
        controlador.HttpContext.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("10.0.0.7");
        Assert.Equal("10.0.0.7", controlador.Ip);

        Assert.Throws<UnauthorizedAccessException>(() => controlador.Usuario);
        var id = Guid.NewGuid();
        controlador.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString())]));
        Assert.Equal(id, controlador.Usuario);
    }

    // ------------------------------------------------------------------ Permisos, límites y documentación

    [Fact]
    public async Task Un_permiso_denegado_por_otro_motivo_usa_el_codigo_general()
    {
        var politica = new AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build();
        var fallo = AuthorizationFailure.Failed(politica.Requirements);

        foreach (var resultado in new[] { PolicyAuthorizationResult.Forbid(), PolicyAuthorizationResult.Forbid(fallo) })
        {
            var contexto = Contexto();
            await new ProblemAuthorizationResultHandler().HandleAsync(_ => Task.CompletedTask, contexto, politica, resultado);

            Assert.Equal(403, contexto.Response.StatusCode);
            Assert.Equal("AUTH_PERMISO_DENEGADO", Cuerpo(contexto).Texto("code"));
        }
    }

    private sealed class Turno(TimeSpan? espera) : RateLimitLease
    {
        public override bool IsAcquired => false;

        public override IEnumerable<string> MetadataNames => [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = espera;
            return espera.HasValue;
        }
    }

    [Fact]
    public void Dice_cuantos_segundos_esperar_y_un_minuto_si_no_se_sabe()
    {
        Assert.Equal(13, ApiServiceExtensions.SegundosDeEspera(new Turno(TimeSpan.FromSeconds(12.1))));
        Assert.Equal(60, ApiServiceExtensions.SegundosDeEspera(new Turno(null)));
    }

    [Fact]
    public async Task La_documentacion_pide_el_token_en_cada_operacion()
    {
        var documento = new OpenApiDocument
        {
            Paths = new OpenApiPaths
            {
                ["/api/v1/viajes"] = new() { Operations = new Dictionary<OperationType, OpenApiOperation> { [OperationType.Get] = new() } },
            },
        };

        await new BearerSecuritySchemeTransformer().TransformAsync(documento, null!, default);

        Assert.Equal("bearer", documento.Components.SecuritySchemes["Bearer"].Scheme);
        Assert.Single(documento.Paths["/api/v1/viajes"].Operations[OperationType.Get].Security);
    }

    [Fact]
    public void Sin_secciones_de_configuracion_se_usan_los_valores_por_defecto()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { ContentRootPath = Path.GetTempPath() });

        Assert.Same(builder, builder.AddApiServices());

        Assert.Equal(120, new RateLimitSettings().SolicitudesPorMinuto);
        Assert.Empty(new CorsSettings().AllowedOrigins);
    }

    // ------------------------------------------------------------------ Archivo .env

    [Fact]
    public void En_desarrollo_carga_el_env_mas_cercano_sin_cambiar_lo_que_ya_estaba_definido()
    {
        var raiz = Directory.CreateTempSubdirectory("karider-env-").FullName;
        var proyecto = Directory.CreateDirectory(Path.Combine(raiz, "src", "api")).FullName;
        var prefijo = "KARIDER_PRUEBA_" + Guid.NewGuid().ToString("N") + "_";
        File.WriteAllLines(Path.Combine(raiz, ".env"),
        [
            "# comentario", "", "línea sin igual", "=sin clave",
            prefijo + "NUEVA = \"valor con comillas\"", prefijo + "DEFINIDA=del archivo",
        ]);
        Environment.SetEnvironmentVariable(prefijo + "DEFINIDA", "del sistema");
        try
        {
            DotEnv.Cargar("Production", proyecto);
            Assert.Null(Environment.GetEnvironmentVariable(prefijo + "NUEVA"));

            DotEnv.Cargar("development", proyecto);
            Assert.Equal("valor con comillas", Environment.GetEnvironmentVariable(prefijo + "NUEVA"));
            Assert.Equal("del sistema", Environment.GetEnvironmentVariable(prefijo + "DEFINIDA"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(prefijo + "NUEVA", null);
            Environment.SetEnvironmentVariable(prefijo + "DEFINIDA", null);
            Directory.Delete(raiz, recursive: true);
        }
    }

    [Fact]
    public void Sin_archivo_env_no_hace_nada()
    {
        // Seis niveles sin .env: no sigue buscando hasta la raíz del disco.
        var raiz = Directory.CreateTempSubdirectory("karider-sin-env-").FullName;
        var hondo = Directory.CreateDirectory(Path.Combine(raiz, "a", "b", "c", "d", "e", "f")).FullName;
        try
        {
            Assert.Null(Record.Exception(() => DotEnv.Cargar("Development", hondo, Path.GetPathRoot(raiz)!)));
        }
        finally
        {
            Directory.Delete(raiz, recursive: true);
        }
    }
}
