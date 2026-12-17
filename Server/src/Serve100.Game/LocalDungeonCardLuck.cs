using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonCardLuckItem(uint Item,int Grade,int Rarity);
public sealed record LocalDungeonCardLuckSnapshot(string Version,string Hash,int Points,int Multiplier,
    ImmutableArray<LocalDungeonCardLuckItem> Items);
public sealed record LocalDungeonCardLuckClaim(string Version,string Hash,byte CharacterLevel,int Before,int After,
    ImmutableArray<LocalDungeonLuckDebit> Debits);

public static class LocalDungeonCardLuckRules
{
    // Older clear caller collects users before both previews; only successful
    // inventory insertion invokes static UseLuckPoint. Not authenticated N9 RNG.
    public const string Version="SoloCardLuck/v1;preview-snapshot;successful-claim-debit;older-reference";
    public static LocalDungeonCardLuckSnapshot Freeze(LocalCharacter character,ILocalDungeonLuckPolicy policy,
        ImmutableArray<LocalDungeonPaidCardItemReward> items,Func<LocalItemTemplate,LocalDungeonCardLuckItem?> metadata)
    {
        LocalDungeonLuckRules.Validate(character.Gameplay.Progression);
        var rows=ImmutableArray.CreateBuilder<LocalDungeonCardLuckItem>();
        if(!items.IsDefaultOrEmpty)
            foreach(var item in items)
                if(item.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
                    rows.Add(metadata(item.Template)??throw new InvalidDataException("Card equipment lacks frozen grade and rarity"));
        int points=character.Gameplay.Progression.LuckPoints;
        var snapshot=new LocalDungeonCardLuckSnapshot(Version,policy.Hash,points,policy.LookupMultiplier(points),rows.ToImmutable());
        Validate(snapshot,items);return snapshot;
    }
    public static void Validate(LocalDungeonCardLuckSnapshot? snapshot,ImmutableArray<LocalDungeonPaidCardItemReward> items)
    {
        if(snapshot is null)return;
        if(snapshot.Version!=Version||!Hash(snapshot.Hash)||snapshot.Points is <0 or >100000||snapshot.Multiplier<0
            ||snapshot.Items.IsDefault||snapshot.Items.Length>126)
            throw new InvalidDataException("Invalid frozen card luck snapshot");
        if(!items.IsDefaultOrEmpty&&items.Any(row=>row is null||row.Template is null))
            throw new InvalidDataException("Card luck equipment core is absent");
        LocalDungeonPaidCardItemReward[] equipment=items.IsDefaultOrEmpty?[]:items.Where(row=>row.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment).ToArray();
        if(snapshot.Items.Length!=equipment.Length)throw new InvalidDataException("Card luck lost its equipment identities");
        for(int i=0;i<equipment.Length;i++)
            if(snapshot.Items[i] is not {} row||row.Item!=equipment[i].Template.TemplateId||row.Grade is <1 or >255||row.Rarity is <0 or >8)
                throw new InvalidDataException("Card luck metadata differs from its frozen equipment");
    }
    public static (LocalCharacter Character,LocalDungeonCardLuckClaim? Proof) Claim(LocalCharacter character,
        LocalDungeonCardLuckSnapshot? snapshot,ImmutableArray<LocalDungeonPaidCardItemReward> items,ILocalDungeonLuckPolicy? policy)
    {
        Validate(snapshot,items);
        if(snapshot is null)return(character,null); // Historical plans keep their original semantics.
        if(policy is null||policy.Hash!=snapshot.Hash)throw new InvalidDataException("Card luck parameter owner changed after preview");
        var progress=character.Gameplay.Progression;LocalDungeonLuckRules.Validate(progress);
        int points=progress.LuckPoints;var debits=ImmutableArray.CreateBuilder<LocalDungeonLuckDebit>();
        foreach(var item in snapshot.Items)
        {
            if(item.Rarity!=2)continue;
            int rate=policy.LookupRareDeduction(character.Level,Math.Abs(item.Grade-character.Level));
            int after=LocalDungeonLuckRules.Deduct(points,rate);
            debits.Add(new(item.Item,item.Grade,rate,points,after));points=after;
        }
        var proof=new LocalDungeonCardLuckClaim(Version,snapshot.Hash,character.Level,progress.LuckPoints,points,debits.ToImmutable());
        ValidateClaim(snapshot,proof);
        return(character with {Gameplay=character.Gameplay with {Progression=progress with {LuckPoints=points}}},proof);
    }
    public static void ValidateClaim(LocalDungeonCardLuckSnapshot? snapshot,LocalDungeonCardLuckClaim? proof)
    {
        if(snapshot is null)
        {if(proof is not null)throw new InvalidDataException("Historical card acquired an unqualified luck debit");return;}
        if(snapshot.Version!=Version||!Hash(snapshot.Hash)||snapshot.Items.IsDefault||snapshot.Items.Length>126
            ||snapshot.Items.Any(row=>row is null||row.Item==0||row.Grade is <1 or >255||row.Rarity is <0 or >8))
            throw new InvalidDataException("Card claim has malformed luck qualification");
        if(proof is null||proof.Version!=Version||proof.Hash!=snapshot.Hash||proof.CharacterLevel==0
            ||proof.Before is <0 or >100000||proof.After is <0 or >100000||proof.Debits.IsDefault)
            throw new InvalidDataException("Card claim omitted its frozen luck proof");
        var expected=snapshot.Items.Where(row=>row.Rarity==2).ToArray();
        if(proof.Debits.Length!=expected.Length)throw new InvalidDataException("Card claim luck debit count differs");
        int points=proof.Before;
        for(int i=0;i<expected.Length;i++)
        {
            var row=proof.Debits[i];
            if(row is null||row.Item!=expected[i].Item||row.Grade!=expected[i].Grade||row.Before!=points||row.Percent<0
                ||row.After!=LocalDungeonLuckRules.Deduct(points,row.Percent))
                throw new InvalidDataException("Card claim luck debit differs from its item and arithmetic");
            points=row.After;
        }
        if(points!=proof.After)throw new InvalidDataException("Card claim luck balance differs");
    }
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
