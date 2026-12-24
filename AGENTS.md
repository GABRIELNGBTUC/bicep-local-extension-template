# Context

This is a template repository for building Bicep local extensions in .NET. A Bicep local extension allows you to extend Azure Bicep with custom resource types that execute arbitrary .NET logic (e.g. calling APIs, manipulating files, querying Azure services) during a deployment.

The template provides all the boilerplate needed to get started: a typed resource handler, a custom type generator, a source generator for automatic handler registration, a gRPC probe for testing, and a unit test project.

## Structure

```
BicepLocalExtension/              — Main extension host (entry point)
BicepLocalExtension.SourceGenerator/ — Roslyn source generator (auto-registers handlers)
BicepLocalExtension.UnitTests/    — MSTest unit tests
BicepLocalExtension.GrpcProbe/    — Console tool for manual gRPC testing
```

### Handlers

Each task performed by the extension has a handler. Handlers are classes derived from `TypedResourceHandler<TResource, TIdentifiers>`.

Each handler requires:
1. A **resource model** — a record annotated with `[ResourceType("ResourceName")]`
2. An **identifier model** — a record with the properties used to identify the resource in `Get` operations

Despite having more methods, only `CreateOrUpdate` and `Get` should be implemented. All handlers are **automatically registered** by the source generator — no manual wiring in `Program.cs` is needed.

### Resource model

Resource models live in the `Models/` directory.

- Annotate the type with `[ResourceType("ResourceName")]`
- Annotate each property with `[ExtendedTypeProperty("Description", flags)]`
- Supported property types: `string`, `int`, `bool`, enums, classes (including recursive ones), collections implementing `IEnumerable<T>` and `Dictionary<string, T>`. Other value types (`long`, `Guid`, `DateTime`...) throw a `NotImplementedException` when the type files are generated (probe `get-type-files` or `bicep publish-extension`), not when the host starts. Framework classes such as `object` or `Uri` are not rejected, but produce unusable types
- `int?` and `bool?` accept `null` automatically. For strings, enums (including nullable ones) and classes, set `isNullable: true` in the attribute

#### Polymorphic models

Use `[JsonPolymorphic]` and `[JsonDerivedType]` (see `Models/Configuration.cs`). If the base type also exposes the discriminator as a property, annotate it with `[JsonIgnore]`.

System.Text.Json expects the discriminator to be the first property by default. Handlers that read a polymorphic resource or configuration must override their serializer options:

```csharp
protected override JsonSerializerOptions SerializerOptions =>
    field ??= new(base.SerializerOptions) { AllowOutOfOrderMetadataProperties = true };
```

### Custom Type Generator

`CustomTypeGenerator` generates the Bicep type index from .NET model types at startup. `CustomTypeProvider` scans assemblies for `[ResourceType]`-annotated types.

### Source Generator

`BicepLocalExtension.SourceGenerator` scans for all concrete `TypedResourceHandler` subclasses and emits a `WithAllResourceHandlers(this IBicepExtensionBuilder)` extension method so `Program.cs` stays clean.

## Build

```powershell
dotnet build BicepLocalExtension.slnx
```

To publish a self-contained single-file binary:

```powershell
dotnet publish BicepLocalExtension/BicepLocalExtension.csproj -c Release -r win-x64
```

Or use the provided script, which publishes for all platforms and then runs `bicep publish-extension` (requires PowerShell 7.4+ and the Bicep CLI). `-Version` stamps the assemblies; `-Target` can be a local path or an ACR reference (`br:<registry>.azurecr.io/<repository>:<version>`):

```powershell
.\BicepLocalExtension\Scripts\publish.ps1 -ProjectNamespace BicepLocalExtension -Version 0.1.0
```

## Testing

### Unit tests

Unit tests are in `BicepLocalExtension.UnitTests` using MSTest, Moq, and FluentAssertions.

```powershell
dotnet test --project BicepLocalExtension.UnitTests/BicepLocalExtension.UnitTests.csproj
```

### Writing new handler tests

When adding a new handler:

1. Inject external dependencies (file system, Azure SDKs, etc.) via constructor parameters using interfaces, placed with their implementations in a `Services/` directory and registered as singletons in `Program.cs`
2. Create a corresponding `*Tests.cs` in `BicepLocalExtension.UnitTests/Handlers/`
3. Use `Mock<IYourService>(MockBehavior.Strict)` for injected dependencies
4. Call `_mockService.VerifyAll()` in `[TestCleanup]`

When building `ResourceSpecification.Properties` for test inputs, serialize with `JsonSerializerDefaults.Web` options so camelCase property names are used. If the resource is polymorphic, serialize it as the **base type** (e.g. `JsonSerializer.Serialize<MyBaseResource>(derived, options)`) so that the JSON type discriminator is included.

### Test type generation (gRPC probe)

To test that the extension generates types correctly, use the `BicepLocalExtension.GrpcProbe` console app:

The probe starts the extension host itself, because the host only accepts mutual TLS connections from the process that launched it (the certificates are sent through its standard input). Starting the host manually with `dotnet run` fails.

1. Build the solution:
```powershell
dotnet build BicepLocalExtension.slnx
```

2. Ping to verify connectivity:
```powershell
dotnet run --project "BicepLocalExtension.GrpcProbe/BicepLocalExtension.GrpcProbe.csproj" -- --extension .\BicepLocalExtension\bin\Debug\net11.0\win-x64\BicepLocalExtension.exe --command ping
```

3. Retrieve and save the generated type files:
```powershell
dotnet run --project "BicepLocalExtension.GrpcProbe/BicepLocalExtension.GrpcProbe.csproj" -- --extension .\BicepLocalExtension\bin\Debug\net11.0\win-x64\BicepLocalExtension.exe --command get-type-files --output .\type-files
```

Expected result for `get-type-files`:
- A non-empty `Index file content length`
- `Type files returned` greater than `0`
- If `--output` is used, `index.json` and `types.json` written to the target folder

The probe can also call handlers directly with `create-or-update` and `get`; see `BicepLocalExtension.GrpcProbe/README.md`.

Validate the contents of `types.json` against your model records to confirm all properties are present.

### CI

`.github/workflows/unit-tests.yml` runs the unit tests on every push and pull request.

## Adding a new resource

1. Create a resource model in `Models/`:
   ```csharp
   [ResourceType("MyNewResource")]
   public record MyNewResource(
       [property: ExtendedTypeProperty("The name", ObjectTypePropertyFlags.Identifier | ObjectTypePropertyFlags.Required)]
       string Name,
       [property: ExtendedTypeProperty("Some value")]
       string? Value
   ) : MyNewResourceIdentifiers(Name);
   ```

2. Create an identifier model:
   ```csharp
   public record MyNewResourceIdentifiers(string Name);
   ```

3. Create a handler in `Handlers/`:
   ```csharp
   public partial class MyNewResourceHandler : TypedResourceHandler<MyNewResource, MyNewResourceIdentifiers>
   {
       // implement CreateOrUpdate and Get
   }
   ```

4. The source generator will automatically register the handler — no changes to `Program.cs` needed.

5. Add unit tests in `BicepLocalExtension.UnitTests/Handlers/MyNewResourceHandlerTests.cs`.
````
