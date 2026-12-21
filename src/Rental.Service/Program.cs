using System.Text;
using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.OpenApi;
using Microsoft.IdentityModel.Tokens;
using Scm4059.Contracts;
using Scm4059.Rental.Service;
using Scm4059.Rental.Service.Services;

AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);
var builder = WebApplication.CreateBuilder(args);
var httpPort = builder.Configuration.GetValue("Http:Port", 5001);
builder.WebHost.ConfigureKestrel(options =>
    options.ListenAnyIP(httpPort, listen => listen.Protocols = HttpProtocols.Http1));

var configPath = builder.Configuration["AssignmentConfigPath"]
    ?? Path.Combine(AppContext.BaseDirectory, "assignment-config.json");
var assignment = AssignmentConfig.Load(configPath);
var grpcAddress = builder.Configuration["Availability:Address"] ?? "http://localhost:5002";
var issuer = builder.Configuration["Jwt:Issuer"] ?? "scm-4059.local";
var audience = builder.Configuration["Jwt:Audience"] ?? "scm-4059-rental-api";
var signingKey = builder.Configuration["Jwt:SigningKey"];
if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
    throw new InvalidOperationException("Set Jwt__SigningKey to a runtime secret of at least 32 UTF-8 bytes.");

builder.Services.AddSingleton(assignment);
builder.Services.AddSingleton<RentalStore>();
builder.Services.AddSingleton<SubscriptionHub>();
builder.Services.AddGrpcClient<Availability.AvailabilityClient>(options => options.Address = new Uri(grpcAddress))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { EnableMultipleHttp2Connections = true });
builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Components ??= new OpenApiComponents();
    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Paste a user or admin JWT token."
    };

    foreach (var (path, pathItem) in document.Paths)
    {
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)) continue;
        if (pathItem.Operations is null) continue;
        foreach (var operation in pathItem.Operations.Values)
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });
        }
    }

    return Task.CompletedTask;
}));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(5),
            RoleClaimType = "role",
            NameClaimType = "sub"
        };
    });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("AdminOnly", policy => policy.RequireRole("admin")));
builder.Services.AddServiceModelServices();
builder.Services.AddServiceModelMetadata();
builder.Services.AddSingleton<AvailabilitySoapService>();

var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.UseAuthentication();
app.UseAuthorization();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/openapi/v1.json", "SCM-4059 Rental API v1");
    options.RoutePrefix = "swagger";
});
app.MapOpenApi();
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "rental" }));
app.MapGet("/openapi.yaml", async (CancellationToken ct) =>
{
    var path = Path.Combine(AppContext.BaseDirectory, "openapi.yaml");
    return File.Exists(path)
        ? Results.Text(await File.ReadAllTextAsync(path, ct), "application/yaml")
        : Results.NotFound();
});

var transactions = app.MapGroup("/api/transactions").RequireAuthorization();
transactions.MapPost("/", async (CreateRentalRequest request, RentalStore store,
    AssignmentConfig config, Availability.AvailabilityClient availability,
    SubscriptionHub hub, CancellationToken ct) =>
{
    var error = Validate(request, config);
    if (error is not null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = [error] });
    await store.WriteGate.WaitAsync(ct);
    try
    {
        var id = Guid.NewGuid().ToString("N");
        ChangeReply changed;
        try
        {
            changed = await availability.ReserveAsync(new ReservationChange
            {
                TransactionId = id,
                ResourceId = request.ResourceId!.Trim(),
                Credits = checked(request.Quantity * request.RentalDays)
            }, cancellationToken: ct).ResponseAsync;
        }
        catch (RpcException ex) { return MapGrpcFailure(ex); }

        var transaction = new RentalTransaction(id, request.ResourceId!.Trim(), request.EquipmentName!.Trim(),
            request.Renter!.Trim(), request.Quantity, request.RentalDays,
            request.Quantity * request.RentalDays, "Active", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        store.Add(transaction);
        await hub.PublishAsync(transaction.Id, transaction.ResourceId, "created", changed.RemainingCapacity, ct);
        return Results.Created($"/api/transactions/{transaction.Id}", transaction);
    }
    finally { store.WriteGate.Release(); }
}).WithName("CreateRental").WithSummary("Create a rental transaction").Produces<RentalTransaction>(201)
  .ProducesValidationProblem(400).ProducesProblem(409).ProducesProblem(503);

transactions.MapGet("/{id}", (string id, RentalStore store) =>
    store.TryGet(id, out var transaction) ? Results.Ok(transaction) : Results.NotFound())
    .WithName("GetRental").WithSummary("Get a rental transaction by ID").Produces<RentalTransaction>();

transactions.MapGet("/", (RentalStore store) => Results.Ok(store.All()))
    .WithName("ListRentals").WithSummary("List current in-memory rental transactions");

transactions.MapPut("/{id}", async (string id, CreateRentalRequest request, RentalStore store,
    AssignmentConfig config, Availability.AvailabilityClient availability,
    SubscriptionHub hub, CancellationToken ct) =>
{
    var error = Validate(request, config);
    if (error is not null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = [error] });
    await store.WriteGate.WaitAsync(ct);
    try
    {
        if (!store.TryGet(id, out var old)) return Results.NotFound();
        if (old.Status != "Active") return Results.Conflict(new { error = "Cancelled transactions cannot be updated." });
        if (!StringComparer.Ordinal.Equals(old.ResourceId, request.ResourceId!.Trim()))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["resourceId"] = ["Change the rental resource by cancelling and creating a new transaction."] });
        ChangeReply changed;
        try
        {
            changed = await availability.AdjustAsync(new ReservationChange
            {
                TransactionId = id,
                ResourceId = old.ResourceId,
                Credits = checked(request.Quantity * request.RentalDays)
            }, cancellationToken: ct).ResponseAsync;
        }
        catch (RpcException ex) { return MapGrpcFailure(ex); }

        var updated = old with
        {
            EquipmentName = request.EquipmentName!.Trim(), Renter = request.Renter!.Trim(),
            Quantity = request.Quantity, RentalDays = request.RentalDays,
            Credits = request.Quantity * request.RentalDays, UpdatedAt = DateTimeOffset.UtcNow
        };
        if (!store.TryReplace(id, old, updated)) return Results.Conflict(new { error = "Concurrent update; retry the request." });
        await hub.PublishAsync(updated.Id, updated.ResourceId, "updated", changed.RemainingCapacity, ct);
        return Results.Ok(updated);
    }
    finally { store.WriteGate.Release(); }
}).RequireAuthorization("AdminOnly").WithName("UpdateRental").WithSummary("Update an active rental").Produces<RentalTransaction>()
  .ProducesProblem(403).ProducesProblem(409);

transactions.MapDelete("/{id}", async (string id, RentalStore store,
    Availability.AvailabilityClient availability, SubscriptionHub hub, CancellationToken ct) =>
{
    await store.WriteGate.WaitAsync(ct);
    try
    {
        if (!store.TryGet(id, out var old)) return Results.NotFound();
        if (old.Status != "Active") return Results.Conflict(new { error = "Rental was already cancelled." });
        ChangeReply changed;
        try
        {
            changed = await availability.ReleaseAsync(new ReleaseRequest { TransactionId = id }, cancellationToken: ct).ResponseAsync;
        }
        catch (RpcException ex) { return MapGrpcFailure(ex); }
        var cancelled = old with { Status = "Cancelled", UpdatedAt = DateTimeOffset.UtcNow };
        if (!store.TryReplace(id, old, cancelled)) return Results.Conflict(new { error = "Concurrent update; retry the request." });
        await hub.PublishAsync(cancelled.Id, cancelled.ResourceId, "cancelled", changed.RemainingCapacity, ct);
        return Results.NoContent();
    }
    finally { store.WriteGate.Release(); }
}).RequireAuthorization("AdminOnly").WithName("CancelRental").WithSummary("Cancel a rental and release credits")
  .Produces(204).ProducesProblem(403).ProducesProblem(409);

app.MapPost("/api/admin/reset", async (RentalStore store, Availability.AvailabilityClient availability,
    AssignmentConfig config, CancellationToken ct) =>
{
    await store.WriteGate.WaitAsync(ct);
    try
    {
        try { await availability.ResetAsync(new ResetRequest { Confirm = true }, cancellationToken: ct).ResponseAsync; }
        catch (RpcException ex) { return MapGrpcFailure(ex); }
        store.Clear();
        return Results.Ok(new { reset = true, assignment = config.AssignmentNumber });
    }
    finally { store.WriteGate.Release(); }
}).RequireAuthorization("AdminOnly").WithSummary("Reset all transactions and initial credit capacity");

app.Map("/ws", HandleWebSocketAsync);
app.UseServiceModel(serviceBuilder =>
{
    serviceBuilder.AddService<AvailabilitySoapService>();
    serviceBuilder.AddServiceEndpoint<AvailabilitySoapService, IAvailabilitySoap>(
        new BasicHttpBinding(), "/soap/availability");
    serviceBuilder.ConfigureServiceHostBase<AvailabilitySoapService>(host =>
    {
        var metadata = host.Description.Behaviors.Find<ServiceMetadataBehavior>();
        if (metadata is null)
        {
            metadata = new ServiceMetadataBehavior();
            host.Description.Behaviors.Add(metadata);
        }
        metadata.HttpGetEnabled = true;
        if (app.Environment.IsDevelopment())
        {
            var debug = host.Description.Behaviors.Find<ServiceDebugBehavior>();
            if (debug is not null) debug.IncludeExceptionDetailInFaults = true;
        }
    });
});
app.Run();

static string? Validate(CreateRentalRequest request, AssignmentConfig config)
{
    if (string.IsNullOrWhiteSpace(request.ResourceId) || !config.Resources.Any(r => r.Id == request.ResourceId.Trim()))
        return "resourceId must identify one of the configured rental-credit resources.";
    if (string.IsNullOrWhiteSpace(request.EquipmentName) || request.EquipmentName.Length > 100)
        return "equipmentName is required and must not exceed 100 characters.";
    if (string.IsNullOrWhiteSpace(request.Renter) || request.Renter.Length > 100)
        return "renter is required and must not exceed 100 characters.";
    if (request.Quantity <= 0 || request.Quantity > 10000) return "quantity must be from 1 to 10000.";
    if (request.RentalDays < config.BusinessRule.MinimumRentalDays || request.RentalDays > config.BusinessRule.MaximumRentalDays)
        return $"rentalDays must be from {config.BusinessRule.MinimumRentalDays} to {config.BusinessRule.MaximumRentalDays}.";
    return null;
}

static IResult MapGrpcFailure(RpcException ex) => ex.StatusCode switch
{
    StatusCode.NotFound => Results.NotFound(new { error = ex.Status.Detail }),
    StatusCode.InvalidArgument => Results.BadRequest(new { error = ex.Status.Detail }),
    StatusCode.AlreadyExists => Results.Conflict(new { error = ex.Status.Detail }),
    StatusCode.FailedPrecondition => Results.Conflict(new { error = ex.Status.Detail }),
    StatusCode.Unavailable or StatusCode.DeadlineExceeded => Results.Problem(statusCode: 503, title: "Availability service unavailable"),
    _ => Results.Problem(statusCode: 502, title: "Availability service failed")
};

static async Task HandleWebSocketAsync(HttpContext context)
{
    if (context.User.Identity?.IsAuthenticated != true)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "Bearer";
        return;
    }
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    var hub = context.RequestServices.GetRequiredService<SubscriptionHub>();
    var config = context.RequestServices.GetRequiredService<AssignmentConfig>();
    var availability = context.RequestServices.GetRequiredService<Availability.AvailabilityClient>();
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var subscriberId = hub.Add(socket);
    var buffer = new byte[4096];
    try
    {
        while (socket.State == System.Net.WebSockets.WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
        {
            using var payload = new MemoryStream();
            System.Net.WebSockets.ValueWebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
                if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                {
                    if (socket.State == System.Net.WebSockets.WebSocketState.CloseReceived)
                        await socket.CloseOutputAsync(socket.CloseStatus ?? System.Net.WebSockets.WebSocketCloseStatus.NormalClosure,
                            socket.CloseStatusDescription, context.RequestAborted);
                    return;
                }
                payload.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(payload.ToArray());
                var root = json.RootElement;
                var action = root.TryGetProperty("action", out var actionValue) ? actionValue.GetString() : null;
                var resourceId = root.TryGetProperty("resourceId", out var idValue) ? idValue.GetString() : null;
                if (action != "subscribe" || string.IsNullOrWhiteSpace(resourceId) || !config.Resources.Any(r => r.Id == resourceId))
                {
                    await hub.SendDirectAsync(subscriberId, new { type = "error", message = "Send {\"action\":\"subscribe\",\"resourceId\":\"4059-R1\"} for a configured resource." }, context.RequestAborted);
                    continue;
                }
                var available = await availability.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = resourceId }, cancellationToken: context.RequestAborted);
                hub.Subscribe(subscriberId, resourceId);
                await hub.SendDirectAsync(subscriberId, new { type = "subscribed", resourceId, remainingCapacity = available.RemainingCapacity }, context.RequestAborted);
            }
            catch (System.Text.Json.JsonException)
            {
                await hub.SendDirectAsync(subscriberId, new { type = "error", message = "Message must be valid JSON." }, context.RequestAborted);
            }
            catch (RpcException ex)
            {
                await hub.SendDirectAsync(subscriberId, new { type = "error", message = ex.Status.Detail }, context.RequestAborted);
            }
        }
    }
    catch (OperationCanceledException) { }
    catch (System.Net.WebSockets.WebSocketException) { }
    finally { hub.Remove(subscriberId); }
}
