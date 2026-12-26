using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NyxWeave.App.Runtime;

namespace NyxWeave.App.Services;

/// <summary>
/// 把内嵌 wwwroot 解压到本地 Web 目录。用「内容指纹」而非程序集版本判定是否需要重解：
/// 只要内嵌资源有任何字节变化，指纹就变，下次启动自动覆盖 —— 彻底避免“改了但没生效”的缓存坑。
/// </summary>
public static class WebAssets
{
    public static string Extract()
    {
        var asm = Assembly.GetExecutingAssembly();
        var marker = Path.Combine(AppPaths.WebDir, ".ver");

        // 收集所有内嵌 wwwroot 资源（名字 + 内容），计算稳定 SHA-256 指纹
        var assets = new List<(string name, byte[] bytes)>();
        foreach (var res in asm.GetManifestResourceNames())
        {
            if (!res.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase)) continue;
            using var st = asm.GetManifestResourceStream(res);
            if (st is null) continue;
            using var ms = new MemoryStream();
            st.CopyTo(ms);
            assets.Add((res, ms.ToArray()));
        }

        string fingerprint;
        using (var sha = SHA256.Create())
        {
            var sb = new StringBuilder();
            foreach (var (name, bytes) in assets.OrderBy(a => a.name, StringComparer.Ordinal))
            {
                sb.Append(name).Append(':').Append(bytes.Length).Append(':');
                sb.Append(Convert.ToBase64String(sha.ComputeHash(bytes)));
                sb.Append('|');
            }
            fingerprint = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
        }

        try
        {
            if (assets.Count > 0 && File.Exists(marker) && File.ReadAllText(marker).Trim() == fingerprint
                && Directory.EnumerateFiles(AppPaths.WebDir).Any())
                return AppPaths.WebDir; // 内容一致，跳过
        }
        catch { }

        foreach (var (res, bytes) in assets)
        {
            var rel = res["wwwroot/".Length..];
            var target = Path.Combine(AppPaths.WebDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, bytes);
        }

        try { File.WriteAllText(marker, fingerprint); } catch { }
        AppLog.Info("前端资源已解压/更新（指纹 " + fingerprint[..12] + "）→ " + AppPaths.WebDir);
        return AppPaths.WebDir;
    }
}
