using KARider.Application.Abstractions;
using KARider.Application.Features.Notificaciones;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KARider.UnitTests.Application;

/// <summary>
/// Cada fase usa su propio AppDbContext (como ocurriría entre peticiones HTTP reales): evita que el
/// proveedor InMemory confunda el seguimiento de cambios al reutilizar un mismo contexto ya rastreado.
/// </summary>
public sealed class NotificacionServiceTests
{
    private readonly string _baseDatos = Guid.NewGuid().ToString();
    private readonly Guid _usuarioId = Guid.NewGuid();

    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(_baseDatos)
        .Options);

    private NotificacionService Servicio(AppDbContext db, IPushSender? push = null) =>
        new(db, push ?? new PushFalso(null), TimeProvider.System);

    private async Task SembrarNotificacionesAsync(int leidas, int noLeidas)
    {
        await using var db = NuevoContexto();
        for (var i = 0; i < leidas; i++)
        {
            var n = Notificacion.Crear(_usuarioId, TipoNotificacion.ReservaConfirmada, "Título", "Mensaje", null, null);
            n.MarcarLeida(DateTimeOffset.UtcNow);
            db.Notificaciones.Add(n);
        }
        for (var i = 0; i < noLeidas; i++)
        {
            db.Notificaciones.Add(Notificacion.Crear(_usuarioId, TipoNotificacion.ReservaConfirmada, "Título", "Mensaje", null, null));
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Listar_cuenta_las_no_leidas_aunque_se_pida_solo_un_subconjunto()
    {
        await SembrarNotificacionesAsync(leidas: 2, noLeidas: 3);
        await using var db = NuevoContexto();

        var bandeja = await Servicio(db).ListarAsync(_usuarioId, new NotificacionesQuery(), default);

        Assert.Equal(3, bandeja.NoLeidas);
        Assert.Equal(5, bandeja.Notificaciones.Total);
    }

    [Fact]
    public async Task Listar_solo_no_leidas_filtra_la_pagina()
    {
        await SembrarNotificacionesAsync(leidas: 2, noLeidas: 3);
        await using var db = NuevoContexto();

        var bandeja = await Servicio(db).ListarAsync(_usuarioId, new NotificacionesQuery(SoloNoLeidas: true), default);

        Assert.Equal(3, bandeja.Notificaciones.Total);
        Assert.All(bandeja.Notificaciones.Items, n => Assert.False(n.Leida));
    }

    [Fact]
    public async Task MarcarLeida_una_notificacion_inexistente_o_ajena_falla()
    {
        await SembrarNotificacionesAsync(leidas: 0, noLeidas: 1);
        await using var db = NuevoContexto();

        var resultadoInexistente = await Servicio(db).MarcarLeidaAsync(_usuarioId, Guid.NewGuid(), default);
        var notificacionId = await db.Notificaciones.Select(n => n.Id).FirstAsync();
        var resultadoAjeno = await Servicio(db).MarcarLeidaAsync(Guid.NewGuid(), notificacionId, default);

        Assert.Equal("NOTIFICACION_NO_ENCONTRADA", resultadoInexistente.Error.Code);
        Assert.Equal("NOTIFICACION_NO_ENCONTRADA", resultadoAjeno.Error.Code);
    }

    [Fact]
    public async Task MarcarLeida_marca_la_notificacion_propia()
    {
        await SembrarNotificacionesAsync(leidas: 0, noLeidas: 1);
        await using var db = NuevoContexto();
        var notificacionId = await db.Notificaciones.Select(n => n.Id).FirstAsync();

        var resultado = await Servicio(db).MarcarLeidaAsync(_usuarioId, notificacionId, default);

        Assert.True(resultado.IsSuccess);
        await using var verificacion = NuevoContexto();
        Assert.True((await verificacion.Notificaciones.FirstAsync(n => n.Id == notificacionId)).Leida);
    }

    [Fact]
    public async Task MarcarTodasLeidas_marca_solo_las_pendientes_del_usuario_y_cuenta_cuantas_fueron()
    {
        await SembrarNotificacionesAsync(leidas: 1, noLeidas: 2);
        await using var db = NuevoContexto();

        var total = await Servicio(db).MarcarTodasLeidasAsync(_usuarioId, default);

        Assert.Equal(2, total);
        await using var verificacion = NuevoContexto();
        Assert.All(await verificacion.Notificaciones.ToListAsync(), n => Assert.True(n.Leida));
    }

    [Fact]
    public async Task Suscribir_un_endpoint_nuevo_lo_crea()
    {
        await using var db = NuevoContexto();

        var resultado = await Servicio(db).SuscribirAsync(
            _usuarioId, new SuscripcionPushRequest("https://push.ejemplo/abc", "p256dh", "auth"), default);

        Assert.True(resultado.IsSuccess);
        await using var verificacion = NuevoContexto();
        Assert.Single(verificacion.SuscripcionesPush, s => s.Endpoint == "https://push.ejemplo/abc" && s.UsuarioId == _usuarioId);
    }

    [Fact]
    public async Task Suscribir_el_mismo_endpoint_desde_otra_cuenta_lo_reasigna()
    {
        var primerUsuario = Guid.NewGuid();
        var segundoUsuario = Guid.NewGuid();
        await using (var db = NuevoContexto())
        {
            await Servicio(db).SuscribirAsync(
                primerUsuario, new SuscripcionPushRequest("https://push.ejemplo/abc", "p256dh-1", "auth-1"), default);
        }

        await using var otro = NuevoContexto();
        await Servicio(otro).SuscribirAsync(
            segundoUsuario, new SuscripcionPushRequest("https://push.ejemplo/abc", "p256dh-2", "auth-2"), default);

        await using var verificacion = NuevoContexto();
        var suscripcion = await verificacion.SuscripcionesPush.FirstAsync(s => s.Endpoint == "https://push.ejemplo/abc");
        Assert.Equal(segundoUsuario, suscripcion.UsuarioId);
        Assert.Equal("p256dh-2", suscripcion.P256dh);
        Assert.Equal(1, await verificacion.SuscripcionesPush.CountAsync());
    }

    [Fact]
    public async Task CancelarSuscripcion_de_otro_usuario_no_la_elimina()
    {
        await using (var db = NuevoContexto())
        {
            await Servicio(db).SuscribirAsync(
                _usuarioId, new SuscripcionPushRequest("https://push.ejemplo/abc", "p256dh", "auth"), default);
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).CancelarSuscripcionAsync(
            Guid.NewGuid(), new CancelarSuscripcionPushRequest("https://push.ejemplo/abc"), default);

        Assert.True(resultado.IsSuccess);
        await using var verificacion = NuevoContexto();
        Assert.Equal(1, await verificacion.SuscripcionesPush.CountAsync());
    }

    [Fact]
    public async Task CancelarSuscripcion_propia_la_elimina()
    {
        await using (var db = NuevoContexto())
        {
            await Servicio(db).SuscribirAsync(
                _usuarioId, new SuscripcionPushRequest("https://push.ejemplo/abc", "p256dh", "auth"), default);
        }

        await using var otro = NuevoContexto();
        var resultado = await Servicio(otro).CancelarSuscripcionAsync(
            _usuarioId, new CancelarSuscripcionPushRequest("https://push.ejemplo/abc"), default);

        Assert.True(resultado.IsSuccess);
        await using var verificacion = NuevoContexto();
        Assert.Equal(0, await verificacion.SuscripcionesPush.CountAsync());
    }

    [Fact]
    public async Task ObtenerClavePublica_sin_VAPID_configurada_indica_que_no_esta_habilitado()
    {
        await using var db = NuevoContexto();

        var clave = Servicio(db, new PushFalso(null)).ObtenerClavePublica();

        Assert.False(clave.Habilitado);
        Assert.Null(clave.PublicKey);
    }

    [Fact]
    public async Task ObtenerClavePublica_con_VAPID_configurada_la_expone_habilitada()
    {
        await using var db = NuevoContexto();

        var clave = Servicio(db, new PushFalso("clave-vapid")).ObtenerClavePublica();

        Assert.True(clave.Habilitado);
        Assert.Equal("clave-vapid", clave.PublicKey);
    }

    private sealed class PushFalso(string? clavePublica) : IPushSender
    {
        public string? PublicKey => clavePublica;

        public Task<IReadOnlyCollection<string>> SendAsync(
            IReadOnlyCollection<SuscripcionPush> suscripciones, PushMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
