using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NBomber.Contracts;
using NBomber.Contracts.Stats;
using NBomber.CSharp;

var scenarioName = args.Length == 0 ? "market_smoke" : args[0];
if (args.Length > 1 || scenarioName is not ("market_smoke" or "market_read" or "queue_publish"))
{
    Console.Error.WriteLine("Choose a scenario: market_smoke, market_read, or queue_publish.");
    return 2;
}

var isQueueTest = scenarioName == "queue_publish";
var baseUrl = Environment.GetEnvironmentVariable("LOAD_TEST_BASE_URL") ??
    (isQueueTest ? "http://localhost:5000" : "http://localhost:5226");
if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme is not ("http" or "https"))
{
    Console.Error.WriteLine("LOAD_TEST_BASE_URL must be an absolute HTTP or HTTPS URL.");
    return 2;
}

using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    BaseAddress = baseUri,
    Timeout = TimeSpan.FromSeconds(10)
};

if (isQueueTest)
{
    var email = Environment.GetEnvironmentVariable("LOAD_TEST_EMAIL");
    var password = Environment.GetEnvironmentVariable("LOAD_TEST_PASSWORD");
    if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
    {
        Console.Error.WriteLine("Set LOAD_TEST_EMAIL and LOAD_TEST_PASSWORD for the queue test account.");
        return 2;
    }

    try
    {
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password });
        login.EnsureSuccessStatusCode();
        var authentication = await login.Content.ReadFromJsonAsync<LoginResponse>();
        if (string.IsNullOrWhiteSpace(authentication?.Token))
        {
            Console.Error.WriteLine("Login response did not contain a token.");
            return 1;
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", authentication.Token);
    }
    catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
    {
        Console.Error.WriteLine("Queue test login failed. Check the Gateway URL and test account credentials.");
        return 1;
    }
}

string[] symbols = ["BTC", "ETH", "SOL", "XRP", "LINK"];
var scenario = scenarioName switch
{
    "market_read" => Scenario.Create(scenarioName, async context =>
        {
            var cancellationToken = context.ScenarioCancellationToken;
            await Step.Run("market_list", context, () => GetMarket(cancellationToken));
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            var symbol = symbols[Random.Shared.Next(symbols.Length)];
            await Step.Run("market_detail", context, async () =>
            {
                using var response = await client.GetAsync($"/api/market/{symbol}", cancellationToken);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    return RecordResponse(response, success: false);
                }

                var coin = await response.Content.ReadFromJsonAsync<CoinResponse>(cancellationToken);
                return RecordResponse(response, coin?.Symbol == symbol);
            });
        })
        .WithLoadSimulations(
            Simulation.RampingConstant(50, TimeSpan.FromSeconds(15)),
            Simulation.RampingConstant(150, TimeSpan.FromMinutes(1)),
            Simulation.RampingConstant(0, TimeSpan.FromSeconds(15))),
    "queue_publish" => Scenario.Create(scenarioName, async context =>
        {
            var cancellationToken = context.ScenarioCancellationToken;
            await Step.Run("wallet_deposit", context, async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/wallet/deposits")
                {
                    Content = JsonContent.Create(new { amount = 100000 })
                };
                request.Headers.Add("Idempotency-Key", $"test-{Guid.NewGuid():N}");
                using var response = await client.SendAsync(request, cancellationToken);
                return RecordWriteResponse(response);
            });

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            var symbol = symbols[Random.Shared.Next(symbols.Length)];
            await Step.Run("market_purchase", context, async () =>
            {
                var amount = Math.Round(0.1 + Random.Shared.NextDouble() * 2, 4);
                var price = 50000 + (context.InvocationNumber - 1) * 10;
                using var response = await client.PostAsJsonAsync($"/api/market/{symbol}", new { amount, price }, cancellationToken);
                return RecordWriteResponse(response);
            });

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        })
        .WithLoadSimulations(
            Simulation.RampingConstant(20, TimeSpan.FromSeconds(15)),
            Simulation.RampingConstant(80, TimeSpan.FromSeconds(45)),
            Simulation.RampingConstant(0, TimeSpan.FromSeconds(20))),
    _ => Scenario.Create(scenarioName, async context =>
        {
            var cancellationToken = context.ScenarioCancellationToken;
            await Step.Run("market_list", context, () => GetMarket(cancellationToken));
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        })
        .WithLoadSimulations(Simulation.KeepConstant(10, TimeSpan.FromSeconds(15)))
};

var runner = NBomberRunner.RegisterScenarios(scenario.WithoutWarmUp().WithRestartIterationOnFail(false))
    .WithTestSuite("CryptoMarket")
    .WithTestName(scenarioName)
    .WithReportFolder(Path.GetFullPath("artifacts/load-tests"))
    .WithReportFormats(ReportFormat.Html, ReportFormat.Csv);

var licenseKey = Environment.GetEnvironmentVariable("NBOMBER_LICENSE_KEY");
if (!string.IsNullOrWhiteSpace(licenseKey))
{
    runner = runner.WithLicense(licenseKey);
}

var stats = runner.Run().ScenarioStats.SingleOrDefault();
if (stats is null || stats.Ok.Request.Count == 0)
{
    return 1;
}

if (scenarioName == "market_smoke")
{
    return stats.Fail.Request.Count == 0 ? 0 : 1;
}

var maxP95 = isQueueTest ? 1500 : 200;
return stats.Ok.Latency.Percent95 < maxP95 && stats.Fail.Request.Percent < 1 ? 0 : 1;

async Task<Response<object>> GetMarket(CancellationToken cancellationToken)
{
    using var response = await client.GetAsync("/api/market", cancellationToken);
    return RecordResponse(response, response.StatusCode == HttpStatusCode.OK);
}

static Response<object> RecordWriteResponse(HttpResponseMessage response) =>
    RecordResponse(response, response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Accepted);

static Response<object> RecordResponse(HttpResponseMessage response, bool success)
{
    var statusCode = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
    return success ? Response.Ok(statusCode: statusCode) : Response.Fail(statusCode: statusCode);
}

record LoginResponse(string Token);
record CoinResponse(string Symbol);
