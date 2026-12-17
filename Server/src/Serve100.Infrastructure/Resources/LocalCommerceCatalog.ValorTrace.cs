using System.Collections.Immutable;

using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private const string ValorTracePath = "etc/limittradingsystem.cos";
    private readonly Dictionary<uint, LocalNpcOffer> _valorTraceMedals = [];
    private readonly HashSet<uint> _valorTraceMerchants = [];
    private readonly HashSet<(uint Npc,uint Shop)> _valorTraceShops = [];
    public LocalValorTraceTrade? ValorTraceTrade { get; private set; }

    private void PrepareValorTraceTrade(HashSet<uint> supported)
    {
        if (!_resources.BudgetPolicy.IsClient110 || _resources.OptionalText(ValorTracePath) is not { } source)
            return;

        var text = string.Join('\n', source.TrimEnd('\0').Split('\n', StringSplitOptions.TrimEntries));
        var trader = CommerceResourceTexts.Block(text, "trader");
        uint traderNumber = Number(ReadField(trader,"no"), "no");
        if (traderNumber != 1 || ReadField(trader,"weekly character tradable count") != "-1")
            throw new InvalidDataException("Unsupported 110CN valor trace trader or character quota");

        var merchantIds = GiftResourceScript.Integers(ReadField(trader,"npc index list"));
        if (merchantIds.Length is 0 or >64 || merchantIds.Distinct().Count() != merchantIds.Length)
            throw new InvalidDataException("Invalid 110CN valor trace merchant list");

        uint medalLimit = Number(ReadField(trader,"weekly total item tradable count"), "weekly total item tradable count");
        uint goldLimit = Number(ReadField(trader,"weekly total gold tradable count"), "weekly total gold tradable count");
        if (medalLimit is 0 or >ushort.MaxValue || goldLimit is 0 or >ushort.MaxValue)
            throw new InvalidDataException("Invalid 110CN valor trace weekly quotas");

        var listed = CommerceResourceTexts.Block(trader, "tradable item list");
        var entries = Regex.Matches(listed, @"(?ms)^\[item\]\s*(.*?)^\[/item\]");
        if (entries.Count is 0 or >16)
            throw new InvalidDataException("Invalid 110CN valor trace exchange list");
        var goldPrices = ImmutableDictionary.CreateBuilder<uint,uint>();
        var templates = new Dictionary<uint, LocalItemTemplate>();
        foreach (Match entry in entries)
        {
            string row = entry.Groups[1].Value;
            uint trace = Read("trade item");
            uint medal = Read("trade target item");
            uint gold = Read("selling price");
            uint shop = Read("shop index");
            var offer = ReadNpcPurchase(medal, templates);
            var purchase = offer.Purchase!;
            if (offer.Equipment || offer.UnitPrice != 0 || purchase.Payments.Length != 1
                || purchase.Payments[0] is not {Count:1, Template.WeeklyDeletionDay:4}
                || purchase.Payments[0].Template.TemplateId != trace || purchase.Limit is not null
                || purchase.RefundProduct != 0 || !goldPrices.TryAdd(trace,gold))
                throw new InvalidDataException("Invalid 110CN valor trace medal payment");
            _valorTraceMedals.Add(medal, offer with
            {
                Purchase = purchase with
                {
                    Limit = new(true, LocalCashPurchasePeriod.Weekly, medalLimit) { WeeklyReset = LocalValorTraceTrade.WeeklyResetDay },
                    AccountLimitProduct = LocalValorTraceTrade.MedalQuotaProduct
                }
            });
            supported.Add(trace);
            supported.Add(medal);
            PrepareValorTraceShop(shop, merchantIds, templates, supported);
            uint Read(string name) => Number(ReadField(row,name),name);
        }
        _valorTraceMerchants.UnionWith(merchantIds);
        _merchantNpcs.UnionWith(merchantIds);
        ValorTraceTrade = new(merchantIds[0], _valorTraceMerchants.ToImmutableHashSet(), goldPrices.ToImmutable(), medalLimit, goldLimit);
    }

    private static string ReadField(string text,string field)
        => Regex.Match(text, @"(?m)^\[" + Regex.Escape(field) + @"\][ \t]+([^\r\n]+)").Groups[1].Value.Trim();

    private void PrepareValorTraceShop(uint shop, IEnumerable<uint> merchantIds, Dictionary<uint,LocalItemTemplate> templates, HashSet<uint> supported)
    {
        var path = _resources.Resolve("itemshop",shop);
        var script = TownResourcePathResolver.ResolveText(path,_resources.OptionalText,out var resolved)
            ?? throw new InvalidDataException("110CN valor trace shop resource is absent");
        uint owner = Number(CommerceResourceTexts.Section(script,"npc").Trim(),"npc");
        bool indexed = script.Contains("[sell item list]", StringComparison.Ordinal);
        if (_resources.TryResolve("npc",owner) is not { } ownerPath)
            throw new InvalidDataException("110CN valor trace shop owner is absent");
        if (!merchantIds.Contains(owner))
        {
            // Forest uses a separate display NPC. Only a matching reverse reference
            // can establish ownership. This does not add the display NPC as a trader.
            if (!indexed || !Regex.IsMatch(CommerceResourceTexts.Block(_resources.Text(ownerPath),"role"),
                    $@"`\[item shop\]`\s+{shop}\b"))
                throw new InvalidDataException("110CN valor trace shop owner is absent from its trader");
        }
        var indexedProducts = indexed ? ParseIndexedValorProducts(script) : null;

        if (!_townShops.TryGetValue((owner,shop),out var placements))
            _townShops.Add((owner,shop),placements = []);
        placements.UnionWith(merchantIds);
        _valorTraceShops.Add((owner,shop));
        var prepared = new Dictionary<uint,LocalNpcOffer?>();
        for (byte job = 0; job <= _resources.BudgetPolicy.MaxJobId; job++)
        {
            var products = indexedProducts ?? LocalPvfNpcShopCatalog.ParseProducts(script,job,isClient110:true);
            foreach (long id in products)
            {
                uint item = (uint)id;
                if (!prepared.TryGetValue(item,out var offer))
                {
                    try
                    {
                        offer = ReadNpcPurchase(item,templates);
                        var purchase = offer.Purchase!;
                        offer = offer with
                        {
                            Purchase = purchase with
                            {
                                Limit = ApplyValorTraceWeek(purchase.Limit),
                                AdditionalLimits = [..purchase.AdditionalLimits.Select(limit => ApplyValorTraceWeek(limit)!)]
                            }
                        };
                        supported.Add(item);
                        foreach (var material in offer.Materials) supported.Add(material.TemplateId);
                    }
                    catch (Exception error) when (error is InvalidDataException or FileNotFoundException)
                    {
                        _npcProductGaps.Add(new(owner,shop,item,resolved,error.Message));
                    }
                    prepared.Add(item,offer);
                }
                if (offer is not null) _npc[(owner,shop,job,item)] = offer;
            }
        }
    }

    // Only the limit-trading catalogue supports this layout. Slot numbers are
    // display positions. Every product still needs its own verified payment.
    internal static HashSet<long> ParseIndexedValorProducts(string script)
    {
        var fields = new GiftResourceScript(script).Fields;
        int cursor = 0;
        bool At(string name) => cursor < fields.Count && fields[cursor].Name == name;
        string Take(string name)
        {
            if (!At(name)) throw new InvalidDataException($"Expected valor shop [{name}]");
            return fields[cursor++].Value;
        }
        void Marker(string name)
        {
            if (Take(name).Length != 0) throw new InvalidDataException($"Unexpected valor shop [{name}] data");
        }
        _ = Number(Take("NPC"), "NPC");
        if (Take("type") != "`[etc shop]`") throw new InvalidDataException("Invalid valor shop type");
        Marker("sell info");
        var slots = new HashSet<uint>();
        var products = new HashSet<long>();
        do
        {
            if (!Regex.IsMatch(Take("tab"), @"^`[^`]+`$")) throw new InvalidDataException("Invalid valor shop tab");
            Marker("sell item list");
            do
            {
                if (!uint.TryParse(Take("item"), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out uint slot) || !slots.Add(slot))
                    throw new InvalidDataException("Invalid or duplicate valor shop slot");
                uint product = Number(Take("index"), "index");
                if (product == 0 || !products.Add(product)) throw new InvalidDataException("Invalid or duplicate valor product");
                Marker("/item");
            } while (At("item"));
            Marker("/sell item list");
            Marker("/tab");
        } while (At("tab"));
        Marker("/sell info");
        // Keep the server's visible trader check even for remote client displays.
        if (At("ignore verification of the area")) Marker("ignore verification of the area");
        if (cursor != fields.Count) throw new InvalidDataException("Unsupported valor shop rules");
        return products;
    }

    private static LocalNpcPurchaseLimit? ApplyValorTraceWeek(LocalNpcPurchaseLimit? limit)
        => limit is { Period: LocalCashPurchasePeriod.Weekly } ? limit with { WeeklyReset = LocalValorTraceTrade.WeeklyResetDay } : limit;

    private LocalNpcOffer ResolveValorTraceMedal(LocalCharacter character,uint npc,uint product)
    {
        if (!_valorTraceMerchants.Contains(npc) || !_townScenes!.HasNpc(character,npc) || !_visibility!.Allows(character,npc)
            || !_valorTraceMedals.TryGetValue(product,out var offer))
            throw new InvalidDataException("110CN valor trace exchange merchant or medal is unavailable");
        return offer;
    }
}
