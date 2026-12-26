using System.Text;
using System.Text.Json;

namespace NyxWeave.Core;

/// <summary>
/// 配置持久化：普通设置存 appsettings.json（明文，便于查看），敏感设置经 <see cref="ISecretProtector"/> 加密另存。
/// 全走文件 IO，OS 无关，可被完整单测；App 注入 DPAPI 版保护器。
/// </summary>
public sealed class SettingsStore
{
    private readonly string _dir;
    private readonly ISecretProtector _protector;
    private readonly string _settingsPath;
    private readonly string _secretsPath;

    public SettingsStore(string dir, ISecretProtector protector)
    {
        _dir = dir;
        _protector = protector;
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "appsettings.json");
        _secretsPath = Path.Combine(dir, "secure.bin");
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var s = JsonSerializer.Deserialize<AppSettings>(json, NyxJson.Options);
                if (s is not null) return s;
            }
        }
        catch { /* 损坏则回退默认，保证不崩溃 */ }
        return new AppSettings();
    }

    public void SaveSettings(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        File.WriteAllText(_settingsPath, json, new UTF8Encoding(false));
    }

    public SecureSettings LoadSecrets()
    {
        try
        {
            if (File.Exists(_secretsPath))
            {
                var blob = File.ReadAllText(_secretsPath);
                if (string.IsNullOrWhiteSpace(blob)) return new SecureSettings();
                var plain = _protector.Unprotect(blob);
                return JsonSerializer.Deserialize<SecureSettings>(plain, NyxJson.Options) ?? new SecureSettings();
            }
        }
        catch { /* 解密失败（换机器/损坏）→ 空，绝不崩 */ }
        return new SecureSettings();
    }

    public void SaveSecrets(SecureSettings secrets)
    {
        var plain = JsonSerializer.Serialize(secrets, NyxJson.Options);
        var blob = _protector.Protect(plain);
        File.WriteAllText(_secretsPath, blob, new UTF8Encoding(false));
    }
}

/// <summary>明文保护器：仅用于不支持 DPAPI 的环境与测试（生产用 DPAPI）。切勿用于保存真实密钥的发布版。</summary>
public sealed class PlainSecretProtector : ISecretProtector
{
    public bool IsAvailable => true;
    public string Protect(string plaintext) => "plain:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));
    public string Unprotect(string ciphertext) =>
        ciphertext.StartsWith("plain:") ? Encoding.UTF8.GetString(Convert.FromBase64String(ciphertext[6..])) : ciphertext;
}
