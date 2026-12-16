using System.Collections.Immutable;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Adapts native requests while the existing session owners commit the complete asset exchange.</summary>
public sealed partial class LocalAuctionModule(ILocalAuctionStore auctions,ILocalSocialTransferStore social,ILocalAuctionCatalog catalog,TimeProvider? clock=null,
    ILogger<LocalAuctionModule>? log=null)
{
    private readonly TimeProvider _clock=clock??TimeProvider.System;
    private long Now=>_clock.GetUtcNow().ToUnixTimeSeconds();
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
            ?new(route.Key,new StateHandler(route.Value)):route;
        foreach(var route in CommandRoutes())yield return route;
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> CommandRoutes()
    {
        foreach(ushort opcode in new ushort[]{182,183,184,185,186,187,188,189,334})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(this));
    }
    private sealed record Publication(LocalSocialParticipant Participant,LocalAuctionActions? Replay=null,LocalAuctionQuotes? Quotes=null) : IModuleOutcome
    {
        public string Status=>"Committed";
        public ImmutableArray<IModuleState> StateChanges
        {
            get
            {
                ImmutableArray<IModuleState> states=Participant.Assets is null?[Participant.Account]:[Participant.Account,Participant.Assets];
                if(Replay is not null)states=states.Add(Replay);
                return Quotes is null?states:states.Add(Quotes);
            }
        }
    }
    private sealed class Handler(LocalAuctionModule module) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>module.HandleAsync(packet,context,token);
    }
    private sealed class StateHandler(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered" or "LocalEntryOculusLoading" or "LocalEntryOculusEntered")
            {
                // These initial notifications belong to the requesting connection's ordered login reply.
                await context.SendAsync(Frame(0,LocalAuctionPackets.ServiceStateOpcode,packet.Sequence,LocalAuctionPackets.ServiceState(0,true)),token);
                await context.SendAsync(Frame(0,LocalAuctionPackets.ServiceStateOpcode,packet.Sequence,LocalAuctionPackets.ServiceState(1,true)),token);
            }
            return result;
        }
    }
    private async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        LocalSocialOwners? owners=null;bool commitInvoked=false,sendingSuccess=false;byte subtype=packet.Opcode==334?(byte)0:packet.Body.Length>0&&packet.Body[0]<=1?packet.Body[0]:(byte)0;
        var action=new LocalAuctionAction(packet.Opcode,packet.Sequence,Convert.ToHexString(packet.Body)){NativeRequestPosition=context.NativeRequestPosition};
        try
        {
            if(packet.Opcode is 185 or 334)
            {
                var wire=LocalAuctionPackets.ReadPurchase(packet.Opcode,packet.Body);subtype=wire.Subtype;
                if(wire.Price<=0||wire.TemplateId<=0||wire.Quantity<0||packet.Opcode==334&&wire.Quantity==0)
                    throw new InvalidDataException("Auction purchase fields are invalid");
                var destination=await auctions.FindAuctionSellerAsync(LocalAuctionRules.SellerCharacter(wire.ListingId),token)
                    ??throw new InvalidDataException("Auction seller is absent");
                if(destination.Account.Account==context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account)
                    throw new InvalidDataException("Auction self purchase is forbidden");
                var peer=OnlineOwner(context,destination.Account);
                owners=await LocalSocialOwners.AcquireAsync(peer is null?[context]:[context,peer],token);
                var before=await ReadOwnerAsync(context,owners.Snapshot(context),token);
                var buyerTownScene=RequireTown(owners.Snapshot(context),context.Session.Id,before);
                var history=owners.Snapshot(context).Get<LocalAuctionActions>();
                if(LocalAuctionReplayRules.Applied(history,before.Account,action,context.NativeRequestIsNew))
                {
                    var repeated=SuccessFrames(context.Client110Bridge,packet,before,subtype,mine:false);
                    await owners.ReleaseReservationsAsync();sendingSuccess=true;await Send(context,repeated,token);
                    return new("LocalAuctionReplayed");
                }
                var seller=peer is null?await social.ReadSocialParticipantAsync(destination.Account,token)
                    :await ReadOwnerAsync(peer,owners.Snapshot(peer),token);
                var listing=seller.Account.Characters.Single(c=>c.Id==destination.Character.Id).Gameplay.Auction.Listings.SingleOrDefault(l=>l.Id==wire.ListingId)
                    ??throw new InvalidDataException("Auction listing is absent");
                var quotes=owners.Snapshot(context).Get<LocalAuctionQuotes>()??throw new InvalidDataException("Search the auction listing before purchasing");
                var decision=LocalAuctionQuoteRules.Resolve(quotes,before.Account,listing,checked((uint)wire.Quantity),wire.Price,
                    checked((uint)wire.TemplateId),wire.Subtype,Now,packet.Sequence,context.NativeRequestPosition,context.NativeRequestIsNew,buyerTownScene);
                if(decision.Replayed)
                {
                    var repeated=SuccessFrames(context.Client110Bridge,packet,before,subtype,mine:false);
                    await owners.ReleaseReservationsAsync();sendingSuccess=true;await Send(context,repeated,token);
                    return new("LocalAuctionReplayed");
                }
                uint quantity=decision.Quantity;
                if(listing.Subtype==0&&(listing.Item is null||!LocalWeiyangAssetRules.IsWeiyang(listing.Item.Template)))catalog.Prepare([listing.ItemId]);
                var plan=LocalAuctionRules.Purchase(before,seller,destination.Character.Id,wire.ListingId,quantity,wire.Price,
                    checked((uint)wire.TemplateId),wire.Subtype,catalog,Now,buyerTownScene);
                LocalSocialParticipant buyerAfter,sellerAfter;byte[][] own,remote=[];
                using(var prepared=await social.PrepareSocialTransferAsync(plan,token))
                {
                    plan.Proof.ValidateMaterialized(plan,prepared);buyerAfter=prepared.ProposedSender;sellerAfter=prepared.ProposedRecipient;
                    own=SuccessFrames(context.Client110Bridge,packet,buyerAfter,subtype,mine:false);
                    if(peer is not null)remote=RefreshFrames(peer.Client110Bridge,packet.Sequence,sellerAfter,mailCharacter:destination.Character.Id);
                    var effects=new Dictionary<GameSession,CommandEffect>{{context.Session,new("LocalAuctionPurchase",new Publication(buyerAfter,
                        LocalAuctionReplayRules.Record(history,before.Account,action,context.NativeRequestIsNew),decision.Quotes))}};
                    if(peer is not null)effects.Add(peer.Session,new("LocalAuctionSold",new Publication(sellerAfter)));
                    var committed=owners.TryCommit(effects,()=>{commitInvoked=true;try{prepared.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token);
                    if(committed is null)return await Reject("Auction purchase rolled back");
                }
                await owners.ReleaseReservationsAsync();sendingSuccess=true;
                var sends=new List<Task>{Send(context,own,token).AsTask()};
                if(peer is not null)sends.Add(Send(peer,remote,CancellationToken.None).AsTask());
                await Task.WhenAll(sends);return new("LocalAuctionPurchased");
            }
            owners=await LocalSocialOwners.AcquireAsync([context],token);
            var current=await ReadOwnerAsync(context,owners.Snapshot(context),token);
            var currentTownScene=RequireTown(owners.Snapshot(context),context.Session.Id,current);
            if(packet.Opcode is 183 or 184)
            {
                var history=owners.Snapshot(context).Get<LocalAuctionActions>();
                if(LocalAuctionReplayRules.Applied(history,current.Account,action,context.NativeRequestIsNew))
                {
                    var repeated=SuccessFrames(context.Client110Bridge,packet,current,subtype,mine:true);
                    await owners.ReleaseReservationsAsync();sendingSuccess=true;await Send(context,repeated,token);return new("LocalAuctionReplayed");
                }
                LocalAuctionPlan plan;
                if(packet.Opcode==183)
                {
                    var wire=context.Client110Bridge?LocalAuctionPackets.ReadList110(packet.Body):LocalAuctionPackets.ReadList(packet.Body);subtype=wire.Subtype;
                    if(wire.BidPrice!=-1||wire.BuyoutPrice<=0)throw new InvalidDataException("Auction listing price is invalid");
                    if(wire.TemplateId<=0||wire.Quantity<=0||wire.DurationHours is <=0 or >24)
                        throw new InvalidDataException("Only fixed-price native auction listings are supported");
                    if(wire.Subtype==1&&(wire.Quantity!=1||wire.SourceList!=0||wire.SourceSlot!=0))
                        throw new InvalidDataException("Native gold consignment requires one denomination and no inventory slot");
                    long unit=wire.Subtype==0?wire.UnitPrice:wire.BuyoutPrice;
                    uint templateId=checked((uint)wire.TemplateId);
                    if(wire.Subtype==0)
                    {
                        if(wire.SourceList is not (0 or LocalWeiyangAssetRules.OddInventory or LocalWeiyangAssetRules.CompassInventory))
                            throw new InvalidDataException("Auction listing source is invalid");
                        var source=LocalItemRules.All(current.Assets!).SingleOrDefault(r=>r.Location==wire.SourceList&&r.Slot==wire.SourceSlot&&r.Template.TemplateId==templateId)
                            ??throw new InvalidDataException("Auction source is absent");
                        // Validate the complete native display before committing any debit.
                        _=LocalAuctionPackets.ItemDisplay(AuctionItemView(source));
                        if(wire.SourceList==0)catalog.Prepare([templateId]);
                    }
                    plan=LocalAuctionRules.List(current.Account,current.Assets!,new(wire.Subtype,wire.SourceList,wire.SourceSlot,
                        templateId,checked((uint)wire.Quantity),unit),catalog,Now,currentTownScene);
                }
                else
                {
                    var wire=LocalAuctionPackets.ReadCancel(packet.Body);subtype=wire.Subtype;
                    var listing=current.Account.Selected!.Gameplay.Auction.Listings.SingleOrDefault(l=>l.Id==wire.ListingId)
                        ??throw new InvalidDataException("Auction listing is absent");
                    if(listing.Subtype!=wire.Subtype)throw new InvalidDataException("Auction cancellation currency differs");
                    plan=LocalAuctionRules.Close(current.Account,current.Assets!,wire.ListingId,false,catalog,Now,currentTownScene);
                }
                LocalSocialParticipant after;byte[][] frames;
                using(var prepared=await auctions.PrepareAuctionAsync(current.Account,current.Assets!,plan,catalog,token))
                {
                    LocalAuctionRules.ValidatePrepared(current.Account,current.Assets!,plan,prepared);
                    after=new(prepared.ProposedAccount,prepared.ProposedAssets);frames=SuccessFrames(context.Client110Bridge,packet,after,subtype,mine:true);
                    var effects=new Dictionary<GameSession,CommandEffect>{{context.Session,new("LocalAuction",new Publication(after,
                        LocalAuctionReplayRules.Record(history,current.Account,action,context.NativeRequestIsNew)))}};
                    var committed=owners.TryCommit(effects,()=>{commitInvoked=true;try{prepared.Commit();return true;}catch(LocalEntryPersistenceException){return false;}},token);
                    if(committed is null)return await Reject("Auction listing transaction rolled back");
                }
                await owners.ReleaseReservationsAsync();sendingSuccess=true;await Send(context,frames,token);return new(packet.Opcode==183?"LocalAuctionListed":"LocalAuctionCancelled");
            }
            byte[] reply;byte[]? priceChat=null;ushort replyOpcode=packet.Opcode;LocalAuctionQuotes? nextQuotes=null;
            switch(packet.Opcode)
            {
                case 186:case 187:
                {
                    var wire=context.Client110Bridge?LocalAuctionPackets.ReadSearch110(packet.Opcode,packet.Body):LocalAuctionPackets.ReadSearch(packet.Opcode,packet.Body);subtype=wire.Subtype;
                    bool unsupportedExtra=context.Client110Bridge
                        ?wire.ExtraFlags3.Length>0&&wire.ExtraFlags3[2] is not (0 or 3)
                        :wire.ExtraFlags3.Length>0&&wire.ExtraFlags3[2]!=0;
                    bool unsupportedTail=context.Client110Bridge
                        ?HasUnsupportedClient110RawTail(wire.RawTail48)
                        :wire.RawTail48.Any(v=>v!=0);
                    if(wire.AdvancedFilter164.Any(v=>v!=0)||unsupportedExtra||unsupportedTail)
                        throw new InvalidDataException("This auction selector requires unsupported advanced item attributes");
                    var query=new LocalAuctionQuery(subtype,wire.Offset,wire.Category,
                        wire.Filters.Length==5?wire.Filters[0]:(byte)8,wire.Filters.Length==5?wire.Filters[3]:(byte)0,
                        wire.Filters.Length==5?wire.Filters[4]:(byte)0,wire.MinUpgrade,wire.MaxUpgrade,
                        wire.ExtraFlags3.Length>0?wire.ExtraFlags3[0]:(byte)0,
                        wire.ExtraFlags3.Length>0&&wire.ExtraFlags3[1]!=0?wire.ExtraFlags3[1]:(byte)31)
                        {ItemIds=wire.Keys.Select(k=>checked((uint)k.TemplateId)).ToImmutableArray(),OptionKeys=wire.Options.ToImmutableArray(),
                            Client110=context.Client110Bridge,MinimumPrice=wire.MinPrice,MaximumPrice=wire.MaxPrice};
                    var plan=LocalAuctionQueryRules.Prepare(query,catalog);long now=Now;
                    var result=await auctions.ReadAuctionPageAsync(plan,now,token);
                    nextQuotes=LocalAuctionQuoteRules.Issue(current.Account,result.Listings.Select(v=>v.Listing),packet.Sequence,context.NativeRequestPosition,currentTownScene);
                    var priceKeys=result.Listings.Select(v=>LocalAuctionPriceKey.From(v.Listing)).ToHashSet();
                    var averages=result.Sales.Where(s=>priceKeys.Contains(LocalAuctionPriceKey.From(s))).GroupBy(LocalAuctionPriceKey.From)
                        .ToDictionary(g=>g.Key,g=>LocalAuctionMarketRules.RecentAverage(g,now));
                    reply=context.Client110Bridge
                        ?LocalAuctionPackets.SearchReply110(subtype,result.Total,result.Listings.Select(v=>LocalAuctionPackets.SearchRow110(
                            v.Listing.Id,v.Listing.Price,Hours(v.Listing),Item(v.Listing),averages.GetValueOrDefault(LocalAuctionPriceKey.From(v.Listing),-1))).ToArray())
                        :LocalAuctionPackets.SearchReply(subtype,result.Total,result.Listings.Select(v=>LocalAuctionPackets.SearchRow(
                            v.Listing.Id,v.Listing.Price,Hours(v.Listing),Item(v.Listing),averages.GetValueOrDefault(LocalAuctionPriceKey.From(v.Listing),-1))).ToArray());
                    replyOpcode=186;break;
                }
                case 188:
                    subtype=LocalAuctionPackets.ReadSubtype(packet.Body);reply=Mine(context.Client110Bridge,current.Account.Selected!,subtype);break;
                case 189:
                    subtype=LocalAuctionPackets.ReadSubtype(packet.Body);reply=LocalAuctionPackets.BidsEmpty(subtype);break;
                case 182:
                {
                    var request=LocalAuctionPackets.ReadAverage(packet.Body);subtype=request.Subtype;
                    if(request.TemplateId<=0)throw new InvalidDataException("Auction average template is invalid");
                    int average=-1;
                    if(request.RawTailValue==0&&request.RawTailFlag==0)
                    {
                        uint itemId=checked((uint)request.TemplateId);
                        var key=subtype==0?new LocalAuctionPriceKey(itemId,0,request.Filters[0],request.Filters[1],request.Filters[2])
                            :new LocalAuctionPriceKey(itemId,1,0,0,0);
                        var book=await auctions.ReadAuctionBookAsync(itemId,token);long now=Now;
                        average=LocalAuctionMarketRules.RecentAverage(book.Sales.Where(s=>LocalAuctionPriceKey.From(s)==key),now);
                        var lowest=LocalAuctionMarketRules.LowestAsk(book.Listings,key,now);
                        string unit=subtype==0?"金币/个":"点券";
                        long denomination=subtype==1?catalog.GoldAmount(itemId):0;
                        string subject=subtype==0?"同品同属性":FormattableString.Invariant($"{denomination:N0}金币寄售");
                        if(lowest.HasValue&&(subtype==0||denomination>0))
                            priceChat=LocalChatPackets.Private(1,0,"[系统 拍卖行]",$"{subject}：近期成交均价{Price(average)}，当前在售最低价{Price(lowest)}。");
                        string Price(int? value)=>value is >0?FormattableString.Invariant($"{value:N0}{unit}"):"暂无";
                    }
                    reply=LocalAuctionPackets.AverageReply(subtype,average);break;
                }
                default:throw new ProtocolException("Unknown native auction operation");
            }
            owners.Commit(new Dictionary<GameSession,CommandEffect>{{context.Session,new("LocalAuctionQuote",new Publication(current,
                LocalAuctionReplayRules.Observe(owners.Snapshot(context).Get<LocalAuctionActions>(),current.Account,packet.Sequence,context.NativeRequestPosition),nextQuotes))}},static()=>{},token);
            await owners.ReleaseReservationsAsync();sendingSuccess=true;
            await Send(context,[Frame(1,replyOpcode,packet.Sequence,reply)],token);
            if(priceChat is not null)await Send(context,[Frame(0,LocalChatPackets.PrivateOpcode,packet.Sequence,priceChat)],token);
            return new("LocalAuctionRead");
        }
        catch(Exception error) when(!commitInvoked&&!sendingSuccess&&error is ProtocolException or InvalidDataException or OverflowException or LocalEntryLeaseException or LocalEntryPersistenceException)
        {return await Reject(error.Message);}
        finally{if(owners is not null)await owners.DisposeAsync();}

        async ValueTask<RouteResult> Reject(string reason)
        {
            if(owners is not null)await owners.ReleaseReservationsAsync();
            await context.RecordResultAsync("LocalAuctionRejected",reason);
            var (code,notice)=FailureFeedback(packet.Opcode,reason);
            // The gold-dialog dispatch table has no message for generic error 0x99.
            if(subtype==1&&code==0x99&&notice is null)notice="金币寄售操作失败，请刷新后重试。";
            var body=packet.Opcode==334?LocalAuctionPackets.PartialRejected(code):LocalAuctionPackets.Rejected(subtype,code);
            var ack=Frame(1,packet.Opcode==187?(ushort)186:packet.Opcode,packet.Sequence,body);
            await Send(context,notice is null?[ack]:[ack,Frame(0,LocalServerNoticePackets.Opcode,packet.Sequence,
                LocalServerNoticePackets.Announcement(notice))],token);
            return new("LocalAuctionRejected",reason);
        }
    }
    private RouteContext? OnlineOwner(RouteContext context,LocalAccountSnapshot account)
    {
        if(account.OwnerGuid==Guid.Empty||account.Phase==LocalEntryPhase.Exited)return null;
        return context.OnlinePeers?.Invoke().SingleOrDefault(p=>p.Session.Id==account.OwnerGuid&&p.Session.Snapshot.Active
            &&p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account==account.Account)
            ??throw new InvalidDataException("Auction seller's current account owner is unavailable");
    }
    private async Task<LocalSocialParticipant> ReadOwnerAsync(RouteContext context,SessionSnapshot snapshot,CancellationToken token)
    {
        var account=snapshot.Get<LocalAccountSnapshot>()??throw new LocalEntryLeaseException();
        if(!snapshot.Active||!LocalEntryRules.Owns(account,context.Session.Id))throw new LocalEntryLeaseException();
        var assets=account.Selected is null?null:snapshot.Get<LocalAssetsSnapshot>();
        var actual=await social.ReadSocialParticipantAsync(account,token);
        if(!Same(actual,new(account,assets)))throw new LocalEntryLeaseException();return actual;
    }
    private static LocalChannelTownScene? RequireTown(SessionSnapshot snapshot,Guid sessionId,LocalSocialParticipant participant)
    {
        var townScene=LocalChannelTownScene.CaptureTown(snapshot,sessionId,participant.Account) is {IsClient110Scene:true} lobby?lobby:null;
        if(participant.Account.Selected is null||participant.Assets is null
            ||!LocalAssetsRules.CanMove(participant.Account,snapshot.Get<LocalDungeonState>(),snapshot.Get<LocalTownRecovery>(),townScene))
            throw new InvalidDataException("Auction requires a ready town");
        if(snapshot.Get<LocalPlayerTradeState>() is {Active:true})
            throw new InvalidDataException("Auction is unavailable during player trade");
        return townScene;
    }
    private static bool Same(LocalSocialParticipant a,LocalSocialParticipant b)
        =>LocalAssetsRules.SameAccountFacts(a.Account,b.Account)&&(a.Assets is null?b.Assets is null:b.Assets is not null&&LocalItemRules.SameAssets(a.Assets,b.Assets));
    private byte[] Mine(bool client110Bridge,LocalCharacter character,byte subtype)
    {
        var active=character.Gameplay.Auction.Listings
            .Where(l=>l.Subtype==subtype&&l.Status==LocalAuctionStatus.Active&&l.ExpiresAt>Now)
            .OrderBy(l=>l.Id);
        return client110Bridge
            ?LocalAuctionPackets.MineReply110(subtype,0,active.Select(l=>LocalAuctionPackets.MineRow110(l.Id,l.Price,character.Name,Hours(l),Item(l))).ToArray())
            :LocalAuctionPackets.MineReply(subtype,0,active.Select(l=>LocalAuctionPackets.MineRow(l.Id,l.Price,character.Name,Hours(l),Item(l))).ToArray());
    }
    private byte Hours(LocalAuctionListing listing)=>checked((byte)Math.Clamp((listing.ExpiresAt-Now+3599)/3600,1,255));
    private static LocalBagItemView Item(LocalAuctionListing listing)=>listing.Item is {} item?AuctionItemView(item)
        :new(0,listing.ItemId,listing.Quantity,0,new byte[119],false);
    private static LocalBagItemView AuctionItemView(LocalItemAsset item)
    {
        var view=LocalAssetsModule.ItemView(item);
        if(!LocalWeiyangAssetRules.IsWeiyang(item.Template))return view;
        var row=item.Template.Kind==LocalItemKind.WeiyangOdd
            ?LocalWeiyangProjection.OddRow(item)
            :LocalWeiyangProjection.CompassRow(item);
        return view with {WeiyangAttributes16=row.Raw.AsSpan(128,16).ToArray()};
    }
    private byte[][] SuccessFrames(bool client110Bridge,WirePacket request,LocalSocialParticipant participant,byte subtype,bool mine)
    {
        var frames=new List<byte[]>{Frame(1,request.Opcode,request.Sequence,request.Opcode==334?LocalAuctionPackets.PartialAccepted():LocalAuctionPackets.Accepted(subtype))};
        frames.AddRange(RefreshFrames(client110Bridge,request.Sequence,participant,participant.Account.Selected?.Id));
        if(mine)frames.Add(Frame(1,188,request.Sequence,Mine(client110Bridge,participant.Account.Selected!,subtype)));
        return frames.ToArray();
    }
    private static byte[][] RefreshFrames(bool client110Bridge,ushort sequence,LocalSocialParticipant participant,ushort? mailCharacter)
    {
        var frames=new List<byte[]>();
        if(participant.Assets is {} assets)
        {
            frames.Add(Frame(0,13,sequence,client110Bridge?Client110AssetsSkillsModule.OrdinaryBagPacket110(assets):LocalAssetsModule.BagPacket(assets)));
            if(client110Bridge)
            {
                frames.Add(Frame(0,13,sequence,Client110AssetsSkillsModule.WeiyangOddBagPacket110(assets)));
                frames.Add(Frame(0,13,sequence,Client110AssetsSkillsModule.WeiyangCompassBagPacket110(assets)));
            }
            frames.Add(Frame(0,53,sequence,LocalEntryPackets.AccountWallet(assets.Cera,assets.HappyPoints)));
        }
        if(participant.Account.Selected is {} selected&&selected.Id==mailCharacter)
            frames.Add(Frame(0,99,sequence,LocalMailPackets.AlarmCount(LocalMailboxRules.Project(selected.Gameplay.Mailbox).Unread)));
        return frames.ToArray();
    }
    /// <summary>110CN 客户端 C186/C187 在未勾选高级筛选时，默认于 RawTail48 前 12B 填充 6 个 U16(2) 且后 36B 全 0。</summary>
    private static bool HasUnsupportedClient110RawTail(byte[] rawTail48)
    {
        if(rawTail48.Length==0)return false;
        int head=Math.Min(12,rawTail48.Length);
        for(int i=0;i+1<head;i+=2)
        {
            ushort v=(ushort)(rawTail48[i]|(rawTail48[i+1]<<8));
            if(v is not (0 or 2))return true;
        }
        for(int i=head;i<rawTail48.Length;i++)
            if(rawTail48[i]!=0)return true;
        return false;
    }
    private static byte[] Frame(byte cls,ushort opcode,ushort sequence,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,sequence,body);
    private static ValueTask Send(RouteContext context,IReadOnlyList<byte[]> frames,CancellationToken token)=>LocalSocialDelivery.SendFramesAsync(context,frames,token);
}
