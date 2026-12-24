using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bicep.Local.Rpc;
using BicepLocalExtension.Models;
using FluentAssertions;
using Grpc.Core;
using Grpc.Net.Client;

namespace BicepLocalExtension.UnitTests;

/// <summary>
/// Starts the real extension process to validate the registrations made in Program.cs.
/// </summary>
[TestClass]
public sealed class ExtensionHostTests
{
    private static LocalExtensionAuthentication _authentication = null!;
    private static Process _host = null!;
    private static GrpcChannel _channel = null!;
    private static BicepExtension.BicepExtensionClient _client = null!;

    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task StartHost(TestContext context)
    {
        var port = GetFreePort();
        var fileName = typeof(MyResource).Assembly.GetName().Name + (OperatingSystem.IsWindows() ? ".exe" : "");

        _host = Process.Start(new ProcessStartInfo(Path.Join(AppContext.BaseDirectory, fileName), ["--http", $"{port}"])
        {
            RedirectStandardInput = true
        })!;

        // The host only accepts the certificates sent by its parent process through the standard input
        _authentication = LocalExtensionAuthentication.Create();
        await _authentication.WriteBootstrapAsync(_host.StandardInput.BaseStream, context.CancellationToken);
        _host.StandardInput.Close();

        var handler = new SocketsHttpHandler();
        handler.SslOptions.LocalCertificateSelectionCallback = (_, _, _, _, _) => _authentication.ClientCertificate;
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null &&
            LocalExtensionAuthentication.MatchesCertificate(certificate, _authentication.ServerCertificate);

        _channel = GrpcChannel.ForAddress($"https://localhost:{port}",
            new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
        _client = new BicepExtension.BicepExtensionClient(_channel);

        await WaitUntilReady(context.CancellationToken);
    }

    [ClassCleanup]
    public static void StopHost()
    {
        _channel?.Dispose();

        if (_host is { HasExited: false })
        {
            _host.Kill(entireProcessTree: true);
            _host.WaitForExit();
        }

        _host?.Dispose();
        _authentication?.Dispose();
    }

    [TestMethod]
    public async Task GetTypeFiles_ReturnsResourcesAndConfiguration()
    {
        var response = await _client.GetTypeFilesAsync(new Empty(), cancellationToken: TestContext.CancellationToken);

        using var index = JsonDocument.Parse(response.IndexFile);
        index.RootElement.GetProperty("resources").TryGetProperty(nameof(MyResource), out _).Should().BeTrue();
        index.RootElement.GetProperty("settings").TryGetProperty("configurationType", out _).Should().BeTrue();

        // Only the custom generator emits a discriminated type for the configuration
        response.TypeFiles["types.json"].Should().Contain("DiscriminatedObjectType");
    }

    [TestMethod]
    public async Task CreateOrUpdate_CallsTheRegisteredHandler()
    {
        var response = await _client.CreateOrUpdateAsync(new ResourceSpecification
        {
            Type = nameof(MyResource),
            Config = """{"authenticationMode":"AzureCli"}""",
            Properties = JsonSerializer.Serialize(new MyResource("abc", OperationType.Reverse, null, null), _jsonOptions)
        }, cancellationToken: TestContext.CancellationToken);

        response.ErrorData.Should().BeNull();
        JsonSerializer.Deserialize<MyResource>(response.Resource.Properties, _jsonOptions)!.Output.Should().Be("cba");
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitUntilReady(CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                await _client.PingAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5),
                    cancellationToken: cancellationToken);
                return;
            }
            catch (RpcException) when (!_host.HasExited && elapsed.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(250, cancellationToken);
            }
        }
    }
}
