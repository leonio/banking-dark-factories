using System.Security.Cryptography;
using System.Text;

namespace Factory.Line;

/// <summary>
/// The product as people see it: a hash, never the content.
/// </summary>
/// <remarks>
/// In a dark factory nobody reads what the line makes; the tests decide. The control room shows a profile only by its
/// hash. The content is still in <c>factory.db</c>, the release folder and (with content capture on) the traces, for
/// engineers diagnosing the factory itself, never for fixing a profile by hand.
/// </remarks>
public static class Product
{
    /// <summary>
    /// A short, stable name for a profile: <c>sha256:</c> and the first 12 hex digits.
    /// </summary>
    public static string Hash(string profile) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(profile)))[..12];
}
