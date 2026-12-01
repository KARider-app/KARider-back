using KARider.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace KARider.Application.Abstractions;

/// <summary>
/// Puerto de persistencia. La implementación (EF Core + PostgreSQL) vive en Infrastructure.
/// </summary>
public interface IApplicationDbContext
{
    DbSet<Usuario> Usuarios { get; }
    DbSet<Carrera> Carreras { get; }
    DbSet<PuntoEncuentro> PuntosEncuentro { get; }
    DbSet<Vehiculo> Vehiculos { get; }
    DbSet<Viaje> Viajes { get; }
    DbSet<ParadaViaje> ParadasViaje { get; }
    DbSet<HistorialEdicionViaje> HistorialEdicionesViaje { get; }
    DbSet<Reserva> Reservas { get; }
    DbSet<Calificacion> Calificaciones { get; }
    DbSet<CodigoVerificacion> CodigosVerificacion { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Notificacion> Notificaciones { get; }
    DbSet<SuscripcionPush> SuscripcionesPush { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public enum PasswordVerification
{
    Failed,
    Success,
    SuccessRehashNeeded
}

public interface IPasswordHasher
{
    string Hash(string password);

    PasswordVerification Verify(string hashedPassword, string providedPassword);
}

/// <summary>Genera y verifica secretos de un solo uso (códigos y refresh tokens) usando HMAC con pepper.</summary>
public interface ISecretHasher
{
    string Hash(string value);

    bool Verify(string value, string hash);

    string GenerateNumericCode(int digits);

    string GenerateToken();
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiraEn);

public interface ITokenService
{
    AccessToken CreateAccessToken(Usuario usuario);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default);
}

public sealed record PushMessage(string Titulo, string Mensaje, string Tipo, Guid? ViajeId, Guid? ReservaId);

public interface IPushSender
{
    /// <summary>Clave pública VAPID para que el frontend se suscriba (null si push no está configurado).</summary>
    string? PublicKey { get; }

    /// <summary>Envía la notificación y devuelve los endpoints expirados que deben eliminarse.</summary>
    Task<IReadOnlyCollection<string>> SendAsync(
        IReadOnlyCollection<SuscripcionPush> suscripciones,
        PushMessage message,
        CancellationToken cancellationToken = default);
}

/// <summary>Coordenada geográfica (WGS84).</summary>
public sealed record PuntoGeo(double Latitud, double Longitud);

/// <summary>Lugar encontrado al buscar un texto: nombre corto, dirección completa y coordenadas.</summary>
public sealed record LugarGeo(string Nombre, string Direccion, PuntoGeo Punto);

/// <summary>Ruta por calles: trazo de la línea, distancia y duración estimada en auto.</summary>
public sealed record RutaCalculada(IReadOnlyList<PuntoGeo> Trazo, double DistanciaKm, double DuracionMinutos);

/// <summary>
/// HU-08: servicio de mapas (geocodificación de direcciones y cálculo de rutas por calles).
/// La implementación usa OpenStreetMap (Nominatim + OSRM); devuelve null si el servicio externo no responde.
/// </summary>
public interface IServicioMapas
{
    /// <summary>Convierte un texto ("Pachuca", "Tula Centro") en coordenadas, priorizando resultados cerca de <paramref name="cercaDe"/>.</summary>
    Task<PuntoGeo?> GeocodificarAsync(string direccion, PuntoGeo cercaDe, CancellationToken cancellationToken = default);

    /// <summary>HU-22: lugares que coinciden con el texto, del más cercano a <paramref name="cercaDe"/> al más lejano.</summary>
    Task<IReadOnlyList<LugarGeo>> BuscarLugaresAsync(string texto, PuntoGeo cercaDe, CancellationToken cancellationToken = default);

    /// <summary>Ruta en auto que pasa por los puntos en orden (mínimo 2).</summary>
    Task<RutaCalculada?> CalcularRutaAsync(IReadOnlyList<PuntoGeo> puntos, CancellationToken cancellationToken = default);
}

/// <summary>
/// T-13: consultas que resuelve PostgreSQL con funciones almacenadas (ver la migración Sprint5_ProcedimientosAlmacenados).
/// </summary>
public interface IReportesBaseDatos
{
    /// <summary>fn_reporte_viajes_por_destino: viajes con salida en [<paramref name="desde"/>, <paramref name="hasta"/>).</summary>
    Task<IReadOnlyList<KARider.Application.Features.Reportes.ViajesPorDestinoDto>> ViajesPorDestinoAsync(DateTimeOffset desde, DateTimeOffset hasta, CancellationToken cancellationToken = default);

    /// <summary>fn_ranking_conductores: conductores con más viajes completados y mejor calificación.</summary>
    Task<IReadOnlyList<KARider.Application.Features.Reportes.ConductorDestacadoDto>> ConductoresDestacadosAsync(int limite, CancellationToken cancellationToken = default);
}
