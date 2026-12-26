using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NyxWeave.Core;

/// <summary>全局统一的 JSON 约定（枚举以数字序列化，字段 camelCase，容忍注释与尾逗号，不转义非 ASCII）。</summary>
public static class NyxJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    /// <summary>
    /// UI 桥用：枚举既接受字符串名（前端传 "Pending"）也接受数字。
    /// JsonStringEnumConverter 默认 AllowIntegerValues=true，故两种输入都能解析。
    /// </summary>
    public static readonly JsonSerializerOptions Ui = new(Options)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}

public static class IdGen
{
    public static string New() => Guid.NewGuid().ToString("N");

    /// <summary>短文本内容哈希（稳定、跨进程），用于剪贴板去重。</summary>
    public static string Hash(string text)
    {
        // FNV-1a 64，足够去重且无额外依赖
        ulong hash = 14695981039346656037UL;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        return hash.ToString("x16");
    }
}
