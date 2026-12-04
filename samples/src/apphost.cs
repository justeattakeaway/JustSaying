#:package Aspire.Hosting.AppHost
#:package Aspire.Hosting.Dotnet
#:property SignAssembly=false

var builder = DistributedApplication.CreateBuilder(args);

var floci = builder.AddContainer("floci", "floci/floci", "latest")
    .WithHttpEndpoint(port: 4566, targetPort: 4566, name: "gateway");

var flociEndpoint = floci.GetEndpoint("gateway");

builder.AddDotnetProject("ordering-api", "JustSaying.Sample.Restaurant.OrderingApi/JustSaying.Sample.Restaurant.OrderingApi.csproj")
    .WaitFor(floci)
    .WithEnvironment("AWSServiceUrl", flociEndpoint)
    .WithEnvironment("AWSRegion", "eu-west-1");

builder.AddDotnetProject("kitchen-console", "JustSaying.Sample.Restaurant.KitchenConsole/JustSaying.Sample.Restaurant.KitchenConsole.csproj")
    .WaitFor(floci)
    .WithEnvironment("AWSServiceUrl", flociEndpoint)
    .WithEnvironment("AWSRegion", "eu-west-1");

builder.Build().Run();
