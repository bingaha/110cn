using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110ReturnResourceCatalog
{
    public const string ResourcePath = "event/chn_event/200114_newreturnsystem/chn_returnsystem.evt";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static Client110ReturnCatalog Load(PvfResourceProvider resources, LocalPvfItemTemplates templates, bool newbie = false)
    {
        var catalog = Parse(resources.ReadText(ResourcePath, 1024 * 1024), id =>
        {
            templates.Prepare([id]);
            return templates.Get(id) ?? throw new InvalidDataException($"Return reward {id} has no item template");
        }, newbie);
        if (catalog.Layout == Client110ReturnLayout.SixMilestonesWithoutDaily)
            return catalog;
        // Explicit local eligibility policy: the original event does not publish
        // its 'proper dungeon' predicate. Count only 110 normal/hero dungeons
        // positively identified by this PVF, never tutorials or arbitrary clears.
        var eligible = ImmutableArray.CreateBuilder<int>();
        var sources = new StringBuilder(catalog.ResourceHash);
        foreach (var row in resources.ReadIndex("dungeon", resources.BudgetPolicy.MaxListBytes).Entries
                     .Where(row => row.Value.Contains("/110LevelNormalDungeon/", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(row => row.Key))
        {
            string script = resources.ReadText(row.Value, resources.BudgetPolicy.MaxScriptBytes);
            string mode = Field(script, "dungeon mode script").Trim('`');
            if (mode is not ("110LvNormalDungeon" or "110LvHeroesDungeon") || Single(script, "minimum required level") != 110)
                continue;
            eligible.Add(checked((int)row.Key));
            sources.Append('|').Append(row.Key).Append(':').Append(resources.Probe(row.Value).Sha256);
        }
        if (eligible.Count is 0 or > 32) throw new InvalidDataException("Return daily dungeon policy has no bounded resource set");
        var daily = catalog.Missions.Values.Single(mission => mission.Daily);
        return catalog with
        {
            Missions = catalog.Missions.SetItem(daily.Id, daily with { Level = 110, Conditions = eligible.ToImmutable() }),
            ResourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sources.ToString())))
        };
    }

    public static Client110ReturnCatalog Parse(string text, Func<uint, LocalItemTemplate> resolve, bool newbie = false)
    {
        if (text.Length > 1024 * 1024) throw new InvalidDataException("Return resource exceeds its bound");
        string prefix = newbie ? "newbie" : "return";
        // The newer campaign closes the reward section with its full name.
        // Missing a daily block alone must not turn a broken legacy event into this layout.
        bool sixMilestones = text.Contains("[/return mission clear reward]", StringComparison.Ordinal);
        if (sixMilestones && (newbie || text.Contains(" daily mission list]", StringComparison.Ordinal)
                || text.Contains("newbie mission list]", StringComparison.Ordinal)
                || text.Contains("newbie mission clear reward]", StringComparison.Ordinal)
                || text.Contains("[/mission clear reward]", StringComparison.Ordinal)))
            throw new InvalidDataException("Inconsistent return campaign sections");
        var missions = ImmutableDictionary.CreateBuilder<int, Client110ReturnMission>();
        foreach (bool daily in new[] { false, true })
        {
            if (daily && sixMilestones) continue;
            string name = prefix + (daily ? " daily mission list" : " mission list");
            string list = Section(text, name, name);
            foreach (Match match in Regex.Matches(list, @"(?s)\[mission\](.*?)\[/mission\]", RegexOptions.None, Timeout))
            {
                string body = match.Groups[1].Value;
                int id = Single(body, "id"), count = Single(body, "count");
                int level = daily ? 1 : Single(body, "level");
                string type = Field(body, "type").Trim('`');
                var conditions = Numbers(Field(body, "condition"));
                if (id < 1 || count < 1 || level is < 1 or > 110 || type.Length is 0 or > 64 ||
                    conditions.Any(value => value < 0) || conditions.Length > 32 || missions.Count >= 100)
                    throw new InvalidDataException("Invalid return mission identity, level or condition");
                var rewardValues = Numbers(Field(body, "reward"));
                var rewards = Rewards(rewardValues, resolve, allowGuildCoins: true);
                uint guildCoins = 0;
                for (int index = 0; index < rewardValues.Length; index += 2)
                    if ((uint)rewardValues[index] == Client110GuildRules.GuildCoinItemId)
                        guildCoins = checked(guildCoins + (uint)rewardValues[index + 1]);
                if (!missions.TryAdd(id, new(id, type, level, count, conditions, rewards, daily) { GuildCoins = guildCoins }))
                    throw new InvalidDataException("Duplicate return mission id within its player category");
            }
        }
        if (!missions.Values.Any(mission => !mission.Daily) ||
            missions.Values.Count(mission => mission.Daily) != (sixMilestones ? 0 : 1))
            throw new InvalidDataException("Return mission list does not match its campaign");
        int seconds = Single(text, "benefit period");
        if (seconds is < 1 or > 366 * 24 * 3600) throw new InvalidDataException("Invalid return benefit period");
        var welcome = Numbers(Field(text, "welcome reward"));
        if (welcome.Length != 4) throw new InvalidDataException("Return welcome rewards must declare both player categories");
        var accumulated = ImmutableDictionary.CreateBuilder<int, ImmutableArray<LocalAssetGrant>>();
        string rewardSection = prefix + " mission clear reward";
        var values = Numbers(Section(text, rewardSection, sixMilestones ? rewardSection : "mission clear reward"));
        ReadOnlySpan<int> thresholds = [3, 6, 10, 15, 20, 23];
        if (sixMilestones ? values.Length != thresholds.Length * 3 : values.Length == 0 || values.Length % 3 != 0 || values.Length > 9)
            throw new InvalidDataException("Invalid cumulative return rewards");
        for (int index = 0; index < values.Length; index += 3)
        {
            if (values[index] < 1 || (sixMilestones && (values[index] != thresholds[index / 3] || values[index] > missions.Count))
                || !accumulated.TryAdd(values[index], Rewards(values.Slice(index + 1, 2), resolve)))
                throw new InvalidDataException("Invalid cumulative return milestone");
        }
        return new(seconds, missions.ToImmutable(), Rewards(welcome.Slice(newbie ? 2 : 0, 2), resolve), accumulated.ToImmutable())
        {
            ResourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
            Newbie = newbie,
            Layout = sixMilestones ? Client110ReturnLayout.SixMilestonesWithoutDaily : Client110ReturnLayout.DailyAndThreeMilestones
        };
    }

    private static string Field(string body, string name)
        => Regex.Match(body, @"(?m)^\[" + Regex.Escape(name) + @"\][ \t]*\r?\n([^\r\n]*)", RegexOptions.None, Timeout)
            .Groups[1].Value.Trim();

    private static string Section(string body, string name, string end)
    {
        var match = Regex.Match(body, @"(?s)\[" + Regex.Escape(name) + @"\](.*?)\[/" + Regex.Escape(end) + @"\]", RegexOptions.None, Timeout);
        if (!match.Success) throw new InvalidDataException("Missing return resource section " + name);
        return match.Groups[1].Value;
    }

    private static int Single(string body, string name)
    {
        var values = Numbers(Field(body, name));
        return values.Length == 1 ? values[0] : throw new InvalidDataException("Invalid return resource field " + name);
    }

    private static ImmutableArray<int> Numbers(string value)
    {
        var result = ImmutableArray.CreateBuilder<int>();
        foreach (string token in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                throw new InvalidDataException("Invalid integer in return resource");
            result.Add(number);
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<LocalAssetGrant> Rewards(ImmutableArray<int> values, Func<uint, LocalItemTemplate> resolve, bool allowGuildCoins = false)
    {
        if (values.Length == 0 || values.Length % 2 != 0 || values.Length > 32)
            throw new InvalidDataException("Invalid return reward pairs");
        var result = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        for (int index = 0; index < values.Length; index += 2)
        {
            if (values[index] < 1 || values[index + 1] < 1) throw new InvalidDataException("Invalid return reward amount");
            if (allowGuildCoins && (uint)values[index] == Client110GuildRules.GuildCoinItemId) continue;
            var template = resolve(checked((uint)values[index]));
            if (template.TemplateId != (uint)values[index] || template.Kind != LocalItemKind.Stackable)
                throw new InvalidDataException("Return reward requires a verified stackable delivery owner");
            // Declaration only: the claim owner materializes binding/expiry at claim time.
            result.Add(new(template, (uint)values[index + 1], new(1, 0)));
        }
        return result.ToImmutable();
    }
}
