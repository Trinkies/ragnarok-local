using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Ragnarok.Web.Api;

/// <summary>Rejects API calls without the configured key. Does nothing when no key is configured.</summary>
internal sealed class ApiKeyFilter(IOptions<ApiOptions> options) : IEndpointFilter
{
    public const string HeaderName = "X-Api-Key";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var expected = options.Value.Key;
        if (string.IsNullOrEmpty(expected))
        {
            return await next(context);
        }

        var provided = context.HttpContext.Request.Headers[HeaderName].ToString();
        var match = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected));
        return match
            ? await next(context)
            : TypedResults.Problem($"Missing or wrong {HeaderName} header.", statusCode: StatusCodes.Status401Unauthorized);
    }
}
