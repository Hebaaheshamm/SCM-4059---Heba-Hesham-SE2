using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Grpc.Net.Client;
using Scm4059.Contracts;

AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);
var baseUrl = Environment.GetEnvironmentVariable("TEST_BASE_URL") ?? "http://127.0.0.1:5001";
var mode = args.FirstOrDefault() ?? "integration";
var key = Environment.GetEnvironmentVariable("Jwt__SigningKey")
    ?? throw new InvalidOperationException("Set Jwt__SigningKey before running tests.");
var issuer = Environment.GetEnvironmentVariable("Jwt__Issuer") ?? "scm-4059.local";
var audience = Environment.GetEnvironmentVariable("Jwt__Audience") ?? "scm-4059-rental-api";
var userToken = CreateToken(key, issuer, audience, "demo-user", "user");
var adminToken = CreateToken(key, issuer, audience, "demo-admin", "admin");
var client = new HttpClient { BaseAddress = new Uri(baseUrl) };
var grpcAddress = Environment.GetEnvironmentVariable("TEST_GRPC_URL") ?? "http://127.0.0.1:5002";
using var channel = GrpcChannel.ForAddress(grpcAddress);
var grpc = new Availability.AvailabilityClient(channel);

if (mode == "failure")
{
    await RunFailureMode();
    return;
}

await RunIntegration();

async Task RunIntegration()
{
    var noToken = await client.GetAsync("/api/transactions");
    Expect(noToken.StatusCode == HttpStatusCode.Unauthorized, "REST rejects a missing token");
    using var openApiJson = await client.GetAsync("/openapi/v1.json");
    Expect(openApiJson.IsSuccessStatusCode, "runtime OpenAPI document is available");
    using var openApiYaml = await client.GetAsync("/openapi.yaml");
    Expect(openApiYaml.IsSuccessStatusCode && (await openApiYaml.Content.ReadAsStringAsync()).Contains("validRental", StringComparison.Ordinal), "OpenAPI example document is available");
    var invalid = new HttpRequestMessage(HttpMethod.Get, "/api/transactions") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", "invalid.token.value") } };
    Expect((await client.SendAsync(invalid)).StatusCode == HttpStatusCode.Unauthorized, "REST rejects an invalid signature");
    using var wrongIssuer = Authorized(HttpMethod.Get, "/api/transactions", CreateToken(key, "wrong-issuer", audience, "user", "user"));
    Expect((await client.SendAsync(wrongIssuer)).StatusCode == HttpStatusCode.Unauthorized, "REST validates JWT issuer");
    using var expired = Authorized(HttpMethod.Get, "/api/transactions", CreateToken(key, issuer, audience, "user", "user", expired: true));
    Expect((await client.SendAsync(expired)).StatusCode == HttpStatusCode.Unauthorized, "REST validates JWT expiry");
    using var wrongAudience = Authorized(HttpMethod.Get, "/api/transactions", CreateToken(key, issuer, "wrong-audience", "user", "user"));
    Expect((await client.SendAsync(wrongAudience)).StatusCode == HttpStatusCode.Unauthorized, "REST validates JWT audience");
    Expect((await client.GetAsync("/ws")).StatusCode == HttpStatusCode.Unauthorized, "WebSocket handshake rejects a missing token");
    using var invalidWsToken = Authorized(HttpMethod.Get, "/ws", "invalid.token.value");
    Expect((await client.SendAsync(invalidWsToken)).StatusCode == HttpStatusCode.Unauthorized, "WebSocket handshake rejects an invalid token");

    var start = await grpc.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = "4059-R1" });
    Expect(start.RemainingCapacity == 4079, "initial R1 capacity is 4079");
    Expect((await PostRental(userToken, new { resourceId = "4059-R1", equipmentName = "Camera kit", renter = "demo-user", quantity = 1, rentalDays = 5 })).StatusCode == HttpStatusCode.BadRequest, "rental-days upper boundary rejects 5");

    using var create = await PostRental(userToken, new { resourceId = "4059-R1", equipmentName = "Camera kit", renter = "demo-user", quantity = 1, rentalDays = 2 });
    Expect(create.StatusCode == HttpStatusCode.Created, "REST creates a rental and reserves credits");
    using var createdJson = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
    var id = createdJson.RootElement.GetProperty("id").GetString()!;
    Expect(createdJson.RootElement.GetProperty("credits").GetInt32() == 2, "credit rule equals quantity × days");
    using (var getById = Authorized(HttpMethod.Get, $"/api/transactions/{id}", userToken))
        Expect((await client.SendAsync(getById)).StatusCode == HttpStatusCode.OK, "REST reads transaction by ID");
    Expect((await ReadRemainingBySoap("4059-R1")) == 4077, "SOAP availability reflects a REST-created rental");
    Expect((await SoapFaultFor("not-a-resource")).Contains("Fault", StringComparison.OrdinalIgnoreCase), "SOAP returns a Fault for an invalid resource ID");

    var beforeRejected = (await grpc.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = "4059-R1" })).RemainingCapacity;
    using var tooLarge = await PostRental(userToken, new { resourceId = "4059-R1", equipmentName = "Crane", renter = "demo-user", quantity = 2000, rentalDays = 4 });
    Expect(tooLarge.StatusCode == HttpStatusCode.Conflict, "insufficient capacity is rejected");
    Expect((await grpc.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = "4059-R1" })).RemainingCapacity == beforeRejected, "rejected insufficient-capacity request leaves state unchanged");

    using var deniedPut = Authorized(HttpMethod.Put, $"/api/transactions/{id}", userToken);
    deniedPut.Content = JsonContent.Create(new { resourceId = "4059-R1", equipmentName = "Camera kit", renter = "demo-user", quantity = 2, rentalDays = 2 });
    Expect((await client.SendAsync(deniedPut)).StatusCode == HttpStatusCode.Forbidden, "valid non-admin token cannot update");
    using var deniedDelete = Authorized(HttpMethod.Delete, $"/api/transactions/{id}", userToken);
    Expect((await client.SendAsync(deniedDelete)).StatusCode == HttpStatusCode.Forbidden, "valid non-admin token cannot delete");

    using var update = Authorized(HttpMethod.Put, $"/api/transactions/{id}", adminToken);
    update.Content = JsonContent.Create(new { resourceId = "4059-R1", equipmentName = "Camera kit", renter = "demo-user", quantity = 2, rentalDays = 2 });
    using var updatedResponse = await client.SendAsync(update);
    Expect(updatedResponse.StatusCode == HttpStatusCode.OK, $"administrator updates a rental through REST: {updatedResponse.StatusCode} {await updatedResponse.Content.ReadAsStringAsync()}");
    Expect((await grpc.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = "4059-R1" })).RemainingCapacity == 4075, "update adjusts reserved credits");
    using var cancel = Authorized(HttpMethod.Delete, $"/api/transactions/{id}", adminToken);
    Expect((await client.SendAsync(cancel)).StatusCode == HttpStatusCode.NoContent, "administrator cancels and releases a rental");
    using var doubleCancel = Authorized(HttpMethod.Delete, $"/api/transactions/{id}", adminToken);
    Expect((await client.SendAsync(doubleCancel)).StatusCode == HttpStatusCode.Conflict, "duplicate release is rejected");
    Expect((await grpc.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = "4059-R1" })).RemainingCapacity == 4079, "cancel and rejected duplicate release preserve capacity");
    using (var getCancelled = Authorized(HttpMethod.Get, $"/api/transactions/{id}", userToken))
        Expect((await client.SendAsync(getCancelled)).StatusCode == HttpStatusCode.OK, "cancelled transaction remains readable");

    await TestWebSocketNotifications();
    var wsdl = await client.GetAsync("/soap/availability?wsdl");
    Expect(wsdl.IsSuccessStatusCode && (await wsdl.Content.ReadAsStringAsync()).Contains("definitions", StringComparison.OrdinalIgnoreCase), "SOAP WSDL is available");
    using var reset = Authorized(HttpMethod.Post, "/api/admin/reset", adminToken);
    Expect((await client.SendAsync(reset)).StatusCode == HttpStatusCode.OK, "administrator can reset initial state");
    Expect((await grpc.GetAvailabilityAsync(new AvailabilityRequest { ResourceId = "4059-R3" })).RemainingCapacity == 4089, "reset restores all personalised seed capacity");
    Console.WriteLine("RESULT: all integration checks passed");
}

async Task TestWebSocketNotifications()
{
    using var socket = new ClientWebSocket();
    socket.Options.SetRequestHeader("Authorization", $"Bearer {userToken}");
    var wsUri = new UriBuilder(baseUrl) { Scheme = "ws", Path = "/ws" }.Uri;
    await socket.ConnectAsync(wsUri, CancellationToken.None);
    await SendWs(socket, new { action = "subscribe", resourceId = "not-a-resource" });
    using var badSubscription = JsonDocument.Parse(await ReceiveWs(socket));
    Expect(badSubscription.RootElement.GetProperty("type").GetString() == "error", "WebSocket reports an invalid resource subscription");
    await SendWs(socket, new { action = "subscribe", resourceId = "4059-R2" });
    using var ack = JsonDocument.Parse(await ReceiveWs(socket));
    Expect(ack.RootElement.GetProperty("type").GetString() == "subscribed", "WebSocket acknowledges a valid subscription");

    using var create = await PostRental(userToken, new { resourceId = "4059-R2", equipmentName = "Tripod", renter = "demo-user", quantity = 1, rentalDays = 1 });
    Expect(create.StatusCode == HttpStatusCode.Created, "WebSocket test rental is created");
    using var created = JsonDocument.Parse(await ReceiveWs(socket));
    var transactionId = created.RootElement.GetProperty("transactionId").GetString()!;
    Expect(created.RootElement.GetProperty("eventType").GetString() == "created" && created.RootElement.GetProperty("resourceId").GetString() == "4059-R2", "WebSocket delivers created event on the subscribed connection");

    using var update = Authorized(HttpMethod.Put, $"/api/transactions/{transactionId}", adminToken);
    update.Content = JsonContent.Create(new { resourceId = "4059-R2", equipmentName = "Tripod", renter = "demo-user", quantity = 1, rentalDays = 2 });
    Expect((await client.SendAsync(update)).StatusCode == HttpStatusCode.OK, "WebSocket test rental is updated");
    using var updated = JsonDocument.Parse(await ReceiveWs(socket));
    Expect(updated.RootElement.GetProperty("eventType").GetString() == "updated", "WebSocket delivers updated event");

    using var cancel = Authorized(HttpMethod.Delete, $"/api/transactions/{transactionId}", adminToken);
    Expect((await client.SendAsync(cancel)).StatusCode == HttpStatusCode.NoContent, "WebSocket test rental is cancelled");
    using var cancelled = JsonDocument.Parse(await ReceiveWs(socket));
    Expect(cancelled.RootElement.GetProperty("eventType").GetString() == "cancelled", "WebSocket delivers cancellation event");
    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "test complete", CancellationToken.None);
}

async Task RunFailureMode()
{
    using var listRequest = Authorized(HttpMethod.Get, "/api/transactions", userToken);
    var initial = await client.SendAsync(listRequest);
    Expect(initial.IsSuccessStatusCode, "failure-mode service starts with an empty transaction set");
    using var pre = JsonDocument.Parse(await initial.Content.ReadAsStringAsync());
    Expect(pre.RootElement.GetArrayLength() == 0, "failure-mode transaction store is empty before gRPC failure");
    using var failed = await PostRental(userToken, new { resourceId = "4059-R1", equipmentName = "Camera", renter = "demo-user", quantity = 1, rentalDays = 1 });
    Expect(failed.StatusCode == HttpStatusCode.ServiceUnavailable, "REST does not report success when gRPC is unreachable");
    using var afterRequest = Authorized(HttpMethod.Get, "/api/transactions", userToken);
    using var after = await client.SendAsync(afterRequest);
    using var afterJson = JsonDocument.Parse(await after.Content.ReadAsStringAsync());
    Expect(afterJson.RootElement.GetArrayLength() == 0, "failed gRPC reservation leaves transaction state unchanged");
    Console.WriteLine("RESULT: all gRPC-failure checks passed");
}

async Task<HttpResponseMessage> PostRental(string token, object body)
{
    using var request = Authorized(HttpMethod.Post, "/api/transactions", token);
    request.Content = JsonContent.Create(body);
    return await client.SendAsync(request);
}

async Task<int> ReadRemainingBySoap(string resourceId)
{
    using var response = await client.PostAsync("/soap/availability", SoapContent(resourceId));
    var responseText = await response.Content.ReadAsStringAsync();
    Expect(response.IsSuccessStatusCode, $"SOAP availability request succeeds: {response.StatusCode} {responseText}");
    var xml = XDocument.Parse(responseText);
    return int.Parse(xml.Descendants().First(x => x.Name.LocalName == "RemainingCapacity").Value);
}

async Task<string> SoapFaultFor(string resourceId)
{
    using var response = await client.PostAsync("/soap/availability", SoapContent(resourceId));
    return await response.Content.ReadAsStringAsync();
}

static StringContent SoapContent(string resourceId)
{
    var body = $"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" xmlns:t=\"urn:scm:4059:equipment\"><s:Header/><s:Body><t:GetAvailability><t:resourceId>{System.Security.SecurityElement.Escape(resourceId)}</t:resourceId></t:GetAvailability></s:Body></s:Envelope>";
    var content = new StringContent(body, Encoding.UTF8, "text/xml");
    content.Headers.Add("SOAPAction", "\"urn:scm:4059:equipment/IAvailabilitySoap/GetAvailability\"");
    return content;
}

static HttpRequestMessage Authorized(HttpMethod method, string path, string token)
{
    var request = new HttpRequestMessage(method, path);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    return request;
}

static async Task SendWs(ClientWebSocket socket, object value)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
    await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
}

static async Task<string> ReceiveWs(ClientWebSocket socket)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var buffer = new byte[4096];
    using var output = new MemoryStream();
    ValueWebSocketReceiveResult result;
    do
    {
        result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
        output.Write(buffer, 0, result.Count);
    } while (!result.EndOfMessage);
    return Encoding.UTF8.GetString(output.ToArray());
}

static string CreateToken(string key, string issuer, string audience, string subject, string role, bool expired = false)
{
    var now = DateTimeOffset.UtcNow;
    var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
    var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new
    {
        sub = subject,
        role,
        iss = issuer,
        aud = audience,
        nbf = now.AddMinutes(-1).ToUnixTimeSeconds(),
        exp = (expired ? now.AddMinutes(-5) : now.AddHours(1)).ToUnixTimeSeconds()
    }));
    var signingInput = $"{header}.{payload}";
    var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.ASCII.GetBytes(signingInput));
    return $"{signingInput}.{Base64Url(signature)}";
}

static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

static void Expect(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException($"FAIL: {label}");
    Console.WriteLine($"PASS: {label}");
}
