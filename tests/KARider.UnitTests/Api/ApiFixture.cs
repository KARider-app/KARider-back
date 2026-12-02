using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using KARider.Application.Abstractions;
using KARider.Domain.Entities;
using KARider.Infrastructure.Persistence;
using KARider.UnitTests.Application;
using KARider.UnitTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace KARider.UnitTests.Api;

/// <summary>Las pruebas de la API completa comparten una sola base de datos y no corren en paralelo entre sí.</summary>
[CollectionDefinition(Nombre)]
public sealed class ColeccionApi : ICollectionFixture<ApiFixture>
{
    public const string Nombre = "API completa";
}

/// <summary>Guarda los correos en memoria para leer los códigos de verificación.</summary>
public sealed partial class CorreosDePrueba : IEmailSender
{
    private readonly ConcurrentDictionary<string, string> _codigos = new();

    public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
    {
        _codigos[to] = Codigo().Match(htmlBody).Groups[1].Value;
        return Task.CompletedTask;
    }

    public string CodigoDe(string correo) => _codigos[correo];

    [GeneratedRegex(@">(\d{6})<")]
    private static partial Regex Codigo();
}

/// <summary>Push de prueba: con clave pública, sin enviar nada.</summary>
public sealed class PushDePrueba : IPushSender
{
    public string? PublicKey => "clave-publica-de-prueba";

    public Task<IReadOnlyCollection<string>> SendAsync(
        IReadOnlyCollection<SuscripcionPush> suscripciones, PushMessage message, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyCollection<string>>([]);
}

/// <summary>La API real (Program.cs) en memoria, con su base de datos de pruebas y sin servicios externos.</summary>
public sealed class ApiDePrueba(string entorno, string conexion, CorreosDePrueba correos, params (string Clave, string Valor)[] ajustes)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(entorno);
        // Estos valores tienen prioridad sobre appsettings, variables de entorno y user-secrets: nunca se usa Neon.
        builder.UseSetting("ConnectionStrings:DefaultConnection", conexion);
        builder.UseSetting("Jwt:SigningKey", "clave-solo-para-pruebas-0123456789-abcdef");
        builder.UseSetting("Hashing:Pepper", "pepper-solo-para-pruebas-0123456789-abcdef");
        builder.UseSetting("CierreViajes:Habilitado", "false");
        builder.UseSetting("Smtp:Host", "");
        foreach (var (clave, valor) in ajustes)
        {
            builder.UseSetting(clave, valor);
        }

        builder.ConfigureTestServices(servicios =>
        {
            servicios.Replace(ServiceDescriptor.Singleton<IEmailSender>(correos));
            servicios.Replace(ServiceDescriptor.Singleton<IPushSender, PushDePrueba>());
            servicios.Replace(ServiceDescriptor.Singleton<IServicioMapas>(new MapasFalsos()));
        });
    }

    /// <summary>Cliente con su propia IP (el límite de /auth es por IP) y sin seguir redirecciones.</summary>
    public HttpClient CrearCliente(string? token = null)
    {
        var cliente = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });
        cliente.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.{Aleatorio()}.{Aleatorio()}.{Aleatorio()}");
        if (token is not null)
        {
            cliente.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return cliente;
    }

    private static int Aleatorio() => Random.Shared.Next(1, 255);
}

/// <summary>Una cuenta ya registrada, verificada y con sesión.</summary>
public sealed record Cuenta(Guid Id, string Correo, string Password, string RefreshToken, HttpClient Cliente);

/// <summary>
/// Crea una base de datos nueva en el PostgreSQL de pruebas, levanta la API (que aplica las migraciones al arrancar)
/// y borra la base al terminar. Sin la variable KARIDER_PRUEBAS_PG no hace nada y las pruebas se omiten.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public const string Password = "Clave-Segura1";

    private static int _consecutivo = Random.Shared.Next(1_000_000, 8_000_000);
    private string _servidor = string.Empty;
    private string _base = string.Empty;
    private ApiDePrueba? _api;

    public CorreosDePrueba Correos { get; } = new();

    public string Conexion { get; private set; } = string.Empty;

    public ApiDePrueba Api => _api ?? throw new InvalidOperationException("Sin base de datos de pruebas.");

    public async Task InitializeAsync()
    {
        _servidor = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(_servidor))
        {
            return;
        }

        _base = "karider_api_" + Guid.NewGuid().ToString("N")[..12];
        Conexion = new NpgsqlConnectionStringBuilder(_servidor) { Database = _base, Pooling = false }.ConnectionString;
        _api = new ApiDePrueba("Pruebas", Conexion, Correos,
            ("Database:AplicarMigracionesAlIniciar", "true"),
            ("Cors:AllowedOrigins:0", "https://karider.ejemplo"),
            ("Rendimiento:MinWorkerThreads", "8"));

        // El primer cliente arranca la API: crea la base y aplica todas las migraciones.
        using var cliente = _api.CrearCliente();
        Assert.Equal(HttpStatusCode.OK, (await cliente.GetAsync("/health/ready")).StatusCode);
    }

    public async Task DisposeAsync()
    {
        if (_api is null)
        {
            return;
        }

        await _api.DisposeAsync();
        await using var conexion = new NpgsqlConnection(_servidor);
        await conexion.OpenAsync();
        await using var borrar = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_base} WITH (FORCE)", conexion);
        await borrar.ExecuteNonQueryAsync();
    }

    /// <summary>Datos únicos para registrar una cuenta (la matrícula, el correo y las placas no se pueden repetir).</summary>
    public static object DatosRegistro(string rol, out string correo)
    {
        var n = Interlocked.Increment(ref _consecutivo).ToString("D8", CultureInfo.InvariantCulture);
        correo = $"prueba{n}@uttt.edu.mx";
        return new
        {
            rol,
            nombreCompleto = rol == "Conductor" ? "Conductora de Prueba" : "Pasajero de Prueba",
            matricula = n,
            telefono = "7731234567",
            carreraId = 1,
            cuatrimestre = 10,
            correoInstitucional = correo,
            password = Password,
            confirmarPassword = Password,
            vehiculo = rol == "Conductor"
                ? new { modelo = "Nissan Versa", color = "Gris", anio = 2022, placas = "T" + n, capacidad = 4 }
                : null,
        };
    }

    /// <summary>Registra, verifica el correo con el código recibido e inicia sesión, como lo hace la PWA.</summary>
    public async Task<Cuenta> CrearCuentaAsync(string rol = "Pasajero")
    {
        var cliente = Api.CrearCliente();
        var registro = await cliente.PostAsJsonAsync("/api/v1/auth/registro", DatosRegistro(rol, out var correo));
        var id = (await registro.LeerAsync(HttpStatusCode.Created)).GetProperty("usuarioId").GetGuid();
        await (await cliente.PostAsJsonAsync("/api/v1/auth/verificar-correo",
            new { correoInstitucional = correo, codigo = Correos.CodigoDe(correo) })).LeerAsync();
        var sesion = await (await cliente.PostAsJsonAsync("/api/v1/auth/login",
            new { correoInstitucional = correo, password = Password, rol, recordarme = true })).LeerAsync();

        cliente.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", sesion.Texto("accessToken"));
        return new Cuenta(id, correo, Password, sesion.Texto("refreshToken"), cliente);
    }

    public static object DatosViaje(int asientos = 2, string destino = "Tepeji del Río", bool publicar = true) => new
    {
        puntoEncuentroId = 1,
        destino,
        destinoLatitud = 19.9035,
        destinoLongitud = -99.3414,
        fechaSalida = DateTimeOffset.UtcNow.AddDays(1),
        asientos,
        gastoTotal = 150.50m,
        notas = "Salgo puntual",
        paradas = new[] { "El Crucero" },
        publicar,
    };

    public static async Task<Guid> PublicarAsync(Cuenta conductor, int asientos = 2, string destino = "Tepeji del Río") =>
        (await (await conductor.Cliente.PostAsJsonAsync("/api/v1/viajes", DatosViaje(asientos, destino))).LeerAsync(HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

    public static async Task<Guid> ReservarAsync(Cuenta pasajero, Guid viajeId, int asientos = 1) =>
        (await (await pasajero.Cliente.PostAsJsonAsync($"/api/v1/viajes/{viajeId}/reservas", new { asientos })).LeerAsync(HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

    /// <summary>Cambia datos directamente en la base, para estados que la app ya no produce por sí sola.</summary>
    public async Task EnBaseAsync(Func<AppDbContext, Task> accion)
    {
        await using var alcance = Api.Services.CreateAsyncScope();
        await accion(alcance.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task DejarPendienteAsync(Guid reservaId) =>
        EnBaseAsync(db => db.Database.ExecuteSqlAsync($"UPDATE reservas SET estado = 'Pendiente' WHERE id = {reservaId}"));
}

internal static class RespuestaExtensions
{
    /// <summary>Comprueba el estado (mostrando el cuerpo si no coincide) y devuelve el JSON.</summary>
    public static async Task<JsonElement> LeerAsync(this HttpResponseMessage respuesta, HttpStatusCode esperado = HttpStatusCode.OK)
    {
        var cuerpo = await respuesta.Content.ReadAsStringAsync();
        Assert.True(respuesta.StatusCode == esperado, $"Se esperaba {esperado} y llegó {respuesta.StatusCode}: {cuerpo}");
        return cuerpo.Length == 0 ? default : JsonDocument.Parse(cuerpo).RootElement.Clone();
    }

    /// <summary>Comprueba que sea un error con el formato estándar (Problem Details) y el código indicado.</summary>
    public static async Task<JsonElement> ErrorAsync(this HttpResponseMessage respuesta, HttpStatusCode esperado, string codigo)
    {
        var problema = await respuesta.LeerAsync(esperado);
        Assert.EndsWith("json", respuesta.Content.Headers.ContentType?.MediaType, StringComparison.Ordinal);
        Assert.Equal(codigo, problema.Texto("code"));
        Assert.Equal((int)esperado, problema.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(problema.Texto("detail")));
        return problema;
    }

    public static string Texto(this JsonElement json, string propiedad) => json.GetProperty(propiedad).GetString()!;
}
