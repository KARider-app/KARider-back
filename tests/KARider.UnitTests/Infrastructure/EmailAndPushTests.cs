using KARider.Application.Abstractions;
using KARider.Domain.Entities;
using KARider.Infrastructure.Notifications;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Infrastructure;

public sealed class EmailAndPushTests
{
    private sealed class EntornoFalso(string nombre) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nombre;
        public string ApplicationName { get; set; } = "KARider.UnitTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Fact]
    public async Task LogEmailSender_en_desarrollo_registra_el_correo_para_poder_probar_la_verificacion()
    {
        var logger = new LoggerFalso();
        var sender = new LogEmailSender(new EntornoFalso(Environments.Development), logger);

        await sender.SendAsync("ana@uttt.edu.mx", "Asunto", "<p>cuerpo</p>", default);

        Assert.Contains(logger.Mensajes, m => m.Contains("Asunto", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LogEmailSender_fuera_de_desarrollo_nunca_registra_el_contenido_del_correo()
    {
        var logger = new LoggerFalso();
        var sender = new LogEmailSender(new EntornoFalso(Environments.Production), logger);

        await sender.SendAsync("ana@uttt.edu.mx", "Asunto", "<p>cuerpo secreto</p>", default);

        Assert.DoesNotContain(logger.Mensajes, m => m.Contains("cuerpo secreto", StringComparison.Ordinal));
    }

    [Fact]
    public void WebPushOptions_sin_llaves_VAPID_no_queda_configurado()
    {
        Assert.False(new WebPushOptions().Configurado);
        Assert.False(new WebPushOptions { PublicKey = "clave" }.Configurado);
        Assert.True(new WebPushOptions { PublicKey = "clave-publica", PrivateKey = "clave-privada" }.Configurado);
    }

    [Fact]
    public void WebPushSender_sin_VAPID_configurada_no_expone_la_clave_publica()
    {
        var sender = new WebPushSender(Options.Create(new WebPushOptions()), NullLogger<WebPushSender>.Instance);

        Assert.Null(sender.PublicKey);
    }

    [Fact]
    public void WebPushSender_con_VAPID_configurada_expone_la_clave_publica()
    {
        var sender = new WebPushSender(
            Options.Create(new WebPushOptions { PublicKey = "clave-publica", PrivateKey = "clave-privada" }),
            NullLogger<WebPushSender>.Instance);

        Assert.Equal("clave-publica", sender.PublicKey);
    }

    [Fact]
    public async Task WebPushSender_sin_VAPID_configurada_no_intenta_enviar_nada()
    {
        var sender = new WebPushSender(Options.Create(new WebPushOptions()), NullLogger<WebPushSender>.Instance);
        var suscripcion = SuscripcionPush.Crear(Guid.NewGuid(), "https://push.ejemplo/abc", "p256dh", "auth");

        var expirados = await sender.SendAsync([suscripcion], new PushMessage("Título", "Mensaje", "Tipo", null, null), default);

        Assert.Empty(expirados);
    }

    private sealed class LoggerFalso : Microsoft.Extensions.Logging.ILogger<LogEmailSender>
    {
        public List<string> Mensajes { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Mensajes.Add(formatter(state, exception));
    }
}
