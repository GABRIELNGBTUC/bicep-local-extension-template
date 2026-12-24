using BicepLocalExtension.Exceptions;
using BicepLocalExtension.Models;
using FluentAssertions;

namespace BicepLocalExtension.UnitTests.Exceptions;

[TestClass]
public sealed class PropertyMissingExceptionTests
{
    [TestMethod]
    public void Constructor_WithPropertyName_ReturnsSimpleMessage()
    {
        new PropertyMissingException("Operation").Message.Should().Be("Property Operation is missing");
    }

    [TestMethod]
    public void Constructor_WithEnumType_ListsPossibleValues()
    {
        new PropertyMissingException("Operation", typeof(OperationType)).Message
            .Should().Be("Property \"operation\" is missing. Possible values are: Uppercase, Lowercase, Reverse");
    }

    [TestMethod]
    public void Constructor_WithNonEnumType_ReturnsSimpleMessage()
    {
        new PropertyMissingException("Operation", typeof(string)).Message.Should().Be("Property Operation is missing");
    }
}
