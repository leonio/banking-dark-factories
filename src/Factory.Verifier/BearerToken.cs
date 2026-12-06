using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Factory.Verifier;

/// <summary>
/// A static bearer token: just enough to show the shape.
/// </summary>
/// <remarks>
/// Agent Framework's A2A hosting does not secure the endpoints it maps; the host has to call
/// <c>RequireAuthorization()</c> on each one. A real fleet would validate short-lived JWTs from its identity provider
/// here instead.
/// </remarks>
public sealed class BearerTokenHandler(
    IOptionsMonitor<BearerTokenHandler.Settings> settings,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<BearerTokenHandler.Settings>(settings, logger, encoder)
{
    /// <summary>
    /// The authentication scheme name.
    /// </summary>
    public const string SchemeName = "Bearer";

    /// <summary>
    /// The handler's settings.
    /// </summary>
    public sealed class Settings : AuthenticationSchemeOptions
    {
        /// <summary>
        /// The token callers must present.
        /// </summary>
        public string Token { get; set; } = "";
    }

    /// <inheritdoc />
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        const string prefix = "Bearer ";
        string header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        // Constant-time comparison, so response timing does not reveal how much of a guessed token was right.
        byte[] presented = Encoding.UTF8.GetBytes(header.AsSpan(prefix.Length).Trim().ToString());
        byte[] expected = Encoding.UTF8.GetBytes(Options.Token);
        if (expected.Length == 0 || !CryptographicOperations.FixedTimeEquals(presented, expected))
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid token."));
        }

        // The name identifier is what claims-based agent isolation scopes A2A tasks and sessions by.
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "factory-line")], SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
