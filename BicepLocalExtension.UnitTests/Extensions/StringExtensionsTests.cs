using BicepLocalExtension.Extensions;
using FluentAssertions;

namespace BicepLocalExtension.UnitTests.Extensions;

[TestClass]
public sealed class StringExtensionsTests
{
    [TestMethod]
    [DataRow("Operation", "operation")]
    [DataRow("MyProperty", "myProperty")]
    [DataRow("my property", "myProperty")]
    [DataRow("my-property_name", "myPropertyName")]
    [DataRow("", "", DisplayName = "Empty")]
    [DataRow("   ", "   ", DisplayName = "Whitespace only")]
    [DataRow("-_-", "-_-", DisplayName = "Separators only")]
    public void ToCamelCase_ReturnsExpectedValue(string source, string expected)
    {
        source.ToCamelCase().Should().Be(expected);
    }
}
