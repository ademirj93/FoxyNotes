using System.Security.Cryptography;
using System.Text;

namespace FoxyNotes.Domain.Common;

public static class DomainHashing
{
    public static string ComputeSha256(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }
}
