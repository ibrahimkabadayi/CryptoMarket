using System.Text.Json;
using Notifications.API.Application.Interfaces;
using StackExchange.Redis;

namespace Notifications.API.Infrastructure.Caching;

public class CacheService(IConnectionMultiplexer connectionMultiplexer) : ICacheService
{
    private readonly IDatabase _db = connectionMultiplexer.GetDatabase();

    public async Task<T?> GetAsync<T>(string key)
    {
        var value = await _db.StringGetAsync(key);

        if (value.HasValue)
        {
            return JsonSerializer.Deserialize<T>(value.ToString());
        }

        return default;
    }

    public async Task RemoveAsync(string key)
    {
        await _db.KeyDeleteAsync(key);
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan? expirationTime = null)
    {
        var json = JsonSerializer.Serialize(value);

        await _db.StringSetAsync(key, json, expirationTime);
    }
}
