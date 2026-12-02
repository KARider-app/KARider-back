using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using KARider.UnitTests.Infrastructure;

namespace KARider.UnitTests.Api;

/// <summary>El ciclo completo de un viaje por HTTP: publicar, reservar, viajar, calificar y consultar reportes.</summary>
[Collection(ColeccionApi.Nombre)]
public sealed class ApiViajesTests(ApiFixture fixture)
{
    [PostgresFact]
    public async Task Un_viaje_de_principio_a_fin()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var pasajero = await fixture.CrearCuentaAsync();
        var destino = "Destino " + Guid.NewGuid().ToString("N")[..8];

        // Publicar, buscar y editar
        var publicado = await conductora.Cliente.PostAsJsonAsync("/api/v1/viajes", ApiFixture.DatosViaje(2, destino));
        var viaje = await publicado.LeerAsync(HttpStatusCode.Created);
        var viajeId = viaje.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/viajes/{viajeId}", publicado.Headers.Location?.ToString());
        Assert.Equal(75.25m, viaje.GetProperty("aportePorAsiento").GetDecimal());

        var fecha = DateTimeOffset.UtcNow.AddDays(1).ToOffset(TimeSpan.FromHours(-6)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var encontrados = await (await pasajero.Cliente.GetAsync(
            $"/api/v1/viajes?destino={Uri.EscapeDataString(destino)}&puntoEncuentroId=1&fecha={fecha}&orden=Calificacion&pagina=1&tamanoPagina=6")).LeerAsync();
        Assert.Equal(1, encontrados.GetProperty("total").GetInt32());
        Assert.Equal("Nissan Versa", encontrados.GetProperty("items")[0].GetProperty("vehiculo").Texto("modelo"));
        Assert.Equal(1, (await (await conductora.Cliente.GetAsync("/api/v1/viajes/publicados?estado=Programado&tamanoPagina=50")).LeerAsync()).GetProperty("total").GetInt32());

        var reservaId = await ApiFixture.ReservarAsync(pasajero, viajeId);
        await (await conductora.Cliente.PutAsJsonAsync($"/api/v1/viajes/{viajeId}", new
        {
            puntoEncuentroId = 2,
            destino,
            destinoLatitud = 19.9035,
            destinoLongitud = -99.3414,
            fechaSalida = DateTimeOffset.UtcNow.AddDays(2),
            asientos = 3,
            gastoTotal = 150,
            mensajeAviso = "Salimos un día después",
        })).LeerAsync();

        // Detalle según quién lo mira
        var deConductora = await (await conductora.Cliente.GetAsync($"/api/v1/viajes/{viajeId}")).LeerAsync();
        Assert.Equal("Pasajero de Prueba", deConductora.GetProperty("solicitudes")[0].GetProperty("pasajero").Texto("nombreCompleto"));
        var dePasajero = await (await pasajero.Cliente.GetAsync($"/api/v1/viajes/{viajeId}")).LeerAsync();
        Assert.Equal(reservaId, dePasajero.GetProperty("miReserva").GetProperty("id").GetGuid());
        Assert.Equal("7731234567", dePasajero.GetProperty("conductor").Texto("telefono"));

        // Reservas del pasajero y cobro del aporte
        var mias = await (await pasajero.Cliente.GetAsync("/api/v1/reservas?estado=Confirmada&pagina=1&tamanoPagina=6")).LeerAsync();
        Assert.Equal(6, mias.GetProperty("tamanoPagina").GetInt32());
        Assert.False(mias.GetProperty("tieneSiguiente").GetBoolean());
        Assert.StartsWith("KAR-UTTT-", (await (await pasajero.Cliente.GetAsync($"/api/v1/reservas/{reservaId}")).LeerAsync()).Texto("folio"), StringComparison.Ordinal);
        var pagada = await (await conductora.Cliente.PostAsync($"/api/v1/reservas/{reservaId}/aporte-pagado", null)).LeerAsync();
        Assert.True(pagada.GetProperty("aportePagado").GetBoolean());
        var aportes = await (await conductora.Cliente.GetAsync($"/api/v1/viajes/{viajeId}/aportes")).LeerAsync();
        Assert.Equal(1, aportes.GetProperty("aportesPagados").GetInt32());

        // En curso: ubicación, ruta y llegada
        await (await conductora.Cliente.PatchAsJsonAsync($"/api/v1/viajes/{viajeId}/estado", new { estado = "EnCurso" })).LeerAsync();
        var ubicar = await conductora.Cliente.PutAsJsonAsync($"/api/v1/viajes/{viajeId}/ubicacion", new { latitud = 20.01, longitud = -99.34 });
        Assert.Equal(HttpStatusCode.NoContent, ubicar.StatusCode);
        var ubicacion = await (await pasajero.Cliente.GetAsync($"/api/v1/viajes/{viajeId}/ubicacion")).LeerAsync();
        Assert.Equal(20.01, ubicacion.GetProperty("latitud").GetDouble());
        Assert.Equal("EnCurso", ubicacion.Texto("estadoViaje"));
        Assert.True((await (await pasajero.Cliente.GetAsync($"/api/v1/viajes/{viajeId}/ruta")).LeerAsync()).GetProperty("porCalles").GetBoolean());
        Assert.Equal("Destino", (await (await pasajero.Cliente.GetAsync($"/api/v1/viajes/{viajeId}/llegada")).LeerAsync()).Texto("objetivo"));

        // Terminado: calificación mutua, historial y reputación
        await (await conductora.Cliente.PatchAsJsonAsync($"/api/v1/viajes/{viajeId}/estado", new { estado = "Completado" })).LeerAsync();
        var pendientes = await (await pasajero.Cliente.GetAsync("/api/v1/calificaciones/pendientes")).LeerAsync();
        Assert.Equal(conductora.Id, pendientes[0].GetProperty("evaluadoId").GetGuid());
        var calificar = new { viajeId, evaluadoId = conductora.Id, estrellas = 5, etiquetas = new[] { "Puntual" }, comentario = "Excelente" };
        var calificada = await pasajero.Cliente.PostAsJsonAsync("/api/v1/calificaciones", calificar);
        Assert.Equal("Excelente", (await calificada.LeerAsync(HttpStatusCode.Created)).Texto("comentario"));
        Assert.Equal($"/api/v1/usuarios/{conductora.Id}/calificaciones", calificada.Headers.Location?.ToString());
        await (await pasajero.Cliente.PostAsJsonAsync("/api/v1/calificaciones", calificar)).ErrorAsync(HttpStatusCode.Conflict, "CALIFICACION_DUPLICADA");
        var reputacion = await (await conductora.Cliente.GetAsync("/api/v1/perfil/calificaciones?pagina=1&tamanoPagina=6")).LeerAsync();
        Assert.Equal("Puntual", reputacion.GetProperty("etiquetas")[0].Texto("etiqueta"));
        var historial = await (await pasajero.Cliente.GetAsync("/api/v1/perfil/historial?rol=Pasajero")).LeerAsync();
        Assert.Equal(destino, historial.GetProperty("items")[0].Texto("destino"));
        Assert.Equal("Conductora de Prueba", historial.GetProperty("items")[0].GetProperty("companero").Texto("nombreCompleto"));

        // Reportes calculados por las funciones almacenadas
        var hoy = DateTime.UtcNow;
        var reporte = await (await pasajero.Cliente.GetAsync($"/api/v1/reportes/viajes-por-destino?desde={hoy:yyyy-MM-dd}&hasta={hoy.AddDays(5):yyyy-MM-dd}")).LeerAsync();
        Assert.Contains(reporte.EnumerateArray(), d => d.Texto("destino") == destino && d.GetProperty("viajesCompletados").GetInt32() == 1);
        await (await pasajero.Cliente.GetAsync("/api/v1/reportes/viajes-por-destino?desde=2026-12-31&hasta=2026-01-01")).ErrorAsync(HttpStatusCode.BadRequest, "REPORTE_RANGO_INVALIDO");
        var ranking = await (await pasajero.Cliente.GetAsync("/api/v1/reportes/conductores-destacados?limite=50")).LeerAsync();
        Assert.Contains(ranking.EnumerateArray(), c => c.GetProperty("conductorId").GetGuid() == conductora.Id);
    }

    [PostgresFact]
    public async Task El_conductor_acepta_o_rechaza_solicitudes_pendientes_y_el_pasajero_cancela()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var viajeId = await ApiFixture.PublicarAsync(conductora, asientos: 4);
        var (aceptado, rechazado, cancela) = (await fixture.CrearCuentaAsync(), await fixture.CrearCuentaAsync(), await fixture.CrearCuentaAsync());
        var r1 = await ApiFixture.ReservarAsync(aceptado, viajeId);
        var r2 = await ApiFixture.ReservarAsync(rechazado, viajeId, 2);
        var r3 = await ApiFixture.ReservarAsync(cancela, viajeId);

        // Desde HU-07 las reservas se confirman solas; una pendiente solo puede venir de antes.
        await (await conductora.Cliente.PostAsync($"/api/v1/reservas/{r1}/aceptar", null)).ErrorAsync(HttpStatusCode.UnprocessableEntity, "RESERVA_ESTADO_INVALIDO");
        await (await conductora.Cliente.PostAsync($"/api/v1/reservas/{r2}/rechazar", null)).ErrorAsync(HttpStatusCode.UnprocessableEntity, "RESERVA_ESTADO_INVALIDO");
        await fixture.DejarPendienteAsync(r1);
        await fixture.DejarPendienteAsync(r2);

        Assert.Equal("Confirmada", (await (await conductora.Cliente.PostAsync($"/api/v1/reservas/{r1}/aceptar", null)).LeerAsync()).Texto("estado"));
        Assert.Equal("Rechazada", (await (await conductora.Cliente.PostAsync($"/api/v1/reservas/{r2}/rechazar", null)).LeerAsync()).Texto("estado"));
        Assert.Equal("Cancelada", (await (await cancela.Cliente.PostAsync($"/api/v1/reservas/{r3}/cancelar", null)).LeerAsync()).Texto("estado"));

        // Los asientos rechazados y cancelados vuelven a estar disponibles.
        var viaje = await (await conductora.Cliente.GetAsync($"/api/v1/viajes/{viajeId}")).LeerAsync();
        Assert.Equal(3, viaje.GetProperty("asientosDisponibles").GetInt32());
    }

    [PostgresFact]
    public async Task Dos_pasajeros_no_se_quedan_con_el_mismo_ultimo_asiento()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var viajeId = await ApiFixture.PublicarAsync(conductora, asientos: 1);
        var pasajeros = new[] { await fixture.CrearCuentaAsync(), await fixture.CrearCuentaAsync(), await fixture.CrearCuentaAsync() };

        var respuestas = await Task.WhenAll(pasajeros.Select(p => p.Cliente.PostAsJsonAsync($"/api/v1/viajes/{viajeId}/reservas", new { asientos = 1 })));

        Assert.Single(respuestas, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(2, respuestas.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [PostgresFact]
    public async Task Solo_un_conductor_busca_lugares_para_el_destino()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var pasajero = await fixture.CrearCuentaAsync();

        Assert.Equal(0, (await (await conductora.Cliente.GetAsync("/api/v1/mapas/lugares?texto=Tepeji")).LeerAsync()).GetArrayLength());
        await (await pasajero.Cliente.GetAsync("/api/v1/mapas/lugares?texto=Tepeji")).ErrorAsync(HttpStatusCode.Forbidden, "AUTH_ROL_CONDUCTOR_REQUERIDO");
    }

    [PostgresFact]
    public async Task Las_solicitudes_que_nadie_atendio_se_rechazan_al_salir_y_cada_quien_ve_su_reserva()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var viajeId = await ApiFixture.PublicarAsync(conductora, asientos: 4);
        var (confirmado, pendiente, cancelado) = (await fixture.CrearCuentaAsync(), await fixture.CrearCuentaAsync(), await fixture.CrearCuentaAsync());
        await ApiFixture.ReservarAsync(confirmado, viajeId);
        await fixture.DejarPendienteAsync(await ApiFixture.ReservarAsync(pendiente, viajeId));
        await (await cancelado.Cliente.PostAsync($"/api/v1/reservas/{await ApiFixture.ReservarAsync(cancelado, viajeId)}/cancelar", null)).LeerAsync();

        async Task<(string Estado, string? Telefono)> VerAsync(Cuenta c)
        {
            var viaje = await (await c.Cliente.GetAsync($"/api/v1/viajes/{viajeId}")).LeerAsync();
            return (viaje.GetProperty("miReserva").Texto("estado"), viaje.GetProperty("conductor").GetProperty("telefono").GetString());
        }

        // El teléfono del conductor solo lo ve quien tiene un lugar confirmado.
        Assert.Equal(("Confirmada", "7731234567"), await VerAsync(confirmado));
        Assert.Equal(("Pendiente", null), await VerAsync(pendiente));
        Assert.Equal(("Cancelada", null), await VerAsync(cancelado));

        await (await conductora.Cliente.PatchAsJsonAsync($"/api/v1/viajes/{viajeId}/estado", new { estado = "EnCurso", mensaje = "Ya voy" })).LeerAsync();
        Assert.Equal(("Rechazada", null), await VerAsync(pendiente));
        var avisos = await (await pendiente.Cliente.GetAsync("/api/v1/notificaciones")).LeerAsync();
        Assert.Contains(avisos.GetProperty("notificaciones").GetProperty("items").EnumerateArray(), n => n.Texto("tipo") == "ReservaRechazada");

        await (await conductora.Cliente.PatchAsJsonAsync($"/api/v1/viajes/{viajeId}/estado", new { estado = "Completado" })).LeerAsync();
        Assert.Equal(("Completada", "7731234567"), await VerAsync(confirmado));

        // El conductor también califica a su pasajero; las etiquetas y el comentario son opcionales.
        var calificada = await conductora.Cliente.PostAsJsonAsync("/api/v1/calificaciones", new { viajeId, evaluadoId = confirmado.Id, estrellas = 4 });
        Assert.Equal("Pasajero", (await calificada.LeerAsync(HttpStatusCode.Created)).Texto("rolEvaluado"));
    }

    [PostgresFact]
    public async Task Cancelar_un_viaje_avisa_a_sus_pasajeros()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var pasajero = await fixture.CrearCuentaAsync();
        var viajeId = await ApiFixture.PublicarAsync(conductora);
        await ApiFixture.ReservarAsync(pasajero, viajeId);

        await (await conductora.Cliente.PatchAsJsonAsync($"/api/v1/viajes/{viajeId}/estado", new { estado = "Cancelado" })).LeerAsync();

        var avisos = await (await pasajero.Cliente.GetAsync("/api/v1/notificaciones")).LeerAsync();
        Assert.Contains(avisos.GetProperty("notificaciones").GetProperty("items").EnumerateArray(), n => n.Texto("tipo") == "ViajeCancelado");
    }
}
