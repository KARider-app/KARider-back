using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using KARider.UnitTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KARider.UnitTests.Api;

/// <summary>Registro, sesión, perfil, vehículos y notificaciones por HTTP, con la API y PostgreSQL reales.</summary>
[Collection(ColeccionApi.Nombre)]
public sealed class ApiCuentaTests(ApiFixture fixture)
{
    [PostgresFact]
    public async Task Registro_verificacion_sesion_y_cierre()
    {
        using var cliente = fixture.Api.CrearCliente();
        var registro = await cliente.PostAsJsonAsync("/api/v1/auth/registro", ApiFixture.DatosRegistro("Pasajero", out var correo));
        Assert.Equal("/api/v1/perfil", registro.Headers.Location?.ToString());
        var creado = await registro.LeerAsync(HttpStatusCode.Created);
        Assert.Equal(correo, creado.Texto("correoInstitucional"));

        // Aún sin verificar: no puede entrar, y pedir otro código enseguida no revela nada ni envía otro.
        var datosLogin = new { correoInstitucional = correo, password = ApiFixture.Password, rol = "Pasajero", recordarme = false };
        await (await cliente.PostAsJsonAsync("/api/v1/auth/login", datosLogin)).ErrorAsync(HttpStatusCode.Forbidden, "AUTH_CORREO_NO_VERIFICADO");
        await (await cliente.PostAsJsonAsync("/api/v1/auth/reenviar-codigo", new { correoInstitucional = correo })).LeerAsync(HttpStatusCode.Accepted);

        await (await cliente.PostAsJsonAsync("/api/v1/auth/verificar-correo",
            new { correoInstitucional = correo, codigo = fixture.Correos.CodigoDe(correo) })).LeerAsync();
        var sesion = await (await cliente.PostAsJsonAsync("/api/v1/auth/login", datosLogin)).LeerAsync();
        Assert.Equal("Bearer", sesion.Texto("tokenType"));
        Assert.Equal("Pasajero", sesion.GetProperty("usuario").Texto("rol"));
        Assert.True(sesion.GetProperty("refreshTokenExpiraEn").GetDateTimeOffset() > sesion.GetProperty("accessTokenExpiraEn").GetDateTimeOffset());

        var renovada = await (await cliente.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = sesion.Texto("refreshToken") })).LeerAsync();
        cliente.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renovada.Texto("accessToken"));
        var cierre = await cliente.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = renovada.Texto("refreshToken") });
        Assert.Equal(HttpStatusCode.NoContent, cierre.StatusCode);
        await (await cliente.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = renovada.Texto("refreshToken") }))
            .ErrorAsync(HttpStatusCode.Unauthorized, "AUTH_REFRESH_TOKEN_INVALIDO");
    }

    [PostgresFact]
    public async Task Cambiar_y_restablecer_la_contrasena()
    {
        var cuenta = await fixture.CrearCuentaAsync();
        await (await cuenta.Cliente.PostAsJsonAsync("/api/v1/auth/cambiar-contrasena",
            new { passwordActual = cuenta.Password, nuevaPassword = "Otra-Clave2", confirmarPassword = "Otra-Clave2" })).LeerAsync();

        await (await cuenta.Cliente.PostAsJsonAsync("/api/v1/auth/olvide-contrasena", new { correoInstitucional = cuenta.Correo }))
            .LeerAsync(HttpStatusCode.Accepted);
        await (await cuenta.Cliente.PostAsJsonAsync("/api/v1/auth/restablecer-contrasena", new
        {
            correoInstitucional = cuenta.Correo,
            codigo = fixture.Correos.CodigoDe(cuenta.Correo),
            nuevaPassword = "Tercera-Clave3",
            confirmarPassword = "Tercera-Clave3",
        })).LeerAsync();

        using var otro = fixture.Api.CrearCliente();
        await (await otro.PostAsJsonAsync("/api/v1/auth/login",
            new { correoInstitucional = cuenta.Correo, password = "Tercera-Clave3", recordarme = false })).LeerAsync();
        await (await otro.PostAsJsonAsync("/api/v1/auth/login",
            new { correoInstitucional = cuenta.Correo, password = cuenta.Password, recordarme = false }))
            .ErrorAsync(HttpStatusCode.Unauthorized, "AUTH_CREDENCIALES_INVALIDAS");
    }

    [PostgresFact]
    public async Task Perfil_propio_publico_y_credenciales()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var pasajero = await fixture.CrearCuentaAsync();

        var perfil = await (await conductora.Cliente.GetAsync("/api/v1/perfil")).LeerAsync();
        Assert.Equal(conductora.Correo, perfil.Texto("correoInstitucional"));
        Assert.Equal(0, perfil.GetProperty("estadisticas").GetProperty("viajesRealizados").GetInt32());

        var actualizado = await (await conductora.Cliente.PutAsJsonAsync("/api/v1/perfil",
            new { telefono = "7739998877", cuatrimestre = 11, fotoUrl = "https://cdn.ejemplo/foto.jpg" })).LeerAsync();
        Assert.Equal("7739998877", actualizado.Texto("telefono"));

        var credenciales = await (await conductora.Cliente.GetAsync("/api/v1/perfil/credenciales")).LeerAsync();
        Assert.Equal("Alumno Regular Activo", credenciales.Texto("estatus"));
        Assert.Equal(1, credenciales.GetProperty("vehiculos").GetArrayLength());
        await (await conductora.Cliente.GetAsync($"/api/v1/usuarios/{conductora.Id}/credenciales")).LeerAsync();

        var publico = await (await pasajero.Cliente.GetAsync($"/api/v1/usuarios/{conductora.Id}")).LeerAsync();
        Assert.True(publico.GetProperty("verificado").GetBoolean());
        Assert.False(publico.TryGetProperty("telefono", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await pasajero.Cliente.GetAsync($"/api/v1/usuarios/{conductora.Id}/credenciales")).StatusCode);
        await (await pasajero.Cliente.GetAsync($"/api/v1/usuarios/{Guid.NewGuid()}")).ErrorAsync(HttpStatusCode.NotFound, "USUARIO_NO_ENCONTRADO");
        var reputacion = await (await pasajero.Cliente.GetAsync($"/api/v1/usuarios/{conductora.Id}/calificaciones")).LeerAsync();
        Assert.Equal(0, reputacion.GetProperty("resenas").GetProperty("total").GetInt32());
    }

    [PostgresFact]
    public async Task Vehiculos_registrar_actualizar_y_dar_de_baja()
    {
        var cuenta = await fixture.CrearCuentaAsync();
        var placas = "V" + Random.Shared.Next(10_000_000, 99_999_999);
        object Auto(string modelo) => new { modelo, color = "Azul", anio = 2021, placas, capacidad = 3 };

        var respuesta = await cuenta.Cliente.PostAsJsonAsync("/api/v1/vehiculos", Auto("Aveo"));
        var id = (await respuesta.LeerAsync(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/vehiculos/{id}", respuesta.Headers.Location?.ToString());

        // Otra cuenta no puede registrar las mismas placas.
        var otra = await fixture.CrearCuentaAsync();
        await (await otra.Cliente.PostAsJsonAsync("/api/v1/vehiculos", Auto("Copia"))).ErrorAsync(HttpStatusCode.Conflict, "VEHICULO_PLACAS_DUPLICADAS");

        var editado = await (await cuenta.Cliente.PutAsJsonAsync($"/api/v1/vehiculos/{id}", Auto("Aveo LT"))).LeerAsync();
        Assert.Equal("Aveo LT", editado.Texto("modelo"));
        Assert.Equal(HttpStatusCode.NoContent, (await cuenta.Cliente.DeleteAsync($"/api/v1/vehiculos/{id}")).StatusCode);
        Assert.Equal(0, (await (await cuenta.Cliente.GetAsync("/api/v1/vehiculos")).LeerAsync()).GetArrayLength());
        await (await cuenta.Cliente.DeleteAsync($"/api/v1/vehiculos/{id}")).ErrorAsync(HttpStatusCode.NotFound, "VEHICULO_NO_ENCONTRADO");
    }

    [PostgresFact]
    public async Task Notificaciones_y_suscripcion_push()
    {
        var conductora = await fixture.CrearCuentaAsync("Conductor");
        var pasajero = await fixture.CrearCuentaAsync();
        await ApiFixture.PublicarAsync(conductora);

        var bandeja = await (await pasajero.Cliente.GetAsync("/api/v1/notificaciones?soloNoLeidas=true")).LeerAsync();
        var primera = bandeja.GetProperty("notificaciones").GetProperty("items")[0];
        Assert.True(bandeja.GetProperty("noLeidas").GetInt32() > 0);
        Assert.Equal(HttpStatusCode.NoContent, (await pasajero.Cliente.PostAsync($"/api/v1/notificaciones/{primera.GetProperty("id").GetGuid()}/leer", null)).StatusCode);
        await (await pasajero.Cliente.PostAsync($"/api/v1/notificaciones/{Guid.NewGuid()}/leer", null)).ErrorAsync(HttpStatusCode.NotFound, "NOTIFICACION_NO_ENCONTRADA");
        await (await pasajero.Cliente.PostAsync("/api/v1/notificaciones/leer-todas", null)).LeerAsync();

        using var anonimo = fixture.Api.CrearCliente();
        Assert.True((await (await anonimo.GetAsync("/api/v1/notificaciones/push/clave-publica")).LeerAsync()).GetProperty("habilitado").GetBoolean());
        var endpoint = $"https://push.ejemplo/{Guid.NewGuid():N}";
        var alta = await pasajero.Cliente.PostAsJsonAsync("/api/v1/notificaciones/push/suscripciones", new { endpoint, p256dh = "clave", auth = "auth" });
        Assert.Equal(HttpStatusCode.NoContent, alta.StatusCode);
        var baja = await pasajero.Cliente.PostAsJsonAsync("/api/v1/notificaciones/push/suscripciones/cancelar", new { endpoint });
        Assert.Equal(HttpStatusCode.NoContent, baja.StatusCode);
    }

    [PostgresFact]
    public async Task Los_catalogos_son_publicos()
    {
        using var cliente = fixture.Api.CrearCliente();
        Assert.True((await (await cliente.GetAsync("/api/v1/catalogos/carreras")).LeerAsync()).GetArrayLength() > 0);
        Assert.Equal("Puerta Principal (Torniquetes Acceso A)",
            (await (await cliente.GetAsync("/api/v1/catalogos/puntos-encuentro")).LeerAsync())[0].Texto("nombre"));
        Assert.Contains("Puntual", (await (await cliente.GetAsync("/api/v1/catalogos/etiquetas-calificacion")).LeerAsync()).EnumerateArray().Select(e => e.GetString()));
    }

    [PostgresFact]
    public async Task Al_entrar_con_un_hash_antiguo_la_contrasena_se_guarda_con_el_metodo_actual()
    {
        var cuenta = await fixture.CrearCuentaAsync();
        var antiguo = new PasswordHasher<object>(Options.Create(
            new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2 })).HashPassword(new object(), cuenta.Password);
        await fixture.EnBaseAsync(db => db.Database.ExecuteSqlAsync($"UPDATE usuarios SET password_hash = {antiguo} WHERE id = {cuenta.Id}"));

        var datos = new { correoInstitucional = cuenta.Correo, password = cuenta.Password, recordarme = false };
        await (await cuenta.Cliente.PostAsJsonAsync("/api/v1/auth/login", datos)).LeerAsync();

        await fixture.EnBaseAsync(async db => Assert.NotEqual(antiguo, (await db.Usuarios.SingleAsync(u => u.Id == cuenta.Id)).PasswordHash));
        await (await cuenta.Cliente.PostAsJsonAsync("/api/v1/auth/login", datos)).LeerAsync();
    }
}
