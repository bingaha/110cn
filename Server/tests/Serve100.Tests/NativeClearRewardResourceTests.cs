using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class NativeClearRewardResourceTests
{
    private const string Source="""
        [drop prob count]
        2
        [drop prob]
        `default` 1 2 10000 0 3 5 9000 100 `event` 1 2 8000 0 3 5 7000 101
        [/drop prob]
        [drop kind prob]
        10000 0
        [drop item type prob]
        0 9500 0 500
        [dungeon difficulty drop bonusrate]
        0 600 1000 1400 1200
        [basis of rarity dicision]
        800000 999900 999900 1000000 1000001 1000002 1000003 1000004
        [party member drop bonusrate]
        [dungeon type]
        -1 1 1.2 1.4 1.6
        [/dungeon type]
        [dungeon type]
        0 1 1.1 1.2 1.3
        [/dungeon type]
        [/party member drop bonusrate]
        [dungeon difficulty gold drop bonusrate]
        1.02 1.3 1.4 1.6 2
        [reward item rate per map max count]
        1 2000 2 3000
        [/reward item rate per map max count]
        [specific goldcard group]
        [reward group]
        100
        [reward dungeon type list]
        0 8
        [/reward dungeon type list]
        [reward item list]
        10158700 500 2 10158964 5 1
        [/reward item list]
        [/reward group]
        [/specific goldcard group]
        [dungeon_index specific reward rate]
        [dungeon type]
        45 9595 0 10093974 10000 3
        [/dungeon type]
        [/dungeon_index specific reward rate]
        [dungeon index privilege service reward rate]
        [dungeon type]
        100000159 0 10313060 10000 3
        [/dungeon type]
        [/dungeon index privilege service reward rate]
        [special dungeon clear reward]
        [dungeon type]
        71
        [mail message]
        `game_server_msg_580` `game_server_msg_581`
        [dungeon index]
        291100320
        [clear reward]
        10305821 1000000 2 10305820 100000 1
        [/clear reward]
        [special clear reward]
        10305618 600 1
        [/special clear reward]
        [special clear reward item list]
        20000 1 101030803 100 101000783 100
        [/special clear reward item list]
        [/dungeon index]
        [/dungeon type]
        [/special dungeon clear reward]
        [gold card blank item]
        25 111 2 75 222 1
        [/gold card blank item]
        [pcroom card blank item]
        50 7454 1
        [/pcroom card blank item]
        [chronicle set reward rate]
        [/chronicle set reward rate]
        [static table]
        [table]
        1 10305786 50000 25
        [/table]
        [/static table]
        [clear reward gold]
        5400 937
        [/clear reward gold]
        [special clear reward item]
        [group]
        [dungeon]
        5400
        [/dungeon]
        [reward item]
        10310936 1 50 1
        [/reward item]
        [/group]
        [/special clear reward item]
        [cardslot specific reward table]
        [table]
        `abaddon_special_3` `card 1` 490014289 10000 10
        [/table]
        [/cardslot specific reward table]
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Native clear reward source preserves profiles and PVF scales",Parse);
        yield return ("Native clear reward source accepts nine rarity columns and rejects out-of-domain layouts",RarityColumns);
        yield return ("Native clear reward source rejects noncontiguous profiles",Reject);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual PVF clear reward source preserves native resource scales",Actual);
    }

    private static Task Parse()
    {
        var source=LocalDungeonClearRewardSource.Parse(Source,new string('A',64));
        Check.Equal(2,source.Native.Profiles.Length);Check.Equal("default",source.Native.Profiles[0].Name);
        Check.Equal((uint)10000,source.Native.Profiles[0].Ranges[0].Probability);
        Check.Equal((uint)100,source.Native.Profiles[0].Ranges[1].Auxiliary);
        Check.Equal((decimal)1400,source.Native.DifficultyDropBonuses[3]);
        Check.Equal(2,source.Native.PartyBonuses.Length);Check.Equal(-1,source.Native.PartyBonuses[0].DungeonType);
        Check.Equal((uint)3000,source.Native.MapCountRates[1].Rate);Check.Equal(64,source.Hash.Length);
        Check.Equal(1,source.Native.SpecificGoldcardGroups.Length);
        Check.Equal((uint)100,source.Native.SpecificGoldcardGroups[0].Group);
        Check.Equal((uint)10158964,source.Native.SpecificGoldcardGroups[0].Items[1].Item);
        Check.Equal(1,source.Native.DungeonIndexRewardRates.Length);
        Check.Equal((uint)9595,source.Native.DungeonIndexRewardRates[0].DungeonIndex);
        Check.Equal((uint)10093974,source.Native.DungeonIndexRewardRates[0].Items[0].Item);
        Check.Equal(1,source.Native.PrivilegeServiceRewardRates.Length);
        Check.Equal((uint)100000159,source.Native.PrivilegeServiceRewardRates[0].DungeonIndex);
        Check.Equal((uint)10313060,source.Native.PrivilegeServiceRewardRates[0].Item.Item);
        Check.Equal(1,source.Native.SpecialDungeonClearRewards.Length);
        var special=source.Native.SpecialDungeonClearRewards[0];
        Check.Equal((uint)71,special.DungeonType);
        Check.Equal("game_server_msg_581",special.MailMessages[1]);
        Check.Equal((uint)291100320,special.Entries[0].DungeonIndex);
        Check.Equal((uint)10305821,special.Entries[0].ClearRewards[0].Item);
        Check.Equal((uint)20000,special.Entries[0].ItemList.Maximum);
        Check.Equal((uint)101000783,special.Entries[0].ItemList.Items[1].Item);
        Check.Equal(7,source.Native.AdditionalNativeSections.Length);
        Check.True(source.Native.AdditionalNativeSections.Any(row=>row.Name=="cardslot specific reward table"
            &&row.Body.Contains("abaddon_special_3",StringComparison.Ordinal)));
        Check.True(source.Native.AdditionalNativeSections.Any(row=>row.Name=="clear reward gold"
            &&row.Body.Contains("5400 937",StringComparison.Ordinal)));
        Check.Equal((uint)937,source.Native.ClearRewardGoldRates[0].Rate);
        Check.Equal((uint)5400,source.Native.SpecialClearRewardItemGroups[0].DungeonIndexes[0]);
        Check.Equal((uint)10310936,source.Native.SpecialClearRewardItemGroups[0].Items[0].Item);
        Check.Equal("card 1",source.Native.CardSlotRewardTables[0].Rewards[0].Slot);
        Check.Equal((uint)490014289,source.Native.CardSlotRewardTables[0].Rewards[0].Item);
        Check.Equal(2,source.Native.GoldCardBlankItems.Length);
        Check.Equal((uint)25,source.Native.GoldCardBlankItems[0].Weight);
        Check.Equal((uint)111,source.Native.GoldCardBlankItems[0].Item);
        Check.Equal((uint)2,source.Native.GoldCardBlankItems[0].Quantity);
        Check.Equal(1,source.Native.PcroomCardBlankItems.Length);
        Check.Equal((uint)7454,source.Native.PcroomCardBlankItems[0].Item);
        return Task.CompletedTask;
    }
    internal static string NineRaritySource()
        =>Source.Replace("800000 999900 999900 1000000 1000001 1000002 1000003 1000004",
            "800000 999900 999900 1000000 1000001 1000002 1000003 1000004 1000005",StringComparison.Ordinal);
    private static Task RarityColumns()
    {
        var source=LocalDungeonClearRewardSource.Parse(NineRaritySource(),new string('A',64));
        Check.Equal(9,source.Native.RarityColumns);
        Check.Equal(9,source.Native.RarityThresholds.Length);
        Check.Equal((uint)1000005,source.Native.RarityThresholds[^1]);
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearRewardSource.Parse(
            NineRaritySource().Replace("1000005","1000006",StringComparison.Ordinal),new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearRewardSource.Parse(
            NineRaritySource().Replace("1000005","1000004 1000005",StringComparison.Ordinal),new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearRewardSource.Parse(
            NineRaritySource().Replace("1000003 1000004 1000005","1000004 1000003 1000005",StringComparison.Ordinal),new string('A',64)));
        return Task.CompletedTask;
    }
    private static Task Reject()
    {
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearRewardSource.Parse(Source.Replace("3 5 9000 100","4 5 9000 100",StringComparison.Ordinal),new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearRewardSource.Parse(Source.Replace("25 111 2 75 222 1","25 111 2 75 222",StringComparison.Ordinal),new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonClearRewardSource.Parse(Source.Replace("25 111 2 75 222 1","25 0 2",StringComparison.Ordinal),new string('A',64)));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var source=LocalDungeonClearRewardSource.Prepare(resources);
        Check.Equal("84F3144187DE2323CCD2CB64A5BA5FB8396E2645F7160B7AA9EE33804EFD169E",resources.Probe(LocalDungeonClearRewardSource.ResourcePath).Sha256);
        Check.True(source.Profiles.Any(row=>row.Name=="default"));Check.Equal(5,source.Native.DifficultyDropBonuses.Length);
        Check.Equal(8,source.Native.RarityThresholds.Length);Check.True(source.Native.PartyBonuses.Length>=1);
        Check.True(source.Native.SpecificGoldcardGroups.Length>=2);
        Check.True(source.Native.DungeonIndexRewardRates.Length>0);
        Check.True(source.Native.PrivilegeServiceRewardRates.Length>0);
        Check.True(source.Native.SpecialDungeonClearRewards.Length>0);
        Check.True(source.Native.SpecialDungeonClearRewards.All(row=>row.Entries.All(entry=>entry.ItemList.Items.Length>0)));
        string[] additional={"gold card blank item","pcroom card blank item","chronicle set reward rate","static table",
            "clear reward gold","special clear reward item","cardslot specific reward table"};
        Check.True(additional.All(tag=>source.Native.AdditionalNativeSections.Any(row=>row.Name==tag)));
        Check.True(source.Native.AdditionalNativeSections.Single(row=>row.Name=="cardslot specific reward table")
            .Body.Contains("abaddon_special_3",StringComparison.Ordinal));
        Check.True(source.Native.ClearRewardGoldRates.Length>0);
        Check.True(source.Native.SpecialClearRewardItemGroups.Length>0);
        Check.True(source.Native.CardSlotRewardTables.Length>0);
        Check.True(source.Native.CardSlotRewardTables.SelectMany(row=>row.Rewards)
            .Any(row=>row.Item==10313060&&row.Weight==10000));
        Check.True(source.Native.GoldCardBlankItems.IsEmpty);
        Check.True(source.Native.PcroomCardBlankItems.Any(row=>row.Weight==50&&row.Item==7454&&row.Quantity==1));
        return Task.CompletedTask;
    }
}
