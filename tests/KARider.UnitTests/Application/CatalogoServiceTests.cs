using KARider.Application.Features.Catalogos;
using KARider.Domain.Entities;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KARider.UnitTests.Application;

public sealed class CatalogoServiceTests
{
    private AppDbContext NuevoContexto() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options);

    [Fact]
    public async Task ObtenerCarreras_solo_lista_las_activas_ordenadas_por_nombre()
    {
        await using var db = NuevoContexto();
        db.Carreras.AddRange(
            new Carrera { Id = 1, Nombre = "Ingeniería en Software", Activa = true },
            new Carrera { Id = 2, Nombre = "Administración", Activa = true },
            new Carrera { Id = 3, Nombre = "Carrera dada de baja", Activa = false });
        await db.SaveChangesAsync();

        var carreras = await new CatalogoService(db).ObtenerCarrerasAsync(default);

        Assert.Equal(["Administración", "Ingeniería en Software"], carreras.Select(c => c.Nombre));
    }

    [Fact]
    public async Task ObtenerPuntosEncuentro_solo_lista_los_activos_ordenados_por_id()
    {
        await using var db = NuevoContexto();
        db.PuntosEncuentro.AddRange(
            new PuntoEncuentro { Id = 2, Nombre = "Puerta Norte", Descripcion = "", Latitud = 0, Longitud = 0, Activo = true },
            new PuntoEncuentro { Id = 1, Nombre = "Entrada UTTT", Descripcion = "", Latitud = 0, Longitud = 0, Activo = true },
            new PuntoEncuentro { Id = 3, Nombre = "Cerrado", Descripcion = "", Latitud = 0, Longitud = 0, Activo = false });
        await db.SaveChangesAsync();

        var puntos = await new CatalogoService(db).ObtenerPuntosEncuentroAsync(default);

        Assert.Equal(["Entrada UTTT", "Puerta Norte"], puntos.Select(p => p.Nombre));
    }

    [Fact]
    public void ObtenerEtiquetasCalificacion_expone_el_catalogo_completo()
    {
        var etiquetas = CatalogoService.ObtenerEtiquetasCalificacion();

        Assert.Equal(EtiquetasCalificacion.Todas, etiquetas);
    }
}
