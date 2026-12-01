using System.Net;
using System.Net.Http.Json;
using NBomber.Contracts;
using NBomber.CSharp;

namespace CryptoMarket.LoadTests.Market;

internal static class MarketScenarios
{
    private static readonly string[] Symbols = ["BTC", "ETH", "SOL", "XRP", "LINK"];

    internal static ScenarioProps CreateSmoke(HttpClient client) =>
        Scenario.Create("market_smoke", async context =>
        {
            var cancellationToken = context.ScenarioCancellationToken;
            await Step.Run("market_list", context, () => GetMarketAsync(client, cancellationToken));
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        })
        .WithLoadSimulations(Simulation.KeepConstant(10, TimeSpan.FromSeconds(15)));

    internal static ScenarioProps CreateRead(HttpClient client) =>
        Scenario.Create("market_read", async context =>
        {
            var cancellationToken = context.ScenarioCancellationToken;
            await Step.Run("market_list", context, () => GetMarketAsync(client, cancellationToken));
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            var symbol = Symbols[Random.Shared.Next(Symbols.Length)];
            await Step.Run("market_detail", context, async () =>
            {
                using var response = await client.GetAsync($"/api/market/{symbol}", cancellationToken);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    return LoadTestResponse.Record(response, success: false);
                }

                var coin = await response.Content.ReadFromJsonAsync<CoinResponse>(cancellationToken);
                return LoadTestResponse.Record(response, coin?.Symbol == symbol);
            });
        })
        .WithLoadSimulations(
            Simulation.RampingConstant(50, TimeSpan.FromSeconds(15)),
            Simulation.RampingConstant(150, TimeSpan.FromMinutes(1)),
            Simulation.RampingConstant(0, TimeSpan.FromSeconds(15)));

    private static async Task<Response<object>> GetMarketAsync(HttpClient client, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync("/api/market", cancellationToken);
        return LoadTestResponse.Record(response, response.StatusCode == HttpStatusCode.OK);
    }

    private sealed record CoinResponse(string Symbol);
}
