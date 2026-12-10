using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

var baseCompose = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../compose.yaml"));
var testCompose = Path.Combine(AppContext.BaseDirectory, "compose.yaml");
var project = $"volt-s07-{Guid.NewGuid():N}";
var jwtKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var encryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

try
{
    await ComposeAsync("up", "--build", "--detach", "backend");
    await VerifyAsync();
}
finally
{
    await ComposeAsync("down", "--volumes");
}

async Task VerifyAsync()
{
    var address = (await ComposeAsync("port", "backend", "8080")).Trim();
    var client = new HttpClient { BaseAddress = new Uri($"http://{address}"), Timeout = TimeSpan.FromSeconds(5) };
    await WaitForHealthAsync(client);
    using (var swaggerUi = await client.GetAsync("/swagger/index.html"))
    {
        Assert(swaggerUi.StatusCode == HttpStatusCode.OK, "Swagger UI is unavailable");
        Assert((await swaggerUi.Content.ReadAsStringAsync()).Contains("Swagger UI", StringComparison.OrdinalIgnoreCase), "Swagger UI page did not render");
    }
    using (var openApiResponse = await client.GetAsync("/swagger/v1/swagger.json"))
    {
        Assert(openApiResponse.StatusCode == HttpStatusCode.OK, "OpenAPI document is unavailable");
        using var openApi = JsonDocument.Parse(await openApiResponse.Content.ReadAsStringAsync());
        var root = openApi.RootElement;
        Assert(root.GetProperty("paths").TryGetProperty("/api/workspaces", out _), "OpenAPI document is missing workspace routes");
        Assert(root.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _), "OpenAPI document is missing JWT Bearer authentication");
        var protectedOperation = root.GetProperty("paths").GetProperty("/api/workspaces").GetProperty("get");
        Assert(protectedOperation.GetProperty("security").EnumerateArray().Any(item => item.TryGetProperty("Bearer", out _)), "Protected route is missing its Bearer requirement");
        var publicOperation = root.GetProperty("paths").GetProperty("/api/auth/register").GetProperty("post");
        Assert(!publicOperation.TryGetProperty("security", out _), "Public registration route must not be documented as requiring authentication");
    }
    Console.WriteLine("PASS Swagger UI and OpenAPI document expose API routes and JWT Bearer authorization");

    using var anonymous = await SendAsync(HttpMethod.Post, "/api/workspaces", new { name = "Denied" }, expected: HttpStatusCode.Unauthorized);
    Console.WriteLine("PASS anonymous workspace access is rejected");

    var owner = await RegisterAsync("owner");
    var reader = await RegisterAsync("reader");
    var outsider = await RegisterAsync("outsider");
    var workspace = await SendAsync(HttpMethod.Post, "/api/workspaces", new { name = "Team vault" }, owner.Token, HttpStatusCode.Created);
    var workspaceId = workspace.RootElement.GetProperty("id").GetGuid();
    var secret = await SendAsync(HttpMethod.Post, $"/api/workspaces/{workspaceId}/secrets",
        new { name = "Deploy token", description = "CI access", value = "s06-test-secret-value" }, owner.Token,
        HttpStatusCode.Created, expectNoStore: true);
    var secretId = secret.RootElement.GetProperty("id").GetGuid();
    var storedValue = await ComposeAsync("exec", "-T", "postgres", "psql", "-v", "ON_ERROR_STOP=1", "-U", "volt", "-d", "volt", "-Atc", "SELECT \"Value\" FROM secrets LIMIT 1");
    Assert(storedValue.StartsWith("voltenc:v1:", StringComparison.Ordinal)
        && !storedValue.Contains("s06-test-secret-value", StringComparison.Ordinal), "PostgreSQL stored the secret value in plaintext");
    Console.WriteLine("PASS PostgreSQL stores the secret encrypted with a key supplied outside the database");
    await ComposeAsync("exec", "-T", "postgres", "psql", "-v", "ON_ERROR_STOP=1", "-U", "volt", "-d", "volt", "-Atc",
        "UPDATE secrets SET \"Value\"='s06-test-secret-value' WHERE \"Id\"=(SELECT \"Id\" FROM secrets LIMIT 1)");
    await ComposeAsync("restart", "backend");
    client.Dispose();
    address = (await ComposeAsync("port", "backend", "8080")).Trim();
    client = new HttpClient { BaseAddress = new Uri($"http://{address}"), Timeout = TimeSpan.FromSeconds(5) };
    await WaitForHealthAsync(client);
    storedValue = await ComposeAsync("exec", "-T", "postgres", "psql", "-v", "ON_ERROR_STOP=1", "-U", "volt", "-d", "volt", "-Atc", "SELECT \"Value\" FROM secrets LIMIT 1");
    Assert(storedValue.StartsWith("voltenc:v1:", StringComparison.Ordinal)
        && !storedValue.Contains("s06-test-secret-value", StringComparison.Ordinal), "Application startup did not encrypt an existing plaintext row");
    var migratedSecret = await SendAsync(HttpMethod.Get, $"/api/secrets/{secretId}", token: owner.Token);
    Assert(migratedSecret.RootElement.GetProperty("value").GetString() == "s06-test-secret-value",
        "Migrating an existing row made its secret unreadable");
    Console.WriteLine("PASS startup migration encrypts an existing plaintext row without changing its API value");
    var outsiderWorkspace = await SendAsync(HttpMethod.Post, "/api/workspaces", new { name = "Other team" }, outsider.Token, HttpStatusCode.Created);
    var outsiderWorkspaceId = outsiderWorkspace.RootElement.GetProperty("id").GetGuid();
    var outsiderSecret = await SendAsync(HttpMethod.Post, $"/api/workspaces/{outsiderWorkspaceId}/secrets",
        new { name = "Private token", description = "", value = "other-workspace-value" }, outsider.Token, HttpStatusCode.Created);
    var outsiderSecretId = outsiderSecret.RootElement.GetProperty("id").GetGuid();
    Console.WriteLine("PASS owner creates a workspace and secret");

    var secretPath = $"/api/secrets/{secretId}";
    var readersPath = $"{secretPath}/readers";
    var secretInput = new { name = "Denied", description = "", value = "synthetic-denied" };
    await SendAsync(HttpMethod.Get, secretPath, expected: HttpStatusCode.Unauthorized);
    await SendAsync(HttpMethod.Post, $"/api/workspaces/{workspaceId}/secrets", secretInput, expected: HttpStatusCode.Unauthorized);
    await SendAsync(HttpMethod.Put, secretPath, secretInput, expected: HttpStatusCode.Unauthorized);
    await SendAsync(HttpMethod.Delete, secretPath, expected: HttpStatusCode.Unauthorized);
    await SendAsync(HttpMethod.Post, readersPath, new { email = reader.Email }, expected: HttpStatusCode.Unauthorized);
    await SendAsync(HttpMethod.Delete, $"{readersPath}/{reader.Id}", expected: HttpStatusCode.Unauthorized);
    var ownerSecretsAfterDenials = await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/secrets", token: owner.Token);
    Assert(ownerSecretsAfterDenials.RootElement.GetArrayLength() == 1, "Anonymous request changed the secret list");
    Console.WriteLine("PASS anonymous secret and grant operations are rejected");

    await SendAsync(HttpMethod.Get, $"/api/secrets/{secretId}", token: reader.Token, expected: HttpStatusCode.NotFound);
    await SendAsync(HttpMethod.Get, $"/api/secrets/{outsiderSecretId}", token: owner.Token, expected: HttpStatusCode.NotFound);
    await SendAsync(HttpMethod.Put, $"/api/secrets/{outsiderSecretId}",
        new { name = "Tampered", description = "", value = "tampered" }, owner.Token, HttpStatusCode.NotFound);
    Console.WriteLine("PASS ungranted reader and unrelated user cannot read the secret");

    var readerGrant = await SendAsync(HttpMethod.Post, $"/api/secrets/{secretId}/readers",
        new { email = reader.Email }, owner.Token, HttpStatusCode.Created);
    Assert(readerGrant.RootElement.GetProperty("userId").GetGuid() == reader.Id, "Grant returned the wrong reader");
    var workspaces = await SendAsync(HttpMethod.Get, "/api/workspaces", token: reader.Token, expected: HttpStatusCode.OK);
    Assert(workspaces.RootElement.EnumerateArray().Any(item => item.GetProperty("id").GetGuid() == workspaceId), "Shared workspace was not listed");
    var auditBeforeList = await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/audit", token: owner.Token, expected: HttpStatusCode.OK);
    var readsBeforeList = auditBeforeList.RootElement.EnumerateArray().Count(item => item.GetProperty("action").GetString() == "secret.read");
    var sharedSecrets = await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/secrets", token: reader.Token, expected: HttpStatusCode.OK);
    Assert(sharedSecrets.RootElement.GetArrayLength() == 1, "Reader cannot list a granted secret");
    Assert(!sharedSecrets.RootElement[0].TryGetProperty("value", out _), "Secret listing exposed the secret value");
    var auditAfterList = await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/audit", token: owner.Token, expected: HttpStatusCode.OK);
    var readsAfterList = auditAfterList.RootElement.EnumerateArray().Count(item => item.GetProperty("action").GetString() == "secret.read");
    Assert(readsAfterList == readsBeforeList, "Listing metadata created a secret.read audit event");
    var read = await SendAsync(HttpMethod.Get, $"/api/secrets/{secretId}", token: reader.Token,
        expected: HttpStatusCode.OK, expectNoStore: true);
    Assert(read.RootElement.GetProperty("value").GetString() == "s06-test-secret-value", "Reader did not get the expected value");
    var auditAfterRead = await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/audit", token: owner.Token, expected: HttpStatusCode.OK);
    Assert(auditAfterRead.RootElement.EnumerateArray().Any(item =>
        item.GetProperty("action").GetString() == "secret.read" && item.GetProperty("actorId").GetGuid() == reader.Id && item.GetProperty("objectId").GetGuid() == secretId),
        "Reading one secret did not create its matching audit event");
    Console.WriteLine("PASS secret listing returns metadata only; detail request returns value and records the actual read");

    await SendAsync(HttpMethod.Put, $"/api/secrets/{secretId}",
        new { name = "Changed", description = "", value = "tampered" }, reader.Token, HttpStatusCode.Forbidden);
    await SendAsync(HttpMethod.Delete, $"/api/secrets/{secretId}", token: reader.Token, expected: HttpStatusCode.Forbidden);
    await SendAsync(HttpMethod.Post, $"/api/secrets/{secretId}/readers",
        new { email = outsider.Email }, reader.Token, HttpStatusCode.Forbidden);
    await SendAsync(HttpMethod.Delete, $"{readersPath}/{reader.Id}", token: reader.Token, expected: HttpStatusCode.Forbidden);
    await SendAsync(HttpMethod.Post, $"/api/workspaces/{workspaceId}/secrets",
        new { name = "Denied", description = "", value = "nope" }, reader.Token, HttpStatusCode.Forbidden);
    var unchanged = await SendAsync(HttpMethod.Get, $"/api/secrets/{secretId}", token: owner.Token, expected: HttpStatusCode.OK);
    Assert(unchanged.RootElement.GetProperty("value").GetString() == "s06-test-secret-value", "Rejected changes altered the secret");
    Console.WriteLine("PASS reader cannot modify, delete, or share; rejected changes preserve state");

    var updated = await SendAsync(HttpMethod.Put, $"/api/secrets/{secretId}",
        new { name = "Deploy token rotated", description = "Updated", value = "rotated-value" }, owner.Token,
        HttpStatusCode.OK, expectNoStore: true);
    Assert(updated.RootElement.GetProperty("value").GetString() == "rotated-value", "Owner update was not saved");
    Console.WriteLine("PASS secret creation, reading and updating responses forbid HTTP caching");
    var readers = await SendAsync(HttpMethod.Get, $"/api/secrets/{secretId}/readers", token: owner.Token, expected: HttpStatusCode.OK);
    Assert(readers.RootElement.GetArrayLength() == 1 && readers.RootElement[0].GetProperty("userId").GetGuid() == reader.Id,
        "Rejected reader operations changed the grant list");
    await SendAsync(HttpMethod.Delete, $"/api/secrets/{secretId}/readers/{reader.Id}", token: owner.Token, expected: HttpStatusCode.NoContent);
    await SendAsync(HttpMethod.Get, $"/api/secrets/{secretId}", token: reader.Token, expected: HttpStatusCode.NotFound);
    Console.WriteLine("PASS owner updates the secret and revocation immediately removes reader access");

    await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/audit", token: reader.Token, expected: HttpStatusCode.Forbidden);
    await SendAsync(HttpMethod.Delete, $"/api/secrets/{secretId}", token: owner.Token, expected: HttpStatusCode.NoContent);
    var empty = await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/secrets", token: owner.Token, expected: HttpStatusCode.OK);
    Assert(empty.RootElement.GetArrayLength() == 0, "Owner deletion did not remove the secret");
    Console.WriteLine("PASS owner deletes a secret");

    var audit = await SendAsync(HttpMethod.Get, $"/api/workspaces/{workspaceId}/audit", token: owner.Token);
    var requiredActions = new[] { "secret.created", "secret.read", "secret.updated", "secret.deleted", "access.granted", "access.revoked" };
    foreach (var action in requiredActions)
    {
        var expectedActor = action == "secret.read" ? reader.Id : owner.Id;
        Assert(audit.RootElement.EnumerateArray().Any(item =>
            item.GetProperty("action").GetString() == action
            && item.GetProperty("objectId").GetGuid() == secretId
            && item.GetProperty("actorId").GetGuid() == expectedActor
            && item.GetProperty("createdAt").TryGetDateTimeOffset(out _)), $"Audit event {action} is missing or incomplete");
    }
    foreach (var value in new[] { "s06-test-secret-value", "rotated-value", "S07-test-password-2026" })
        Assert(!audit.RootElement.GetRawText().Contains(value, StringComparison.Ordinal), "Audit log contains sensitive fixture data");
    Console.WriteLine("PASS owner-only audit records all six actions without fixture secrets or password");
    client.Dispose();

    async Task<(Guid Id, string Email, string Token)> RegisterAsync(string prefix)
    {
        var email = $"{prefix}-{Guid.NewGuid():N}@example.test";
        var result = await SendAsync(HttpMethod.Post, "/api/auth/register",
            new { email, displayName = prefix, password = "S07-test-password-2026" }, expected: HttpStatusCode.Created);
        var token = result.RootElement.GetProperty("token").GetString()!;
        var profile = await SendAsync(HttpMethod.Get, "/api/users/me", token: token);
        return (profile.RootElement.GetProperty("id").GetGuid(), email, token);
    }

    async Task<JsonDocument> SendAsync(HttpMethod method, string path, object? body = null, string? token = null,
        HttpStatusCode expected = HttpStatusCode.OK, bool expectNoStore = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        Assert(response.StatusCode == expected, $"{method} {path}: expected {(int)expected}, got {(int)response.StatusCode}");
        if (expectNoStore)
            Assert(response.Headers.CacheControl?.NoStore == true, $"{method} {path}: missing Cache-Control: no-store");
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text.Length == 0 ? "null" : text);
    }
}

async Task<string> ComposeAsync(params string[] args)
{
    var startInfo = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    startInfo.Environment["VOLT_S07_JWT_KEY"] = jwtKey;
    startInfo.Environment["VOLT_SECRET_ENCRYPTION_KEY"] = encryptionKey;
    startInfo.Environment["COMPOSE_ANSI"] = "never";
    startInfo.Environment["COMPOSE_PROGRESS"] = "plain";
    string[] composeArgs = ["compose", "--ansi", "never", "--progress", "plain", "-p", project, "-f", baseCompose, "-f", testCompose];
    foreach (var arg in composeArgs.Concat(args)) startInfo.ArgumentList.Add(arg);
    using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start Docker Compose");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    var output = await stdout;
    var errors = await stderr;
    Assert(process.ExitCode == 0, $"Docker Compose failed: {errors}");
    return output;
}

static async Task WaitForHealthAsync(HttpClient client)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
    while (!deadline.IsCancellationRequested)
    {
        try
        {
            using var response = await client.GetAsync("/health", deadline.Token);
            if (response.IsSuccessStatusCode) return;
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) when (!deadline.IsCancellationRequested) { }
        try { await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token); }
        catch (OperationCanceledException) { break; }
    }
    throw new InvalidOperationException("Volt did not become healthy within 75 seconds");
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
