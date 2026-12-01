using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NBomber.Contracts;
using NBomber.CSharp;

namespace CryptoMarket.LoadTests.Portfolio;

internal static class QueuePublishScenario
{
    private static readonly string[] Symbols = ["BTC", "ETH", "SOL", "XRP", "LINK"];

    internal static async Task<int> AuthenticateAsync(HttpClient client)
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
            return 0;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            Console.Error.WriteLine("Queue test login failed. Check the Gateway URL and test account credentials.");
            return 1;
        }
    }

    internal static ScenarioProps Create(HttpClient client) =>
        Scenario.Create("queue_publish", async context =>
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
            var symbol = Symbols[Random.Shared.Next(Symbols.Length)];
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
            Simulation.RampingConstant(0, TimeSpan.FromSeconds(20)));

    private static Response<object> RecordWriteResponse(HttpResponseMessage response) =>
        LoadTestResponse.Record(response, response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Accepted);

    private sealed record LoginResponse(string Token);
}
