using System.Security.Cryptography;
using System.Text;

namespace Desk.Core;

public static class Sha256Hex
{
    public static string OfText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
