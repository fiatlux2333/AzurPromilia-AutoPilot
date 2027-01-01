using Apap.Games.AzurPromilia;

namespace Apap.Desktop;

internal sealed partial class Workbench
{
    private CommunityShelf PlanShelf()
    {
        string root = ProfileFile(_root, IsJapanese, "community-v1");
        CheckToolDirectory(root);
        return new CommunityShelf(root);
    }

    private Job AuthorizeCommunityPlan(CommunityInstall row, CommunityProgram program, string plan)
    {
        var (job, routeKey) = CommunityPlanTarget(program, plan);
        var binding = PlanShelf().Authorize(row, ProgressProfile, plan, routeKey);
        return job with { Community = binding };
    }

    private (Job Job, string? RouteKey) CommunityPlanTarget(CommunityProgram program, string plan)
    {
        var node = (program.Plans ?? []).FirstOrDefault(p => ReadString(p, "id") == plan);
        if (node.ValueKind != JsonValueKind.Object) throw new DataError("community.expired");
        string op = ReadString(node, "op");
        if (!program.Capabilities.Contains("workflow.add") || !program.Capabilities.Contains(op))
            throw new DataError("community.permission");
        if (op is "task.daily" or "task.mail")
            return (new Job("rewards", Category: op == "task.daily" ? "daily" : "mail"), null);
        if (op == "task.home")
        {
            string module = ReadString(node, "module");
            bool revisit = node.GetProperty("revisit").GetBoolean();
            if (module is not ("mill" or "hatch") || revisit && !program.Capabilities.Contains("home.revisit"))
                throw new DataError("community.permission");
            int recipe = module == "mill" ? node.GetProperty("recipe").GetInt32() : 0;
            int quantity = module == "mill" ? node.GetProperty("quantity").GetInt32() : 1;
            static ProductionOrder[] EmptyOrders() => Enumerable.Repeat(new ProductionOrder(-1, 0), 12).ToArray();
            var home = new HomeOptions([module], false, false, EmptyOrders(), EmptyOrders(), EmptyOrders(),
                EmptyOrders(), revisit ? [module] : []);
            return (new Job("home", Recipes: [recipe], Quantity: quantity, Home: home), null);
        }
        if (op != "task.patrol") throw new DataError("community.permission");

        string id = ReadString(node, "routeId");
        string map = ReadString(node, "mapId");
        // The route ID alone does not establish where the loaded line came from.
        if (!_library.Routes().Any(r => r.Id == id && r.Source == RouteSource.Builtin && r.MapId == map))
            throw new DataError("community.expired");
        var route = _library.Get(id);
        if (!RoutePurpose.Accepts(route, "patrol")) throw new DataError("route.purpose");
        var assets = _library.AssetsFor(map);
        if (assets.MapPath == null) throw new DataError("atlas.required");
        route = route.Checked(assets.Atlas);
        if (route.PreviewReason(() => (assets.Atlas.Version, assets.Terrain)) is { } reason)
            throw new DataError(reason);
        return (new Job("patrol", id), route.ContentKey());
    }

    private Job ReadCommunityTarget(CommunityShelf shelf, CommunityBinding binding, bool visit)
    {
        var (row, routeKey) = shelf.ApprovalFor(binding, ProgressProfile);
        var (item, program) = InspectCommunity(shelf.Read(row), row.Source == "hub");
        VerifyCommunity(item, row.Item);
        // Restore runs before the route library is initialized.
        if (visit && !(program.Plans ?? []).Any(p => ReadString(p, "id") == binding.Plan &&
            ReadString(p, "op") == "task.home")) throw new DataError("community.expired");
        var (native, key) = CommunityPlanTarget(program, binding.Plan);
        if (key != routeKey) throw new DataError("community.expired");
        return native with { Community = binding };
    }

    private Job VerifyCommunityPlan(Job job)
    {
        if (job.Community is not { } binding) return job;
        try
        {
            return CheckCommunityJob(job, ReadCommunityTarget(PlanShelf(), binding, job.Building > 0));
        }
        catch (Exception e) when (job.Building > 0 && VisitReadFailure(e))
        {
            throw new DataError("community.expired", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException ||
            e is DataError { Key: "pack.missing" or "community.disabled" or "community.digest" })
        {
            throw new DataError("community.expired", e);
        }
    }

    private static Job CheckCommunityJob(Job job, Job expected)
    {
        // Compare every wire field, including nested arrays. Engine metadata is JsonIgnored.
        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(job, JsonFile.Options),
                JsonSerializer.SerializeToElement(expected, JsonFile.Options)))
            throw new DataError("community.expired");
        if (job.Building > 0)
        {
            if (expected.Home is not { Modules: [var module] } home || !home.Repeats(module))
                throw new DataError("community.expired");
            return job;
        }
        return expected with { Plan = job.Plan, StartError = job.StartError, ReadsJournal = job.ReadsJournal };
    }

    private static bool VisitReadFailure(Exception e) =>
        e is DataError or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or NullReferenceException;

    // A missing index looks like an empty shelf to first-time installers. For a saved
    // visit it means we cannot establish revocation. Keep it pending and fail closed.
    private HomeVisit[] CheckVisitApprovals(HomeVisit[] visits, CommunityShelf? shelf, bool restore,
        HashSet<CommunityBinding> deferred)
    {
        if (!visits.Any(v => v.Job.Community != null)) return visits;
        if (shelf == null)
        {
            try
            {
                string root = ProfileFile(_root, IsJapanese, "community-v1");
                if (File.Exists(Path.Combine(root, "index.json"))) shelf = PlanShelf();
            }
            catch (Exception e) when (VisitReadFailure(e)) { shelf = null; }
        }
        var targets = new Dictionary<CommunityBinding, Job>();
        var kept = HomeAlarm.ApprovedVisits(visits, job =>
        {
            var binding = job.Community!;
            if (shelf != null)
            {
                try
                {
                    shelf.ApprovalFor(binding, ProgressProfile);
                    if (!restore) return true;
                }
                catch (DataError e) when (e.Key is "community.expired" or "community.disabled" or "pack.missing")
                {
                    return false;
                }
                catch (Exception e) when (VisitReadFailure(e)) { deferred.Add(binding); return true; }

                try
                {
                    targets[binding] = ReadCommunityTarget(shelf, binding, true);
                    return true;
                }
                catch (Exception e) when (VisitReadFailure(e)) { }
            }
            deferred.Add(binding);
            return true;
        });
        if (!restore || targets.Count == 0) return kept;
        // Buildings sharing a grant still have independent persisted parameters.
        return kept.Where(v =>
        {
            if (v.Job.Community is not { } binding || !targets.TryGetValue(binding, out var expected)) return true;
            try { CheckCommunityJob(v.Job with { Building = v.Number }, expected); return true; }
            catch (DataError) { return false; }
        }).ToArray();
    }
}
