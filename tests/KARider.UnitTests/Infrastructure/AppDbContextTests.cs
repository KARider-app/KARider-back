using KARider.Domain.Entities;
using KARider.Domain.Enums;
using KARider.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KARider.UnitTests.Infrastructure;

public sealed class AppDbContextTests
{
    [Fact]
    public async Task ParadasViaje_se_puede_consultar_directamente_ademas_de_por_el_viaje()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        var conductor = Usuario.Crear("Conductor", "22300001", "7731234567", "c@uttt.edu.mx", "hash", Rol.Conductor, 1, 1);
        var vehiculo = Vehiculo.Crear(conductor.Id, "Versa", "Azul", 2022, "HNX-421-C", 4);
        var viaje = Viaje.Crear(conductor.Id, vehiculo, 1, "Tula", null, null,
            DateTimeOffset.UtcNow.AddHours(2), 3, 150m, null, ["Actopan Centro"], publicar: true, DateTimeOffset.UtcNow).Value;
        db.Usuarios.Add(conductor);
        db.Vehiculos.Add(vehiculo);
        db.Viajes.Add(viaje);
        await db.SaveChangesAsync();

        var parada = Assert.Single(await db.ParadasViaje.ToListAsync());

        Assert.Equal("Actopan Centro", parada.Nombre);
    }
}
