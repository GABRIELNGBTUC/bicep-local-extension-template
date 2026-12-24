using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Bicep.Local.Rpc;
using Grpc.Core;
using Grpc.Net.Client;

var argsList = args.ToList();
var extensionPath = GetOption(argsList, "--extension");
var command = GetOption(argsList, "--command") ?? "get-type-files";
var outputDir = GetOption(argsList, "--output");
var resourceType = GetOption(argsList, "--type") ?? "MyResource";
var config = GetOption(argsList, "--config");
var apiVersion = GetOption(argsList, "--api-version");

if (argsList.Contains("--help", StringComparer.OrdinalIgnoreCase) ||
    argsList.Contains("-h", StringComparer.OrdinalIgnoreCase))
{
    PrintHelp();
    return;
}

if (string.IsNullOrWhiteSpace(extensionPath) || !File.Exists(extensionPath))
{
    Console.Error.WriteLine($"Extension binary not found: '{extensionPath}'. Build the extension and pass its path with '--extension'.");
    Environment.ExitCode = 1;
    return;
}

// The extension host only accepts mutual TLS: the process that launches it creates the certificates
// and sends them through the standard input of the host. The probe must therefore start the host itself.
using var authentication = LocalExtensionAuthentication.Create();
var port = GetFreePort();
using var host = StartHost(extensionPath, port);

try
{
    await authentication.WriteBootstrapAsync(host.StandardInput.BaseStream, CancellationToken.None);
    host.StandardInput.Close();

    using var handler = new SocketsHttpHandler();
    handler.SslOptions.ClientCertificates = [authentication.ClientCertificate];
    handler.SslOptions.LocalCertificateSelectionCallback = (_, _, _, _, _) => authentication.ClientCertificate;
    handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        certificate is not null &&
        LocalExtensionAuthentication.MatchesCertificate(certificate, authentication.ServerCertificate);

    using var channel = GrpcChannel.ForAddress($"https://localhost:{port}", new GrpcChannelOptions { HttpHandler = handler });
    var client = new BicepExtension.BicepExtensionClient(channel);

    await WaitUntilReadyAsync(client, host);

    switch (command.ToLowerInvariant())
    {
        case "ping":
            // WaitUntilReadyAsync only returns after a successful ping
            Console.WriteLine("Ping succeeded.");
            break;

        case "get-type-files":
            await RunGetTypeFilesAsync(client, outputDir);
            break;

        case "create-or-update":
            await RunCreateOrUpdateAsync(client, argsList, resourceType, config, apiVersion);
            break;

        case "get":
            await RunGetAsync(client, argsList, resourceType, config, apiVersion);
            break;

        default:
            Console.Error.WriteLine($"Unsupported command '{command}'.");
            PrintHelp();
            Environment.ExitCode = 1;
            break;
    }
}
catch (Exception exception)
{
    // Handled here so that the host is always stopped by the finally block
    Console.Error.WriteLine(exception);
    Environment.ExitCode = 1;
}
finally
{
    if (!host.HasExited)
    {
        host.Kill(entireProcessTree: true);
        await host.WaitForExitAsync();
    }
}

static int GetFreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

static Process StartHost(string extensionPath, int port)
{
    var fullPath = Path.GetFullPath(extensionPath);
    var isAssembly = Path.GetExtension(fullPath).Equals(".dll", StringComparison.OrdinalIgnoreCase);

    var startInfo = new ProcessStartInfo(isAssembly ? "dotnet" : fullPath)
    {
        RedirectStandardInput = true,
        UseShellExecute = false
    };

    if (isAssembly)
        startInfo.ArgumentList.Add(fullPath);

    startInfo.ArgumentList.Add("--http");
    startInfo.ArgumentList.Add(port.ToString());

    return Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start '{fullPath}'.");
}

static async Task WaitUntilReadyAsync(BicepExtension.BicepExtensionClient client, Process host)
{
    var timeout = Stopwatch.StartNew();

    while (true)
    {
        try
        {
            await client.PingAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(5));
            return;
        }
        catch (RpcException) when (!host.HasExited && timeout.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(250);
        }
    }
}

static async Task RunGetTypeFilesAsync(BicepExtension.BicepExtensionClient client, string? outputDir)
{
    var response = await client.GetTypeFilesAsync(new Empty());

    Console.WriteLine($"Index file content length: {response.IndexFile.Length}");
    Console.WriteLine($"Type files returned: {response.TypeFiles.Count}");

    if (TryCountResources(response.IndexFile, out var resourceCount))
    {
        Console.WriteLine($"Resources in index: {resourceCount}");
    }

    foreach (var kv in response.TypeFiles.OrderBy(k => k.Key))
    {
        Console.WriteLine($"- {kv.Key} ({kv.Value.Length} chars)");
    }

    if (string.IsNullOrWhiteSpace(outputDir))
        return;

    Directory.CreateDirectory(outputDir);

    var indexFilePath = Path.Combine(outputDir, "index.json");
    await File.WriteAllTextAsync(indexFilePath, response.IndexFile);

    foreach (var kv in response.TypeFiles)
    {
        var path = Path.Combine(outputDir, kv.Key.Replace('/', Path.DirectorySeparatorChar));
        var directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        await File.WriteAllTextAsync(path, kv.Value);
    }

    Console.WriteLine($"Saved type files to: {Path.GetFullPath(outputDir)}");
}

static async Task RunCreateOrUpdateAsync(
    BicepExtension.BicepExtensionClient client,
    List<string> args,
    string resourceType,
    string? config,
    string? apiVersion)
{
    var properties = ResolveJsonInput(args, "--properties", "--properties-file");

    var request = new ResourceSpecification
    {
        Type = resourceType,
        Properties = properties
    };

    if (!string.IsNullOrWhiteSpace(config))
        request.Config = config;

    if (!string.IsNullOrWhiteSpace(apiVersion))
        request.ApiVersion = apiVersion;

    var response = await client.CreateOrUpdateAsync(request);
    PrintOperationResponse(response);
}

static async Task RunGetAsync(
    BicepExtension.BicepExtensionClient client,
    List<string> args,
    string resourceType,
    string? config,
    string? apiVersion)
{
    var identifiers = ResolveJsonInput(args, "--identifiers", "--identifiers-file");

    var request = new ResourceReference
    {
        Type = resourceType,
        Identifiers = identifiers
    };

    if (!string.IsNullOrWhiteSpace(config))
        request.Config = config;

    if (!string.IsNullOrWhiteSpace(apiVersion))
        request.ApiVersion = apiVersion;

    var response = await client.GetAsync(request);
    PrintOperationResponse(response);
}

static string ResolveJsonInput(List<string> args, string inlineOptionName, string fileOptionName)
{
    var inline = GetOption(args, inlineOptionName);
    if (!string.IsNullOrWhiteSpace(inline))
        return inline;

    var filePath = GetOption(args, fileOptionName);
    if (!string.IsNullOrWhiteSpace(filePath))
        return File.ReadAllText(filePath);

    throw new InvalidOperationException($"Missing payload. Provide '{inlineOptionName}' or '{fileOptionName}'.");
}

static void PrintOperationResponse(LocalExtensibilityOperationResponse response)
{
    if (response.Resource is not null)
    {
        Console.WriteLine("Operation succeeded.");
        Console.WriteLine($"Type: {response.Resource.Type}");
        Console.WriteLine($"Status: {response.Resource.Status ?? "Succeeded"}");
        Console.WriteLine("Identifiers:");
        Console.WriteLine(FormatJson(response.Resource.Identifiers));
        Console.WriteLine("Properties:");
        Console.WriteLine(FormatJson(response.Resource.Properties));
        return;
    }

    Console.WriteLine("Operation failed.");
    if (response.ErrorData?.Error is null)
    {
        Console.WriteLine("No error details returned.");
        return;
    }

    Console.WriteLine($"Code: {response.ErrorData.Error.Code}");
    Console.WriteLine($"Message: {response.ErrorData.Error.Message}");

    foreach (var detail in response.ErrorData.Error.Details)
    {
        Console.WriteLine($"- Detail code: {detail.Code} | Message: {detail.Message} | Target: {detail.Target}");
    }
}

static string FormatJson(string json)
{
    try
    {
        using var doc = JsonDocument.Parse(json);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        doc.RootElement.WriteTo(writer);
        writer.Flush();
        return Encoding.UTF8.GetString(stream.ToArray());
    }
    catch (JsonException)
    {
        return json;
    }
}

static bool TryCountResources(string indexFileJson, out int resourceCount)
{
    resourceCount = 0;

    try
    {
        using var doc = JsonDocument.Parse(indexFileJson);

        if (!doc.RootElement.TryGetProperty("resources", out var resources) ||
            resources.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        resourceCount = resources.EnumerateObject().Count();
        return true;
    }
    catch (JsonException)
    {
        return false;
    }
}

static string? GetOption(List<string> args, string name)
{
    for (var i = 0; i < args.Count - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }

    return null;
}

static void PrintHelp()
{
    Console.WriteLine("Usage:");
    Console.WriteLine("  BicepLocalExtension.GrpcProbe --extension <path> --command <ping|get-type-files|create-or-update|get> [options]");
    Console.WriteLine();
    Console.WriteLine("Global options:");
    Console.WriteLine("  --extension <path>                    Built extension executable (or .dll) to start and call");
    Console.WriteLine("  --type <resource-type>                Resource type (default: MyResource)");
    Console.WriteLine("  --config <json>                       Optional resource config as JSON string");
    Console.WriteLine("  --api-version <value>                 Optional apiVersion value");
    Console.WriteLine();
    Console.WriteLine("Command options:");
    Console.WriteLine("  get-type-files: --output <path>");
    Console.WriteLine("  create-or-update: --properties <json> OR --properties-file <path>");
    Console.WriteLine("  get: --identifiers <json> OR --identifiers-file <path>");
    Console.WriteLine();
    Console.WriteLine("Examples:");
    Console.WriteLine("  BicepLocalExtension.GrpcProbe --command ping --extension .\\BicepLocalExtension.exe");
    Console.WriteLine("  BicepLocalExtension.GrpcProbe --command get-type-files --extension .\\BicepLocalExtension.exe --output .\\type-files");
    Console.WriteLine("  BicepLocalExtension.GrpcProbe --command create-or-update --extension .\\BicepLocalExtension.exe --type MyResource --properties-file .\\my-resource.properties.json");
    Console.WriteLine("  BicepLocalExtension.GrpcProbe --command get --extension .\\BicepLocalExtension.exe --type MyResource --identifiers-file .\\my-resource.identifiers.json");
}
