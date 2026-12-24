using System.Collections;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Bicep.Types.Concrete;
using BicepLocalExtension.Generator;
using FluentAssertions;

namespace BicepLocalExtension.UnitTests.Generator;

/// <summary>
/// Validates how each kind of .NET property is converted to a Bicep type.
/// </summary>
[TestClass]
public sealed class CustomTypeGeneratorPropertyTests
{
    public enum Color { Red, Green }

    public record Child(string Value);

    public record Supported(
        int Number,
        bool Flag,
        Color Color,
        Color? OptionalColor,
        Child Child,
        string[] Names,
        Child[] Children,
        IEnumerable<int> Numbers,
        List<string> NameList,
        IReadOnlyList<Child> ChildList,
        Color[] Colors,
        Dictionary<string, string> Texts,
        Dictionary<string, bool> Flags,
        Dictionary<string, int> Counts,
        Dictionary<string, Child> ChildrenByName);

    public record OnlyInArray(Child[] Values);

    public record OnlyInDictionary(Dictionary<string, Child> Values);

    public record Annotated(
        [property: ExtendedTypeProperty("The secret", ObjectTypePropertyFlags.Required, isSecure: true),
                   MinLength(2), MaxLength(8), BicepStringPattern("^[a-z]+$")]
        string Secret);

    public record Nullables(
        int? Number,
        [property: ExtendedTypeProperty(null, isNullable: true)] int? AnnotatedNumber,
        [property: ExtendedTypeProperty(null, isNullable: true)] string? Text,
        string? NotAnnotatedText);

    public record MixedSecrets(
        string[] Plain,
        [property: ExtendedTypeProperty(null, isSecure: true)] string[] Secret,
        Dictionary<string, string> PlainByName,
        [property: ExtendedTypeProperty(null, isSecure: true)] Dictionary<string, string> SecretByName);

    public record Node(string Name, Node? Next, Node[] Children, Dictionary<string, Node> ChildrenByName);

    public record SharedChild(
        Child Plain,
        [property: ExtendedTypeProperty(null, isSecure: true)] Child Secure);

    public record Parent(Owned Owned);

    public record Owned(Parent? Parent);

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(Leaf), "Leaf")]
    [JsonDerivedType(typeof(Group), "Group")]
    public record Element;

    public record Leaf(string Value) : Element;

    public record Group(Element[] Elements) : Element;

    public record ElementOwner(Element Element);

    public record UnsupportedValue(Guid Value);

    public record UnsupportedCollection(ArrayList Values);

    public record UnsupportedElement(long[] Values);

    public record UnsupportedDictionaryValue(Dictionary<string, long> Values);

    public record UnsupportedDictionaryKey(Dictionary<int, string> Values);

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(Circle), "Circle")]
    public record Shape(string Label);

    public record Circle(string Label, int Radius) : Shape(Label);

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [JsonDerivedType(typeof(DerivedWithoutDiscriminator))]
    public record BaseWithoutDiscriminator;

    public record DerivedWithoutDiscriminator : BaseWithoutDiscriminator;

    [TestMethod]
    [DataRow("number", "IntegerType")]
    [DataRow("flag", "BooleanType")]
    public void GenerateTypeDefinition_PrimitiveProperty_UsesMappedType(string property, string expectedType)
    {
        var types = Generate(typeof(Supported));

        TypeName(PropertyType(types, nameof(Supported), property)).Should().Be(expectedType);
    }

    [TestMethod]
    [DataRow("color")]
    [DataRow("optionalColor")]
    public void GenerateTypeDefinition_EnumProperty_IsUnionOfLiterals(string property)
    {
        var types = Generate(typeof(Supported));

        var union = PropertyType(types, nameof(Supported), property);

        TypeName(union).Should().Be("UnionType");
        union.GetProperty("elements").EnumerateArray()
            .Select(x => Resolve(types, x).GetProperty("value").GetString())
            .Should().Equal("Red", "Green");
    }

    [TestMethod]
    public void GenerateTypeDefinition_ClassProperty_ReferencesObjectType()
    {
        var types = Generate(typeof(Supported));

        AssertIsChild(PropertyType(types, nameof(Supported), "child"));
    }

    [TestMethod]
    [DataRow("names", "StringType")]
    [DataRow("children", "ObjectType")]
    [DataRow("numbers", "IntegerType")]
    [DataRow("nameList", "StringType")]
    [DataRow("childList", "ObjectType")]
    [DataRow("colors", "UnionType")]
    public void GenerateTypeDefinition_CollectionProperty_IsArrayOfElementType(string property, string expectedType)
    {
        var types = Generate(typeof(Supported));

        var array = PropertyType(types, nameof(Supported), property);

        TypeName(array).Should().Be("ArrayType");
        TypeName(Resolve(types, array.GetProperty("itemType"))).Should().Be(expectedType);
    }

    [TestMethod]
    [DataRow("texts", "StringType")]
    [DataRow("flags", "BooleanType")]
    [DataRow("counts", "IntegerType")]
    [DataRow("childrenByName", "ObjectType")]
    public void GenerateTypeDefinition_DictionaryProperty_UsesValueTypeAsAdditionalProperties(string property,
        string expectedType)
    {
        var types = Generate(typeof(Supported));

        var dictionary = PropertyType(types, nameof(Supported), property);

        TypeName(dictionary).Should().Be("ObjectType");
        TypeName(Resolve(types, dictionary.GetProperty("additionalProperties"))).Should().Be(expectedType);
    }

    [TestMethod]
    [DataRow(typeof(OnlyInArray), "itemType")]
    [DataRow(typeof(OnlyInDictionary), "additionalProperties")]
    public void GenerateTypeDefinition_ClassOnlyUsedInCollection_IsGenerated(Type type, string elementReference)
    {
        var types = Generate(type);

        AssertIsChild(Resolve(types, PropertyType(types, type.Name, "values").GetProperty(elementReference)));
    }

    [TestMethod]
    public void GenerateTypeDefinition_AnnotatedString_KeepsMetadataAndConstraints()
    {
        var types = Generate(typeof(Annotated));

        var property = ObjectType(types, nameof(Annotated)).GetProperty("properties").GetProperty("secret");
        property.GetProperty("description").GetString().Should().Be("The secret");
        property.GetProperty("flags").GetInt32().Should().Be((int)ObjectTypePropertyFlags.Required);

        var type = Resolve(types, property.GetProperty("type"));
        type.GetProperty("sensitive").GetBoolean().Should().BeTrue();
        type.GetProperty("minLength").GetInt32().Should().Be(2);
        type.GetProperty("maxLength").GetInt32().Should().Be(8);
        type.GetProperty("pattern").GetString().Should().Be("^[a-z]+$");
    }

    [TestMethod]
    [DataRow("number", "IntegerType")]
    [DataRow("annotatedNumber", "IntegerType")]
    [DataRow("text", "StringType")]
    public void GenerateTypeDefinition_NullableProperty_IsUnionWithNull(string property, string expectedType)
    {
        var types = Generate(typeof(Nullables));

        var union = PropertyType(types, nameof(Nullables), property);

        TypeName(union).Should().Be("UnionType");
        union.GetProperty("elements").EnumerateArray().Select(x => TypeName(Resolve(types, x)))
            .Should().Equal(expectedType, "NullType");
    }

    [TestMethod]
    public void GenerateTypeDefinition_NullableStringWithoutAnnotation_IsNotNullable()
    {
        var types = Generate(typeof(Nullables));

        TypeName(PropertyType(types, nameof(Nullables), "notAnnotatedText")).Should().Be("StringType");
    }

    [TestMethod]
    [DataRow("plain", "itemType", false)]
    [DataRow("secret", "itemType", true)]
    [DataRow("plainByName", "additionalProperties", false)]
    [DataRow("secretByName", "additionalProperties", true)]
    public void GenerateTypeDefinition_CollectionsOfSameType_KeepTheirOwnSensitivity(string property,
        string elementReference, bool expectedSensitive)
    {
        var types = Generate(typeof(MixedSecrets));

        var collection = PropertyType(types, nameof(MixedSecrets), property);

        Resolve(types, collection.GetProperty(elementReference)).GetProperty("sensitive").GetBoolean()
            .Should().Be(expectedSensitive);
    }

    [TestMethod]
    public void GenerateTypeDefinition_ClassUsedWithDifferentAnnotations_IsGeneratedOnce()
    {
        var types = Generate(typeof(SharedChild));

        // PropertyType() resolves both to the only generated Child
        ObjectType(types, nameof(Child));
        AssertIsChild(PropertyType(types, nameof(SharedChild), "plain"));
        AssertIsChild(PropertyType(types, nameof(SharedChild), "secure"));
    }

    [TestMethod]
    public void GenerateTypeDefinition_SelfReferencingType_ReferencesItself()
    {
        var types = Generate(typeof(Node));

        // ObjectType() fails if the type was generated more than once
        var node = ObjectType(types, nameof(Node));
        PropertyType(types, nameof(Node), "next").GetRawText().Should().Be(node.GetRawText());
        Resolve(types, PropertyType(types, nameof(Node), "children").GetProperty("itemType")).GetRawText().Should().Be(node.GetRawText());
        Resolve(types, PropertyType(types, nameof(Node), "childrenByName").GetProperty("additionalProperties"))
            .GetRawText().Should().Be(node.GetRawText());
    }

    [TestMethod]
    public void GenerateTypeDefinition_MutuallyReferencingTypes_ReferenceEachOther()
    {
        var types = Generate(typeof(Parent));

        PropertyType(types, nameof(Parent), "owned").GetRawText().Should().Be(ObjectType(types, nameof(Owned)).GetRawText());
        PropertyType(types, nameof(Owned), "parent").GetRawText().Should().Be(ObjectType(types, nameof(Parent)).GetRawText());
    }

    [TestMethod]
    public void GenerateTypeDefinition_RecursivePolymorphicProperty_ReferencesDiscriminatedType()
    {
        var types = Generate(typeof(ElementOwner));

        var element = PropertyType(types, nameof(ElementOwner), "element");
        TypeName(element).Should().Be("DiscriminatedObjectType");
        element.GetProperty("elements").EnumerateObject().Select(x => x.Name).Should().BeEquivalentTo("Leaf", "Group");
        Resolve(types, PropertyType(types, nameof(Group), "elements").GetProperty("itemType")).GetRawText().Should().Be(element.GetRawText());
    }

    [TestMethod]
    public void GenerateTypeDefinition_PolymorphicType_KeepsBasePropertiesOnBaseOnly()
    {
        var types = Generate(typeof(Shape));

        var shape = types.EnumerateArray().Single(x => TypeName(x) == "DiscriminatedObjectType");
        shape.GetProperty("baseProperties").EnumerateObject().Select(x => x.Name).Should().Equal("label");

        ObjectType(types, nameof(Circle)).GetProperty("properties").EnumerateObject().Select(x => x.Name)
            .Should().BeEquivalentTo("kind", "radius");
    }

    [TestMethod]
    public void GenerateTypeDefinition_DerivedTypeWithoutDiscriminator_Throws()
    {
        var act = () => Generate(typeof(BaseWithoutDiscriminator));

        act.Should().Throw<ArgumentNullException>().WithParameterName(nameof(JsonDerivedTypeAttribute.TypeDiscriminator));
    }

    [TestMethod]
    [DataRow(typeof(UnsupportedValue), "Unsupported property type System.Guid")]
    [DataRow(typeof(UnsupportedCollection), "Unsupported collection type System.Collections.ArrayList")]
    [DataRow(typeof(UnsupportedElement), "Unsupported property type System.Int64")]
    [DataRow(typeof(UnsupportedDictionaryValue), "Unsupported property type System.Int64")]
    public void GenerateTypeDefinition_UnsupportedPropertyType_ThrowsWithTypeName(Type type, string expectedMessage)
    {
        var act = () => Generate(type);

        act.Should().Throw<NotImplementedException>().WithMessage(expectedMessage);
    }

    [TestMethod]
    public void GenerateTypeDefinition_DictionaryWithNonStringKey_Throws()
    {
        var act = () => Generate(typeof(UnsupportedDictionaryKey));

        act.Should().Throw<ArgumentException>().WithMessage("Dictionary must have a string as key");
    }

    [TestMethod]
    [DataRow(true, DisplayName = "Null map")]
    [DataRow(false, DisplayName = "Empty map")]
    public void Constructor_WithoutTypeMap_Throws(bool useNull)
    {
        var act = () => new CustomTypeGenerator("MyExtension", "0.0.1", true, null, new TypeFactory([]),
            new CustomTypeProvider([]), useNull ? null! : new Dictionary<Type, Func<TypeBase>>());

        act.Should().Throw<ArgumentException>().WithMessage("typeToTypeBaseMap");
    }

    /// <summary>
    /// Generates the types of an extension without resources, using <paramref name="type"/> as its configuration.
    /// </summary>
    private static JsonElement Generate(Type type)
    {
        var typeDictionary = new Dictionary<Type, Func<TypeBase>>
        {
            { typeof(string), () => new StringType() },
            { typeof(bool), () => new BooleanType() },
            { typeof(int), () => new IntegerType() }
        }.ToImmutableDictionary();

        var definition = new CustomTypeGenerator("MyExtension", "0.0.1", true, type, new TypeFactory([]),
            new CustomTypeProvider([]), typeDictionary).GenerateTypeDefinition();

        using var document = JsonDocument.Parse(definition.TypeFileContents["types.json"]);
        return document.RootElement.Clone();
    }

    private static void AssertIsChild(JsonElement type)
    {
        TypeName(type).Should().Be("ObjectType");
        type.GetProperty("name").GetString().Should().Be(nameof(Child));
        type.GetProperty("properties").TryGetProperty("value", out _).Should().BeTrue();
    }

    private static string? TypeName(JsonElement type) => type.GetProperty("$type").GetString();

    private static JsonElement ObjectType(JsonElement types, string name) =>
        types.EnumerateArray().Single(x => TypeName(x) == "ObjectType" && x.GetProperty("name").GetString() == name);

    private static JsonElement PropertyType(JsonElement types, string objectName, string property) =>
        Resolve(types, ObjectType(types, objectName).GetProperty("properties").GetProperty(property).GetProperty("type"));

    private static JsonElement Resolve(JsonElement types, JsonElement reference) =>
        types[int.Parse(reference.GetProperty("$ref").GetString()![2..])];
}
