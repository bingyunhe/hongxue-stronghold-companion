namespace HongxueCompanion.Core.Models;

public sealed record CodexTactic(string Id, string Name, string Desc, string Category,
    bool IsTeamShared, string[] Covenants, string AidCovenant, string IconPath, string Summary)
{
    public string Effect => IsTeamShared
        ? Desc[..Desc.IndexOf("若存在其他队友", StringComparison.Ordinal)].TrimEnd('，', '；')
        : Desc;
}
