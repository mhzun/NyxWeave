using NyxWeave.Core;

namespace NyxWeave.Agents;

/// <summary>Agent 注册表：按 Id 解析，支持增删。引擎/UI 只依赖 <see cref="IAgentResolver"/>。</summary>
public sealed class AgentRegistry : IAgentResolver
{
    private readonly Dictionary<string, IAgent> _agents = new(StringComparer.OrdinalIgnoreCase);
    public string? DefaultAgentId { get; set; }

    public void Register(IAgent agent) => _agents[agent.Id] = agent;
    public bool Unregister(string id) => _agents.Remove(id);
    public IReadOnlyCollection<string> Ids => _agents.Keys.ToList();

    public IAgent? Resolve(string? agentId)
    {
        if (string.IsNullOrWhiteSpace(agentId)) return DefaultAgentId is null ? null : Resolve(DefaultAgentId);
        return _agents.TryGetValue(agentId, out var a) ? a : null;
    }

    public IReadOnlyList<IAgent> All() => _agents.Values.ToList();

    public async Task<IReadOnlyList<AgentDescriptor>> DescribeAsync(CancellationToken ct = default)
    {
        var list = new List<AgentDescriptor>();
        foreach (var a in _agents.Values)
        {
            AgentProbeResult p;
            try { p = await a.ProbeAsync(ct); }
            catch (Exception ex) { p = AgentProbeResult.Bad("探测异常：" + ex.Message); }
            list.Add(new AgentDescriptor(a.Id, a.DisplayName, p.IsCli ? "cli" : "desktop", p.Available, p.IsCli, p.Detail));
        }
        return list;
    }
}
