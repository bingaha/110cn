using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAradMercenary(uint Id,byte Grade,byte Job,byte Grow,uint Level,uint Experience,uint RewardLevel);
public sealed record LocalAradRecruitCandidate(uint Resource,byte Job,byte Grow);
public sealed record LocalAradRecruitChoice(int Results,int Cost,ImmutableArray<uint> Items);
public sealed record LocalAradLevelReward(uint Level,ImmutableArray<uint> Tokens);
public sealed record LocalAradEconomyCatalog(ImmutableArray<ImmutableArray<uint>> ExperienceTables,ImmutableArray<int> GradeWeights,
    ImmutableArray<uint> DuplicateCapsules,ImmutableArray<LocalAradRecruitCandidate> Normal,ImmutableArray<LocalAradRecruitCandidate> Special,
    ImmutableArray<LocalAradRecruitChoice> Choices,uint WeeklyGoldPicks,uint CapsuleMaximum,uint CapsuleExperience,ImmutableArray<LocalAradLevelReward> Rewards)
{
    public uint TutorialRewardItem {get;init;}
    public uint TutorialRewardCount {get;init;}
    public byte CharacterGrade=>checked((byte)GradeWeights.Length);
    public uint Level(uint experience,byte? grade=null)=>checked(1u+(uint)ExperienceTables[grade??CharacterGrade].Count(threshold=>experience>=threshold));
    public bool HasNormalProfession(byte job,byte grow)=>Normal.Any(row=>row.Job==job&&row.Grow==grow);
}
public sealed partial record LocalAradAccountState
{
    public ImmutableDictionary<uint,LocalAradMercenary> Mercenaries {get;init;}=ImmutableDictionary<uint,LocalAradMercenary>.Empty;
    public ImmutableDictionary<uint,uint> CharacterExperience {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    public ImmutableDictionary<uint,uint> CharacterRewardLevel {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    public ImmutableDictionary<uint,uint> Items {get;init;}=ImmutableDictionary<uint,uint>.Empty;
    public int GoldPickWeek {get;init;}
}

public static class LocalAradEconomyRules
{
    public static LocalAradAccountState ApplyTutorialReward(LocalAradAccountState state,LocalAradEconomyCatalog catalog)
    {
        if(state.TutorialRewardClaimed||state.TutorialCompleted||!state.Mercenaries.IsEmpty||!state.Items.IsEmpty
            ||catalog.TutorialRewardItem==0||catalog.TutorialRewardCount==0)return state;
        uint stock=state.Items.GetValueOrDefault(catalog.TutorialRewardItem);
        if(stock>uint.MaxValue-catalog.TutorialRewardCount)throw new LocalAradEconomyRejected(19);
        return state with {TutorialRewardClaimed=true,
            Items=state.Items.SetItem(catalog.TutorialRewardItem,stock+catalog.TutorialRewardCount)};
    }

    public static LocalAradAccountState ConfirmTutorial(LocalAradAccountState state)
        =>state.TutorialCompleted?state:state with {TutorialCompleted=true};

    public static LocalAradAccountState AddExperience(LocalAradAccountState state,uint character,uint mercenary,uint amount,LocalAradEconomyCatalog catalog)
    {
        if((character==0)==(mercenary==0))throw new InvalidDataException("Arad experience requires one member");
        if(mercenary==0)
        {
            uint updated=(uint)Math.Min(catalog.ExperienceTables[catalog.CharacterGrade][^1],(ulong)state.CharacterExperience.GetValueOrDefault(character)+amount);
            return state with {CharacterExperience=state.CharacterExperience.SetItem(character,updated)};
        }
        var member=state.Mercenaries[mercenary];
        uint experience=(uint)Math.Min(catalog.ExperienceTables[member.Grade][^1],(ulong)member.Experience+amount);
        return state with {Mercenaries=state.Mercenaries.SetItem(mercenary,member with {Experience=experience,Level=catalog.Level(experience,member.Grade)})};
    }

    public static (LocalAradAccountState State,uint Tokens) ApplyLevelRewards(LocalAradAccountState state,uint character,uint mercenary,LocalAradEconomyCatalog catalog)
    {
        if((character==0)==(mercenary==0))throw new InvalidDataException("Arad level reward requires one member");
        var member=mercenary==0?null:state.Mercenaries[mercenary];
        uint level=member?.Level??catalog.Level(state.CharacterExperience.GetValueOrDefault(character));
        uint last=member?.RewardLevel??state.CharacterRewardLevel.GetValueOrDefault(character);
        uint tokens=0,through=last;
        foreach(var row in catalog.Rewards.Where(row=>row.Level>last&&row.Level<=level))
        {
            tokens=checked(tokens+row.Tokens[member?.Grade??catalog.CharacterGrade]);
            through=row.Level;
        }
        if(through==last)return (state,0);
        return (member==null?state with {CharacterRewardLevel=state.CharacterRewardLevel.SetItem(character,through)}
            :state with {Mercenaries=state.Mercenaries.SetItem(mercenary,member with {RewardLevel=through})},tokens);
    }
}

public sealed record LocalAradMutation(LocalAdventureState Adventure,LocalCharacter Character,LocalAssetsSnapshot Assets,
    Action<LocalAccountSnapshot,LocalAssetsSnapshot> Validate);
public interface ILocalAradStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareAradAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAradMutation plan,CancellationToken token);
}
