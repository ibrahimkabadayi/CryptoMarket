using System.Globalization;
using NBomber.Contracts;
using NBomber.CSharp;

namespace CryptoMarket.LoadTests;

internal static class LoadTestResponse
{
    internal static Response<object> Record(HttpResponseMessage response, bool success)
    {
        var statusCode = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        return success ? Response.Ok(statusCode: statusCode) : Response.Fail(statusCode: statusCode);
    }
}
