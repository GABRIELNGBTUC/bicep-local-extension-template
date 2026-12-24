using System.Text.Json;
using Bicep.Local.Extension.Host.Handlers;
using Bicep.Local.Rpc;
using BicepLocalExtension.Models;
using FluentAssertions;

namespace BicepLocalExtension.UnitTests.Models;

[TestClass]
public sealed class ConfigurationTests
{
    [TestMethod]
    public void ApiKeyConfiguration_SetsAuthenticationModeAndKey()
    {
        var configuration = new ApiKeyConfiguration("key");

        configuration.AuthenticationMode.Should().Be(AuthenticationMode.ApiKey);
        configuration.ApiKey.Should().Be("key");
    }

    [TestMethod]
    public void AzureCliConfiguration_SetsAuthenticationMode()
    {
        new AzureCliConfiguration().AuthenticationMode.Should().Be(AuthenticationMode.AzureCli);
    }

    [TestMethod]
    [DataRow("00000000-0000-0000-0000-000000000001")]
    [DataRow(null, DisplayName = "System-assigned identity")]
    public void ManagedIdentityConfiguration_SetsAuthenticationModeAndObjectId(string? objectId)
    {
        var configuration = new ManagedIdentityConfiguration(objectId);

        configuration.AuthenticationMode.Should().Be(AuthenticationMode.ManagedIdentity);
        configuration.ObjectId.Should().Be(objectId);
    }

    public static IEnumerable<(string json, Configuration expected)> SerializedConfigurations =>
    [
        ("""{"authenticationMode":"ApiKey","apiKey":"key"}""", new ApiKeyConfiguration("key")),
        ("""{"authenticationMode":"AzureCli"}""", new AzureCliConfiguration()),
        ("""{"authenticationMode":"ManagedIdentity","objectId":"id"}""", new ManagedIdentityConfiguration("id")),
        // The discriminator is not always the first property
        ("""{"apiKey":"key","authenticationMode":"ApiKey"}""", new ApiKeyConfiguration("key")),
    ];

    [TestMethod]
    [DynamicData(nameof(SerializedConfigurations))]
    public async Task Configuration_IsDeserializedByHandlers(string json, Configuration expected)
    {
        var handler = new ConfigurationReader();

        var response = await handler.CreateOrUpdate(new ResourceSpecification
        {
            Type = handler.Type,
            Config = json,
            Properties = """{"name":"abc"}"""
        }, CancellationToken.None);

        response.ErrorData.Should().BeNull();
        handler.Configuration.Should().Be(expected);
    }

    [TestMethod]
    public void Configuration_WhenSerialized_WritesDiscriminatorOnce()
    {
        JsonSerializer.Serialize<Configuration>(new AzureCliConfiguration(), JsonSerializerOptions.Web)
            .Should().Be("""{"authenticationMode":"AzureCli"}""");
    }

    /// <summary>
    /// Captures the configuration as received by a handler.
    /// </summary>
    private sealed class ConfigurationReader : TypedResourceHandler<MyResource, MyResourceIdentifiers, Configuration>
    {
        public Configuration? Configuration { get; private set; }

        protected override JsonSerializerOptions SerializerOptions =>
            field ??= new(base.SerializerOptions) { AllowOutOfOrderMetadataProperties = true };

        protected override Task<ResourceResponse> CreateOrUpdate(ResourceRequest request,
            CancellationToken cancellationToken)
        {
            Configuration = request.Config;
            return Task.FromResult(GetResponse(request));
        }

        protected override MyResourceIdentifiers GetIdentifiers(MyResource properties) => new(properties.Name);
    }
}
