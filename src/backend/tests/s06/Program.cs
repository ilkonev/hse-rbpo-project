using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var baseCompose = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../compose.yaml"));
var testCompose = Path.Combine(AppContext.BaseDirectory, "compose.yaml");
var project = $"volt-s06-{Guid.NewGuid():N}";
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
    using var client = new HttpClient
    {
        BaseAddress = new Uri($"http://{address}"),
        Timeout = TimeSpan.FromSeconds(3)
    };
    await WaitForHealthAsync(client);

    const string email = "s06-user@example.test";
    const string register = "/api/auth/register";
    const string login = "/api/auth/login";
    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    var wrongPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    using var invalid = await ExpectAsync(register, HttpStatusCode.BadRequest,
        JsonContent.Create(new { email, password, displayName = "" }));
    using var malformed = await ExpectAsync(register, HttpStatusCode.BadRequest,
        new StringContent("{\"email\":", Encoding.UTF8, "application/json"));
    foreach (var response in new[] { invalid, malformed })
    {
        var message = response.RootElement.GetProperty("message").GetString();
        Assert(response.RootElement.EnumerateObject().Count() == 1
            && message == "Проверьте корректность заполнения полей.",
            "Invalid registration must return only the public validation message");
    }
    Assert(await QueryAsync("SELECT count(*) FROM users") == "0", "Rejected input created a user");
    Console.WriteLine("PASS invalid fields and malformed JSON return HTTP 400 without creating a user");

    using var registration = await ExpectAsync(register, HttpStatusCode.Created,
        JsonContent.Create(new { email, password, displayName = "S06 User" }));
    CheckFields(registration, "token", "email", "displayName");
    Assert(registration.RootElement.GetProperty("email").GetString() == email,
        "Registration returned the wrong email");
    Console.WriteLine("PASS valid registration returns HTTP 201 and a public response");

    var hash = await QueryAsync("SELECT \"PasswordHash\" FROM users");
    Assert(hash.Length > 0 && !hash.Contains(password, StringComparison.Ordinal),
        "Database did not store a password hash");
    Console.WriteLine("PASS PostgreSQL stores a password hash without the plaintext");

    using var rejectedLogin = await ExpectAsync(login, HttpStatusCode.Unauthorized,
        JsonContent.Create(new { email, password = wrongPassword }));
    Console.WriteLine("PASS login with an incorrect password returns HTTP 401");

    using var auth = await ExpectAsync(login, HttpStatusCode.OK, JsonContent.Create(new { email, password }));
    CheckFields(auth, "token", "email", "displayName");
    var token = auth.RootElement.GetProperty("token").GetString();
    using var profile = await ExpectAsync("/api/users/me", HttpStatusCode.OK, token: token);
    CheckFields(profile, "id", "email", "displayName");
    Assert(profile.RootElement.GetProperty("email").GetString() == email,
        "Login returned access to the wrong profile");
    Console.WriteLine("PASS correct password signs in and the token returns the expected profile");

    var logs = await ComposeAsync("logs", "--no-color", "backend", "postgres");
    foreach (var value in new[] { password, wrongPassword, hash })
    {
        Assert(!logs.Contains(value, StringComparison.Ordinal),
            "Container logs contain sensitive authentication data");
    }
    Console.WriteLine("PASS backend and PostgreSQL logs contain neither submitted passwords nor the stored hash");

    async Task<JsonDocument> ExpectAsync(string path, HttpStatusCode expected,
        HttpContent? payload = null, string? token = null)
    {
        using var request = new HttpRequestMessage(payload is null ? HttpMethod.Get : HttpMethod.Post, path)
        {
            Content = payload
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.SendAsync(request);
        Assert(response.StatusCode == expected,
            $"{path}: expected HTTP {(int)expected}, got {(int)response.StatusCode}");
        var body = await response.Content.ReadAsStringAsync();
        Assert(!body.Contains(password, StringComparison.Ordinal)
            && !body.Contains(wrongPassword, StringComparison.Ordinal),
            $"{path}: a submitted password appears in the response");
        return JsonDocument.Parse(body.Length == 0 ? "null" : body);
    }
}

async Task<string> QueryAsync(string sql) => (await ComposeAsync(
    "exec", "-T", "postgres", "psql", "-v", "ON_ERROR_STOP=1",
    "-U", "volt", "-d", "volt", "-Atc", sql)).Trim();

async Task<string> ComposeAsync(params string[] args)
{
    var startInfo = new ProcessStartInfo("docker")
    {
        RedirectStandardOutput = true,
        UseShellExecute = false
    };
    startInfo.Environment["VOLT_S06_JWT_KEY"] = jwtKey;
    startInfo.Environment["VOLT_SECRET_ENCRYPTION_KEY"] = encryptionKey;
    startInfo.Environment["COMPOSE_ANSI"] = "never";
    startInfo.Environment["COMPOSE_PROGRESS"] = "plain";
    // Compose runs with redirected output, so its progress renderer must not use a terminal.
    string[] composeArgs =
    [
        "compose", "--ansi", "never", "--progress", "plain",
        "-p", project, "-f", baseCompose, "-f", testCompose
    ];
    foreach (var arg in composeArgs.Concat(args))
    {
        startInfo.ArgumentList.Add(arg);
    }

    using var process = Process.Start(startInfo)
        ?? throw new InvalidOperationException("Could not start Docker Compose");
    var stdout = process.StandardOutput.ReadToEndAsync();
    await process.WaitForExitAsync();
    var output = await stdout;
    Assert(process.ExitCode == 0, $"Docker Compose {args[0]} exited with code {process.ExitCode}");
    return output;
}

static async Task WaitForHealthAsync(HttpClient client)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    while (!deadline.IsCancellationRequested)
    {
        try
        {
            using var response = await client.GetAsync("/health", deadline.Token);
            if (response.IsSuccessStatusCode)
            {
                return;
            }
        }
        catch (HttpRequestException)
        {
            // The API may still be starting.
        }
        catch (OperationCanceledException) when (!deadline.IsCancellationRequested)
        {
            // A single request can time out before the startup deadline.
        }

        await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token);
    }

    throw new InvalidOperationException("Volt did not become healthy within 60 seconds");
}

static void CheckFields(JsonDocument response, params string[] expected)
{
    var actual = response.RootElement.EnumerateObject().Select(field => field.Name);
    Assert(expected.ToHashSet(StringComparer.Ordinal).SetEquals(actual), "Unexpected response fields");
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
