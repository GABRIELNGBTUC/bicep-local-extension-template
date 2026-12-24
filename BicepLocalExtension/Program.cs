using System.Collections.Immutable;
using Azure.Bicep.Types.Concrete;
using Microsoft.AspNetCore.Builder;
using Bicep.Local.Extension.Host.Extensions;
using BicepLocalExtension;
using BicepLocalExtension.Generator;
using BicepLocalExtension.Handlers;
using BicepLocalExtension.Models;
using Microsoft.Extensions.DependencyInjection;

var builder = WebApplication.CreateBuilder();

builder.AddBicepExtensionHost(args);
var bicepExtension = builder.Services
    .AddBicepExtension()
    .WithDefaults("MyExtension", "0.0.1", isSingleton: true)
    .WithTypeAssembly(typeof(Program).Assembly)
    .WithConfigurationType<Configuration>()
    .WithAllResourceHandlers();

// Comment out the block below to use the built-in generator in the Bicep extension nuget package
// This custom generator has more features than the built-in generator but may contain bugs and comparatively generates a larger index file
// It must stay AFTER WithDefaults: the fluent API appends registrations and the last one wins.
// ******************************************
var typeDictionary = new Dictionary<Type, Func<TypeBase>>
{
    { typeof(string), () => new StringType() },
    { typeof(bool), () => new BooleanType() },
    { typeof(int), () => new IntegerType() }
}.ToImmutableDictionary();
var typeFactory = new TypeFactory([]);

foreach (var type in typeDictionary)
{
    typeFactory.Create(type.Value);
}

var typeProvider = new CustomTypeProvider(configurationType: typeof(Configuration));

// Called statically: in Azure.Bicep.Local.Extension 0.50.24 the WithTypeProvider(ITypeProvider) overload
// is missing the 'this' modifier, so it cannot be chained as an extension method.
IBicepExtensionBuilderExtensions.WithTypeProvider(bicepExtension, typeProvider)
    .WithTypeDefinitionBuilder(new CustomTypeGenerator(
        name: "MyExtension",
        version: "0.0.1",
        isSingleton: true,
        typeof(Configuration),
        typeFactory,
        typeProvider,
        typeDictionary));
// ******************************************

var app = builder.Build();

app.MapBicepExtension();

await app.RunAsync();
