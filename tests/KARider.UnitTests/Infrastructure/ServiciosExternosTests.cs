using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using KARider.Application.Abstractions;
using KARider.Domain.Entities;
using KARider.Infrastructure.Notifications;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WebPush;

namespace KARider.UnitTests.Infrastructure;

/// <summary>Correo y notificaciones push contra servidores locales de mentira: nada sale a internet.</summary>
public sealed class ServiciosExternosTests
{
    // ------------------------------------------------------------------ Correo (SMTP con cifrado)

    /// <summary>Servidor SMTP mínimo que exige STARTTLS y guarda lo que recibe.</summary>
    private sealed class ServidorSmtp : IDisposable
    {
        private readonly TcpListener _escucha = new(IPAddress.Loopback, 0);

        public ServidorSmtp()
        {
            using var llave = RSA.Create(2048);
            var solicitud = new CertificateRequest("CN=localhost", llave, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var temporal = solicitud.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            Certificado = X509CertificateLoader.LoadPkcs12(temporal.Export(X509ContentType.Pfx), null);
            _escucha.Start();
            Sesion = AtenderAsync();
        }

        public X509Certificate2 Certificado { get; }

        public int Puerto => ((IPEndPoint)_escucha.LocalEndpoint).Port;

        public Task Sesion { get; }

        public List<string> Comandos { get; } = [];

        public string Mensaje { get; private set; } = string.Empty;

        private async Task AtenderAsync()
        {
            using var cliente = await _escucha.AcceptTcpClientAsync();
            Stream canal = cliente.GetStream();
            var (lector, escritor) = Abrir(canal);
            await escritor.WriteLineAsync("220 prueba");
            while (await lector.ReadLineAsync() is { } linea)
            {
                Comandos.Add(linea);
                switch (linea.Split(' ')[0].ToUpperInvariant())
                {
                    case "EHLO":
                        await escritor.WriteLineAsync("250-localhost");
                        await escritor.WriteLineAsync(canal is SslStream ? "250 AUTH LOGIN" : "250 STARTTLS");
                        break;
                    case "STARTTLS":
                        await escritor.WriteLineAsync("220 listo");
                        var cifrado = new SslStream(canal);
                        await cifrado.AuthenticateAsServerAsync(Certificado);
                        canal = cifrado;
                        (lector, escritor) = Abrir(canal);
                        break;
                    case "AUTH":
                        await escritor.WriteLineAsync("334 UGFzc3dvcmQ6");
                        Comandos.Add("CLAVE " + Encoding.UTF8.GetString(Convert.FromBase64String((await lector.ReadLineAsync())!)));
                        await escritor.WriteLineAsync("235 bien");
                        break;
                    case "DATA":
                        await escritor.WriteLineAsync("354 adelante");
                        var texto = new StringBuilder();
                        while (await lector.ReadLineAsync() is { } parte && parte != ".")
                        {
                            texto.AppendLine(parte);
                        }

                        Mensaje = texto.ToString();
                        await escritor.WriteLineAsync("250 recibido");
                        break;
                    case "QUIT":
                        await escritor.WriteLineAsync("221 adiós");
                        return;
                    default:
                        await escritor.WriteLineAsync("250 ok");
                        break;
                }
            }
        }

        private static (StreamReader, StreamWriter) Abrir(Stream canal) =>
            (new StreamReader(canal, Encoding.ASCII), new StreamWriter(canal, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" });

        public void Dispose()
        {
            _escucha.Dispose();
            Certificado.Dispose();
        }
    }

    [Theory]
    [InlineData("karider", "secreto")]
    [InlineData(null, null)]
    public async Task El_correo_se_envia_cifrado_con_las_credenciales_configuradas(string? usuario, string? password)
    {
        using var servidor = new ServidorSmtp();
#pragma warning disable SYSLIB0014 // SmtpClient solo permite confiar en el certificado de prueba por esta vía
        var anterior = ServicePointManager.ServerCertificateValidationCallback;
        ServicePointManager.ServerCertificateValidationCallback = (_, certificado, _, _) => certificado!.GetCertHashString() == servidor.Certificado.GetCertHashString();
        try
        {
            var correo = new SmtpEmailSender(Options.Create(new SmtpOptions
            {
                Host = "localhost",
                Port = servidor.Puerto,
                Usuario = usuario,
                Password = password,
            }));

            await correo.SendAsync("ana@uttt.edu.mx", "Codigo KARider", "<p>123456</p>");
        }
        finally
        {
            ServicePointManager.ServerCertificateValidationCallback = anterior;
        }
#pragma warning restore SYSLIB0014

        Assert.Contains("STARTTLS", servidor.Comandos);
        Assert.Contains(servidor.Comandos, c => c.Contains("<ana@uttt.edu.mx>", StringComparison.Ordinal));
        Assert.Equal(usuario is not null, servidor.Comandos.Contains("CLAVE secreto"));
        Assert.Contains("Subject: Codigo KARider", servidor.Mensaje, StringComparison.Ordinal);
        Assert.Contains("no-reply@karider.app", servidor.Mensaje, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ Notificaciones push

    [Fact]
    public async Task Un_push_se_envia_a_cada_dispositivo_y_avisa_cuales_ya_no_existen()
    {
        var recibidos = new List<string>();
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        await using var servicioPush = builder.Build();
        servicioPush.Run(contexto =>
        {
            var ruta = contexto.Request.Path.Value!;
            recibidos.Add(ruta);
            contexto.Response.StatusCode = ruta switch { "/vigente" => 201, "/vencido" => 410, "/borrado" => 404, _ => 500 };
            return Task.CompletedTask;
        });
        await servicioPush.StartAsync();
        var direccion = servicioPush.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

        var llaves = VapidHelper.GenerateVapidKeys();
        using var push = new WebPushSender(
            Options.Create(new WebPushOptions { PublicKey = llaves.PublicKey, PrivateKey = llaves.PrivateKey }),
            NullLogger<WebPushSender>.Instance);
        var auth = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        SuscripcionPush Dispositivo(string ruta) => SuscripcionPush.Crear(Guid.NewGuid(), direccion + ruta, llaves.PublicKey, auth);

        var expirados = await push.SendAsync(
            [Dispositivo("/vigente"), Dispositivo("/vencido"), Dispositivo("/borrado"), Dispositivo("/con-falla")],
            new PushMessage("Título", "Mensaje", "ViajeNuevo", Guid.NewGuid(), null));

        // Una falla temporal (500) no detiene a los demás ni borra la suscripción.
        Assert.Equal(["/vigente", "/vencido", "/borrado", "/con-falla"], recibidos);
        Assert.Equal([direccion + "/vencido", direccion + "/borrado"], expirados);
    }
}
