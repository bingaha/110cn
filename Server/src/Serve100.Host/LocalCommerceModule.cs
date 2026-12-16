using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCommerceModule
{
    private static string AccountCargoFailure(ushort opcode,LocalCommerceOutcome outcome)
    {
        string reason=outcome.Result==LocalCommerceStatus.PersistenceFailure?"保存失败，请稍后重试。":outcome.Reason switch
        {
            "Account cargo opening state has changed"=>"账号金库状态已变化，请重新打开金库。",
            "Account cargo opening level is insufficient"=>"角色等级未达到账号金库的开通要求。",
            "Account cargo upgrade materials are insufficient"=>"扩容所需材料不足。",
            "Account cargo upgrade gold is insufficient"=>"扩容所需金币不足。",
            "Account cargo next stage requires its native cash purchase"=>"下一阶段需要在商城购买对应的扩容服务。",
            "Account cargo is already at its maximum stage"=>"账号金库已达到最大容量。",
            "Account cargo resource is unavailable"=>"账号金库配置暂不可用。",
            _=>"当前账号金库操作条件不满足，请重新确认。"
        };
        return (opcode==305?"开通账号金库":"扩容账号金库")+"失败："+reason;
    }

    internal static string GiftFailureMessage(LocalGiftFailure failure)=>failure switch
    {
        LocalGiftFailure.MissingSource=>"该位置已没有礼盒，请重新打开背包。",
        LocalGiftFailure.Locked=>"礼盒已锁定，请先解锁。",
        LocalGiftFailure.Expired=>"礼盒已过期。",
        LocalGiftFailure.TooEarly=>"尚未到该礼盒的使用时间。",
        LocalGiftFailure.Level=>"当前角色等级不符合礼盒要求。",
        LocalGiftFailure.Job=>"当前职业无法使用该礼盒。",
        LocalGiftFailure.Quantity=>"礼盒开启数量无效，请检查持有数量。",
        LocalGiftFailure.RequestType=>"开启方式与礼盒不符，请重新打开礼盒。",
        LocalGiftFailure.Selection=>"请选择该礼盒提供的奖励。",
        LocalGiftFailure.Materials=>"开启礼盒所需的材料不足。",
        LocalGiftFailure.Cooldown=>"礼盒仍在冷却中，请稍后再使用。",
        LocalGiftFailure.DailyLimit=>"该礼盒今天的使用次数已用完。",
        LocalGiftFailure.WeeklyLimit=>"该礼盒本周的使用次数已用完。",
        LocalGiftFailure.Inventory=>"奖励对应的物品栏空间不足，请清理背包后再开启。",
        LocalGiftFailure.Weight=>"领取奖励后将超过角色负重上限。",
        LocalGiftFailure.MaterialLimit=>"领取奖励后将超过该共用材料的堆叠上限。",
        LocalGiftFailure.GoldLimit=>"领取奖励后将超过可携带的金币上限。",
        LocalGiftFailure.CoinLimit=>"领取奖励后将超过复活币上限。",
        LocalGiftFailure.UnavailableReward=>"该礼盒的奖励暂不可领取。",
        LocalGiftFailure.Scene=>"当前场景无法开启礼盒，请返回城镇后再试。",
        _=>"当前无法开启此礼盒。"
    };
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> WithCatalog(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,ILocalCommerceCatalog catalog)
    {
        var projections=new ConditionalWeakTable<GameSession,PurchaseProjection>();
        return routes.Select(route=>new KeyValuePair<RouteKey,IFrameHandler>(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new CatalogHandler(handler,catalog,
            route.Key is {Transport:TransportKind.Game,Class:1,Opcode:120 or 143 or 64},projections))));
    }
    private sealed class PurchaseProjection
    {public Guid Owner;public long Epoch;public HashSet<uint> Sent=[];}
    private sealed class CatalogHandler(IFrameHandler inner,ILocalCommerceCatalog catalog,bool reportUnknown,
        ConditionalWeakTable<GameSession,PurchaseProjection> projections) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var limits=catalog.CashPurchaseLimits;
            var result=await inner.HandleAsync(packet,context with
                {CashPurchaseLimits=limits,CashPurchasePolicies=catalog.CashPurchasePolicies,CharacterCashPurchaseLimits=catalog.CharacterCashPurchaseLimits,
                    CharacterCashPurchasePolicies=catalog.CharacterCashPurchasePolicies},token);
            if(reportUnknown && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
            {
                uint[] unknown=assets.CashPurchases.Keys.Where(id=>!LocalNpcPurchaseRules.IsCounter(id)&&!LocalFestivalPurchaseBonusRules.IsCounter(id)&&!LocalMileagePurchaseRules.IsCounter(id)
                    &&!limits.ContainsKey(id)&&!catalog.AccountPurchaseCodes.Contains(id)).Order().ToArray();
                if(unknown.Length!=0)await context.RecordResultAsync("LocalCashPurchaseLimitsUnrecognized",
                    System.Text.Json.JsonSerializer.Serialize(new{Restrictions=unknown,Policy="History retained; unsupported products unavailable; snapshot contains qualified limits"}));
            }
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(catalog.AccountPurchaseCodes.Count!=0&&account?.Selected is not null&&LocalEntryRules.Owns(account,context.Session.Id)
                &&account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady
                &&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} current&&current.Owner==account.OwnerGuid&&current.Epoch==account.Epoch
                &&current.CharacterId==account.Selected.Id)
            {
                var projection=projections.GetOrCreateValue(context.Session);
                if(projection.Owner!=account.OwnerGuid||projection.Epoch!=account.Epoch)
                {projection.Owner=account.OwnerGuid;projection.Epoch=account.Epoch;projection.Sent.Clear();}
                var codes=catalog.AccountPurchaseCodes.Where(code=>!LocalFestivalPurchaseBonusRules.IsCounter(code)&&current.CashPurchases.TryGetValue(code,out var purchase)
                    &&purchase.Count>0&&!projection.Sent.Contains(code)).Order().ToArray();
                if(codes.Length!=0)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,68,packet.Sequence,
                        LocalCommercePackets.PurchasedCodes(codes)),token);
                    projection.Sent.UnionWith(codes);
                }
            }
            return result;
        }
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {
        foreach(ushort opcode in new ushort[]{18,21,22,23,26,64,95,96,134,160,305,306,307,308,393,510})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(opcode));
    }
    private sealed class Handler(ushort opcode) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalCommerceCommand command;
            try{command=Parse(packet);}catch(ProtocolException ex)
            {
                await context.RecordResultAsync("LocalCommerceRejected",System.Text.Json.JsonSerializer.Serialize(new{Opcode=opcode,Reason=ex.Message,ClientUI="NOT_OBSERVED"}));
                if(opcode==21)
                {
                    await RejectWithNotice("购买请求无效，请重新选择商品和数量。");
                    return new("LocalCommerceRejected",ex.Message);
                }
                if(opcode is 160 or 510)
                {
                    await RejectWithNotice("礼盒开启请求无效，请重新打开礼盒。");
                    return new("LocalCommerceRejected",ex.Message);
                }
                await Ack(opcode==18?LocalInventoryDiscardPackets.Rejected():opcode==64?LocalCommercePackets.CashRejected(packet.Body.Length>=11?BinaryPrimitives.ReadUInt32LittleEndian(packet.Body.AsSpan(7)):0):LocalCommercePackets.Rejected(opcode is 23 or 393?(ushort)0:opcode is 307 or 308?(ushort)10:(ushort)4));
                return new("LocalCommerceRejected",ex.Message);
            }
            var beforeClaim=command is LocalMailClaimCommand?context.Session.Snapshot.Get<LocalAssetsSnapshot>():null;
            var result=await context.Session.SubmitAsync(command,token);var outcome=result.Outcome as LocalCommerceOutcome??throw new ProtocolException("Commerce owner omitted its result");
            string detail=command is LocalNpcBuyCommand buy&&outcome.NpcPurchaseStage is {} stage
                ?System.Text.Json.JsonSerializer.Serialize(new
                    {Opcode=opcode,buy.Npc,buy.Shop,buy.Template,Job=outcome.Account.Selected?.Job,Stage=stage.ToString(),outcome.Reason,ClientUI="NOT_OBSERVED"})
                :command is LocalDisassembleCommand disassembly
                ?System.Text.Json.JsonSerializer.Serialize(new
                    {Opcode=opcode,disassembly.Npc,disassembly.Slots,outcome.Reason,outcome.DisassemblySource,
                        Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"})
                :System.Text.Json.JsonSerializer.Serialize(new
                    {Opcode=opcode,outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"});
            await context.RecordResultAsync("LocalCommerce"+outcome.Result,detail);
            if(outcome.Result==LocalCommerceStatus.LeaseLost)throw new ProtocolException("Commerce account owner is retired");
            if(command is LocalNpcBuyCommand && outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                if(outcome.Result==LocalCommerceStatus.Rejected&&outcome.Error==4)await Ack(LocalCommercePackets.Rejected(4));
                else await RejectWithNotice(NpcPurchaseFailure(outcome));
                return new("LocalCommerce"+outcome.Result,outcome.Reason);
            }
            if(command is LocalCashPackageOpenCommand && outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                if(outcome.Result==LocalCommerceStatus.PersistenceFailure)
                    await RejectWithNotice("礼盒开启结果保存失败，请稍后重试。");
                else if(opcode==160 && outcome.GiftFailure==LocalGiftFailure.Inventory && packet.Body.Length!=91)
                    await Ack(LocalCommercePackets.Rejected(4));
                else
                    await RejectWithNotice(GiftFailureMessage(outcome.GiftFailure));
                return new("LocalCommerce"+outcome.Result,outcome.Reason);
            }
            if(opcode is 307 or 308 && outcome.Result==LocalCommerceStatus.PersistenceFailure)
            {await Ack(LocalCommercePackets.Rejected(10));return new("LocalCommercePersistenceFailure",outcome.Reason);}
            if(opcode is 305 or 306 && outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await Ack(LocalCommercePackets.Rejected(outcome.Error));
                await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(AccountCargoFailure(opcode,outcome)));
                return new("LocalCommerce"+outcome.Result,outcome.Reason);
            }
            if(outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {await Ack(opcode==18?LocalInventoryDiscardPackets.Rejected():opcode==64?LocalCommercePackets.CashRejected(((LocalCashBuyCommand)command).Commodity,outcome.Result==LocalCommerceStatus.PersistenceFailure?(ushort)20:outcome.Error):LocalCommercePackets.Rejected(opcode is 23 or 393?(ushort)0:outcome.Error));
                if(command is LocalInventoryDiscardCommand or LocalSellCommand or LocalDisassembleCommand)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(InventoryFailure(command,outcome)));
                else if(command is LocalSkillMaterialConsumeCommand&&outcome.Result==LocalCommerceStatus.Rejected
                    &&outcome.Reason is LocalSkillMaterialConsumeRules.ReturningToTown or LocalSkillMaterialConsumeRules.DungeonSettling)
                    await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(outcome.Reason));
                return new("LocalCommerce"+outcome.Result,outcome.Reason);}
            if(command is LocalMailReadCommand)
            {
                await Ack(LocalMailPackets.OpenAccepted(LocalMailboxRules.Project(outcome.Account.Selected!.Gameplay.Mailbox).NotLoaded));
                await ProjectMailboxAsync(context,packet.Sequence,outcome.Account,token,opening:true);
                return new("LocalCommerce"+outcome.Result);
            }
            var assets=outcome.Assets??throw new ProtocolException("Commerce result omitted its committed assets");
            switch(command)
            {
                case LocalEquipmentMaterialConsumeCommand equipmentMaterial:
                    await Ack(LocalInventoryDiscardPackets.EquipmentMaterialAccepted(equipmentMaterial.Rows.Select(r=>new LocalDiscardRow(r.Action,r.Slot,r.Template,r.Count)).ToArray()));
                    await Bag();break;
                case LocalSkillMaterialConsumeCommand skillMaterial:
                    await Ack(LocalInventoryDiscardPackets.SkillMaterialAccepted(skillMaterial.Rows.Select(r=>new LocalDiscardRow(r.Action,r.Slot,r.Template,r.Count)).ToArray()));
                    await Bag();break;
                case LocalInventoryDiscardCommand discard:
                    await Ack(LocalInventoryDiscardPackets.Accepted(discard.Rows.Select(r=>new LocalDiscardRow(r.Action,r.Slot,r.Template,r.Count)).ToArray()));
                    await Bag();break;
                case LocalEquipmentRepairCommand repair:
                    await Ack(LocalEquipmentRepairPackets.Repaired(checked((uint)assets.Gold),repair.List,repair.Slot));
                    await Bag();
                    await Notice(14,LocalAssetsPackets.OrdinaryWornSet(assets.Worn.Select(View).ToArray()));break;
                case LocalAvatarBoxCommand box:
                    await GiftResult(box.Slot);await GiftBags();break;
                case LocalMagicSealCommand unseal:
                    var changed=LocalItemRules.All(assets).Single(r=>r.Location==0 && r.Slot==unseal.Slot);
                    byte[] update=LocalAssetsPackets.OrdinaryBagUpdate(checked((uint)assets.Gold),[View(changed)]);
                    // The result window reads the updated inventory; clear common command pending after the absolute update.
                    await Notice(14,update);await Ack([1]);break;
                case LocalCashPackageOpenCommand open:
                    if(opcode==160&&outcome.CargoStageGiftApplied)await Ack(LocalCommercePackets.CargoStageGiftOpened(open.Slot));
                    else if(opcode==160)await GiftResult(open.Slot);
                    else await Ack(LocalCommercePackets.CashPackageOpened(open.Slot));
                    await GiftBags();
                    if(outcome.GiftRewards.Any(reward=>reward.EpicPiece))
                        await Notice(LocalEpicBookPackets.Opcode,LocalEpicBookPackets.Snapshot(assets.EpicPieces));
                    if(outcome.RefreshPersonalCargo)await Notice(13,LocalAssetsModule.CargoPacket(assets,2));
                    break;
                case LocalNpcBuyCommand:
                    if(outcome.Grants.IsDefaultOrEmpty)throw new ProtocolException("NPC purchase omitted actual grant rows");
                    var first=outcome.Grants[0];var row=LocalItemRules.All(assets).Single(r=>r.InstanceId==first.InstanceId);
                    uint medal=checked((uint)LocalItemRules.All(assets).Where(r=>r.Location==0 && r.Slot==2 && r.Template.TemplateId==2).Sum(r=>(long)r.Count));
                    await Ack(LocalCommercePackets.Bought(checked((uint)assets.Gold),medal,checked((uint)assets.Cera),
                        LocalEquipmentSelectionPackets.CommerceView(View(row) with {Slot=first.Slot,TemplateId=first.TemplateId,
                            CountOrQuality=row.Template.Kind==LocalItemKind.Stackable?first.Granted:row.Attributes.QualitySeed})));
                    foreach(var extra in outcome.Grants.Skip(1))
                    {
                        var added=LocalItemRules.All(assets).Single(r=>r.InstanceId==extra.InstanceId);
                        await Notice(14,new PacketWriter().U8(added.Location).U16(1).Raw(LocalAssetsPackets.ItemRow(View(added))).Bytes());
                    }
                    if(!outcome.ExchangeCounts.IsDefaultOrEmpty)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,707,packet.Sequence,
                            LocalFateExchangeModule.CountsBody(outcome.ExchangeCounts)),token);
                    }
                    if(outcome.RefreshCommonInventory||!outcome.ExchangeCounts.IsDefaultOrEmpty)
                        await Notice(13,LocalAssetsModule.CommonInventoryPacket(assets));
                    await Bag();break;
                case LocalCashBuyCommand cash:
                    for(int i=0;i<cash.Commodities.Length;i++)
                        await Ack(LocalCommercePackets.CashBought(cash.Commodities[i],(uint)i,(uint)(cash.Commodities.Length-1),cash.Lines[i].Ordinary?-1:0));
                    await Notice(53,LocalEntryPackets.AccountWallet(assets.Cera,assets.HappyPoints));
                    await Notice(413,LocalMileagePackets.Snapshot(assets.Mileage.Balance,assets.Mileage.ByCashshop,assets.Mileage.Today));
                    await Bag();
                    if(outcome.RefreshCharacterSlots)await Notice(66,LocalPremiumPackets.CharacterSlots(LocalCharacterSlots.Capacity(assets.Premium)));
                    if(outcome.RefreshPersonalCargo)await Notice(13,LocalAssetsModule.CargoPacket(assets,2));
                    if(outcome.RefreshAccountCargo)await Notice(13,LocalAssetsModule.CargoPacket(assets,12));
                    if(outcome.RefreshAvatarCapacity || cash.Lines.Any(row=>!row.Ordinary))await Notice(13,LocalSpecialAssetsPackets.AvatarBag(
                        outcome.Account.Selected!.Gameplay.SpecialAssets.Items.Where(row=>row.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),outcome.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion));
                    if(outcome.RefreshNameTag)
                    {
                        var actor=LocalEntryModule.View(outcome.Account.Selected!);
                        await Notice(2,LocalActorProjection.Mode1(context,actor));
                        foreach(var runeProjection in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))await Notice(runeProjection.Opcode,runeProjection.Body);
                        await Notice(2,LocalActorProjection.Mode0(context,actor));
                    }
                    if(outcome.RefreshSkillStyles)
                    {
                        // Native Mode1 skips the local actor style; Mode0 applies its durable entitlement.
                        var actor=LocalEntryModule.View(outcome.Account.Selected!);
                        await Notice(2,LocalActorProjection.Mode1(context,actor));
                        foreach(var runeProjection in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))await Notice(runeProjection.Opcode,runeProjection.Body);
                        await Notice(2,LocalActorProjection.Mode0(context,actor));
                        await LocalSkillsModule.ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                    }
                    if(outcome.RefreshPets)
                    {
                        var special=outcome.Account.Selected!.Gameplay.SpecialAssets;
                        await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                        await Notice(105,LocalSpecialAssetsPackets.Creatures(special.Items.Where(row=>row.Pet is not null).Select(row=>LocalSpecialAssetsModule.CreatureView(row,special.TownDisplay,context.PetNames)).ToArray()));
                    }
                    if(assets.CashPurchases.Count!=0 || context.CharacterCashPurchaseLimits?.Count>0 || context.CashPurchasePolicies?.Count>0)
                        await Notice(851,CashLimitsPacket(assets,context.CashPurchaseLimits,
                            character:outcome.Account.Selected,characterLimits:context.CharacterCashPurchaseLimits,policies:context.CashPurchasePolicies,
                            characterPolicies:context.CharacterCashPurchasePolicies));
                    break;
                case LocalAccountCargoGoldCommand transfer:
                    await Ack(LocalAccountCargoPackets.GoldTransferred(outcome.Result==LocalCommerceStatus.Replayed?0u:transfer.Amount));
                    // Native ACK mutates carried gold by delta; absolute projections must follow it.
                    await Bag();await Notice(13,LocalAssetsModule.CargoPacket(assets,12));break;
                case LocalAccountCargoUpgradeCommand:
                    await Ack(LocalAccountCargoPackets.Accepted());await Bag();
                    await Notice(13,LocalAssetsModule.CargoPacket(assets,12));break;
                case LocalSellCommand sale:
                    await Ack(LocalCommercePackets.Sold(checked((uint)assets.Gold),sale.Rows.Select(r=>new LocalSaleRow(r.List,r.Slot,r.Count,0)).ToArray()));await Bag();break;
                case LocalDisassembleCommand dis:
                    await Ack(LocalCommercePackets.Disassembled(dis.List,dis.Tool,dis.Slots,outcome.Grants.Select(g=>(g.Slot,g.TemplateId,g.Granted)).ToArray()));await Bag();
                    if(dis.List==LocalWeiyangAssetRules.OddInventory)
                    {
                        await Notice(13,LocalWeiyangProjection.OddInventory(assets));
                        if(LocalWeiyangProjection.HasWorn(assets))
                        {
                            await Notice(2,LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true,assets));
                            foreach(var runeProjection in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))await Notice(runeProjection.Opcode,runeProjection.Body);
                        }
                    }
                    break;
                case LocalMailClaimCommand:
                    await Ack(LocalCommercePackets.Claimed(outcome.Claims));
                    var transfers=outcome.Account.Selected!.Gameplay.Mailbox.ClaimTransfers;
                    if(outcome.Apply&&beforeClaim is not null&&LocalInventoryAcquisitionModule.CanProjectDelta(beforeClaim,assets)
                        &&outcome.Claims.All(claim=>!transfers.TryGetValue(claim.Claim,out var transfer)
                            ||(!transfer.Source.Template.AccountCommonInventory
                                &&LocalItemRules.BagLocation(transfer.Source.Template) is 0 or LocalWeiyangAssetRules.OddInventory)))
                        await LocalInventoryAcquisitionModule.SendDeltaAsync(context,packet.Sequence,beforeClaim,assets,token);
                    else await Bag();
                    if(outcome.Claims.Any(claim=>outcome.Account.Selected!.Gameplay.Mailbox.Mails.Any(m=>m.MailId==claim.Mail
                        &&m.Attachments.Any(a=>a.ClaimId==claim.Claim&&a.Asset.Template.Kind==LocalItemKind.WeiyangOdd))))
                        await Notice(13,LocalWeiyangProjection.OddInventory(assets));
                    if(outcome.Claims.Any(claim=>outcome.Account.Selected!.Gameplay.Mailbox.Mails.Any(m=>m.MailId==claim.Mail
                        &&m.Attachments.Any(a=>a.ClaimId==claim.Claim&&a.Asset.Template.Kind==LocalItemKind.WeiyangCompass))))
                        await Notice(13,LocalWeiyangProjection.CompassInventory(assets));
                    if(outcome.Claims.Any(claim=>outcome.Account.Selected!.Gameplay.Mailbox.Mails.Any(m=>m.MailId==claim.Mail
                        &&m.Attachments.Any(a=>a.ClaimId==claim.Claim&&a.Asset.Template.AccountCommonInventory))))
                        await Notice(13,LocalAssetsModule.CommonInventoryPacket(assets));
                    await Mail();break;
                case LocalMailChangeCommand change:
                    await Ack(LocalCommercePackets.MailChanged(change.Ids,change.State));await Mail();break;
                default:throw new ProtocolException("Commerce wire command unsupported");
            }
            return new("LocalCommerce"+outcome.Result);
            ValueTask Ack(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
            async ValueTask RejectWithNotice(string message)
            {
                await Ack(LocalCommercePackets.Rejected(0));
                await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(message));
            }
            ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,packet.Sequence,body),token);
            async ValueTask Bag()
            {
                await Notice(13,LocalAssetsModule.BagPacket(assets));
                if(assets.Items.Any(row=>row.Location==7))await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                if(assets.Items.Any(row=>row.Location==LocalMedalInventory.Location))await Notice(13,LocalAssetsModule.MedalPacket(assets));
            }
            ValueTask GiftResult(ushort sourceSlot)
            {
                List<LocalSelectionBoxReward> all;
                if(!outcome.GiftRewards.IsDefaultOrEmpty)
                {
                    // 以实际抽到的奖励为准。背包差异反推会漏掉帐号共同库存/共享材料的合并行
                    // （那些行不在Location==0），导致回包缺项或为空、客户端断线。
                    var ordinary=LocalItemRules.All(assets).ToDictionary(row=>row.InstanceId);
                    var grantedById=outcome.Grants.Where(g=>ordinary[g.InstanceId].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.WeiyangCompass))
                        .GroupBy(g=>g.TemplateId).ToDictionary(g=>g.Key,g=>new Queue<LocalItemAsset>(g.Select(row=>ordinary[row.InstanceId])));
                    var specialById=outcome.GiftSpecialGrants.GroupBy(s=>s.Template.TemplateId)
                        .ToDictionary(g=>g.Key,g=>new Queue<LocalSpecialAsset>(g));
                    all=new List<LocalSelectionBoxReward>();
                    foreach(var r in outcome.GiftRewards)
                    {
                        if(r.Wallet is {} w)
                        {
                            if(w.HappyPoints>0)all.Add(new(r.TemplateId,r.Count,0));
                            if(w.Gold>0)all.Add(new(0,(uint)w.Gold,0));
                            if(w.Coin>0)all.Add(new(1,(uint)w.Coin,0));
                            continue;
                        }
                        byte attach=outcome.GiftRewardAttachTypes.GetValueOrDefault(r.TemplateId,r.AttachType);
                        if(r.Template is {Kind:LocalItemKind.Stackable or LocalItemKind.WeiyangCompass})all.Add(new(r.TemplateId,r.Count,attach));
                        else for(uint n=0;n<r.Count;n++)
                        {
                            uint quantity;
                            if(r.SpecialProduct is {} sp)
                            {
                                if(!specialById.TryGetValue(r.TemplateId,out var queue)||!queue.TryDequeue(out var row))
                                    throw new ProtocolException("Gift result omitted a committed special instance");
                                quantity=sp.Template.Kind==LocalSpecialItemKind.Avatar?1u:row.Pet?.NativeSerial??row.Attributes.QualitySeed;
                            }
                            else
                            {
                                if(!grantedById.TryGetValue(r.TemplateId,out var queue)||!queue.TryDequeue(out var row))
                                    throw new ProtocolException("Gift result omitted a committed equipment instance");
                                quantity=row.Attributes.QualitySeed;
                            }
                            all.Add(new(r.TemplateId,quantity,attach));
                        }
                    }
                }
                else
                {
                    var ordinary=outcome.Grants.Select(grant=>
                    {
                        var item=LocalItemRules.All(assets).Single(r=>r.InstanceId==grant.InstanceId);
                        return new LocalSelectionBoxReward(grant.TemplateId,item.Template.Kind is LocalItemKind.Stackable or LocalItemKind.WeiyangCompass?grant.Granted:item.Attributes.QualitySeed,
                            outcome.GiftRewardAttachTypes[grant.TemplateId]);
                    });
                    var special=outcome.GiftSpecialGrants.Select(row=>new LocalSelectionBoxReward(row.Template.TemplateId,
                        row.Template.Kind==LocalSpecialItemKind.Avatar?1:row.Pet?.NativeSerial??row.Attributes.QualitySeed,
                        outcome.GiftRewardAttachTypes[row.Template.TemplateId]));
                    var wallet=new List<LocalSelectionBoxReward>();
                    if(outcome.GiftGold>0)wallet.Add(new(0,outcome.GiftGold,0));
                    if(outcome.GiftCoins>0)wallet.Add(new(1,outcome.GiftCoins,0));
                    all=ordinary.Concat(special).Concat(wallet).ToList();
                }
                return Ack(LocalCommercePackets.SelectionBoxOpened(outcome.OpenedBoxTemplate,sourceSlot,all.ToArray(),
                    command is LocalCashPackageOpenCommand opened?opened.OpenCount:1));
            }
            async ValueTask GiftBags()
            {
                await Bag();var special=outcome.Account.Selected!.Gameplay.SpecialAssets;
                if(!outcome.Grants.IsDefaultOrEmpty&&outcome.Grants.Any(row=>row.Location==LocalWeiyangAssetRules.CompassInventory))
                    await Notice(13,LocalWeiyangProjection.CompassInventory(assets));
                if(outcome.GiftSpecialGrants.Any(row=>row.Template.Kind==LocalSpecialItemKind.Avatar))
                    await Notice(13,LocalSpecialAssetsPackets.AvatarBag(special.Items.Where(row=>row.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),special.AvatarExpansion));
                if(outcome.GiftSpecialGrants.Any(row=>row.Template.Kind is LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact))
                {
                    await Notice(13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                    await Notice(105,LocalSpecialAssetsPackets.Creatures(special.Items.Where(row=>row.Pet is not null).Select(row=>LocalSpecialAssetsModule.CreatureView(row,special.TownDisplay,context.PetNames)).ToArray()));
                }
                if(outcome.GiftSpecialGrants.Any(row=>row.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone))
                {
                    await Notice(13,LocalSpecialAssetsModule.RuneBagPacket(outcome.Account.Selected!));
                    await Notice(14,LocalSpecialAssetsModule.RuneWornPacket(outcome.Account.Selected!));
                }
            }
            ValueTask Mail(bool opening=false)=>ProjectMailboxAsync(context,packet.Sequence,outcome.Account,token,opening);
        }
        private static string NpcPurchaseFailure(LocalCommerceOutcome outcome)
        {
            if(outcome.Result==LocalCommerceStatus.PersistenceFailure)return "购买未完成，请稍后重试。";
            return outcome.Reason switch
            {
                "Insufficient gold" or "Insufficient NPC purchase gold"=>"购买所需金币不足。",
                "Insufficient NPC purchase materials" or "Insufficient unexpired Seria account common coins"=>"购买所需材料不足。",
                string reason when reason.StartsWith("Insufficient eligible NPC purchase material:",StringComparison.Ordinal)=>"购买所需材料不足。",
                "NPC purchase limit reached" or "Seria account daily purchase limit reached"=>"该商品已达到购买上限。",
                "Carried inventory weight would exceed the character limit"=>"购买后将超过角色负重上限。",
                _=>outcome.NpcPurchaseStage switch
                {
                    LocalNpcPurchaseStage.MerchantEligibility or LocalNpcPurchaseStage.SceneEligibility=>"当前地点或剧情阶段无法使用该商店。",
                    LocalNpcPurchaseStage.ProductCatalog=>"该商品在当前商店不可购买。",
                    LocalNpcPurchaseStage.PurchaseRules=>"购买条件未满足，请检查角色资格和购买数量。",
                    _=>"购买未完成，请稍后重试。"
                }
            };
        }
        private static string InventoryFailure(LocalCommerceCommand command,LocalCommerceOutcome outcome)
        {
            string action=command switch
            {
                LocalSellCommand=>"出售",LocalInventoryDiscardCommand=>"丢弃",LocalDisassembleCommand=>"分解",
                _=>throw new InvalidOperationException("Unsupported inventory failure command")
            };
            string reason=outcome.Result==LocalCommerceStatus.PersistenceFailure?"物品保存失败，请稍后重试。":outcome.Reason switch
            {
                "Disassembly equipment upgrade state is unsupported"=>"所选装备含未支持的改造状态或未净化的异界气息。",
                "Disassembly equipment upgrade core is inconsistent"=>"装备属性数据不一致，请联系管理员处理。",
                "Acquired equipment forbids disassembly"=>"该装备禁止分解。",
                "PVF prohibits equipment disassembly"=>"该装备的资源规则禁止分解。",
                "Asset destination category is full"=>"分解材料所在物品栏已满，请整理对应栏位。",
                "Carried gold would exceed the prepared level limit"=>"角色携带金币已达到上限，请先存入金库或减少携带金币。",
                "Sale product is unavailable or requires unsupported rules"=>"该物品不允许出售或出售规则尚未接入。",
                "Inventory discard source template changed"=>"该栏位的物品已变化，请重新选择。",
                "Inventory discard quantity exceeds source"=>"丢弃数量超过当前持有数量。",
                "Inventory discard slot is not open"=>"该背包栏位尚未开放。",
                "Inventory discard item type is unsupported"=>"该类型物品暂不支持丢弃。",
                "Inventory discard permission is unavailable"=>"当前规则不允许丢弃该物品。",
                "Inventory discard resource does not match the item" or "Inventory discard resource policy is unavailable"=>"暂时无法确认该物品的丢弃规则。",
                "Sale amount exceeds source quantity"=>"出售数量超过当前持有数量。",
                "Sale sources invalid or repeated"=>"出售列表无效，请重新选择物品。",
                "Disassembly reward pool is invalid"=>"暂时无法发放该装备的分解产物。",
                "Asset source quantity, lock, expiry or identity changed"=>"物品已锁定、已到期或数量发生变化，请检查后重试。",
                "Sale source is absent" or "Disassembly source is absent" or "Inventory discard source is absent"=>"该位置已没有物品，请重新打开背包。",
                "Shop wire NPC has no visible qualified placement in the current area/story phase"=>"当前商店不可用，请重新打开可交易的NPC商店。",
                _=>"当前物品状态不满足操作条件，请重新确认物品数量及所在位置。"
            };
            return action+"失败："+reason;
        }
        private LocalCommerceCommand Parse(WirePacket packet)
        {
            switch(opcode)
            {
                case 307:case 308:
                    return new LocalAccountCargoGoldCommand(packet.Sequence,opcode==307,LocalAccountCargoPackets.ReadGold(packet.Body));
                case 305:case 306:
                    LocalAccountCargoPackets.Read(packet.Body);return new LocalAccountCargoUpgradeCommand(packet.Sequence,opcode==305);
                case 18:
                    var discard=LocalInventoryDiscardPackets.Read(packet.Body);
                    var rows=discard.Rows.Select(r=>new LocalInventoryDiscardLine(r.Action,r.Slot,r.Template,r.Count)).ToImmutableArray();
                    // The shared native sender appends its one-shot skip marker
                    // independently of operation. It never bypasses server eligibility.
                    if(discard.State<=1&&rows.All(r=>r.Action==3))
                        return new LocalEquipmentMaterialConsumeCommand(packet.Sequence,discard.List,discard.Context,discard.State,rows);
                    if(rows.All(r=>r.Action==2))
                        return new LocalSkillMaterialConsumeCommand(packet.Sequence,discard.List,discard.Context,discard.State,rows);
                    if(rows.All(r=>r.Action==1))
                        return new LocalInventoryDiscardCommand(packet.Sequence,discard.List,discard.Context,discard.State,rows);
                    throw new ProtocolException("Unsupported native inventory material operation");
                case 23:var repair=LocalEquipmentRepairPackets.Read(packet.Body);return new LocalEquipmentRepairCommand(packet.Sequence,repair.List,repair.Slot,repair.Npc,repair.Mode,repair.Quick);
                case 393:var unseal=LocalMagicSealPackets.ReadUnseal(packet.Body);return new LocalMagicSealCommand(packet.Sequence,unseal.EquipmentSlot,unseal.ScrollSlot);
                case 160:var selected=LocalCommercePackets.ReadGiftBoxUse(packet.Body);return new LocalCashPackageOpenCommand(packet.Sequence,selected.Slot)
                    {RequestOpcode=160,Category=selected.Category,Subcategory=selected.Subcategory,RandomRequest=selected.Random,
                        OpenCount=selected.OpenCount,Body=ImmutableArray.Create(packet.Body.ToArray()),
                        Candidates=selected.Candidates.Select(c=>new LocalGiftBoxRequestChoices(
                            c.Items.Select(id=>new LocalGiftBoxSelection(id,0)).ToImmutableArray(),
                            c.Attributes.Select(a=>new LocalGiftBoxAttributeSelection(a.TemplateId,a.Ability)).ToImmutableArray())
                            {Runes=c.Runes.Select(r=>new Serve100.Game.LocalGiftBoxRuneSelection(r.TemplateId,r.First,r.Second,r.Third)).ToImmutableArray()}).ToImmutableArray()};
                case 510:var box=LocalCommercePackets.ReadGiftBoxOpen(packet.Body);return new LocalCashPackageOpenCommand(packet.Sequence,box.Slot)
                    {Selections=box.Selections.Select(s=>new LocalGiftBoxSelection(s.TemplateId,s.Option)).ToImmutableArray(),Body=ImmutableArray.Create(packet.Body.ToArray())};
                case 21:var buy=LocalCommercePackets.ReadBuy(packet.Body);return new LocalNpcBuyCommand(packet.Sequence,buy.TemplateId,buy.Count,buy.Npc,buy.Shop);
                case 22:var sale=LocalCommercePackets.ReadSale(packet.Body);return new LocalSellCommand(packet.Sequence,sale.Npc,sale.Shop,sale.Rows.Select(r=>new LocalSaleInput(r.List,r.Slot,r.Count)).ToImmutableArray());
                case 26:var dis=LocalCommercePackets.ReadDisassembly(packet.Body);return new LocalDisassembleCommand(packet.Sequence,dis.List,dis.ToolSlot,dis.Npc,dis.Slots.ToImmutableArray())
                    {Body=ImmutableArray.Create(packet.Body.ToArray())};
                case 64:
                    var cash=LocalCommercePackets.ReadCashSelections(packet.Body);
                    return new LocalCashBuyCommand(packet.Sequence,cash.Select(row=>row.Commodity).ToImmutableArray())
                        {Selections=cash.Select(row=>new LocalCashBuySelection(row.Commodity,row.AvatarFlag,row.AbilityId,row.PurchaseModel)
                            {CouponTemplate=row.CouponTemplate,CouponSlot=row.CouponSlot,MileagePage=row.MileagePage}).ToImmutableArray()};
                case 95:var claim=LocalCommercePackets.ReadMail(packet.Body,false);return new LocalMailClaimCommand(packet.Sequence,claim.Ids.ToImmutableArray());
                case 96:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalMailReadCommand();
                case 134:var change=LocalCommercePackets.ReadMail(packet.Body,true);return new LocalMailChangeCommand(packet.Sequence,change.Ids.ToImmutableArray(),change.State);
                default:throw new ProtocolException("Commerce opcode unsupported");
            }
        }
    }
    private static LocalBagItemView View(LocalItemAsset row)=>LocalAssetsModule.ItemView(row);
    public static byte[] CashLimitsPacket(LocalAssetsSnapshot assets,IReadOnlyDictionary<uint,uint>? limits=null,DateTimeOffset? now=null,
        LocalCharacter? character=null,IReadOnlyDictionary<uint,uint>? characterLimits=null,IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? policies=null,
        IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? characterPolicies=null)
    {
        // The no-catalog overload retains the preexisting, proven schema9 restriction only.
        limits??=System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty.Add(310,1);
        if(limits.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is 0 or >byte.MaxValue))
            throw new ProtocolException("Cash purchase limit definition is invalid");
        if(policies is not null && policies.Any(row=>row.Value is null || !limits.TryGetValue(row.Key,out uint limit)
            || limit!=row.Value.Limit || row.Value.Period is not (LocalCashPurchasePeriod.Daily or LocalCashPurchasePeriod.Weekly or LocalCashPurchasePeriod.Monthly)))
            throw new ProtocolException("Account cash purchase period disagrees with the frozen catalog");
        var instant=now??DateTimeOffset.UtcNow;
        var rows=limits.Select(row=>
        {
            var period=policies?.GetValueOrDefault(row.Key)?.Period??LocalCashPurchasePeriod.Weekly;
            var purchase=assets.CashPurchases.GetValueOrDefault(row.Key);
            var window=LocalCashPurchaseLimits.Resolve(period,instant,purchase);
            uint remaining=window.Future || window.Used>=row.Value?0:row.Value-window.Used;
            return(row.Key,checked((uint)window.Reset),remaining);
        }).ToList();
        if(characterLimits is {Count:>0})
        {
            if(character is null || character.Gameplay.CharacterCashPurchases is not {} purchases
                || characterLimits.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is 0 or >byte.MaxValue || limits.ContainsKey(row.Key))
                || purchases.Count>4096 || purchases.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is null
                    || row.Value.PeriodStart<=0 || row.Value.Count>byte.MaxValue))
                throw new ProtocolException("Character cash purchase projection is unavailable or invalid");
            if(characterPolicies is not null&&characterPolicies.Any(row=>row.Value is null||!characterLimits.TryGetValue(row.Key,out uint limit)
                ||limit!=row.Value.Limit||row.Value.Period is not (LocalCashPurchasePeriod.Daily or LocalCashPurchasePeriod.Lifetime)))
                throw new ProtocolException("Character cash period disagrees with the frozen catalog");
            foreach(var row in characterLimits)
            {
                var purchase=purchases.GetValueOrDefault(row.Key);
                var period=characterPolicies?.GetValueOrDefault(row.Key)?.Period??LocalCashPurchasePeriod.Daily;
                var window=LocalCashPurchaseLimits.Resolve(period,instant,purchase);
                uint remaining=window.Future||window.Used>=row.Value?0:row.Value-window.Used;
                rows.Add((row.Key,checked((uint)window.Reset),remaining));
            }
        }
        return LocalCommercePackets.CashPurchaseLimits(rows.OrderBy(row=>row.Key).ToArray());
    }
    public static (ushort Opcode,byte[] Body)[] MailboxProjection(LocalAccountSnapshot account,bool announceUnread=true)
    {
        var page=LocalMailboxRules.Project(account.Selected!.Gameplay.Mailbox);
        var pages=LocalMailPackets.MailboxPages(Mails(page),page.NotLoaded).Select(body=>((ushort)97,body));
        return announceUnread?[..pages,(99,LocalMailPackets.AlarmCount(page.Unread))]:[..pages];
    }
    public static async ValueTask ProjectMailboxAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,CancellationToken token,bool opening=false,bool reset=false)
    {
        if(context.Client110Bridge)
        {
            await Client110AssetsSkillsModule.ProjectMailbox110Async(context,sequence,account,token,opening,reset);
            return;
        }
        var effect=await context.Session.SubmitAsync(new LocalMailAlarmCommand(opening,reset),token);
        var (plan,page)=MailAlarmProjection(effect,account);
        var bodies=LocalMailPackets.MailboxPages(Mails(page),page.NotLoaded);
        byte[]? alarm=plan.Count is {} count?LocalMailPackets.AlarmCount(count):null;
        foreach(var body in bodies)await Notice(97,body);
        if(alarm is not null)await Notice(99,alarm);
        await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan),token);
        ValueTask Notice(ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,body),token);
    }
    public static async ValueTask ProjectMailAlarmAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalMailAlarmCommand(),token);
        var (plan,_)=MailAlarmProjection(effect,account);
        if(plan.Count is {} count)await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,99,sequence,LocalMailPackets.AlarmCount(count)),token);
        await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan),token);
    }
    private static (LocalMailAlarmPlan Plan,LocalMailboxPage Page) MailAlarmProjection(SessionResult effect,LocalAccountSnapshot expected)
    {
        if(effect.Outcome is not LocalMailAlarmOutcome {Plan:{} plan,Account:{Selected:{} character} account})
            throw new ProtocolException("Mailbox projection lost its notification owner");
        // A committed delivery can advance the same owner while Host sends other
        // town projections. Use the snapshot frozen with the alarm plan, keeping
        // the caller's original owner/epoch/character fence.
        if(expected.Selected is not {} prior || plan.Next.Owner!=expected.OwnerGuid || plan.Next.Epoch!=expected.Epoch
            || plan.Next.CharacterId!=prior.Id || plan.Next.Owner!=account.OwnerGuid || plan.Next.Epoch!=account.Epoch
            || plan.Next.CharacterId!=character.Id || plan.Revision!=character.Revision)
            throw new ProtocolException("Mailbox projection differs from its current notification owner");
        var page=LocalMailboxRules.Project(character.Gameplay.Mailbox);
        if(plan.UnreadStamp!=page.UnreadStamp || !plan.Next.ObservedUnread.SetEquals(page.UnreadIds))
            throw new ProtocolException("Mailbox projection differs from its frozen notification plan");
        return(plan,page);
    }
    private static LocalMailView[] Mails(LocalMailboxPage page)=>page.Mails.Select(m=>new LocalMailView(m.MailId,m.Sender,m.Body,m.Gold,m.Created,
        m.Attachments.Select(a=>new LocalMailAttachmentView(a.ClaimId,LocalEquipmentSelectionPackets.CommerceView(View(a.Asset) with
            {CountOrQuality=a.Asset.Template.Kind==LocalItemKind.Stackable?a.Asset.Count:a.Asset.Attributes.QualitySeed}),a.Claimed)
            {Odd=a.Asset.Template.Kind==LocalItemKind.WeiyangOdd?LocalWeiyangProjection.OddRow(a.Asset):null}).ToArray(),m.Read,m.Saved,m.Deleted,m.GoldClaimed)).ToArray();
}
