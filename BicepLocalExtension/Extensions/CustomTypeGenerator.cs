using System.Collections;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using Azure.Bicep.Types;
using Azure.Bicep.Types.Concrete;
using Azure.Bicep.Types.Index;
using Azure.Bicep.Types.Serialization;
using Bicep.Local.Extension.Types;
using Bicep.Local.Extension.Types.Attributes;
using BicepLocalExtension.Extensions;

namespace BicepLocalExtension.Generator;


public class CustomTypeProvider : ITypeProvider
{
    private readonly Assembly[] assemblies;

    public CustomTypeProvider(Assembly[]? assemblies = null, Type? configurationType = null, Type? fallbackType = null)
    {
        this.assemblies = assemblies ?? GetAssembliesInReferenceScope();
        ConfigurationType = configurationType;
        FallbackType = fallbackType;
    }

    /// <inheritdoc />
    public Type? ConfigurationType { get; }

    /// <inheritdoc />
    public Type? FallbackType { get; }

    private static Assembly[] GetAssembliesInReferenceScope()
    {
        var executingAssembly = Assembly.GetExecutingAssembly();
        return executingAssembly
            .GetReferencedAssemblies()
            .Select(Assembly.Load)
            .Append(executingAssembly)
            .ToArray();
    }

    /// <summary>
    /// Provides resource type discovery for Bicep extensions by scanning loaded assemblies for types
    /// annotated with <see cref="ResourceTypeAttribute"/>.
    /// </summary>
    public IEnumerable<(Type type, ResourceTypeAttribute attribute)> GetResourceTypes(bool throwOnDuplicate)
    {
        var result = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(x => x.IsVisible)
            .Select(x => (type: x, attribute: x.GetCustomAttribute<ResourceTypeAttribute>(true)!))
            .Where(x => x.attribute is not null)
            .ToImmutableArray();

        foreach (var group in result.GroupBy(x => x.attribute.FullName))
        {
            yield return group.First();
        }
    }
}


public sealed class CustomTypeGenerator : ITypeDefinitionBuilder
{
    private readonly ITypeProvider typeProvider;
    private readonly IDictionary<Type, Func<TypeBase>> typeToTypeBaseMap;

    private readonly Dictionary<TypeCacheKey, TypeBase> typeCache;
    private readonly string name;
    private readonly string version;
    private readonly bool isSingleton;
    private readonly Type? configurationType;
    private readonly TypeFactory factory;


    /// <summary>
    /// Provides functionality to generate Bicep resource type definitions from .NET types.
    /// </summary>
    public CustomTypeGenerator(
        string name,
        string version,
        bool isSingleton,
        Type? configurationType,
        TypeFactory factory,
        ITypeProvider typeProvider,
        IDictionary<Type, Func<TypeBase>> typeToTypeBaseMap)
    {
        this.name = name;
        this.version = version;
        this.isSingleton = isSingleton;
        this.configurationType = configurationType;
        this.factory = factory;
        this.typeProvider = typeProvider;

        this.typeToTypeBaseMap = typeToTypeBaseMap is null || typeToTypeBaseMap.Count == 0
            ? throw new ArgumentException(nameof(typeToTypeBaseMap))
            : typeToTypeBaseMap;

        this.typeCache = new Dictionary<TypeCacheKey, TypeBase>();
    }

    /// <summary>
    /// Generates Bicep resource type definitions based on the types provided by the <see cref="ITypeProvider"/>.
    /// This method inspects the resource types, their properties, and associated attributes to produce
    /// a <see cref="TypeDefinition"/> containing the serialized type and index metadata for use in Bicep extensions.
    /// </summary>
    /// <returns>
    /// A <see cref="TypeDefinition"/> object containing the JSON representations of the resource types and their index.
    /// </returns>
    /// <remarks>
    /// This method will throw a <see cref="NotImplementedException"/> if a property type is encountered that cannot be mapped
    /// to a supported Bicep type (e.g., unsupported primitives or collections).
    /// </remarks>
    public TypeDefinition GenerateTypeDefinition()
    {
        var typesJsonPath = "types.json";
        var resourceTypes = typeProvider.GetResourceTypes()
            .Select(x => GenerateResource(x.type, x.attribute))
            .ToDictionary(rt => rt.Name, rt => new CrossFileTypeReference(typesJsonPath, factory.GetIndex(rt)));

        CrossFileTypeReference? config = null;
        if (configurationType is not null)
        {
            config = new CrossFileTypeReference(typesJsonPath, factory.GetIndex(ResolveObjectType(configurationType)));
        }

        var index = new TypeIndex(
            resourceTypes,
            new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<CrossFileTypeReference>>>(),
            [],
            new(name, version, isSingleton, configurationType: config!),
            null);

        return new(
            IndexFileContent: GetString(stream => TypeSerializer.SerializeIndex(stream, index)),
            TypeFileContents: new Dictionary<string, string>
            {
                [typesJsonPath] = GetString(stream => TypeSerializer.Serialize(stream, factory.GetTypes())),
            }.ToImmutableDictionary());
    }

    private ResourceType GenerateResource(Type type, ResourceTypeAttribute attribute)
        => factory.Create(() => new ResourceType(
            name: attribute.FullName,
            body: factory.GetReference(ResolveObjectType(type)),
            functions: null,
            writableScopes_in: ScopeType.All,
            readableScopes_in: ScopeType.All));

    /// <summary>
    /// Converts a .NET type to a Bicep type. Used for properties, collection elements and dictionary values.
    /// </summary>
    /// <param name="type">The .NET type to convert</param>
    /// <param name="annotation">The annotation of the property using the type. Its string constraints also apply to the strings inside collections.</param>
    private TypeBase ResolveType(Type type, ExtendedTypePropertyAttribute annotation)
    {
        // The constraints are part of the key: two properties of the same .NET type can have different ones
        var key = new TypeCacheKey(type, annotation.IsSecure, annotation.MinLength, annotation.MaxLength,
            annotation.Pattern);

        if (typeCache.TryGetValue(key, out var cachedType))
        {
            return cachedType;
        }

        TypeBase resolvedType;

        if (type == typeof(string))
        {
            resolvedType = factory.Create(() => new StringType(
                sensitive: annotation.IsSecure,
                minLength: annotation.MinLength,
                maxLength: annotation.MaxLength,
                pattern: annotation.Pattern));
        }
        else if (typeToTypeBaseMap.TryGetValue(type, out var typeFunc))
        {
            resolvedType = factory.Create(typeFunc);
        }
        else if (Nullable.GetUnderlyingType(type) is { } underlyingType)
        {
            // A nullable enum only means that the property can be omitted: it stays a plain union of its members
            resolvedType = underlyingType.IsEnum
                ? ResolveType(underlyingType, annotation)
                : CreateNullableType(ResolveType(underlyingType, annotation));
        }
        else if (type.IsEnum)
        {
            var enumMembers = type.GetEnumNames()
                .Select(x => factory.AddOrGetReference(new StringLiteralType(x)))
                .ToImmutableArray();

            resolvedType = factory.Create(() => new UnionType(enumMembers));
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            var genericArguments = type.GetGenericArguments();
            if (genericArguments[0] != typeof(string))
            {
                throw new ArgumentException("Dictionary must have a string as key");
            }

            var valueReference = factory.GetReference(ResolveType(genericArguments[1], annotation));
            resolvedType = factory.Create(() => new ObjectType(
                $"Dictionary<string, {genericArguments[1].Name}>",
                new Dictionary<string, ObjectTypeProperty>(),
                valueReference));
        }
        else if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            var elementType = GetElementType(type)
                              ?? throw new NotImplementedException($"Unsupported collection type {type}");

            var elementReference = factory.GetReference(ResolveType(elementType, annotation));
            resolvedType = factory.Create(() => new ArrayType(elementReference));
        }
        else if (type.IsClass)
        {
            return ResolveObjectType(type);
        }
        else
        {
            throw new NotImplementedException($"Unsupported property type {type}");
        }

        typeCache[key] = resolvedType;
        return resolvedType;
    }

    /// <summary>
    /// Converts a class to an object type, or to a discriminated object type when it is polymorphic.
    /// </summary>
    /// <remarks>
    /// The type is cached before its properties are resolved, so that recursive models reference it instead of
    /// being explored endlessly.
    /// </remarks>
    private TypeBase ResolveObjectType(Type type)
    {
        var key = new TypeCacheKey(type);
        if (typeCache.TryGetValue(key, out var cachedType))
        {
            return cachedType;
        }

        var properties = new Dictionary<string, ObjectTypeProperty>();

        if (type.GetCustomAttribute<JsonPolymorphicAttribute>() is not { } polymorphicAttribute)
        {
            var objectType = factory.Create(() => new ObjectType(type.Name, properties, null));
            typeCache[key] = objectType;
            AddProperties(type, properties);
            return objectType;
        }

        var discriminatorName = polymorphicAttribute.TypeDiscriminatorPropertyName!;
        var elements = new Dictionary<string, ITypeReference>();
        var discriminatedType = factory.Create(() =>
            new DiscriminatedObjectType(type.Name, discriminatorName, properties, elements));
        typeCache[key] = discriminatedType;
        AddProperties(type, properties);

        foreach (var derivedType in type.GetCustomAttributes<JsonDerivedTypeAttribute>())
        {
            elements.Add(derivedType.DerivedType.Name,
                factory.GetReference(CreateDiscriminatedMember(derivedType, discriminatorName, properties.Keys)));
        }

        return discriminatedType;
    }

    private ObjectType CreateDiscriminatedMember(JsonDerivedTypeAttribute derivedType, string discriminatorName,
        IEnumerable<string> basePropertyNames)
    {
        var typeDiscriminator = derivedType.TypeDiscriminator?.ToString()
                                ?? throw new ArgumentNullException(nameof(derivedType.TypeDiscriminator),
                                    "The type discriminator property from JsonDerivedTypeAttribute cannot be null.");

        var properties = new Dictionary<string, ObjectTypeProperty>();
        AddProperties(derivedType.DerivedType, properties);

        // The base properties are declared once, on the discriminated type
        foreach (var basePropertyName in basePropertyNames)
        {
            properties.Remove(basePropertyName);
        }

        properties[discriminatorName] = new ObjectTypeProperty(
            factory.AddOrGetReference(new StringLiteralType(typeDiscriminator)),
            ObjectTypePropertyFlags.Required,
            "The discriminator for derived types.");

        return factory.Create(() => new ObjectType(derivedType.DerivedType.Name, properties, null));
    }

    private void AddProperties(Type type, Dictionary<string, ObjectTypeProperty> properties)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var annotation = property.GetCustomAttribute<ExtendedTypePropertyAttribute>(true)
                             ?? new ExtendedTypePropertyAttribute(null);

            annotation.MergeStringPropertyAttribute(
                property.GetCustomAttribute<MaxLengthAttribute>(false),
                property.GetCustomAttribute<MinLengthAttribute>(false),
                property.GetCustomAttribute<BicepStringPatternAttribute>(false));

            var propertyType = ResolveType(property.PropertyType, annotation);

            // Nullable reference types cannot be detected from the property type, hence the attribute
            var isAlreadyNullable = Nullable.GetUnderlyingType(property.PropertyType) is { IsEnum: false };
            if (annotation.IsNullable && !isAlreadyNullable)
            {
                propertyType = CreateNullableType(propertyType);
            }

            properties[CamelCase(property.Name)] = new ObjectTypeProperty(
                factory.GetReference(propertyType),
                annotation.Flags,
                annotation.Description);
        }
    }

    private UnionType CreateNullableType(TypeBase type)
    {
        var nullReference = factory.AddOrGetReference(new NullType());
        return factory.Create(() => new UnionType([factory.GetReference(type), nullReference]));
    }

    private static Type? GetElementType(Type collectionType)
        => collectionType.IsArray
            ? collectionType.GetElementType()
            : collectionType.GetInterfaces()
                .Append(collectionType)
                .FirstOrDefault(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0];

    private string GetString(Action<Stream> streamWriteFunc)
    {
        using var memoryStream = new MemoryStream();
        streamWriteFunc(memoryStream);

        return Encoding.UTF8.GetString(memoryStream.ToArray());
    }

    private static string CamelCase(string input)
        => $"{input[..1].ToLowerInvariant()}{input[1..]}";

    private readonly record struct TypeCacheKey(
        Type Type,
        bool IsSecure = false,
        int? MinLength = null,
        int? MaxLength = null,
        string? Pattern = null);
}
