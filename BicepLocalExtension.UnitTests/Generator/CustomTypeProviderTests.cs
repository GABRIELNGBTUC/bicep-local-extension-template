using Bicep.Local.Extension.Types.Attributes;
using BicepLocalExtension.Generator;
using BicepLocalExtension.Models;
using FluentAssertions;

namespace BicepLocalExtension.UnitTests.Generator;

[TestClass]
public sealed class CustomTypeProviderTests
{
    [ResourceType("Duplicated")]
    public record FirstDuplicate(string Name);

    [ResourceType("Duplicated")]
    public record SecondDuplicate(string Name);

    [ResourceType("Hidden")]
    internal record HiddenResource(string Name);

    [TestMethod]
    public void GetResourceTypes_WithoutAssemblies_ScansTheExtensionAssembly()
    {
        new CustomTypeProvider().GetResourceTypes(throwOnDuplicate: false)
            .Should().Contain(x => x.type == typeof(MyResource) && x.attribute.FullName == nameof(MyResource));
    }

    [TestMethod]
    public void GetResourceTypes_WithDuplicateAndHiddenTypes_ReturnsOneVisibleTypePerName()
    {
        var provider = new CustomTypeProvider([typeof(CustomTypeProviderTests).Assembly]);

        provider.GetResourceTypes(throwOnDuplicate: false)
            .Should().ContainSingle().Which.attribute.FullName.Should().Be("Duplicated");
    }

    [TestMethod]
    public void Constructor_ExposesConfigurationAndFallbackTypes()
    {
        var provider = new CustomTypeProvider([], typeof(Configuration), typeof(MyResource));

        provider.ConfigurationType.Should().Be<Configuration>();
        provider.FallbackType.Should().Be<MyResource>();
    }
}
