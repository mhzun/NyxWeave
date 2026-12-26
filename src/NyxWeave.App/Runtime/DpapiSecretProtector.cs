using System.Security.Cryptography;
using System.Text;
using NyxWeave.Core;

namespace NyxWeave.App.Runtime;

/// <summary>基于 Windows DPAPI（当前用户域）的密钥保护器。密文只能在同一用户下解密。</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    // 附加熵，防止同机器其他进程轻易解密（非强防护，仅多一道）。
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NyxWeave.sec.v1");

    public bool IsAvailable => OperatingSystem.IsWindows();

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return plaintext;
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext), Entropy, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(bytes);
    }

    public string Unprotect(string ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext)) return ciphertext;
        if (!ciphertext.StartsWith("dpapi:")) return ciphertext; // 兼容旧明文
        var raw = Convert.FromBase64String(ciphertext[6..]);
        var plain = ProtectedData.Unprotect(raw, Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plain);
    }
}
