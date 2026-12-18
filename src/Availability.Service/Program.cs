using Microsoft.AspNetCore.Server.Kestrel.Core;
using Scm4059.Contracts;
using Scm4059.Availability.Service;

var builder = WebApplication.CreateBuilder(args);
var port = builder.Configuration.GetValue("Grpc:Port", 5002);
builder.WebHost.ConfigureKestrel(options =>
    options.ListenAnyIP(port, listen => listen.Protocols = HttpProtocols.Http2));

var configPath = builder.Configuration["AssignmentConfigPath"]
    ?? Path.Combine(AppContext.BaseDirectory, "assignment-config.json");
var assignment = AssignmentConfig.Load(configPath);
builder.Services.AddSingleton(assignment);
builder.Services.AddSingleton<CapacityStore>();
builder.Services.AddGrpc();

var app = builder.Build();
app.MapGrpcService<AvailabilityGrpcService>();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "availability" }));
app.MapGet("/", () => Results.Text("SCM-4059 Availability gRPC service. Use a gRPC client."));
app.Run();
