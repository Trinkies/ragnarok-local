namespace Ragnarok.Web.Api;

/// <summary>Settings of the REST API under <c>/api</c>.</summary>
public sealed class ApiOptions
{
    public const string SectionName = "Api";

    /// <summary>
    /// If set, every API request needs the header <c>X-Api-Key</c> with this value. Empty by default:
    /// the ports are bound to 127.0.0.1, so only this machine can call the API. Set it before exposing the port.
    /// </summary>
    public string? Key { get; set; }

    /// <summary>Web origins allowed to call the API from a browser (CORS), e.g. <c>http://localhost:3000</c>.</summary>
    public List<string> AllowedOrigins { get; set; } = [];
}
