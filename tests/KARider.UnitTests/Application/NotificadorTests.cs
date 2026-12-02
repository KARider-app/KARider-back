using KARider.Application.Abstractions;
using KARider.Application.Features.Notificaciones;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace KARider.UnitTests.Application;

/// <summary>
/// Cada fase usa su propio AppDbContext (como ocurriría entre peticiones HTTP reales): evita que el
/// proveedor InMemory confunda el seguimiento de cambios al reutilizar un mismo contexto ya rastreado.
/// </summary>
public sealed class NotificadorTests
{
    private readonly string _baseDatos = Guid.NewGuid().ToString();

    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_baseDatos)
        .Options);

    [Fact]
    public async Task Sin_VAPID_configurada_no_intenta_despachar_nada()
    {
        await using var db = NuevoContexto();
        var push = new PushFalso();
        var notificador = new Notificador(db, push, NullLogger<Notificador>.Instance);
        notificador.Agregar(Guid.NewGuid(), TipoNotificacion.ReservaConfirmada, "Título", "Mensaje");
        await db.SaveChangesAsync();

        await notificador.DespacharAsync(default);

        Assert.Empty(push.Enviados);
    }

    [Fact]
    public async Task Sin_notificaciones_pendientes_no_hace_nada()
    {
        await using var db = NuevoContexto();
        var push = new PushFalso("clave-vapid");
        var notificador = new Notificador(db, push, NullLogger<Notificador>.Instance);

        await notificador.DespacharAsync(default);

        Assert.Empty(push.Enviados);
    }

    [Fact]
    public async Task Sin_suscripciones_del_usuario_no_llama_al_envio()
    {
        var usuarioId = Guid.NewGuid();
        await using var db = NuevoContexto();
        var push = new PushFalso("clave-vapid");
        var notificador = new Notificador(db, push, NullLogger<Notificador>.Instance);
        notificador.Agregar(usuarioId, TipoNotificacion.ReservaConfirmada, "Título", "Mensaje");
        await db.SaveChangesAsync();

        await notificador.DespacharAsync(default);

        Assert.Empty(push.Enviados);
    }

    [Fact]
    public async Task Envia_a_cada_suscripcion_del_usuario_notificado()
    {
        var usuarioId = Guid.NewGuid();
        await using var db = NuevoContexto();
        db.SuscripcionesPush.Add(SuscripcionPush.Crear(usuarioId, "https://push.ejemplo/abc", "p256dh", "auth"));
        await db.SaveChangesAsync();
        var push = new PushFalso("clave-vapid");
        var notificador = new Notificador(db, push, NullLogger<Notificador>.Instance);
        notificador.Agregar(usuarioId, TipoNotificacion.ReservaConfirmada, "Título", "Mensaje", Guid.NewGuid(), Guid.NewGuid());

        await notificador.DespacharAsync(default);

        Assert.Single(push.Enviados);
        Assert.Equal("Título", push.Enviados[0].Titulo);
    }

    [Fact]
    public async Task Quita_las_suscripciones_cuyo_endpoint_ya_expiro()
    {
        var usuarioId = Guid.NewGuid();
        await using var db = NuevoContexto();
        db.SuscripcionesPush.Add(SuscripcionPush.Crear(usuarioId, "https://push.ejemplo/expirado", "p256dh", "auth"));
        await db.SaveChangesAsync();
        var push = new PushFalso("clave-vapid", expirarEndpoint: "https://push.ejemplo/expirado");
        var notificador = new Notificador(db, push, NullLogger<Notificador>.Instance);
        notificador.Agregar(usuarioId, TipoNotificacion.ReservaConfirmada, "Título", "Mensaje");

        await notificador.DespacharAsync(default);

        await using var verificacion = NuevoContexto();
        Assert.Empty(verificacion.SuscripcionesPush);
    }

    [Fact]
    public async Task Si_el_envio_falla_no_lanza_la_excepcion_y_solo_la_registra()
    {
        var usuarioId = Guid.NewGuid();
        await using var db = NuevoContexto();
        db.SuscripcionesPush.Add(SuscripcionPush.Crear(usuarioId, "https://push.ejemplo/abc", "p256dh", "auth"));
        await db.SaveChangesAsync();
        var push = new PushFalso("clave-vapid", lanzarExcepcion: true);
        var notificador = new Notificador(db, push, NullLogger<Notificador>.Instance);
        notificador.Agregar(usuarioId, TipoNotificacion.ReservaConfirmada, "Título", "Mensaje");

        await notificador.DespacharAsync(default); // no debe lanzar

        Assert.True(true);
    }

    private sealed class PushFalso(string? clavePublica = null, string? expirarEndpoint = null, bool lanzarExcepcion = false) : IPushSender
    {
        public List<PushMessage> Enviados { get; } = [];

        public string? PublicKey => clavePublica;

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyCollection<SuscripcionPush> suscripciones, PushMessage message, CancellationToken cancellationToken = default)
        {
            if (lanzarExcepcion)
            {
                throw new InvalidOperationException("Fallo simulado de envío push.");
            }

            Enviados.Add(message);
            IReadOnlyCollection<string> expirados = expirarEndpoint is null
                ? []
                : suscripciones.Where(s => s.Endpoint == expirarEndpoint).Select(s => s.Endpoint).ToList();
            return Task.FromResult(expirados);
        }
    }
}
