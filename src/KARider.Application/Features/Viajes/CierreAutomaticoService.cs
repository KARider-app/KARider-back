using KARider.Application.Abstractions;
using KARider.Application.Common;
using KARider.Application.Features.Notificaciones;
using KARider.Domain.Entities;
using KARider.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KARider.Application.Features.Viajes;

/// <summary>Viajes que se cerraron en una revisión.</summary>
public sealed record ResultadoCierre(int Completados, int Cancelados)
{
    public int Total => Completados + Cancelados;
}

/// <summary>
/// HU-25: cierra los viajes que el conductor nunca terminó, con las mismas reglas que si lo hiciera él:
/// <list type="bullet">
/// <item>En curso y pasadas <see cref="CierreViajesOptions.HorasParaCompletarEnCurso"/> horas de la salida →
/// Completado. Las reservas confirmadas quedan completadas (ya se puede calificar) y las pendientes expiran.</item>
/// <item>Programado (nunca se inició) y pasadas <see cref="CierreViajesOptions.HorasParaCancelarSinIniciar"/>
/// horas de la salida → Cancelado, con sus reservas.</item>
/// </list>
/// Conductor y pasajeros reciben una notificación de lo que pasó.
/// </summary>
public sealed class CierreAutomaticoService(
    IApplicationDbContext db,
    Notificador notificador,
    TimeProvider time,
    IOptions<CierreViajesOptions> opciones,
    ILogger<CierreAutomaticoService> logger)
{
    public async Task<ResultadoCierre> CerrarVencidosAsync(CancellationToken ct)
    {
        var o = opciones.Value;
        var ahora = time.GetUtcNow();
        var limiteCompletar = ahora.AddHours(-o.HorasParaCompletarEnCurso);
        var limiteCancelar = ahora.AddHours(-o.HorasParaCancelarSinIniciar);

        var vencidos = await db.Viajes
            .Include(v => v.Reservas)
            .Where(v => (v.Estado == EstadoViaje.EnCurso && v.FechaSalida < limiteCompletar)
                     || (v.Estado == EstadoViaje.Programado && v.FechaSalida < limiteCancelar))
            .OrderBy(v => v.FechaSalida)
            .Take(o.MaximoPorRevision)
            .ToListAsync(ct);

        var completados = 0;
        var cancelados = 0;
        foreach (var viaje in vencidos)
        {
            // Reservas activas antes del cambio: son las que deben enterarse.
            var afectadas = viaje.Reservas.Where(r => r.EstaActiva).ToList();
            var completar = viaje.Estado == EstadoViaje.EnCurso;
            var resultado = viaje.CambiarEstado(completar ? EstadoViaje.Completado : EstadoViaje.Cancelado, ahora);
            if (resultado.IsFailure)
            {
                logger.LogWarning("No se pudo cerrar automáticamente el viaje {ViajeId}: {Error}", viaje.Id, resultado.Error.Code);
                continue;
            }

            if (completar)
            {
                NotificarCompletado(viaje, afectadas);
                completados++;
            }
            else
            {
                NotificarCancelado(viaje, afectadas);
                cancelados++;
            }
        }

        if (completados + cancelados > 0)
        {
            await db.SaveChangesAsync(ct);
            await notificador.DespacharAsync(ct);
            logger.LogInformation(
                "Cierre automático de viajes: {Completados} completados y {Cancelados} cancelados.", completados, cancelados);
        }

        return new ResultadoCierre(completados, cancelados);
    }

    private void NotificarCompletado(Viaje viaje, List<Reserva> afectadas)
    {
        foreach (var reserva in afectadas)
        {
            if (reserva.Estado == EstadoReserva.Completada)
            {
                notificador.Agregar(reserva.PasajeroId, TipoNotificacion.ViajeCompletado, "Viaje concluido",
                    $"Tu viaje a {viaje.Destino} se dio por concluido. ¡Califica a tu conductor!", viaje.Id, reserva.Id);
            }
            else
            {
                notificador.Agregar(reserva.PasajeroId, TipoNotificacion.ReservaRechazada, "Solicitud no atendida",
                    $"El viaje a {viaje.Destino} salió sin confirmar tu solicitud.", viaje.Id, reserva.Id);
            }
        }

        var conPasajeros = afectadas.Any(r => r.Estado == EstadoReserva.Completada);
        notificador.Agregar(viaje.ConductorId, TipoNotificacion.ViajeCompletado, "Viaje concluido automáticamente",
            conPasajeros
                ? $"No finalizaste tu viaje a {viaje.Destino}, así que lo dimos por concluido. ¡Califica a tus pasajeros!"
                : $"No finalizaste tu viaje a {viaje.Destino}, así que lo dimos por concluido.",
            viaje.Id);
    }

    private void NotificarCancelado(Viaje viaje, List<Reserva> afectadas)
    {
        foreach (var reserva in afectadas)
        {
            notificador.Agregar(reserva.PasajeroId, TipoNotificacion.ViajeCancelado, "Viaje cancelado",
                $"El viaje a {viaje.Destino} no se inició y se canceló automáticamente. Busca otro viaje disponible.",
                viaje.Id, reserva.Id);
        }

        notificador.Agregar(viaje.ConductorId, TipoNotificacion.ViajeCancelado, "Viaje cancelado automáticamente",
            $"Tu viaje a {viaje.Destino} no se inició a tiempo y se canceló automáticamente.", viaje.Id);
    }
}
