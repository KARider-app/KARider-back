using KARider.Application;
using KARider.Application.Abstractions;
using KARider.Infrastructure;
using KARider.Infrastructure.Maps;
using KARider.Infrastructure.Notifications;
using KARider.Infrastructure.Persistence;
using KARider.Infrastructure.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace KARider.UnitTests.Infrastructure;

/// <summary>Qué se registra según la configuración, sin conectarse a ninguna base de datos real.</summary>
public sealed class RegistroDeServiciosTests
{
    // Nadie escucha en el puerto 1: cualquier intento de conexión falla enseguida.
    private const string SinServidor = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2";

    private sealed class Entorno : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Pruebas";
        public string ApplicationName { get; set; } = "KARider.UnitTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static ServiceProvider Crear(params (string Clave, string Valor)[] ajustes)
    {
        var configuracion = new ConfigurationBuilder()
            .AddInMemoryCollection(ajustes.ToDictionary(a => a.Clave, a => (string?)a.Valor))
            .Build();
        return new ServiceCollection()
            .AddLogging()
            .AddSingleton<IHostEnvironment>(new Entorno())
            .AddApplication(configuracion)
            .AddInfrastructure(configuracion)
            .BuildServiceProvider();
    }

    [Fact]
    public void Sin_cadena_de_conexion_la_API_no_arranca_y_dice_que_falta()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Crear());

        Assert.Contains("ConnectionStrings__DefaultConnection", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sin_servidor_de_correo_se_usa_el_que_solo_escribe_en_el_registro()
    {
        await using var servicios = Crear(("ConnectionStrings:DefaultConnection", SinServidor));

        Assert.IsType<LogEmailSender>(servicios.GetRequiredService<IEmailSender>());
        Assert.IsType<ServicioMapasOsm>(servicios.GetRequiredService<IServicioMapas>());
    }

    [Fact]
    public async Task Con_servidor_de_correo_configurado_se_envia_de_verdad()
    {
        await using var servicios = Crear(
            ("ConnectionStrings:DefaultConnection", SinServidor), ("Smtp:Host", "smtp.ejemplo"), ("Database:MaxReintentos", "0"));

        Assert.IsType<SmtpEmailSender>(servicios.GetRequiredService<IEmailSender>());
    }

    [Fact]
    public async Task Las_migraciones_al_arrancar_son_opcionales_y_avisan_si_no_hay_conexion()
    {
        await using var apagadas = Crear(("ConnectionStrings:DefaultConnection", SinServidor));
        await apagadas.AplicarMigracionesSiEstaHabilitadoAsync();

        await using var encendidas = Crear(
            ("ConnectionStrings:DefaultConnection", SinServidor),
            ("Database:AplicarMigracionesAlIniciar", "true"), ("Database:MaxReintentos", "0"));
        await Assert.ThrowsAnyAsync<NpgsqlException>(() => encendidas.AplicarMigracionesSiEstaHabilitadoAsync());
    }

    [Fact]
    public void Las_herramientas_de_migraciones_usan_la_variable_de_entorno_o_una_conexion_de_relleno()
    {
        const string variable = "ConnectionStrings__DefaultConnection";
        var anterior = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, null);
            using var relleno = new DesignTimeDbContextFactory().CreateDbContext([]);
            Assert.Contains("Database=karider;", relleno.Database.GetConnectionString(), StringComparison.Ordinal);

            Environment.SetEnvironmentVariable(variable, "Host=127.0.0.1;Port=1;Database=mi_base");
            using var propia = new DesignTimeDbContextFactory().CreateDbContext([]);
            Assert.Contains("mi_base", propia.Database.GetConnectionString(), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, anterior);
        }
    }

    [Fact]
    public void Un_hash_de_contrasena_antiguo_es_valido_pero_pide_actualizarse()
    {
        var hasher = new PasswordHasherAdapter();
        var antiguo = new PasswordHasher<object>(Microsoft.Extensions.Options.Options.Create(
            new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2 })).HashPassword(new object(), "Clave-Segura1");

        Assert.Equal(PasswordVerification.SuccessRehashNeeded, hasher.Verify(antiguo, "Clave-Segura1"));
        Assert.Equal(PasswordVerification.Success, hasher.Verify(hasher.Hash("Clave-Segura1"), "Clave-Segura1"));
        Assert.Equal(PasswordVerification.Failed, hasher.Verify(antiguo, "otra"));
    }
}
