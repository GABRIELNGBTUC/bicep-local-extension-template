using Azure.Bicep.Types.Concrete;
using BicepLocalExtension.Extensions;
using FluentAssertions;

namespace BicepLocalExtension.UnitTests.Extensions;

[TestClass]
public sealed class TypeFactoryExtensionsTests
{
    [TestMethod]
    public void AddOrGetReference_CalledTwice_RegistersTheTypeOnce()
    {
        var factory = new TypeFactory([]);
        var type = new BooleanType();

        var first = factory.AddOrGetReference(type);
        var second = factory.AddOrGetReference(type);

        first.Type.Should().BeSameAs(type);
        second.Type.Should().BeSameAs(type);
        factory.GetTypes().Should().ContainSingle();
    }
}
