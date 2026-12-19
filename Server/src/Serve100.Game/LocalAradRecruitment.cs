using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalAradRecruitRoll(byte Grade,LocalAradRecruitCandidate Candidate);
public sealed record LocalAradRecruitResult(uint Id,byte Grade,byte Job,byte Grow,bool Duplicate);
public sealed record LocalAradEconomyInput(ushort Opcode,LocalAradMember Member,uint Amount);
public sealed record LocalAradEconomyReceipt(Guid Owner,long Epoch,ushort Character,long Position,LocalAradEconomyInput Input,
    ImmutableArray<LocalAradRecruitResult> Results);
public sealed partial record LocalAradAccountState
{
    public ImmutableDictionary<ushort,LocalAradEconomyReceipt> EconomyReceipts {get;init;}=ImmutableDictionary<ushort,LocalAradEconomyReceipt>.Empty;
}
public sealed record LocalAradEconomyPlan(LocalAdventureState Adventure,long Gold,ImmutableArray<LocalAradRecruitResult> Results,bool Replay=false);
public sealed class LocalAradEconomyRejected(ushort error):Exception {public ushort Error {get;}=error;}

public static class LocalAradRecruitment
{
    public static int Week(DateTimeOffset now)
    {
        var day=DateOnly.FromDayNumber(LocalAradDailyRules.Day(now));
        return day.DayNumber-((int)day.DayOfWeek+3)%7;
    }

    public static LocalAradAccountState RefreshWeek(LocalAradAccountState state,DateTimeOffset now)
    {
        int week=Week(now);
        if(state.GoldPickWeek>week)throw new LocalAradEconomyRejected(19);
        return state.GoldPickWeek==week?state:state with {GoldPickWeek=week,GoldPickCount=0};
    }

    public static ImmutableArray<LocalAradRecruitRoll> Roll(LocalAradEconomyCatalog catalog,uint choice)
    {
        if(choice>=catalog.Choices.Length)throw new LocalAradEconomyRejected(19);
        int total=catalog.GradeWeights.Sum();
        var result=ImmutableArray.CreateBuilder<LocalAradRecruitRoll>(catalog.Choices[(int)choice].Results);
        while(result.Count<result.Capacity)
        {
            int pick=RandomNumberGenerator.GetInt32(total);
            byte grade=0;
            while(pick>=catalog.GradeWeights[grade])pick-=catalog.GradeWeights[grade++];
            var pool=grade>=3?catalog.Special:catalog.Normal;
            result.Add(new(grade,pool[RandomNumberGenerator.GetInt32(pool.Length)]));
        }
        return result.MoveToImmutable();
    }

    public static LocalAradEconomyPlan Plan(LocalAccountSnapshot account,long gold,LocalAradRoster roster,LocalAradEconomyInput input,
        long position,bool isNew,DateTimeOffset now,LocalAradEconomyCatalog catalog,ImmutableArray<LocalAradRecruitRoll> rolls,bool allowSpecialLobby=false)
    {
        bool phaseReady=account.Phase==LocalEntryPhase.TownReady||allowSpecialLobby&&account.Phase==LocalEntryPhase.Selected;
        if(!phaseReady||account.Selected is not {} character||account.Adventure.Name is null
            ||account.AdventureEconomy is not {} shop)throw new LocalAradEconomyRejected(3);
        var adventure=shop.ForMonth(account.Adventure,now);
        var state=adventure.Arad;
        if(position<0)throw new LocalAradEconomyRejected(19);
        if(state.EconomyReceipts.TryGetValue(input.Opcode,out var receipt)&&receipt.Owner==account.OwnerGuid&&receipt.Epoch==account.Epoch
            &&receipt.Character==character.Id&&receipt.Position==position)
        {
            if(receipt.Input!=input)throw new LocalAradEconomyRejected(19);
            return new(account.Adventure,gold,receipt.Results,true);
        }
        if(!isNew)throw new LocalAradEconomyRejected(19);
        state=RefreshWeek(state,now);
        state=LocalAradEconomyRules.ApplyTutorialReward(state,catalog);
        ImmutableArray<LocalAradRecruitResult> results=[];
        switch(input.Opcode)
        {
            case 1801:
                (state,gold,results)=Recruit(state,gold,input.Amount,catalog,rolls);
                break;
            case 1802:
                state=SpendCapsules(state,roster,input,catalog);
                break;
            case 1836:
                if(input.Member==default)throw new LocalAradEconomyRejected(273);
                RequireMember(roster,input.Member,18);
                var reward=LocalAradEconomyRules.ApplyLevelRewards(state,input.Member.Character,input.Member.Mercenary,catalog);
                if(reward.Tokens==0)throw new LocalAradEconomyRejected(273);
                if((ulong)adventure.Points3+reward.Tokens>int.MaxValue)throw new LocalAradEconomyRejected(19);
                adventure=adventure with {Points3=adventure.Points3+reward.Tokens};
                state=reward.State;
                break;
            default:throw new LocalAradEconomyRejected(19);
        }
        var updated=new LocalAradEconomyReceipt(account.OwnerGuid,account.Epoch,character.Id,position,input,results);
        state=state with {EconomyReceipts=state.EconomyReceipts.SetItem(input.Opcode,updated)};
        return new(adventure with {Arad=state},gold,results);
    }

    private static (LocalAradAccountState,long,ImmutableArray<LocalAradRecruitResult>) Recruit(LocalAradAccountState state,long gold,
        uint choiceIndex,LocalAradEconomyCatalog catalog,ImmutableArray<LocalAradRecruitRoll> rolls)
    {
        if(choiceIndex>=catalog.Choices.Length)throw new LocalAradEconomyRejected(19);
        var choice=catalog.Choices[(int)choiceIndex];
        if(rolls.Length!=choice.Results)throw new InvalidDataException("Unexpected Arad draw count");
        if(choiceIndex==1&&!state.FirstGemBoxUsed)state=state with {FirstGemBoxUsed=true,TutorialCompleted=true};
        else if(choiceIndex==2)
        {
            if(state.GoldPickCount>=catalog.WeeklyGoldPicks)throw new LocalAradEconomyRejected(19);
            if(gold<choice.Cost)throw new LocalAradEconomyRejected(271);
            gold-=choice.Cost;
            state=state with {GoldPickCount=checked(state.GoldPickCount+1)};
        }
        else
        {
            var items=state.Items;
            uint required=checked((uint)choice.Cost);
            foreach(uint item in choice.Items)
            {
                uint stock=items.GetValueOrDefault(item);
                uint used=Math.Min(stock,required);
                if(used==0)continue;
                items=used==stock?items.Remove(item):items.SetItem(item,stock-used);
                required-=used;
                if(required==0)break;
            }
            if(required!=0)throw new LocalAradEconomyRejected(271);
            state=state with {Items=items};
        }
        var rows=state.Mercenaries;
        var unique=rows.Values.ToDictionary(row=>(row.Grade,row.Job,row.Grow));
        uint capsules=state.GrowthCapsules,highest=rows.Keys.DefaultIfEmpty(0u).Max();
        var results=ImmutableArray.CreateBuilder<LocalAradRecruitResult>(rolls.Length);
        foreach(var (grade,candidate) in rolls)
        {
            if(grade>=catalog.GradeWeights.Length||catalog.GradeWeights[grade]==0||!(grade>=3?catalog.Special:catalog.Normal).Contains(candidate))
                throw new InvalidDataException("Arad recruitment candidate is absent from the frozen pool");
            var key=(grade,candidate.Job,candidate.Grow);
            bool duplicate=unique.TryGetValue(key,out var member);
            if(duplicate)
            {
                if((ulong)capsules+catalog.DuplicateCapsules[grade]>catalog.CapsuleMaximum)throw new LocalAradEconomyRejected(246);
                capsules+=catalog.DuplicateCapsules[grade];
            }
            else
            {
                member=new(checked(++highest),grade,candidate.Job,candidate.Grow,1,0,0);
                unique.Add(key,member);
                rows=rows.Add(member.Id,member);
            }
            results.Add(new(member!.Id,grade,member.Job,member.Grow,duplicate));
        }
        return (state with {Mercenaries=rows,GrowthCapsules=capsules},gold,results.MoveToImmutable());
    }

    private static LocalAradAccountState SpendCapsules(LocalAradAccountState state,LocalAradRoster roster,LocalAradEconomyInput input,LocalAradEconomyCatalog catalog)
    {
        var member=input.Member;
        if(member.Server!=LocalAdventureRules.CandidateGroup||(member.Character==0)==(member.Mercenary==0)||input.Amount==0)throw new LocalAradEconomyRejected(13);
        if(input.Amount>state.GrowthCapsules)throw new LocalAradEconomyRejected(271);
        var unit=RequireMember(roster,member,13);
        uint maximum=catalog.ExperienceTables[unit.Grade][^1];
        ulong experience=(ulong)input.Amount*catalog.CapsuleExperience;
        if(unit.Experience>=maximum||experience-catalog.CapsuleExperience>=maximum-unit.Experience)throw new LocalAradEconomyRejected(277);
        var updated=LocalAradEconomyRules.AddExperience(state,member.Character,member.Mercenary,(uint)Math.Min(maximum,experience),catalog);
        return updated with {GrowthCapsules=state.GrowthCapsules-input.Amount};
    }

    private static LocalAradUnit RequireMember(LocalAradRoster roster,LocalAradMember member,ushort error)
    {
        try{return roster.Require(member);}
        catch(InvalidDataException){throw new LocalAradEconomyRejected(error);}
    }
}
