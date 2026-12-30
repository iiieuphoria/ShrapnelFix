using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace ShrapnelFixServer;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.iieuphoria.shrapnelfix";
    public string Name { get; init; } = "ShrapnelFix Server";
    public string Author { get; init; } = "mjasi";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("5.0.0", false);
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0", false);
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
}

// Last, so multipliers apply on top of any other mod's edits to the fragment templates.
[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public class ShrapnelFixServer(ISptLogger<ShrapnelFixServer> logger, ModHelper modHelper, TemplateTable templates) : IOnLoad
{
    private const string Tag = "[ShrapnelFix]";

    // The client plugin reads this at game start: {"Values": {section: {setting: value}}}, or {} when not enforcing.
    internal static string ClientSettingsJson = "{}";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly()), "config.json");
        JsonNode? config;
        try
        {
            config = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (Exception ex)
        {
            logger.Error($"{Tag} Couldn't read {path}: {ex.Message}. Server mod is off; clients use their own settings.");
            return Task.CompletedTask;
        }

        ApplyFragmentStats(config?["FragmentStats"]);

        var client = config?["ClientSettings"];
        if (client?["Enforce"]?.GetValue<bool>() == true && client["Values"] is JsonObject values)
        {
            ClientSettingsJson = new JsonObject { ["Values"] = values.DeepClone() }.ToJsonString();
            logger.Info($"{Tag} Sending shared settings to clients ({values.Sum(s => (s.Value as JsonObject)?.Count ?? 0)} values).");
        }

        return Task.CompletedTask;
    }

    private void ApplyFragmentStats(JsonNode? stats)
    {
        if (stats?["Enabled"]?.GetValue<bool>() != true || stats["Fragments"] is not JsonArray fragments) return;

        var items = templates.Items;
        foreach (var fragment in fragments)
        {
            var id = fragment?["Id"]?.GetValue<string>();
            if (id == null || !items.TryGetValue(new MongoId(id), out var item) || item.Properties == null)
            {
                logger.Warning($"{Tag} Fragment template {id} not found, skipped.");
                continue;
            }

            var props = item.Properties;
            double damage = fragment!["Damage"]?.GetValue<double>() ?? 1;
            double penetration = fragment["Penetration"]?.GetValue<double>() ?? 1;
            double armorDamage = fragment["ArmorDamage"]?.GetValue<double>() ?? 1;

            // Whole numbers: the client stores these as ints.
            props.Damage = Math.Round((props.Damage ?? 0) * damage);
            props.PenetrationPower = (int)Math.Round((props.PenetrationPower ?? 0) * penetration);
            props.ArmorDamage = Math.Round((props.ArmorDamage ?? 0) * armorDamage);

            logger.Info($"{Tag} {item.Name}: damage {props.Damage}, penetration {props.PenetrationPower}, armor damage {props.ArmorDamage}");
        }
    }
}

[Injectable]
public class ShrapnelFixRouter(JsonUtil jsonUtil) : StaticRouter(jsonUtil,
[
    new RouteAction<EmptyRequestData>("/shrapnelfix/config",
        (url, info, sessionId, output, cancellationToken) => new ValueTask<string>(ShrapnelFixServer.ClientSettingsJson)),
]);
