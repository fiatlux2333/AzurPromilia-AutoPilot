using System.Text.Json;
using Apap.Core;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CommunityApprovalChecks()
    {
        var item = new CommunityItem("demo.plan", "1.0.0", "Demo", "A", "D", new string('a', 64),
            new string('b', 64), ["workflow.add", "task.patrol"], "1.0.0");
        var legacy = new CommunityInstall("local", item, true);
        var row = legacy.Select(true);
        Check(row.Generation is { Length: 32 } && row.Select(true) == row, "upgrade once and preserve generation");
        var (first, binding) = CommunityApproval.Issue([], row, "", "walk", "A");
        var approval = first.Single();
        Check(binding.Grant.Length == 32 && binding.Grant.All(char.IsAsciiHexDigitLower) &&
            approval.Matches(row) && !approval.Matches(legacy), "bind only generated installation");
        Check(!approval.Matches(row with { Source = "hub" }) &&
            !approval.Matches(row with { Item = item with { Version = "1.0.1" } }) &&
            !approval.Matches(row with { Item = item with { Digest = new string('c', 64) } }),
            "same ID cannot cross source, version or digest");
        var persisted = JsonSerializer.SerializeToElement(first, JsonFile.Options);
        Check(persisted.Deserialize<CommunityApproval[]>(JsonFile.Options)!.Single() == approval,
            "approval survives JSON round trip");
        var disabled = row.Select(false);
        Check(!approval.Matches(disabled) && !approval.Matches(disabled.Select(true)), "no grant resurrection");
        var (again, reused) = CommunityApproval.Issue(first, row.Select(true), "", "walk", "A");
        Check(again == first && reused == binding, "same approval needs no write");
        var (other, second) = CommunityApproval.Issue(first, row, "", "other", null);
        var (profiles, japanese) = CommunityApproval.Issue(other, row, "ja-JP", "walk", "A");
        Check(profiles.Length == 3 && japanese.Grant != binding.Grant, "separate game profiles");
        var (changed, replacement) = CommunityApproval.Issue(profiles, row, "", "walk", "B");
        Check(changed.Length == 3 && replacement.Grant != binding.Grant &&
            changed.Select(a => a.Binding).ToHashSet().SetEquals([replacement, second, japanese]),
            "route change replaces only affected grant");

        var full = first;
        for (int i = 1; i < 256; i++)
            full = CommunityApproval.Issue(full, row with { Item = item with { Id = $"demo.plan{i}" } },
                "", "walk", "A").Approvals;
        Check(CommunityApproval.Issue(full, row, "", "walk", "A").Binding == binding, "reuse at limit");
        bool limited = false;
        try { CommunityApproval.Issue(full, row, "", "extra", null); }
        catch (DataError e) when (e.Key == "community.approvalLimit") { limited = true; }
        Check(limited, "bound approvals without evicting active grants");
    }
}
