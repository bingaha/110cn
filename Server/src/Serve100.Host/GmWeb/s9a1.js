'use strict';
// Browser and node tests share these mutation and recovery rules.
const GmBatch = (() => {
  const storageKey = 's9a1-gm-mail-v1';
  const kindOf = record => record.kind || 'mail';
  const pending = record => !['confirmed','rejected'].includes(record.status);
  const sourceFor = (state, kind) => kind === 'credit' ? state?.creditSourceIdentity : state?.sourceIdentity;
  const belongs = (record, state) => !!sourceFor(state,kindOf(record)) && record.request.sourceIdentity === sourceFor(state,kindOf(record));
  const slotNames = ['first','second','third','fourth'];
  const mountingLabels = ['辟邪玉词条','红色词条','蓝色词条','绿色词条'];
  function freezeCopy(value) {
    if (!value || typeof value !== 'object') return value;
    return Object.freeze(Array.isArray(value) ? value.map(freezeCopy) : Object.fromEntries(Object.entries(value).map(([key,item]) => [key,freezeCopy(item)])));
  }
  function weiyangTemplate(catalog, templateId, sourceIdentity) {
    if (catalog?.ready !== true || !Array.isArray(catalog.templates) ||
      catalog.sourceIdentity && sourceIdentity && catalog.sourceIdentity !== sourceIdentity) return null;
    const matches = catalog.templates.filter(row => row?.templateId === templateId);
    if (matches.length !== 1) return null;
    const template = matches[0];
    if (!Number.isSafeInteger(templateId) || templateId < 1 || !template.name || ![0,1].includes(template.subType) ||
      !Number.isSafeInteger(template.rarity) || !Array.isArray(template.slots) || template.slots.length < 1 || template.slots.length > 4) return null;
    for (const slot of template.slots) {
      if (!slot || !(template.subType === 0 ? slot.mountingId === 0 : [1,2,3].includes(slot.mountingId)) || !Array.isArray(slot.options) || !slot.options.length) return null;
      const types = new Set();
      for (const option of slot.options) {
        if (!option || !Number.isSafeInteger(option.typeId) || option.typeId < 1 || types.has(option.typeId) || !(option.label || option.key) ||
          !Number.isSafeInteger(option.minimum) || !Number.isSafeInteger(option.maximum) || option.minimum > option.maximum || option.minimum === 0 && option.maximum === 0) return null;
        types.add(option.typeId);
      }
    }
    return template;
  }
  function validateWeiyang(catalog, templateId, spec, sourceIdentity) {
    const template = weiyangTemplate(catalog,templateId,sourceIdentity);
    if (!template) throw Error('定制索引或模板不可用，请更新索引并核对数据源后重试。');
    if (!spec?.state || !slotNames.every(key => Object.hasOwn(spec.state,key))) throw Error('定制词条必须包含完整四槽状态。');
    const state = {};
    slotNames.forEach((key,index) => {
      const value = spec.state[key], slot = template.slots[index];
      if (!slot) {
        if (value !== null) throw Error('模板未开放的词条槽必须为空。');
        state[key] = null; return;
      }
      const option = slot.options.find(option => option.typeId === value?.typeId);
      if (!option || value.mountingId !== slot.mountingId) throw Error(`第 ${index + 1} 槽词条类型或颜色无效。`);
      if (!Number.isSafeInteger(value.value) || value.value === 0 || value.value < option.minimum || value.value > option.maximum) throw Error(`第 ${index + 1} 槽数值须为 ${option.minimum}–${option.maximum} 的整数，且不能为 0。`);
      state[key] = {typeId:value.typeId,value:value.value,mountingId:value.mountingId};
    });
    return freezeCopy({state});
  }
  function weiyangSummary(catalog, templateId, spec) {
    const template = weiyangTemplate(catalog,templateId);
    if (!template) return '定制词条索引不可用';
    return template.slots.map((slot,index) => {
      const value = spec.state[slotNames[index]], option = slot.options.find(option => option.typeId === value?.typeId);
      return `第 ${index + 1} 槽 · ${slot.label || mountingLabels[slot.mountingId]} · ${option?.label || option?.key || '词条无效'} = ${value?.value}`;
    }).join('\n');
  }
  function randomUuid(provider = crypto) {
    if (provider.randomUUID) return provider.randomUUID();
    // getRandomValues also works on HTTP origins where randomUUID is absent.
    const bytes = provider.getRandomValues(new Uint8Array(16));
    bytes[6] = (bytes[6] & 15) | 64; bytes[8] = (bytes[8] & 63) | 128;
    const hex = [...bytes].map(value => value.toString(16).padStart(2,'0')).join('');
    return `${hex.slice(0,8)}-${hex.slice(8,12)}-${hex.slice(12,16)}-${hex.slice(16,20)}-${hex.slice(20)}`;
  }
  function read(storage) {
    const value = JSON.parse(storage.getItem(storageKey) || '[]');
    if (!Array.isArray(value) || value.some(row => !row?.request?.requestId)) throw Error('发放记录格式异常，请保留浏览器数据后检查。');
    for (const row of value) row.request = freezeCopy(row.request);
    return value;
  }
  function persist(storage, batch) {
    const rows = read(storage), replacements = new Map(batch.map(row => [row.request.requestId, row]));
    const next = rows.map(row => replacements.get(row.request.requestId) || row);
    const ids = new Set(rows.map(row => row.request.requestId));
    for (const row of batch) if (!ids.has(row.request.requestId)) next.push(row);
    const trimmed = next.length > 300 ? next.slice(next.length - 300) : next;
    storage.setItem(storageKey, JSON.stringify(trimmed));
  }
  function removeRecords(storage, predicate) {
    const rows = read(storage).filter(row => !predicate(row));
    storage.setItem(storageKey, JSON.stringify(rows));
    return rows.length;
  }
  function targets(characters, kind) {
    if (!characters.length || characters.length > 10000) throw Error('请先选择至少 1 个角色。');
    const seenCharacters = new Set(), seenAccounts = new Set(), selected = [];
    for (const row of characters) {
      if (!Number.isSafeInteger(row.characterId) || row.characterId < 1 || row.characterId > 65535) throw Error('角色编号无效。');
      if (seenCharacters.has(row.characterId)) continue;
      seenCharacters.add(row.characterId);
      if (kind === 'credit') {
        if (row.account === undefined || row.account === null || String(row.account).trim() === '') throw Error('角色缺少真实账号信息，无法安全充值。');
        const account = String(row.account);
        if (seenAccounts.has(account)) continue;
        seenAccounts.add(account);
      }
      selected.push(row);
    }
    return selected;
  }
  function extractMailExtras(options) {
    const extras = {};
    const notes = [];
    if (typeof options.sender === 'string' && options.sender.trim()) {
      extras.sender = options.sender.trim();
      notes.push(`发件人：${extras.sender}`);
    }
    if (typeof options.title === 'string' && options.title.trim()) {
      extras.title = options.title.trim();
      notes.push(`标题：${extras.title}`);
    }
    if (typeof options.body === 'string' && options.body.trim()) {
      extras.body = options.body.trim();
    }
    if (options.gold !== undefined && options.gold !== null && options.gold !== 0) {
      if (!Number.isSafeInteger(options.gold) || options.gold < 1 || options.gold > 999999999)
        throw Error('随信金币须为 1–999,999,999 的整数。');
      extras.gold = options.gold;
      notes.push(`金币：${options.gold.toLocaleString()}`);
    }
    if (options.qualityPercent !== undefined && options.qualityPercent !== null && options.qualityPercent !== 0) {
      if (!Number.isSafeInteger(options.qualityPercent) || options.qualityPercent < 1 || options.qualityPercent > 100)
        throw Error('装备品级须为 1–100 的整数。');
      extras.qualityPercent = options.qualityPercent;
      notes.push(options.qualityPercent === 100 ? '品级：最上级(100%)' : `品级：${options.qualityPercent}%`);
    }
    if (options.reinforcement !== undefined && options.reinforcement !== null && options.reinforcement !== 0) {
      if (!Number.isSafeInteger(options.reinforcement) || options.reinforcement < 1 || options.reinforcement > 31)
        throw Error('强化等级须为 0–31 的整数。');
      extras.reinforcement = options.reinforcement;
      notes.push(`强化 +${options.reinforcement}`);
    }
    if (options.forge !== undefined && options.forge !== null && options.forge !== 0) {
      if (!Number.isSafeInteger(options.forge) || options.forge < 1 || options.forge > 8)
        throw Error('锻造等级须为 0–8 的整数。');
      extras.forge = options.forge;
      notes.push(`锻造 +${options.forge}`);
    }
    if (options.amplificationType !== undefined && options.amplificationType !== null && options.amplificationType !== 0) {
      if (!Number.isSafeInteger(options.amplificationType) || options.amplificationType < 1 || options.amplificationType > 4)
        throw Error('红字增幅类型须为 1(体力)/2(精神)/3(力量)/4(智力)。');
      if (!Number.isSafeInteger(options.amplificationValue) || options.amplificationValue < 1 || options.amplificationValue > 65535)
        throw Error('设置红字增幅类型时，增幅数值须为 1–65535 的整数。');
      extras.amplificationType = options.amplificationType;
      extras.amplificationValue = options.amplificationValue;
      const ampNames = ['', '体力', '精神', '力量', '智力'];
      notes.push(`红字${ampNames[options.amplificationType]} +${options.amplificationValue}`);
    }
    return { extras, summary: notes.join(' · ') };
  }
  function createBatch(options) {
    const {kind, sourceIdentity, uuid = randomUuid, existing = []} = options;
    if (!['mail','credit'].includes(kind) || !sourceIdentity) throw Error('发放类型或数据源无效。');
    const selected = targets(options.characters, kind);
    if (kind === 'credit' && (!Number.isSafeInteger(options.amount) || options.amount < 1 || options.amount > 2147483647)) throw Error('请输入 1–2147483647 的整数点券。');
    const goldOnly = kind === 'mail' && (options.goldOnly === true || (options.templateId === 0 && options.count === 0 && Number.isSafeInteger(options.gold) && options.gold > 0));
    if (kind === 'mail') {
      if (goldOnly) {
        if (!Number.isSafeInteger(options.gold) || options.gold < 1 || options.gold > 999999999)
          throw Error('纯金币邮件金额须为 1–999,999,999 的整数。');
      } else if (!Number.isSafeInteger(options.templateId) || options.templateId < 1 || !Number.isSafeInteger(options.count) || options.count < 1 || options.count > 1000000) {
        throw Error('请输入有效物品及数量。');
      }
    }
    const mailExtras = kind === 'mail' ? extractMailExtras(options) : { extras: {}, summary: '' };
    let weiyang;
    if (options.weiyang !== undefined && options.weiyang !== null) {
      if (kind !== 'mail') throw Error('定制玉只能通过邮件发放。');
      if (goldOnly) throw Error('纯金币邮件不支持附加定制玉。');
      if (options.count > 100) throw Error('定制玉每角色数量必须为 1–100 件。');
      weiyang = validateWeiyang(options.weiyangCatalog,options.templateId,options.weiyang,sourceIdentity);
    }
    const effectiveTemplateId = goldOnly ? 0 : options.templateId;
    const effectiveCount = goldOnly ? 0 : options.count;
    const repeat = kind === 'mail' && Number.isSafeInteger(options.repeat) && options.repeat > 1 ? Math.min(20, options.repeat) : 1;
    const batchId = uuid(), created = new Date().toISOString();
    const out = [];
    for (const row of selected) {
      for (let copy = 0; copy < repeat; copy++) {
        let requestId = uuid();
        if (kind === 'credit') requestId = '3157' + row.characterId.toString(16).padStart(4,'0') + requestId.slice(8);
        const request = {characterId:row.characterId, requestId, sourceIdentity};
        if (kind === 'credit') request.amount = options.amount;
        else {
          request.templateId = effectiveTemplateId;
          request.count = effectiveCount;
          Object.assign(request, mailExtras.extras);
        }
        if (weiyang) request.weiyang = freezeCopy(weiyang);
        const record = {kind, batchId, account:row.account, request:Object.freeze(request), target:`${row.name} · #${row.characterId} · ${row.account ?? '账号未知'}`,
          name:kind === 'credit' ? '点券' : (goldOnly ? `纯金币邮件 (${options.gold.toLocaleString()})` : options.name), created, status:'prepared'};
        if (weiyang) record.configuration = weiyangSummary(options.weiyangCatalog,options.templateId,weiyang);
        else if (mailExtras.summary) record.configuration = mailExtras.summary;
        out.push(record);
      }
    }
    return out;
  }
  function summarize(batch, completed = 0) {
    const summary = {total:batch.length, completed, confirmed:0, queued:0, unknown:0, rejected:0, prepared:0};
    for (const row of batch) {
      const status = ['confirmed','queued','rejected'].includes(row.status) ? row.status : ['submitted','unknown'].includes(row.status) ? 'unknown' : 'prepared';
      summary[status]++;
    }
    return summary;
  }
  function parseReply(text) {
    return JSON.parse(text,(key,value,context) => {
      // Mail IDs are opaque Int64 values. Preserve their original digits before JSON rounds them.
      if (key === 'messageId' && typeof value === 'number' && !Number.isSafeInteger(value))
        return context?.source ?? null;
      return value;
    });
  }
  function validMailId(value) {
    if (typeof value === 'number') return Number.isSafeInteger(value) && value > 0;
    return typeof value === 'string' && /^[1-9][0-9]{0,18}$/.test(value) && BigInt(value) <= 9223372036854775807n;
  }
  async function sendBatch(batch, {storage, send, sendMailBatch, sendCreditBatch, onProgress = () => {}}) {
    if (!batch.length) throw Error('没有可发送的请求。');
    for (const record of batch) record.request = freezeCopy(record.request);
    persist(storage, batch);
    let completed = 0;
    onProgress(summarize(batch, completed));
    const applyResult = (record, previous, result) => {
      const isCredit = kindOf(record) === 'credit';
      if (!result || !result.success || !result.readBack) {
        const rejected = ['Rejected','Forbidden','LeaseLost','PersistenceFailure'].includes(result?.status);
        record.status = ['confirmed','queued'].includes(previous) ? previous
          : rejected && !['unknown','submitted'].includes(previous) ? 'rejected' : 'unknown';
        record.error = result?.error || '服务端未确认保存结果。';
        return;
      }
      if (result.queued === true && result.status === 'Queued') record.status = 'queued';
      else if (!result.queued && ['Granted','Replay'].includes(result.status) &&
        (isCredit ? Number.isSafeInteger(result.currentCera) : validMailId(result.messageId))) record.status = 'confirmed';
      else {
        record.status = ['confirmed','queued'].includes(previous) ? previous : 'unknown';
        record.error = '服务端回执不完整，需核对原请求。';
        return;
      }
      record.result = result; delete record.error;
    };
    const batchSender = sendMailBatch && batch.every(row => kindOf(row) === 'mail') ? sendMailBatch
      : sendCreditBatch && batch.every(row => kindOf(row) === 'credit') ? sendCreditBatch : null;
    if (batchSender) {
      const chunkSize = 25;
      for (let offset = 0; offset < batch.length; offset += chunkSize) {
        const chunk = batch.slice(offset, offset + chunkSize);
        const previousStates = chunk.map(record => {
          const prev = record.status;
          record.status = ['confirmed','queued'].includes(prev) ? prev : 'submitted';
          return prev;
        });
        persist(storage, chunk);
        try {
          const response = await batchSender(chunk.map(record => record.request));
          const list = Array.isArray(response?.results) ? response.results : null;
          if (!list || list.length !== chunk.length) throw Error('批量回执数量与请求不一致。');
          for (let i = 0; i < chunk.length; i++) applyResult(chunk[i], previousStates[i], list[i]);
        } catch (error) {
          for (let i = 0; i < chunk.length; i++) {
            const prev = previousStates[i];
            chunk[i].status = ['confirmed','queued'].includes(prev) ? prev
              : error.rejected && !['unknown','submitted'].includes(prev) ? 'rejected' : 'unknown';
            chunk[i].error = error.message;
          }
        }
        persist(storage, chunk);
        completed += chunk.length;
        onProgress(summarize(batch, completed));
      }
      return summarize(batch, completed);
    }
    for (const record of batch) {
      const previous = record.status;
      record.status = ['confirmed','queued'].includes(previous) ? previous : 'submitted';
      persist(storage, [record]);
      try {
        const result = await send(kindOf(record) === 'credit' ? '/api/s9a1/credit' : '/api/s9a1/grant', record.request);
        applyResult(record, previous, result);
      } catch (error) {
        record.status = ['confirmed','queued'].includes(previous) ? previous
          : error.rejected && !['unknown','submitted'].includes(previous) ? 'rejected' : 'unknown';
        record.error = error.message;
      }
      persist(storage, [record]);
      onProgress(summarize(batch, ++completed));
    }
    return summarize(batch, completed);
  }
  return {storageKey, kindOf, pending, sourceFor, belongs, randomUuid, read, removeRecords, targets, createBatch, summarize, parseReply, sendBatch, slotNames, mountingLabels, weiyangTemplate, validateWeiyang, weiyangSummary};
})();
if (typeof module !== 'undefined' && module.exports) module.exports = GmBatch;

if (typeof document !== 'undefined') {
const $ = id => document.getElementById(id);
const FAV_KEY = 's9a1-gm-fav-v1';
const rarities = ['普通','高级','稀有','神器','史诗','勇者','传说','神话'];
const jobNames = {
  0:'鬼剑士(男)', 1:'格斗家(女)', 2:'神枪手(男)', 3:'魔法师(女)', 4:'圣职者(男)',
  5:'神枪手(女)', 6:'暗夜使者', 7:'格斗家(男)', 8:'魔法师(男)', 9:'黑暗武士',
  10:'缔造者', 11:'鬼剑士(女)', 12:'守护者', 13:'魔枪士', 14:'圣职者(女)', 15:'枪剑士',
  16:'弓箭手'
};
const tagLabels = {
  weapon:'武器', coat:'上衣', shoulder:'头肩', pants:'下装', shoes:'鞋', waist:'腰带',
  amulet:'项链', wrist:'手镯', ring:'戒指', support:'辅助装备', 'magic stone':'魔法石',
  earring:'耳环', 'title name':'称号', creature:'宠物', 'artifact red':'宠物装备(红)',
  'artifact blue':'宠物装备(蓝)', 'artifact green':'宠物装备(绿)',
  'hat avatar':'帽子时装', 'hair avatar':'头发时装', 'face avatar':'脸部时装',
  'breast avatar':'胸部时装', 'coat avatar':'上衣时装', 'pants avatar':'下装时装',
  'waist avatar':'腰部时装', 'shoes avatar':'鞋时装', 'skin avatar':'皮肤时装',
  'aurora avatar':'光环时装', 'weapon avatar':'武器装扮',
  skin:'皮肤', aurora:'光环', hair:'头发', hat:'帽子', face:'脸部', neck:'胸部',
  waste:'消耗品', 'enchant waste':'附魔宝珠/消耗', material:'材料', recipe:'设计图',
  quest:'任务品', 'material expert job':'副职业材料', booster:'礼盒/礼包',
  'booster selection':'自选礼盒', 'usable cera package':'点券礼包', etc:'杂物/功能券',
  throw:'投掷品', stackable:'堆叠品', equipment:'装备', odd:'未央玉/辟邪玉',
  card:'附魔卡片', 'upgrade card':'附魔卡', 'upgrade bead':'附魔宝珠',
  emblem:'徽章', 'avatar emblem':'时装徽章', flag:'勋章',
  'flag gem':'守护珠', insignia:'勋章', gem:'守护珠', talisman:'护石', rune:'符文',
  contract:'契约', feed:'宠物饲料', legacy:'传承'
};
const subLabels = {
  ssword:'短剑', katana:'太刀', club:'钝器', hsword:'巨剑', lswd:'巨剑', msword:'巨剑',
  beamsword:'光剑', beamswd:'光剑', knuckle:'手套', gauntlet:'臂铠', claw:'爪',
  boxglove:'拳套', tonfa:'东方棍', revolver:'左轮枪', bowgun:'手弩', automatic:'自动手枪',
  musket:'步枪', hcannon:'手炮', spear:'矛', pole:'棍棒', rod:'魔杖', staff:'法杖',
  broom:'扫把', cross:'十字架', rosary:'念珠', totem:'图腾', scythe:'镰刀', axe:'战斧',
  dagger:'匕首', twinsword:'双剑', twinswd:'双剑', wand:'权杖', chakraweapon:'苦无',
  pike:'长枪', longlance:'长枪', halberd:'战戟', beamspear:'光枪', beam_spear:'光枪',
  javelin:'暗矛', javalin:'暗矛', lblade:'长刀', odachi:'长刀', sblade:'小太刀',
  kodachi:'小太刀', mswd:'重剑', square_sword:'重剑', coreswd:'源力剑', core_blade:'源力剑',
  shield:'盾牌', longbow:'长弓', lyra_bow:'仙弦弓', ether_bow:'以太弓', arbalest:'玄机弓'
};
const wornSlots = {
  12:'武器', 13:'称号', 14:'上衣', 15:'头肩', 16:'下装', 17:'鞋', 18:'腰带',
  19:'项链', 20:'手镯', 21:'戒指', 22:'辅助装备', 23:'魔法石', 24:'副手武器',
  25:'耳环', 30:'名称装饰', 31:'护符', 32:'勋章', 34:'护石(1)', 35:'护石(2)',
  36:'护石(3)', 37:'辟邪玉'
};
const ampLabels = { 1:'体力', 2:'精神', 3:'力量', 4:'智力' };
const directoryMessages = {
  NotActivated: '角色库尚未激活',
  IdentityMismatch: '角色库身份不匹配',
  LocalEntryDisabled: '角色模块未启用',
  Unavailable: '角色目录当前不可用'
};

let state = null, kind = '', page = 0, total = 0, busy = false, searchEpoch = 0, poll = null;
let directory = [], selectedIds = new Set(), selectionIdentity = null, focusedCharId = 0;
let onlinePlayers = [], onlineMap = new Map();
let weiyangCatalog = null, weiyangSignature = '', categoriesLoaded = false;
let batchCart = [], questChapters = [], questChaptersLoaded = false;
let currentInspect = null, selectedMailIds = new Set();
let auditPage = 0, auditTotal = 0;
let activePane = 'pane-items';

const jobText = j => jobNames[j] ?? `职业 ${j}`;
const tagText = t => tagLabels[t] || t || '—';
const subText = s => s ? (subLabels[s] || s) : '';
const fmtTime = sec => {
  if (!sec || sec <= 0) return '—';
  const d = new Date(sec * 1000);
  if (Number.isNaN(d.getTime())) return '—';
  return d.toLocaleString('zh-CN', { hour12: false });
};
const fmtContract = expiresAt => {
  const now = Math.floor(Date.now() / 1000);
  if (!expiresAt || expiresAt <= now) return { active: false, text: '未开通 / 已过期' };
  const days = Math.ceil((expiresAt - now) / 86400);
  return { active: true, text: `${fmtTime(expiresAt)}（剩 ${days} 天）` };
};
const canSelectCharacters = () => state?.directoryStatus === 'Ready' && !busy;
const canDeliver = () => !!(state?.serverRunning && state.directoryStatus === 'Ready' && !busy);
const selectedCharacters = () => directory.filter(row => selectedIds.has(row.characterId));
const focusedCharacter = () => directory.find(row => row.characterId === focusedCharId) || (selectedIds.size === 1 ? directory.find(row => selectedIds.has(row.characterId)) : null);
const customTemplate = (id = Number($('weiyang-template')?.value)) => GmBatch.weiyangTemplate(weiyangCatalog, id, state?.sourceIdentity);
const customTemplates = () => (Array.isArray(weiyangCatalog?.templates) ? weiyangCatalog.templates : []).filter(row => customTemplate(row?.templateId));
const records = () => GmBatch.read(localStorage);

function show(message, error = false) {
  const box = $('feedback');
  if (!box) return;
  box.hidden = false;
  box.textContent = message;
  box.classList.toggle('error', error);
}

async function api(path, body) {
  const response = await fetch(path, {
    cache: 'no-store',
    credentials: 'same-origin',
    method: body ? 'POST' : 'GET',
    headers: body ? { 'Content-Type': 'application/json', 'X-GM-Token': state?.token || '' } : {},
    body: body ? JSON.stringify(body) : undefined
  });
  const text = await response.text();
  const value = text ? GmBatch.parseReply(text) : {};
  if (!response.ok || value.success === false) {
    const error = Error(value.error || `请求失败 (${response.status})`);
    error.rejected = ['Rejected','Forbidden','LeaseLost','PersistenceFailure'].includes(value.status);
    throw error;
  }
  return value;
}

// ===== 页签切换 =====
function switchPane(paneId, updateHash = true) {
  if (!$(paneId)) paneId = 'pane-items';
  activePane = paneId;
  document.querySelectorAll('.s9-tab').forEach(btn => {
    if (!btn.dataset?.pane) return;
    const on = btn.dataset.pane === paneId;
    btn.classList.toggle('active', on);
    btn.setAttribute('aria-selected', String(on));
  });
  ['pane-items','pane-inspect','pane-wallet','pane-weiyang','pane-online','pane-audit'].forEach(id => {
    const p = $(id);
    if (!p) return;
    const on = id === paneId;
    p.hidden = !on;
    p.classList.toggle('active', on);
  });
  if (updateHash && typeof location !== 'undefined' && typeof history !== 'undefined' && location.hash !== '#' + paneId) {
    history.replaceState(null, '', '#' + paneId);
  }
  if (paneId === 'pane-inspect' && focusedCharacter()) loadInspect(focusedCharacter().characterId);
  if (paneId === 'pane-online') loadOnline().catch(e => show(e.message, true));
  if (paneId === 'pane-audit') { renderRecords(); loadAudit(0).catch(e => show(e.message, true)); }
}

function switchSubPane(subId) {
  document.querySelectorAll('.s9-subtab').forEach(b => {
    if (b.dataset?.sub) b.classList.toggle('active', b.dataset.sub === subId);
  });
  ['sub-worn','sub-bag','sub-cargo','sub-mails'].forEach(id => {
    const p = $(id);
    if (!p) return;
    p.hidden = id !== subId;
    p.classList.toggle('active', id === subId);
  });
}

// ===== 收藏夹 =====
function loadFavs() {
  try {
    const arr = JSON.parse(localStorage.getItem(FAV_KEY) || '[]');
    return Array.isArray(arr) ? arr.filter(x => x && x.itemId > 0) : [];
  } catch { return []; }
}
function saveFavs(list) { localStorage.setItem(FAV_KEY, JSON.stringify(list.slice(0, 40))); renderFavs(); }
function isFav(itemId) { return loadFavs().some(x => x.itemId === itemId); }
function toggleFav(item) {
  const list = loadFavs();
  const idx = list.findIndex(x => x.itemId === item.itemId);
  if (idx >= 0) list.splice(idx, 1);
  else list.unshift({ itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag, rarity: item.rarity, stackLimit: item.stackLimit || 0 });
  saveFavs(list);
}
function renderFavs() {
  const list = loadFavs();
  const bar = $('fav-bar'), box = $('fav-list');
  if (!bar || !box) return;
  bar.hidden = !list.length;
  box.replaceChildren();
  for (const item of list) {
    const chip = document.createElement('span');
    chip.className = 's9-fav-chip';
    const label = document.createElement('span');
    label.textContent = `${item.name} (#${item.itemId})`;
    const sendBtn = document.createElement('button');
    sendBtn.type = 'button';
    sendBtn.textContent = '发邮件';
    sendBtn.disabled = !canDeliver() || !selectedIds.size;
    sendBtn.onclick = () => {
      if (item.kind === 'equipment') { createGrant(item, 1); return; }
      const raw = typeof prompt === 'function' ? prompt(`发送「${item.name}」(#${item.itemId}) 数量（1–1000000）：`, '1') : '1';
      if (raw === null) return;
      createGrant(item, Number(raw.trim()));
    };
    const addBtn = document.createElement('button');
    addBtn.type = 'button';
    addBtn.textContent = '+清单';
    addBtn.disabled = busy;
    addBtn.onclick = () => addToCart(item, 1);
    const rmBtn = document.createElement('button');
    rmBtn.type = 'button';
    rmBtn.textContent = '×';
    rmBtn.title = '移除收藏';
    rmBtn.onclick = () => {
      toggleFav(item);
      $('items')?.querySelectorAll('span').forEach(b => {
        if (b.dataset?.favId === String(item.itemId)) { b.classList.toggle('on', false); b.textContent = '☆'; }
      });
    };
    chip.append(label, sendBtn, addBtn, rmBtn);
    box.append(chip);
  }
}

// ===== 免弹窗快发偏好 & 表格多选 & 快速批量粘贴 =====
const FAST_KEY = 's9a1-gm-fast-v1';
const selectedTableItems = new Map();
function isFastMode() {
  const cb = $('fast-no-confirm');
  return cb ? cb.checked : true;
}
function fastConfirm(message) {
  return isFastMode() ? true : confirm(message);
}
function initFastToggle() {
  const cb = $('fast-no-confirm');
  if (!cb) return;
  try {
    const saved = localStorage.getItem(FAST_KEY);
    if (saved === '0') cb.checked = false;
    else cb.checked = true;
  } catch { cb.checked = true; }
  cb.onchange = () => {
    try { localStorage.setItem(FAST_KEY, cb.checked ? '1' : '0'); } catch {}
  };
}
function updateTableBatchBar() {
  const bar = $('table-batch-bar');
  if (!bar) return;
  const n = selectedTableItems.size;
  bar.hidden = n === 0;
  if ($('table-sel-count')) $('table-sel-count').textContent = `已勾选 ${n} 项物品`;
  if ($('table-send-selected')) $('table-send-selected').disabled = !canDeliver() || !selectedIds.size || n === 0;
  if ($('table-cart-selected')) $('table-cart-selected').disabled = busy || n === 0;
  const allCb = $('items-check-all');
  if (allCb) {
    const rowCbs = [...($('items')?.querySelectorAll('input[data-row-check]') || [])].filter(c => !c.disabled);
    allCb.checked = rowCbs.length > 0 && rowCbs.every(c => c.checked);
  }
}

function parsePasteLines(rawText) {
  const lines = String(rawText || '').split(/\r?\n/);
  const merged = new Map();
  const badLines = [];
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i].replace(/#.*$/, '').replace(/\/\/.*$/, '').trim();
    if (!line) continue;
    const m = line.match(/^(\d+)(?:[\s,，:：×xX*]+(\d+))?$/);
    if (!m) { badLines.push(`第 ${i + 1} 行无法识别：${line}`); continue; }
    const id = Number(m[1]);
    const qty = m[2] ? Number(m[2]) : 1;
    if (!Number.isSafeInteger(id) || id < 1 || !Number.isSafeInteger(qty) || qty < 1 || qty > 1000000) {
      badLines.push(`第 ${i + 1} 行数值超限：${line}`); continue;
    }
    merged.set(id, Math.min(1000000, (merged.get(id) || 0) + qty));
  }
  return { entries: [...merged.entries()].map(([itemId, count]) => ({ itemId, count })), badLines };
}

async function resolveAndRunPaste(sendImmediately) {
  const raw = $('paste-items-input')?.value || '';
  const statusEl = $('paste-status');
  const { entries, badLines } = parsePasteLines(raw);
  if (badLines.length) {
    const msg = badLines.slice(0, 4).join('；') + (badLines.length > 4 ? ` 等 ${badLines.length} 处错误` : '');
    if (statusEl) statusEl.textContent = msg;
    show(msg, true);
    return;
  }
  if (!entries.length) { show('请先在文本框中粘贴至少一行「物品ID 数量」。', true); return; }
  if (entries.length > 200) { show('单次批量粘贴最多支持 200 种物品。', true); return; }
  try {
    if (statusEl) statusEl.textContent = `正在解析 ${entries.length} 种物品…`;
    const res = await api('/api/s9a1/items/resolve', { ids: entries.map(e => e.itemId) });
    const byId = new Map((res.items || []).map(it => [it.itemId, it]));
    const missing = res.missing || [];
    const unsupported = [];
    const resolved = [];
    for (const entry of entries) {
      const item = byId.get(entry.itemId);
      if (!item) continue;
      if (item.kind === 'odd' || item.tag === 'odd' || item.mailUnsupportedReason) {
        unsupported.push(`${item.name}(#${item.itemId})`);
        continue;
      }
      const maxQty = item.kind === 'equipment' ? 20 : 1000000;
      const count = Math.min(maxQty, entry.count);
      resolved.push({ itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag || '', count });
    }
    const notes = [];
    if (missing.length) notes.push(`未找到 ID：${missing.slice(0, 8).join(', ')}${missing.length > 8 ? '…' : ''}`);
    if (unsupported.length) notes.push(`需走定制入口：${unsupported.slice(0, 5).join('、')}`);
    if (!resolved.length) {
      const msg = notes.join('；') || '没有可发送的有效物品。';
      if (statusEl) statusEl.textContent = msg;
      show(msg, true);
      return;
    }
    if (statusEl) statusEl.textContent = `已解析 ${resolved.length} 种物品` + (notes.length ? `（${notes.join('；')}）` : '');
    if (!sendImmediately) {
      for (const r of resolved) addToCart(r, r.count, true);
      renderCart();
      show(`已将 ${resolved.length} 种物品加入待发清单` + (notes.length ? `；${notes.join('；')}` : ''));
      return;
    }
    await sendItemsBatch(resolved, '快速粘贴批量发物');
  } catch (error) {
    if (statusEl) statusEl.textContent = error.message;
    show(error.message, true);
  }
}

async function sendItemsBatch(entries, titleLabel = '批量发物') {
  if (!canDeliver() || !entries.length) return false;
  const targets = selectedCharacters();
  if (!targets.length) throw Error('请先在左侧勾选至少 1 个角色。');
  const batchId = GmBatch.randomUuid(), all = [];
  for (const entry of entries) {
    const isEquip = entry.kind === 'equipment';
    const maxQty = isEquip ? 20 : 1000000;
    if (!Number.isSafeInteger(entry.count) || entry.count < 1 || entry.count > maxQty)
      throw Error(`「${entry.name}」数量无效（${isEquip ? '装备 1–20 件' : '1–1,000,000'}）。`);
    const extras = readMailExtras(entry);
    if (extras.forge > 0 && entry.tag !== 'weapon')
      throw Error(`「${entry.name}」不是武器，不能携带锻造等级；请先将锻造归 0。`);
    const sub = GmBatch.createBatch({
      kind: 'mail',
      characters: targets,
      sourceIdentity: state.sourceIdentity,
      templateId: entry.itemId,
      count: isEquip ? 1 : entry.count,
      repeat: isEquip ? entry.count : 1,
      name: entry.name,
      ...extras
    });
    for (const row of sub) { row.batchId = batchId; all.push(row); }
  }
  const preview = entries.slice(0, 6).map(e => `${e.name} (#${e.itemId}) × ${e.count}`).join('\n')
    + (entries.length > 6 ? `\n…另 ${entries.length - 6} 种物品` : '');
  const advLine = $('mail-advanced-summary')?.textContent !== '默认普通邮件'
    ? `\n高级设置：${$('mail-advanced-summary').textContent}` : '';
  if (!fastConfirm(`【${titleLabel}】向 ${targets.length} 个角色并发发送 ${entries.length} 种物品（共 ${all.length} 封邮件）？\n${preview}${advLine}\n收件角色：${targets.slice(0, 5).map(r => r.name).join('、')}${targets.length > 5 ? ` 等 ${targets.length} 人` : ''}`)) return false;
  await runBatch(all, { useMailBatch: all.length >= 2 });
  return true;
}

// ===== 110CN 批量待发清单（购物车，支持携带高级邮件与装备打造参数）=====
function renderCart() {
  const panel = $('cart-panel'), list = $('cart-items'), pill = $('cart-pill');
  if (pill) {
    pill.textContent = `待发清单 ${batchCart.length}`;
    pill.classList.toggle('highlight', batchCart.length > 0);
  }
  if (!panel || !list) return;
  panel.hidden = batchCart.length === 0;
  if ($('cart-count')) $('cart-count').textContent = `共 ${batchCart.length} 种物品`;
  const advText = $('mail-advanced-summary')?.textContent || '默认普通邮件';
  if ($('cart-extra-hint')) {
    $('cart-extra-hint').textContent = advText === '默认普通邮件'
      ? '一键并发发送给所有已勾选角色，无需逐条等待（装备支持 1–20 件自动拆分并发）。'
      : `发送时将自动应用当前高级设置：${advText}（装备打造仅对装备类物品生效）。`;
  }
  list.replaceChildren();
  batchCart.forEach((entry, index) => {
    const isEquip = entry.kind === 'equipment';
    const maxQty = isEquip ? 20 : 1000000;
    const chip = document.createElement('span');
    chip.className = 's9-cart-chip';
    const label = document.createElement('span');
    label.textContent = `${entry.name} (#${entry.itemId})`;
    const qty = document.createElement('input');
    qty.type = 'number'; qty.min = '1'; qty.max = String(maxQty);
    qty.value = String(entry.count);
    qty.disabled = busy;
    qty.onchange = () => {
      const n = Number(qty.value);
      if (!Number.isSafeInteger(n) || n < 1 || n > maxQty) { qty.value = String(entry.count); return; }
      entry.count = n;
    };
    const remove = document.createElement('button');
    remove.type = 'button'; remove.textContent = '×'; remove.title = '移除';
    remove.onclick = () => { batchCart.splice(index, 1); renderCart(); };
    chip.append(label, qty, remove);
    list.append(chip);
  });
  updateSendButtons();
}

function addToCart(item, count, silent = false) {
  if (item.mailUnsupportedReason) { if (!silent) show(item.mailUnsupportedReason, true); return; }
  const isEquip = item.kind === 'equipment';
  const maxQty = isEquip ? 20 : 1000000;
  if (!Number.isSafeInteger(count) || count < 1 || count > maxQty) {
    if (!silent) show(isEquip ? '装备单次数量须为 1–20 件。' : '请输入 1–1,000,000 的有效数量。', true);
    return;
  }
  const existing = batchCart.find(row => row.itemId === item.itemId);
  if (existing) existing.count = Math.min(maxQty, existing.count + count);
  else batchCart.push({ itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag || '', count });
  if (!silent) {
    renderCart();
    show(`已加入待发清单：${item.name} × ${count}（当前共 ${batchCart.length} 种物品）`);
  }
}

async function sendCartBatch() {
  if (!canDeliver() || !batchCart.length) return;
  try {
    const sent = await sendItemsBatch(batchCart, '清单批量发放');
    if (sent) { batchCart = []; renderCart(); }
  } catch (error) { show(error.message, true); }
}

// ===== 高级邮件与打造读取 =====
function readMailExtras(forItem) {
  const sender = ($('mail-sender')?.value || '').trim();
  const title = ($('mail-title')?.value || '').trim();
  const body = ($('mail-body')?.value || '').trim();
  const gold = Number($('mail-gold')?.value || 0);
  const res = {};
  if (sender) res.sender = sender;
  if (title) res.title = title;
  if (body) res.body = body;
  if (gold > 0) res.gold = gold;
  const isEquip = forItem && forItem.kind === 'equipment';
  if (isEquip) {
    const qRaw = ($('craft-quality')?.value || '').trim();
    if (qRaw !== '') res.qualityPercent = Number(qRaw);
    const reinf = Number($('craft-reinforce')?.value || 0);
    if (reinf > 0) res.reinforcement = reinf;
    const forge = Number($('craft-forge')?.value || 0);
    if (forge > 0) res.forge = forge;
    const ampT = Number($('craft-amp-type')?.value || 0);
    const ampV = Number($('craft-amp-val')?.value || 0);
    if (ampT > 0) { res.amplificationType = ampT; res.amplificationValue = ampV; }
  }
  return res;
}

function updateAdvancedSummary() {
  const parts = [];
  if (($('mail-sender')?.value || '').trim()) parts.push('自定义发件人');
  if (($('mail-title')?.value || '').trim()) parts.push('自定义标题');
  const gold = Number($('mail-gold')?.value || 0);
  if (gold > 0) parts.push(`金币 ${gold.toLocaleString()}`);
  const q = ($('craft-quality')?.value || '').trim();
  if (q) parts.push(q === '100' ? '最上级100%' : `品级${q}%`);
  const reinf = Number($('craft-reinforce')?.value || 0);
  if (reinf > 0) parts.push(`强化+${reinf}`);
  const forge = Number($('craft-forge')?.value || 0);
  if (forge > 0) parts.push(`锻造+${forge}`);
  const ampT = Number($('craft-amp-type')?.value || 0);
  if ($('craft-amp-val')) $('craft-amp-val').disabled = ampT === 0;
  if (ampT > 0) parts.push(`红字${ampLabels[ampT]}+${Number($('craft-amp-val')?.value || 0)}`);
  if ($('mail-advanced-summary')) $('mail-advanced-summary').textContent = parts.length ? parts.join(' · ') : '默认普通邮件';
  if ($('send-gold-only')) $('send-gold-only').disabled = !canDeliver() || !selectedIds.size || !(Number.isSafeInteger(gold) && gold > 0);
  if ($('cart-extra-hint') && batchCart.length) {
    $('cart-extra-hint').textContent = parts.length
      ? `发送时将自动应用当前高级设置：${parts.join(' · ')}（装备打造仅对装备类物品生效）。`
      : '一键并发发送给所有已勾选角色，无需逐条等待。';
  }
}

// ===== 左侧聚焦卡片与角色列表 =====
function updateFocusCard() {
  const ch = focusedCharacter();
  const onInfo = ch ? onlineMap.get(ch.characterId) : null;
  if ($('focus-dot')) $('focus-dot').classList.toggle('on', !!onInfo);
  if ($('focus-scene')) {
    $('focus-scene').textContent = ch ? (onInfo ? onInfo.scene : '离线') : '未选择';
    $('focus-scene').classList.toggle('on', !!onInfo);
  }
  if ($('focus-name')) $('focus-name').textContent = ch ? `${ch.name} · Lv.${ch.level}` : '点击下方角色名聚焦';
  if ($('focus-meta')) {
    $('focus-meta').textContent = ch
      ? `#${ch.characterId} · 账号 ${ch.account ?? '未知'} · ${jobText(ch.job)}`
      : '用于单角色资产检视、删邮、货币/疲劳/契约运维';
  }
  const label = ch ? `${ch.name} (#${ch.characterId} · 账号 ${ch.account} · ${jobText(ch.job)} Lv.${ch.level})` : '未选择（请在左侧点击一个角色名或先勾选单个角色）';
  if ($('maint-target-label')) $('maint-target-label').textContent = '当前聚焦角色：' + label;
  if ($('inspect-target-label')) {
    $('inspect-target-label').textContent = ch
      ? '当前检视目标：' + label
      : '请在左侧点击任意角色名，实时读取在线/离线完整资产、穿戴装备（含 110 词条与融合）、背包、仓库与邮箱。';
  }
}

function visibleCharacters() {
  const filter = ($('character-filter')?.value || '').trim().toLocaleLowerCase();
  const onlyOn = !!$('filter-online-only')?.checked;
  return directory.filter(row => {
    if (onlyOn && !onlineMap.has(row.characterId)) return false;
    if (!filter) return true;
    const hay = `${row.name} ${row.account ?? ''} ${row.characterId} ${row.level} ${row.job} ${jobText(row.job)}`.toLocaleLowerCase();
    return hay.includes(filter);
  });
}

function renderCharacters(preserveScroll = true) {
  const panel = $('characters');
  if (!panel) return;
  const prevScroll = preserveScroll ? (panel.scrollTop || 0) : 0;
  panel.replaceChildren();
  const rows = visibleCharacters();
  for (const row of rows) {
    const onInfo = onlineMap.get(row.characterId);
    const wrap = document.createElement('div');
    wrap.className = 's9-character' + (focusedCharId === row.characterId ? ' focused' : '');
    wrap.dataset.charId = String(row.characterId);

    const check = document.createElement('input');
    check.type = 'checkbox';
    check.checked = selectedIds.has(row.characterId);
    check.disabled = !canSelectCharacters();
    check.onchange = () => {
      if (check.checked) {
        selectedIds.add(row.characterId);
        if (!focusedCharId) setFocusedCharacter(row.characterId, false);
      } else {
        selectedIds.delete(row.characterId);
      }
      updateSelectionStats();
      updateFocusCard();
      updateSendButtons();
    };

    const body = document.createElement('div');
    body.className = 's9-char-body';
    body.onclick = () => setFocusedCharacter(row.characterId, activePane === 'pane-inspect');
    body.ondblclick = () => { setFocusedCharacter(row.characterId, false); switchPane('pane-inspect'); };

    const top = document.createElement('div');
    top.className = 's9-char-top';
    const dot = document.createElement('span');
    dot.className = 's9-dot' + (onInfo ? ' on' : '');
    const name = document.createElement('strong');
    name.textContent = `${row.name} · Lv.${row.level}`;
    const scene = document.createElement('span');
    scene.className = 's9-scene-tag' + (onInfo ? ' on' : '');
    scene.textContent = onInfo ? onInfo.scene : '离线';
    top.append(dot, name, scene);

    const detail = document.createElement('small');
    detail.textContent = `#${row.characterId} · ${row.account ?? '账号未知'} · ${jobText(row.job)}`;
    body.append(top, detail);
    wrap.append(check, body);
    panel.append(wrap);
  }
  if (!panel.children.length) {
    panel.textContent = directory.length
      ? ($('filter-online-only')?.checked ? '当前没有匹配的在线角色。' : '没有匹配角色。')
      : state?.directoryStatus === 'Ready' ? '当前逻辑库没有角色。'
      : state?.storageError ? `数据库连接未就绪：${state.storageError}`
      : directoryMessages[state?.directoryStatus] || '正在读取角色…';
  }
  if (preserveScroll) panel.scrollTop = prevScroll;
  updateSelectionStats();
  updateFocusCard();
  updateSendButtons();
}

function patchOnlineBadgesInPlace() {
  const panel = $('characters');
  if (!panel) return;
  panel.querySelectorAll('div').forEach(el => {
    if (!el.dataset?.charId) return;
    const id = Number(el.dataset.charId);
    const onInfo = onlineMap.get(id);
    const dot = el.querySelector?.('.s9-dot');
    const scene = el.querySelector?.('.s9-scene-tag');
    if (dot) dot.classList.toggle('on', !!onInfo);
    if (scene) {
      scene.classList.toggle('on', !!onInfo);
      scene.textContent = onInfo ? onInfo.scene : '离线';
    }
  });
  updateFocusCard();
}

function setFocusedCharacter(charId, loadNow = true) {
  focusedCharId = charId;
  $('characters')?.querySelectorAll('div').forEach(el => {
    if (el.dataset?.charId) el.classList.toggle('focused', Number(el.dataset.charId) === charId);
  });
  updateFocusCard();
  updateSendButtons();
  const ch = focusedCharacter();
  if (loadNow && ch) loadInspect(ch.characterId);
}

function updateSelectionStats() {
  const accounts = new Set(selectedCharacters().map(row => row.account).filter(a => a !== undefined && a !== null && String(a).trim() !== ''));
  if ($('selection-count')) $('selection-count').textContent = `已选 ${selectedIds.size} 角色 · ${accounts.size} 账号`;
}

function updateSendButtons() {
  const ready = canDeliver();
  $('items')?.querySelectorAll('button').forEach(button => {
    if (button.dataset?.action === 'cart') { button.disabled = busy; return; }
    const unsupported = button.dataset?.custom === 'true' && !customTemplate(Number(button.dataset.templateId));
    button.disabled = !ready || !selectedIds.size || unsupported;
    if (button.dataset?.custom === 'true') {
      button.title = unsupported ? '此模板未支持定制，或定制索引不可用；请更新索引后刷新。' : '指定词条和数值后，通过邮件领取。';
    }
  });
  $('items')?.querySelectorAll('small').forEach(hint => {
    if (hint.dataset?.templateId) {
      hint.textContent = customTemplate(Number(hint.dataset.templateId)) ? '指定属性 · 邮件领取' : '未支持定制；需有效索引中注册此模板';
    }
  });
  if ($('credit-submit')) $('credit-submit').disabled = !ready || !selectedIds.size;
  const customReady = customTemplates().length > 0;
  if ($('weiyang-template')) $('weiyang-template').disabled = !ready || !customReady;
  if ($('weiyang-count')) $('weiyang-count').disabled = !ready || !customTemplate();
  $('weiyang-slots')?.querySelectorAll('select,input').forEach(input => { input.disabled = !ready || !customTemplate(); });
  if ($('weiyang-submit')) $('weiyang-submit').disabled = !ready || !selectedIds.size || !customTemplate();
  if ($('select-visible')) $('select-visible').disabled = !canSelectCharacters() || !directory.length;
  if ($('clear-selection')) $('clear-selection').disabled = busy || !selectedIds.size;
  $('characters')?.querySelectorAll('input').forEach(input => { input.disabled = !canSelectCharacters(); });

  if ($('cart-send')) $('cart-send').disabled = !ready || !selectedIds.size || !batchCart.length;
  if ($('cart-clear')) $('cart-clear').disabled = busy || !batchCart.length;
  if ($('paste-send-now')) $('paste-send-now').disabled = !ready || !selectedIds.size || !state?.ready;
  if ($('paste-add-cart')) $('paste-add-cart').disabled = busy || !state?.ready;
  updateTableBatchBar();

  const chapterReady = state?.clientVersion === '110' && questChapters.length > 0;
  if ($('quest-chapter-panel')) $('quest-chapter-panel').hidden = state?.clientVersion !== '110';
  if ($('quest-chapter-select')) $('quest-chapter-select').disabled = !ready || !chapterReady;
  if ($('quest-chapter-submit')) $('quest-chapter-submit').disabled = !ready || !chapterReady || !selectedIds.size || !$('quest-chapter-select').value;

  const focused = focusedCharacter();
  if ($('focus-goto-inspect')) $('focus-goto-inspect').disabled = !focused;
  if ($('focus-goto-maint')) $('focus-goto-maint').disabled = !focused;
  if ($('inspect-refresh')) $('inspect-refresh').disabled = !ready || !focused;
  if ($('inspect-goto-maint')) $('inspect-goto-maint').disabled = !focused;
  if ($('maint-wallet-submit')) $('maint-wallet-submit').disabled = !ready || !focused;
  if ($('maint-fatigue-submit')) $('maint-fatigue-submit').disabled = !ready || !focused;
  if ($('maint-contract-submit')) $('maint-contract-submit').disabled = !ready || !focused;
  if ($('notice-submit')) $('notice-submit').disabled = !state?.serverRunning || busy;
  updateMailDeleteButtons();
  updateAdvancedSummary();
  renderFavs();
}

// ===== 分类下拉加载 =====
async function loadCategories() {
  if (!state?.ready) return;
  try {
    const data = await api('/api/s9a1/categories');
    if (!Array.isArray(data?.tags)) return;
    categoriesLoaded = true;
    const tagSel = $('filter-tag');
    if (tagSel) {
      const prevTag = tagSel.value;
      tagSel.replaceChildren();
      const optAll = document.createElement('option'); optAll.value = ''; optAll.textContent = '全部细分类'; tagSel.append(optAll);
      for (const t of data.tags) {
        const opt = document.createElement('option');
        opt.value = t.key;
        opt.textContent = `${tagText(t.key)} (${t.real}/${t.total})`;
        tagSel.append(opt);
      }
      tagSel.value = prevTag;
    }
    const subSel = $('filter-sub');
    if (subSel && Array.isArray(data.weaponSubs)) {
      const prevSub = subSel.value;
      subSel.replaceChildren();
      const subAll = document.createElement('option'); subAll.value = ''; subAll.textContent = '全部武器子类'; subSel.append(subAll);
      for (const s of data.weaponSubs) {
        const opt = document.createElement('option');
        opt.value = s.key;
        opt.textContent = `${subText(s.key)} (${s.real})`;
        subSel.append(opt);
      }
      subSel.value = prevSub;
    }
  } catch { /* ignore when catalog warming up */ }
}

// ===== 110 级主线章节定位 =====
async function loadQuestChapters() {
  if (state?.clientVersion !== '110') { questChapters = []; return; }
  if (questChaptersLoaded && questChapters.length) return;
  try {
    const data = await api('/api/s9a1/quest-chapters');
    if (!Array.isArray(data?.chapters)) return;
    questChapters = data.chapters;
    questChaptersLoaded = true;
    const select = $('quest-chapter-select');
    if (select) {
      const current = select.value;
      select.replaceChildren();
      for (const ch of questChapters) {
        const option = document.createElement('option');
        option.value = ch.key;
        option.textContent = ch.label;
        select.append(option);
      }
      select.value = questChapters.some(ch => ch.key === current) ? current : (questChapters[0]?.key || '');
      updateQuestChapterSummary();
    }
  } catch { /* ignore transient error */ }
}

function updateQuestChapterSummary() {
  const select = $('quest-chapter-select'), summary = $('quest-chapter-summary');
  if (!select || !summary) return;
  const hit = questChapters.find(ch => ch.key === select.value);
  summary.textContent = hit
    ? `${hit.summary}。写入真实已完成任务并实时刷新游戏内任务栏（须角色在线且在城镇）。`
    : '清空目标章节前的所有前置主线（含 Lv.1~109 过去主线）并实时刷新任务栏，角色须在线且位于城镇。';
}

async function applyQuestChapter() {
  if (!canDeliver()) return;
  const select = $('quest-chapter-select');
  const chapter = questChapters.find(ch => ch.key === select?.value);
  if (!chapter) { show('请先选择目标主线章节。', true); return; }
  const targets = selectedCharacters();
  if (!targets.length) { show('请先在左侧勾选至少 1 个角色。', true); return; }
  if (!confirm(`确定为 ${targets.length} 个角色执行 110 级主线章节定位？\n目标：${chapter.label}\n${chapter.summary}\n角色：${targets.slice(0, 8).map(r => `${r.name} (#${r.characterId})`).join('、')}${targets.length > 8 ? ` 等 ${targets.length} 人` : ''}`)) return;
  busy = true;
  updateSendButtons();
  const okList = [], failList = [];
  try {
    for (const row of targets) {
      try {
        const res = await api('/api/s9a1/quest-chapter', {
          characterId: row.characterId,
          chapterKey: chapter.key,
          requestId: GmBatch.randomUuid(),
          sourceIdentity: state.sourceIdentity
        });
        okList.push(`${row.name}（清理前置 ${res.clearedQuests}）`);
      } catch (err) {
        failList.push(`${row.name}：${err.message}`);
      }
    }
    const lines = [];
    if (okList.length) lines.push(`主线定位成功（${chapter.label}）：${okList.join('、')}`);
    if (failList.length) lines.push(`失败（${failList.length}）：${failList.join('；')}`);
    show(lines.join('\n'), failList.length > 0);
  } finally {
    busy = false;
    updateSendButtons();
  }
}

// ===== 未央定制 =====
function renderWeiyangCatalog() {
  const templates = customTemplates();
  if ($('weiyang-status')) {
    $('weiyang-status').textContent = templates.length
      ? `定制索引已就绪 · ${templates.length} 个可发模板 · 仅邮件领取`
      : '定制索引不可用或没有已支持模板，请更新索引后刷新。普通物品和点券仍可使用。';
  }
  const signature = JSON.stringify([state?.sourceIdentity, templates]);
  if (signature !== weiyangSignature && $('weiyang-template')) {
    weiyangSignature = signature;
    const selected = $('weiyang-template').value;
    $('weiyang-template').replaceChildren();
    const placeholder = document.createElement('option'); placeholder.value = ''; placeholder.textContent = '请选择已支持的模板'; $('weiyang-template').append(placeholder);
    for (const template of templates) {
      const option = document.createElement('option'); option.value = String(template.templateId);
      option.textContent = `${template.name} (#${template.templateId}) · ${template.subType === 0 ? '辟邪玉' : '玉荣'} · ${rarities[template.rarity] || template.rarity}`;
      $('weiyang-template').append(option);
    }
    $('weiyang-template').value = templates.some(row => String(row.templateId) === selected) ? selected : '';
    renderWeiyangSlots();
  }
  updateSendButtons();
}

async function loadWeiyangCatalog() {
  const identity = state?.sourceIdentity;
  try {
    const catalog = await api('/api/s9a1/weiyang');
    if (identity !== state?.sourceIdentity) return;
    weiyangCatalog = catalog;
  } catch { weiyangCatalog = null; }
  renderWeiyangCatalog();
}

function renderWeiyangSlots() {
  const panel = $('weiyang-slots'), template = customTemplate();
  if (!panel) return;
  panel.replaceChildren();
  if (!template) { updateSendButtons(); return; }
  template.slots.forEach((slot, index) => {
    const field = document.createElement('fieldset'); field.className = `s9-weiyang-slot s9-mounting-${slot.mountingId}`;
    const legend = document.createElement('legend'); legend.textContent = `第 ${index + 1} 槽 · ${slot.label || GmBatch.mountingLabels[slot.mountingId]}`;
    const label = document.createElement('label'); label.textContent = '词条';
    const select = document.createElement('select'); select.required = true; select.setAttribute('aria-label', legend.textContent + '词条');
    const placeholder = document.createElement('option'); placeholder.value = ''; placeholder.textContent = '请选择词条'; select.append(placeholder);
    for (const option of slot.options) {
      const choice = document.createElement('option'); choice.value = String(option.typeId); choice.textContent = option.label || option.key; select.append(choice);
    }
    select.value = ''; label.append(select);
    const valueLabel = document.createElement('label'); valueLabel.textContent = '原生数值';
    const value = document.createElement('input'); value.type = 'number'; value.step = '1'; value.required = true; value.setAttribute('aria-label', legend.textContent + '原生整数数值'); valueLabel.append(value);
    const hint = document.createElement('small'); hint.className = 'hint'; hint.textContent = '选择词条后显示 PVF 允许范围，0 不合法。';
    select.onchange = () => {
      const option = slot.options.find(option => option.typeId === Number(select.value));
      value.value = ''; value.min = option ? String(option.minimum) : ''; value.max = option ? String(option.maximum) : '';
      hint.textContent = option ? `PVF 允许范围 ${option.minimum}–${option.maximum} · 整数 · 0 不合法` : '请选择词条。';
    };
    field.append(legend, label, valueLabel, hint); panel.append(field);
  });
  updateSendButtons();
}

function openWeiyang(templateId) {
  if (!customTemplate(templateId) || !canDeliver()) return;
  switchPane('pane-weiyang');
  $('weiyang-template').value = String(templateId);
  renderWeiyangSlots();
  $('weiyang-panel')?.scrollIntoView?.({ behavior: 'smooth', block: 'start' });
  $('weiyang-template')?.focus?.();
}

async function createWeiyangGrant() {
  if (!canDeliver()) return;
  try {
    const template = customTemplate();
    if (!template) throw Error('定制模板不可用，请更新索引后刷新。');
    const selects = $('weiyang-slots').querySelectorAll('select'), values = $('weiyang-slots').querySelectorAll('input');
    const spec = { state: Object.fromEntries(GmBatch.slotNames.map((key, index) => [key, template.slots[index] ?
      { typeId: Number(selects[index].value), value: Number(values[index].value), mountingId: template.slots[index].mountingId } : null])) };
    const count = Number($('weiyang-count').value);
    const batch = GmBatch.createBatch({ kind: 'mail', characters: selectedCharacters(), sourceIdentity: state.sourceIdentity,
      templateId: template.templateId, name: template.name, count, weiyang: spec, weiyangCatalog, existing: records() });
    if (!confirm(`向 ${batch.length} 个角色各发送一封定制邮件？\n${template.name} (#${template.templateId}) · ${rarities[template.rarity] || template.rarity}\n每个角色 ${count} 件 · 共 ${count * batch.length} 件\n${batch[0].configuration}\n${targetPreview(batch)}\n需在游戏内领取。以上词条与原生数值用于每一件附件；到账以邮件保存并回读的确认回执为准。`)) return;
    await runBatch(batch, { useMailBatch: false });
  } catch (error) { show(error.message, true); }
}

// ===== 物品检索与邮件发放 =====
async function search(at = 0) {
  if (!state?.ready) { show('请等待物品索引加载完成。', true); return; }
  const epoch = ++searchEpoch;
  const pageSize = Number($('page-size')?.value) || 20;
  const query = new URLSearchParams({
    q: ($('search-input')?.value || '').trim(),
    kind,
    tag: $('filter-tag')?.value || '',
    sub: $('filter-sub')?.value || '',
    real: $('real-only')?.checked === false ? '0' : '1',
    sort: $('sort-by')?.value || 'id',
    limit: String(pageSize),
    offset: String(at * pageSize),
    minLevel: $('min-level')?.value || '0',
    maxLevel: $('max-level')?.value || '0',
    rarity: $('rarity')?.value ?? '-1'
  });
  try {
    const result = await api('/api/s9a1/items?' + query);
    if (epoch !== searchEpoch) return;
    page = at; total = result.total;
    const tbody = $('items');
    tbody.replaceChildren();
    for (const item of result.items) {
      const tr = document.createElement('tr');
      const custom = item.kind === 'odd' || item.tag === 'odd' || !!item.mailUnsupportedReason;
      const isEquip = item.kind === 'equipment';
      const maxQty = custom ? 1 : (isEquip ? 20 : 1000000);

      const selTd = document.createElement('td');
      const rowCb = document.createElement('input');
      rowCb.type = 'checkbox';
      rowCb.dataset.rowCheck = String(item.itemId);
      rowCb.disabled = custom;
      rowCb.checked = !custom && selectedTableItems.has(item.itemId);
      selTd.append(rowCb);
      tr.append(selTd);

      const favTd = document.createElement('td');
      const star = document.createElement('span');
      star.setAttribute('role', 'button');
      star.setAttribute('tabindex', '0');
      const fav = isFav(item.itemId);
      star.className = 's9-star' + (fav ? ' on' : '');
      star.dataset.favId = String(item.itemId);
      star.textContent = fav ? '★' : '☆';
      star.title = fav ? '取消收藏' : '加入收藏夹';
      star.onclick = () => {
        toggleFav(item);
        const now = isFav(item.itemId);
        star.classList.toggle('on', now);
        star.textContent = now ? '★' : '☆';
      };
      favTd.append(star);
      tr.append(favTd);

      const idTd = document.createElement('td'); idTd.className = 's9-num'; idTd.textContent = String(item.itemId); tr.append(idTd);
      const nameTd = document.createElement('td');
      nameTd.textContent = item.name;
      if (item.placeholder) {
        const ph = document.createElement('span'); ph.className = 's9-tag-pill'; ph.textContent = '占位'; nameTd.append(' ', ph);
      }
      tr.append(nameTd);

      const lvlTd = document.createElement('td'); lvlTd.className = 's9-num'; lvlTd.textContent = String(item.level); tr.append(lvlTd);

      const rTd = document.createElement('td');
      const rSpan = document.createElement('span');
      rSpan.className = `s9-rarity s9-r-${Math.max(0, Math.min(7, item.rarity || 0))}`;
      rSpan.textContent = rarities[item.rarity] ?? String(item.rarity);
      rTd.append(rSpan); tr.append(rTd);

      const typeTd = document.createElement('td');
      typeTd.textContent = tagText(item.tag) + (item.subType ? ` / ${subText(item.subType)}` : '');
      tr.append(typeTd);

      const stackTd = document.createElement('td');
      stackTd.className = 's9-num';
      stackTd.textContent = isEquip ? '1(多件拆封)' : (item.stackLimit > 0 ? String(item.stackLimit) : '—');
      tr.append(stackTd);

      const quantity = document.createElement('input');
      quantity.type = 'number'; quantity.min = '1';
      quantity.max = String(maxQty);
      quantity.value = String(selectedTableItems.get(item.itemId)?.count || 1);
      quantity.disabled = custom;
      quantity.setAttribute('aria-label', item.name + '数量');
      quantity.onchange = () => {
        const n = Number(quantity.value);
        if (!Number.isSafeInteger(n) || n < 1 || n > maxQty) { quantity.value = '1'; return; }
        if (selectedTableItems.has(item.itemId)) selectedTableItems.get(item.itemId).count = n;
      };
      rowCb.onchange = () => {
        if (rowCb.checked) {
          const n = Math.min(maxQty, Math.max(1, Number(quantity.value) || 1));
          selectedTableItems.set(item.itemId, { itemId: item.itemId, name: item.name, kind: item.kind, tag: item.tag || '', count: n });
        } else {
          selectedTableItems.delete(item.itemId);
        }
        updateTableBatchBar();
      };
      const qtyTd = document.createElement('td'); qtyTd.append(quantity); tr.append(qtyTd);

      const action = document.createElement('td');
      const wrap = document.createElement('div'); wrap.className = 's9-row-actions';
      const send = document.createElement('button');
      send.type = 'button';
      send.className = 's9-send-btn small';
      send.textContent = custom ? '定制发放' : '发邮件';
      send.dataset.custom = String(custom);
      send.dataset.templateId = String(item.itemId);
      send.onclick = () => custom ? openWeiyang(item.itemId) : createGrant(item, Number(quantity.value));
      wrap.append(send);
      if (!custom) {
        const add = document.createElement('button');
        add.type = 'button';
        add.className = 's9-btn-ghost small';
        add.textContent = '+清单';
        add.dataset.action = 'cart';
        add.title = '加入批量待发清单，可与其他物品一起一键并发发放';
        add.onclick = () => addToCart(item, Number(quantity.value));
        wrap.append(add);
      }
      action.append(wrap);
      if (custom) {
        const hint = document.createElement('small');
        hint.className = 's9-item-custom-hint';
        hint.dataset.templateId = String(item.itemId);
        action.append(hint);
      }
      tr.append(action);
      tbody.append(tr);
    }
    if (!result.items.length) {
      const tr = document.createElement('tr'), td = document.createElement('td');
      td.colSpan = 10; td.textContent = '没有匹配物品，请调整名称、ID、分类或筛选条件。';
      tr.append(td); tbody.append(tr);
    }
    const maxPage = Math.max(1, Math.ceil(total / pageSize));
    if ($('total')) $('total').textContent = `共 ${total.toLocaleString()} 项 · 第 ${page + 1} / ${maxPage} 页`;
    if ($('previous')) $('previous').disabled = page === 0;
    if ($('next')) $('next').disabled = (page + 1) * pageSize >= total;
    updateSendButtons();
  } catch (error) { show(error.message, true); }
}

async function createGrant(item, count) {
  if (!canDeliver()) return;
  try {
    if (item.mailUnsupportedReason) throw Error(item.mailUnsupportedReason);
    const isEquip = item.kind === 'equipment';
    const maxQty = isEquip ? 20 : 1000000;
    if (!Number.isSafeInteger(count) || count < 1 || count > maxQty)
      throw Error(isEquip ? '装备单次数量须为 1–20 件。' : '请输入 1–1,000,000 的有效数量。');
    const extras = readMailExtras(item);
    if (extras.forge > 0 && item.tag !== 'weapon')
      throw Error('锻造仅支持武器装备，请先将锻造归 0 后再发非武器装备。');
    const batch = GmBatch.createBatch({
      kind: 'mail',
      characters: selectedCharacters(),
      sourceIdentity: state.sourceIdentity,
      templateId: item.itemId,
      count: isEquip ? 1 : count,
      repeat: isEquip ? count : 1,
      name: item.name,
      ...extras
    });
    const extraLine = batch[0].configuration ? `\n附加设置：${batch[0].configuration}` : '';
    const targetCount = selectedCharacters().length;
    if (!fastConfirm(`向 ${targetCount} 个角色发送「${item.name} (#${item.itemId}) × ${count}」（共 ${batch.length} 封邮件）？${extraLine}\n${targetPreview(batch)}`)) return;
    await runBatch(batch, { useMailBatch: batch.length >= 2 });
  } catch (error) { show(error.message, true); }
}

async function createGoldOnlyGrant() {
  if (!canDeliver()) return;
  try {
    const extras = readMailExtras(null);
    if (!Number.isSafeInteger(extras.gold) || extras.gold < 1) throw Error('请在“附带金币”中输入大于 0 的整数金额。');
    const batch = GmBatch.createBatch({
      kind: 'mail',
      goldOnly: true,
      characters: selectedCharacters(),
      sourceIdentity: state.sourceIdentity,
      templateId: 0,
      count: 0,
      ...extras
    });
    if (!fastConfirm(`向 ${batch.length} 个角色各发一封纯金币邮件？\n每封金额：${extras.gold.toLocaleString()} 金币${batch[0].configuration ? '\n' + batch[0].configuration : ''}\n${targetPreview(batch)}`)) return;
    await runBatch(batch, { useMailBatch: batch.length >= 2 });
  } catch (error) { show(error.message, true); }
}

async function createCredit() {
  if (!canDeliver()) return;
  try {
    const amount = Number($('credit-amount').value);
    const batch = GmBatch.createBatch({
      kind: 'credit',
      characters: selectedCharacters(),
      sourceIdentity: GmBatch.sourceFor(state, 'credit'),
      amount
    });
    if (!fastConfirm(`已选 ${selectedIds.size} 个角色，按真实账号去重后批量充值 ${batch.length} 个账号？\n每个账号 ${amount.toLocaleString()} 点券 · 合计 ${(amount * batch.length).toLocaleString()} 点券\n${targetPreview(batch)}`)) return;
    await runBatch(batch, { useCreditBatch: batch.length >= 2 });
  } catch (error) { show(error.message, true); }
}

// ===== 角色资产检视与删邮 =====
function appendCraftAndOptions(cell, item) {
  let any = false;
  if (item.reinforcement > 0) {
    const s = document.createElement('span'); s.className = 's9-tag-pill craft'; s.textContent = `+${item.reinforcement}`; cell.append(s); any = true;
  }
  if (item.forge > 0) {
    const s = document.createElement('span'); s.className = 's9-tag-pill craft'; s.textContent = `锻${item.forge}`; cell.append(s); any = true;
  }
  if (item.amplificationType > 0) {
    const s = document.createElement('span'); s.className = 's9-tag-pill amp';
    s.textContent = `红${ampLabels[item.amplificationType] || item.amplificationType}+${item.amplificationValue}`;
    cell.append(s); any = true;
  }
  if (item.optionSummary) {
    const s = document.createElement('span'); s.className = 's9-tag-pill opt110';
    s.textContent = item.optionSummary;
    cell.append(s); any = true;
  }
  if (!any) cell.textContent = '—';
}

// 110CN 普通背包的实际格位优先于 PVF 的展示标签。
const bagGroups = ['全部','装备','消耗品','材料','任务','副职业','其他'];
const cargoGroups = ['全部','个人仓库','账号仓库','扩展仓库','其他'];
const inventoryFilters = new Map();
const inventoryColors = ['#b8c8db','#58baff','#bc92ff','#ff78bd','#ffcb54','#e5b57e','#ff9457','#ff87ec'];
const inventoryArt = {
  blade:'M27 4L25 14 13 25 9 21 21 8Z M6 17L17 28M5 28L11 22',
  coat:'M11 5L4 9 2 16 8 18 9 14 8 28H24L23 14 24 18 30 16 28 9 21 5 18 9H14Z M16 10V27M9 22H23',
  ring:'M10 9L13 4H19L22 9 16 15Z M10 12A10 10 0 1 0 22 12L16 18Z',
  flask:'M12 4H20V8H12Z M13 8V13L6 23Q4 28 10 28H22Q28 28 26 23L19 13V8Z M9 19H23',
  crystal:'M5 12L11 5H21L27 12 16 28Z M5 12H27M11 5L13 12 16 28 19 12 21 5',
  ingot:'M3 22L7 12 15 7 25 9 29 18 18 25Z M7 12L18 14 25 9M18 14V25',
  scroll:'M8 6Q4 6 4 10H8V25Q8 28 12 28H25Q29 28 29 23H24V9Q24 6 20 6Z M12 13H20M12 17H18M12 28Q16 28 16 23H24',
  chest:'M4 11H28V27H4Z M4 11L8 5H24L28 11M4 17H28M12 11V5M20 11V5M13 15H19V21H13Z',
  card:'M6 4H26V28H6Z M16 8L22 15 16 22 10 15Z',
  gear:'M12 4H20L21 8 26 9 29 15 25 19 25 24 19 28 16 25 11 28 6 24 7 19 3 15 6 9 11 8Z M20 16A4 4 0 1 1 12 16A4 4 0 1 1 20 16'
};
function itemGroup(x, cargo) {
  if (cargo) return ({2:1,12:2,49:3})[x.location] || 4;
  if (x.kind==='Weapon'||x.kind==='Equipment') return 1;
  if (x.location===0 && x.slot>=3 && x.slot<=288) {
    if (x.slot<=120) return 2;
    return x.slot<=176?3:x.slot<=232?4:5;
  }
  return ({material:3,quest:4,'material expert job':5,waste:2})[x.tag] || 6;
}
function inventoryIcon(x) {
  const type = x.kind==='Weapon'?'blade':x.kind==='Equipment'?
    (['ring','wrist','amulet','earring'].includes(x.tag)?'ring':'coat'):
    /礼盒|礼包|宝箱/.test(x.name)?'chest':/卡片/.test(x.name)?'card':
    /金块|锭|金属/.test(x.name)?'ingot':['gear','coat','flask','crystal','scroll','gear','chest'][itemGroup(x,false)];
  const svg = document.createElementNS('http://www.w3.org/2000/svg','svg');
  svg.setAttribute('viewBox','0 0 32 32');
  svg.setAttribute('aria-hidden','true');
  const path = document.createElementNS(svg.namespaceURI,'path');
  path.setAttribute('d',inventoryArt[type]);
  svg.append(path);
  return svg;
}
function invNode(tag,cls,text) {
  const n=document.createElement(tag);
  n.className=cls;
  if(text!=null)n.textContent=text;
  if(tag==='button')n.type='button';
  return n;
}
function invButton(text,action,cls='') {
  const b=invNode('button',cls,text); b.onclick=action; return b;
}
function itemRef(x) {
  return {instanceId:x.instanceId.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/,'$1-$2-$3-$4-$5'),
    templateId:x.templateId,location:x.location,slot:x.slot};
}
function editBlock(data,x) {
  if (state?.clientVersion!=='110'||!state.operatorEnabled||!data.revision||!data.accountRevision) return '仅支持 110CN 全账号运营模式';
  if (data.online) return '请让整个账号退出游戏，再重新读取';
  if (x.locked) return '已锁定或正在解锁';
  if (x.expiresAt && Number(x.expiresAt)<=Date.now()/1000) return '物品已过期';
  if (![0,2,7,12,49].includes(x.location)||!['Stackable','Weapon','Equipment'].includes(x.kind)) return '专用物品仅供查看';
  return '';
}
function itemPosition(x) {
  return (({0:'背包',2:'个人仓库',7:'宠物栏',12:'账号仓库',49:'扩展仓库'})[x.location]||'区域 '+x.location)+' · 第 '+x.slot+' 格';
}
function invEdit(data, rows, action, partial=false) {
  const x=rows[0], deleting=action==='Delete';
  const labels={Delete:'删除物品',Count:'修改数量',Craft:'修改装备属性',Move:'移动至空格'};
  const box=invNode('dialog','inv-dialog'), form=invNode('form','');
  box.append(form);
  const close=()=>box.close();
  box.onclose=()=>box.remove();
  form.append(invNode('h2','',labels[action]),invNode('p','inv-meta',data.name+' · '+data.account+' · 角色 #'+data.characterId));
  const list=invNode('div','inv-review');
  form.append(list);
  function field(parent,label,value,min,max) {
    const wrap=invNode('label','',label), input=invNode('input','');
    input.type='number'; input.min=min; input.max=max; input.required=true; input.value=value;
    wrap.append(input);parent.append(wrap);
    return input;
  }
  const quantities=rows.map(row=>{
    const line=invNode('div','inv-line');
    const desc=invNode('div','',row.name+' × '+row.count);
    desc.append(invNode('small','',itemPosition(row)+' · #'+row.templateId));
    line.append(desc); list.append(line);
    if (!deleting) return;
    if (row.count===1) {line.append(invNode('strong','','删除 1 件'));return;}
    const input=field(line,'删除数量',partial?1:row.count,1,row.count);
    const left=invNode('small','');line.append(left);
    input.oninput=()=>left.textContent=input.validity.valid?'剩余 '+(row.count-input.valueAsNumber):'请核对数量';
    input.oninput();return input;
  });
  const fields=invNode('div','inv-fields'), inputs={};
  form.append(fields);
  if (action==='Count') inputs.count=field(fields,'修改后数量',x.count,1,x.stackLimit);
  if (action==='Move') inputs.destinationSlot=field(fields,'同一容器内的目标空格编号','',0,65535);
  if (action==='Craft') {
    inputs.reinforcement=field(fields,'强化 / 增幅等级',x.reinforcement,0,31);
    inputs.forge=field(fields,'锻造等级',x.forge,0,8);
    inputs.forge.disabled=x.kind!=='Weapon';
    const label=invNode('label','','增幅属性'), select=invNode('select','');
    ['无','体力','精神','力量','智力'].forEach((v,k)=>select.add(new Option(v,k)));
    select.value=x.amplificationType; label.append(select); fields.append(label);
    inputs.amplificationValue=field(fields,'增幅数值',x.amplificationValue,0,65535);
    select.onchange=()=>{
      const v=inputs.amplificationValue;
      v.disabled=select.value==='0'; v.min=v.disabled?0:1;
      if(v.disabled)v.value=0;
    };
    select.onchange();inputs.amplificationType=select;
  }
  const reason=invNode('input','');reason.placeholder='操作备注（可选，写入审计）';reason.maxLength=100;
  form.append(reason);
  const notice=invNode('p','inv-warn',deleting?'删除后无法撤销。请核对角色、物品和数量。':'仅在账号完全离线时可修改。');
  const actions=invNode('div','inv-actions'), submit=invNode('button',deleting?'s9-btn-danger':'s9-btn-primary',deleting?'确认删除 '+rows.length+' 组':'确认修改');
  submit.type='submit';
  actions.append(invButton('取消',close),submit);form.append(notice,actions);
  form.onsubmit=e=>{
    e.preventDefault();
    const ch=focusedCharacter();
    if (!canDeliver()||data!==currentInspect||data.inspectSource!==state.sourceIdentity||
        data.inspectCreditSource!==state.creditSourceIdentity||ch?.characterId!==data.characterId||ch.account!==data.account||
        rows.some(row=>editBlock(data,row))) {
      notice.textContent='角色或连接状态已变化，请关闭并重新读取。';return;
    }
    const edit={...itemRef(x),action,revision:data.revision,accountRevision:data.accountRevision};
    if (deleting) {
      const parts=rows.map((row,i)=>({...itemRef(row),count:quantities[i]?.valueAsNumber??1}));
      edit.count=parts[0].count;
      if(parts.length>1)edit.additional=parts.slice(1);
    } else {
      for(const [k,input] of Object.entries(inputs))edit[k]=Number(input.value);
      if (x.kind==='Equipment' && action==='Craft')edit.forge=0;
    }
    close();
    runMaintenance({kind:'EditItem',itemEdit:edit,reason:reason.value.trim()||labels[action]},null);
  };
  if(deleting)form.onkeydown=e=>{
    if(e.key==='Enter'&&e.target.tagName==='INPUT')e.preventDefault();
  };
  document.body.append(box); box.showModal();
  if(partial)quantities[0]?.select();
}

let invPopup;
function closeInvPopup() {
  invPopup?.remove();invPopup=null;
}
function placeInvPopup(node,anchor) {
  closeInvPopup();invPopup=node;document.body.append(node);
  const r=anchor.getBoundingClientRect();
  node.style.left=Math.max(6,Math.min(innerWidth-node.offsetWidth-8,r.right+6))+'px';
  node.style.top=Math.max(6,Math.min(innerHeight-node.offsetHeight-8,r.top))+'px';
}
if(typeof window!=='undefined'){
  window.addEventListener('pointerdown',e=>{if(!invPopup?.contains(e.target))closeInvPopup()},true);
  window.addEventListener('keydown',e=>{if(e.key==='Escape')closeInvPopup()});
  window.addEventListener('scroll',e=>{if(e.target!==invPopup)closeInvPopup()},true);
  window.addEventListener('resize',closeInvPopup);
}
function renderInventory(root,data,cargo) {
  closeInvPopup();
  root.replaceChildren();
  const rows=(cargo?data.cargoItems:data.bagItems)||[], groups=cargo?cargoGroups:bagGroups;
  const settings=inventoryFilters.get(root.id) || {group:0,query:''};
  inventoryFilters.set(root.id,settings);
  const picked=new Set(), head=invNode('div','inv-head'), tabs=invNode('div','inv-tabs');
  const search=invNode('input',''); search.type='search'; search.placeholder='搜索名称或物品 ID';search.value=settings.query;
  search.setAttribute('aria-label',search.placeholder);
  const grid=invNode('div','inv-grid'),bar=invNode('div','inv-bar'),count=invNode('span','');
  const all=invButton('全选当前结果',()=>{
    for(const x of visible)if(!editBlock(data,x))picked.add(x);
    sync();
  });
  const clear=invButton('取消选择',()=>{picked.clear();sync()});
  const more=invButton('操作…',()=>menu([...picked][0],more));
  const remove=invButton('批量删除',()=>invEdit(data,[...picked],'Delete'),'s9-btn-danger');
  head.append(tabs,search); bar.append(count,all,clear,more,remove);
  root.append(head,invNode('div','inv-hint',data.online?'当前角色在线，仅供查看。编辑前请让整个账号退出游戏并重新读取。':
    '左键多选 · 右键操作 · 悬停查看详情 · 每次最多删除 20 组'),grid,bar);
  let visible=[],cells=new Map();
  const groupButtons=groups.map((label,i)=>{
    const b=invButton(label+' '+(i?rows.filter(x=>itemGroup(x,cargo)===i).length:rows.length),()=>{
      settings.group=i;paint();
    });
    tabs.append(b);return b;
  });
  function sync(){
    for(const [x,b] of cells)b.setAttribute('aria-pressed',String(picked.has(x)));
    count.textContent='已选 '+picked.size+' 组'+(picked.size>20?'，请缩小到 20 组以内':'');
    all.disabled=!visible.some(x=>!editBlock(data,x)&&!picked.has(x));
    clear.disabled=!picked.size;more.disabled=picked.size!==1;
    remove.disabled=!picked.size||picked.size>20;
    remove.textContent=picked.size===1?'删除所选':'批量删除';
  }
  function details(x){
    const tip=invNode('div','inv-details');
    tip.append(invNode('b','',x.name),invNode('small','',itemPosition(x)+' · ID '+x.templateId),
      invNode('div','',(rarities[x.rarity]||'普通')+' · '+(tagLabels[x.tag]||groups[itemGroup(x,cargo)])+' × '+x.count));
    if(x.kind==='Stackable')tip.append(invNode('div','','堆叠上限 '+x.stackLimit));
    else {
      const line=invNode('div','');appendCraftAndOptions(line,x);tip.append(line);
      if(x.qualityPercent)tip.append(invNode('div','','品级 '+x.qualityPercent+'%'));
      if(x.enchantment)tip.append(invNode('div','','附魔 #'+x.enchantment));
    }
    if(x.expiresAt)tip.append(invNode('div','','到期 '+fmtTime(x.expiresAt)));
    const msg=editBlock(data,x);
    if(msg)tip.append(invNode('small','inv-warn',msg));
    return tip;
  }
  function menu(x,anchor){
    const panel=invNode('div','inv-pop inv-menu');
    panel.append(details(x));
    const action=(label,kind,partial=false)=>panel.append(invButton(label,()=>{
      closeInvPopup();invEdit(data,[x],kind,partial);
    },kind==='Delete'?'inv-danger':''));
    if (!editBlock(data,x)) {
      if (x.kind==='Stackable' && x.stackLimit>1)action('修改数量','Count');
      if (x.kind==='Weapon'||x.kind==='Equipment')action('修改装备属性','Craft');
      action('移动至空格','Move');
      if (x.count>1)action('删除指定数量','Delete',true);
      action(x.count===1?'删除物品':'删除整组 × '+x.count,'Delete');
    }
    placeInvPopup(panel,anchor);
    panel.querySelector('button')?.focus({preventScroll:true});
  }
  function paint(){
    picked.clear();cells.clear();grid.replaceChildren();closeInvPopup();
    groupButtons.forEach((b,i)=>b.setAttribute('aria-pressed',String(settings.group===i)));
    const q=settings.query.trim().toLowerCase();
    visible=rows.filter(x=>(!settings.group||itemGroup(x,cargo)===settings.group)&&
      (x.name+' '+x.templateId).toLowerCase().includes(q));
    if (!visible.length)grid.append(invNode('div','inv-empty',q?'未找到匹配的物品':'这里还没有物品'));
    for(const x of visible){
      const b=invButton('',()=>{
        const msg=editBlock(data,x);
        if(msg){menu(x,b);return;}
        closeInvPopup();
        if(picked.has(x))picked.delete(x);else picked.add(x);
        sync();
      },'inv-cell');
      cells.set(x,b);
      b.style.setProperty('--rarity',inventoryColors[x.rarity]||inventoryColors[0]);
      b.setAttribute('aria-label',x.name+' × '+x.count+' '+itemPosition(x));
      b.append(inventoryIcon(x),invNode('span','inv-name',x.name),invNode('small','inv-slot',x.slot));
      if(x.count>1)b.append(invNode('b','inv-qty',x.count.toLocaleString('zh-CN')));
      if(x.reinforcement)b.append(invNode('b','inv-plus','+'+x.reinforcement));
      if(x.locked)b.append(invNode('b','inv-lock','锁'));
      b.oncontextmenu=e=>{e.preventDefault();menu(x,b)};
      b.onkeydown=e=>{if(e.key==='ContextMenu'||(e.shiftKey&&e.key==='F10'))b.oncontextmenu(e)};
      b.onmouseenter=()=>{
        if(invPopup?.classList.contains('inv-menu'))return;
        const tip=details(x);tip.classList.add('inv-pop','inv-tip');placeInvPopup(tip,b);
      };
      b.onmouseleave=()=>{if(invPopup?.classList.contains('inv-tip'))closeInvPopup()};
      grid.append(b);
    }
    grid.scrollTop=0;sync();
  }
  search.oninput=()=>{settings.query=search.value;paint()};
  paint();
}

function renderWornRows(tbody, items) {
  if (!tbody) return;
  tbody.replaceChildren();
  if (!items || !items.length) {
    const tr = document.createElement('tr'), td = document.createElement('td');
    td.colSpan = 6; td.textContent = '空'; tr.append(td); tbody.append(tr); return;
  }
  for (const it of items) {
    const tr = document.createElement('tr');
    const c1 = document.createElement('td');
    c1.textContent = wornSlots[it.slot] || `部位 #${it.slot}`;
    const c2 = document.createElement('td'); c2.className = 's9-num'; c2.textContent = String(it.templateId);
    const c3 = document.createElement('td');
    const r = document.createElement('span'); r.className = `s9-rarity s9-r-${Math.max(0, Math.min(7, it.rarity || 0))}`;
    r.textContent = rarities[it.rarity] ?? '';
    c3.append(r, ' ', it.name || `#${it.templateId}`);
    {
      const c4 = document.createElement('td'); appendCraftAndOptions(c4, it);
      const c5 = document.createElement('td'); c5.className = 's9-num'; c5.textContent = it.qualityPercent ? `${it.qualityPercent}%` : '—';
      const c6 = document.createElement('td');
      const notes = [];
      if (it.enchantment) notes.push(`附魔#${it.enchantment}`);
      if (it.locked) notes.push('已锁');
      if (it.expiresAt) notes.push(`限:${fmtTime(it.expiresAt)}`);
      c6.textContent = notes.join(' · ') || '正常';
      tr.append(c1, c2, c3, c4, c5, c6);
    }
    tbody.append(tr);
  }
}

function updateMailDeleteButtons() {
  const ready = canDeliver() && !!currentInspect;
  const count = selectedMailIds.size;
  const safeSelected = currentInspect ? currentInspect.mails.filter(m => selectedMailIds.has(m.mailId) && m.safeDeletable).length : 0;
  if ($('mail-delete-safe')) $('mail-delete-safe').disabled = !ready || count === 0 || safeSelected !== count;
  if ($('mail-delete-force')) $('mail-delete-force').disabled = !ready || count === 0;
  if ($('mail-sel-hint')) $('mail-sel-hint').textContent = count ? `已勾选 ${count} 封（其中可安全删除 ${safeSelected} 封）` : '';
}

function renderInspect(data) {
  currentInspect = data;
  selectedMailIds.clear();
  if ($('inspect-empty')) $('inspect-empty').hidden = true;
  if ($('inspect-body')) $('inspect-body').hidden = false;

  const metrics = $('inspect-metrics');
  if (metrics) {
    metrics.replaceChildren();
    const cards = [
      ['角色 / 账号', `${data.name} (#${data.characterId}) · ${data.account}`],
      ['职业 / 等级', `${jobText(data.job)} · Lv.${data.level}`],
      ['状态 / 场景', data.online ? `在线 · ${data.scene}` : '离线'],
      ['点券 (Cera)', Number(data.cera || 0).toLocaleString()],
      ['背包金币', Number(data.gold || 0).toLocaleString()],
      ['账号金库金币', Number(data.accountCargoGold || 0).toLocaleString()],
      ['复活币', Number(data.coin || 0).toLocaleString()],
      ['疲劳值', `${data.fatigue} / ${data.fatigueLimit}`, data.fatigueLimit > 0 ? Math.min(100, Math.round(data.fatigue * 100 / data.fatigueLimit)) : 0]
    ];
    for (const [k, v, pct] of cards) {
      const div = document.createElement('div'); div.className = 's9-metric';
      const sm = document.createElement('small'); sm.textContent = k;
      const st = document.createElement('strong'); st.textContent = v;
      div.append(sm, st);
      if (pct !== undefined) {
        const bar = document.createElement('div'); bar.className = 's9-bar';
        const inner = document.createElement('i'); if (inner.style) inner.style.width = `${pct}%`;
        bar.append(inner); div.append(bar);
      }
      metrics.append(div);
    }
  }
  if ($('maint-fatigue-info')) $('maint-fatigue-info').textContent = `当前疲劳：${data.fatigue} / ${data.fatigueLimit}（${data.name}）`;

  const contracts = $('inspect-contracts');
  if (contracts) {
    contracts.replaceChildren();
    const cList = [
      ['霸王之契约 (22)', data.conquerorExpiresAt],
      ['达人之契约 (27)', data.skillMasterExpiresAt],
      ['晶之契约 (97)', data.crystalExpiresAt],
      ['成长之契约 (84)', data.growthExpiresAt]
    ];
    for (const [label, exp] of cList) {
      const info = fmtContract(exp);
      const chip = document.createElement('div');
      chip.className = 's9-contract-chip' + (info.active ? ' active' : '');
      const st = document.createElement('strong'); st.textContent = label;
      const tx = document.createElement('span'); tx.textContent = info.text;
      chip.append(st, tx);
      contracts.append(chip);
    }
  }

  if ($('cnt-worn')) $('cnt-worn').textContent = String((data.worn || []).length);
  if ($('cnt-bag')) $('cnt-bag').textContent = String((data.bagItems || []).length);
  if ($('cnt-cargo')) $('cnt-cargo').textContent = String((data.cargoItems || []).length);
  if ($('cnt-mails')) $('cnt-mails').textContent = `${data.visibleMailCount} / 未读 ${data.unreadMailCount}`;

  renderWornRows($('tbody-worn'), data.worn);
  renderInventory($('sub-bag'), data, false);
  renderInventory($('sub-cargo'), data, true);

  const mBody = $('tbody-mails');
  if (mBody) {
    mBody.replaceChildren();
    if (!data.mails || !data.mails.length) {
      const tr = document.createElement('tr'), td = document.createElement('td');
      td.colSpan = 6; td.textContent = '邮箱为空'; tr.append(td); mBody.append(tr);
    } else {
      for (const mail of data.mails) {
        const tr = document.createElement('tr');
        const tdSel = document.createElement('td');
        const cb = document.createElement('input');
        cb.type = 'checkbox';
        cb.dataset.mailId = mail.mailId;
        cb.onchange = () => {
          if (cb.checked) selectedMailIds.add(mail.mailId);
          else selectedMailIds.delete(mail.mailId);
          updateMailDeleteButtons();
        };
        tdSel.append(cb);

        const tdId = document.createElement('td'); tdId.className = 's9-num'; tdId.textContent = mail.mailId;
        const tdTitle = document.createElement('td');
        const strong = document.createElement('strong'); strong.textContent = mail.title || '(无标题)';
        const sub = document.createElement('small');
        if (sub.style) { sub.style.display = 'block'; sub.style.color = '#64748b'; }
        sub.textContent = `发件人：${mail.sender || '系统'}${mail.body ? ' · ' + mail.body.slice(0, 60) : ''}`;
        tdTitle.append(strong, sub);

        const tdGold = document.createElement('td'); tdGold.className = 's9-num';
        tdGold.textContent = mail.gold > 0 ? `${mail.gold.toLocaleString()}${mail.goldClaimed ? ' (已领)' : ''}` : '—';

        const tdAtt = document.createElement('td');
        if (!mail.attachments || !mail.attachments.length) {
          tdAtt.textContent = '无附件';
        } else {
          for (const a of mail.attachments) {
            const line = document.createElement('div');
            line.textContent = `${a.name || '#' + a.templateId} ×${a.count}` +
              (a.reinforcement ? ` +${a.reinforcement}` : '') +
              (a.forge ? ` 锻${a.forge}` : '') +
              (a.claimed ? ' [已领]' : a.expired ? ' [已过期]' : ' [未领]');
            tdAtt.append(line);
          }
        }

        const tdStat = document.createElement('td');
        const tag = document.createElement('span');
        tag.className = 's9-tag-pill ' + (mail.safeDeletable ? 'ok' : 'danger');
        tag.textContent = mail.safeDeletable ? '可安全删除' : '含未领附件/金币';
        const time = document.createElement('small');
        if (time.style) { time.style.display = 'block'; time.style.color = '#64748b'; }
        time.textContent = fmtTime(mail.created) + (mail.read ? ' · 已读' : ' · 未读');
        tdStat.append(tag, time);

        tr.append(tdSel, tdId, tdTitle, tdGold, tdAtt, tdStat);
        mBody.append(tr);
      }
    }
  }
  updateMailDeleteButtons();
}

let inspectEpoch = 0;
async function loadInspect(characterId) {
  const epoch = ++inspectEpoch;
  const inspectSource=state?.sourceIdentity, inspectCreditSource=state?.creditSourceIdentity;
  if(currentInspect?.characterId!==characterId){
    currentInspect=null;
    closeInvPopup();
    if($('inspect-body'))$('inspect-body').hidden=true;
    if($('inspect-empty'))$('inspect-empty').hidden=false;
  }
  if (!state?.serverRunning) { show('游戏服务端尚未就绪，暂无法读取角色资产。', true); return; }
  try {
    const data = await api(`/api/s9a1/characters/${characterId}/inspect`);
    if (epoch !== inspectEpoch || focusedCharacter()?.characterId !== characterId ||
        inspectSource!==state?.sourceIdentity || inspectCreditSource!==state?.creditSourceIdentity) return;
    renderInspect({...data,inspectSource,inspectCreditSource});
  } catch (error) {
    show(error.message, true);
  }
}

// ===== 单角色运维 =====
async function runMaintenance(payload, confirmText) {
  if (!canDeliver()) return;
  const ch = focusedCharacter();
  if (!ch) { show('请先在左侧点击选择一个角色。', true); return; }
  if (confirmText !== null && !confirm(confirmText)) return;
  busy = true;
  updateSendButtons();
  try {
    const req = {
      characterId: ch.characterId,
      requestId: GmBatch.randomUuid(),
      sourceIdentity: GmBatch.sourceFor(state, 'credit'),
      reason: ($('maint-reason')?.value || '').trim() || undefined,
      ...payload
    };
    const res = await api('/api/s9a1/maintenance', req);
    show(`运维执行成功（${res.status}）：${res.result?.summary || '已完成并回读'}`);
    await loadInspect(ch.characterId);
  } catch (error) {
    show(error.message, true);
  } finally {
    busy = false;
    updateSendButtons();
  }
}

// ===== 在线与公告 =====
function renderOnlineTable() {
  const tbody = $('tbody-online');
  const sel = $('notice-target');
  if (!tbody || !sel) return;
  tbody.replaceChildren();
  const prevTarget = sel.value;
  sel.replaceChildren();
  const allOpt = document.createElement('option'); allOpt.value = '0'; allOpt.textContent = `全服所有在线玩家 (${onlinePlayers.length} 人)`; sel.append(allOpt);

  if ($('online-summary')) $('online-summary').textContent = `当前实时在线 ${onlinePlayers.length} 人`;
  if (!onlinePlayers.length) {
    const tr = document.createElement('tr'), td = document.createElement('td');
    td.colSpan = 8; td.textContent = state?.serverRunning ? '当前没有在线角色。' : '游戏服务端尚未就绪。';
    tr.append(td); tbody.append(tr);
    return;
  }
  for (const p of onlinePlayers) {
    const opt = document.createElement('option');
    opt.value = String(p.characterId);
    opt.textContent = `${p.name} (#${p.characterId} · ${p.account} · ${p.scene})`;
    sel.append(opt);

    const tr = document.createElement('tr');
    const cols = [String(p.characterId), p.name, p.account, String(p.level), jobText(p.job), `#${p.channelId} (${p.channelKind})`, p.scene];
    cols.forEach((v, i) => {
      const td = document.createElement('td');
      if (i === 0 || i === 3) td.className = 's9-num';
      td.textContent = v;
      tr.append(td);
    });
    const act = document.createElement('td');
    const row = document.createElement('div'); row.className = 's9-btn-row';
    const bInspect = document.createElement('button'); bInspect.type = 'button'; bInspect.className = 'small'; bInspect.textContent = '检视';
    bInspect.onclick = () => { setFocusedCharacter(p.characterId, false); switchPane('pane-inspect'); };
    const bMsg = document.createElement('button'); bMsg.type = 'button'; bMsg.className = 'small'; bMsg.textContent = '私发公告';
    bMsg.onclick = () => { $('notice-target').value = String(p.characterId); $('notice-text')?.focus?.(); };
    const bKick = document.createElement('button'); bKick.type = 'button'; bKick.className = 'small s9-btn-danger'; bKick.textContent = '踢下线';
    bKick.onclick = async () => {
      if (!confirm(`确定安全断开在线角色「${p.name}」(#${p.characterId} · ${p.account}) 的连接？`)) return;
      try {
        const res = await api('/api/s9a1/kick', { characterId: p.characterId, account: p.account });
        show(res.message || `已断开 ${p.name}`);
        await loadOnline();
      } catch (e) { show(e.message, true); }
    };
    row.append(bInspect, bMsg, bKick);
    act.append(row);
    tr.append(act);
    tbody.append(tr);
  }
  if (sel.options && [...sel.options].some(o => o.value === prevTarget)) sel.value = prevTarget;
}

async function loadOnline() {
  if (!state?.serverRunning) {
    onlinePlayers = []; onlineMap = new Map();
    if ($('online-pill')) { $('online-pill').textContent = '在线 — 人'; $('online-pill').classList.toggle('online', false); }
    if ($('tab-online-badge')) $('tab-online-badge').textContent = '0';
    patchOnlineBadgesInPlace();
    if (activePane === 'pane-online') renderOnlineTable();
    return;
  }
  const prevKeys = [...onlineMap.keys()].sort((a,b) => a - b).join(',');
  const data = await api('/api/s9a1/online');
  onlinePlayers = Array.isArray(data?.players) ? data.players : [];
  onlineMap = new Map(onlinePlayers.map(p => [p.characterId, p]));
  if ($('online-pill')) {
    $('online-pill').textContent = `在线 ${onlinePlayers.length} 人`;
    $('online-pill').classList.toggle('online', onlinePlayers.length > 0);
  }
  if ($('tab-online-badge')) $('tab-online-badge').textContent = String(onlinePlayers.length);
  const nextKeys = [...onlineMap.keys()].sort((a,b) => a - b).join(',');
  if ($('filter-online-only')?.checked && prevKeys !== nextKeys) renderCharacters(true);
  else patchOnlineBadgesInPlace();
  if (activePane === 'pane-online') renderOnlineTable();
}

// ===== 服务端审计 =====
async function loadAudit(at = 0) {
  const pageSize = 30;
  const query = new URLSearchParams({
    account: ($('audit-account')?.value || '').trim(),
    action: $('audit-action')?.value || '',
    q: ($('audit-q')?.value || '').trim(),
    offset: String(at * pageSize),
    limit: String(pageSize)
  });
  const data = await api('/api/s9a1/audit?' + query);
  auditPage = at; auditTotal = data.total || 0;
  const tbody = $('tbody-audit');
  if (!tbody) return;
  tbody.replaceChildren();
  const entries = Array.isArray(data.entries) ? data.entries : [];
  if (!entries.length) {
    const tr = document.createElement('tr'), td = document.createElement('td');
    td.colSpan = 7; td.textContent = '暂无匹配的审计记录。'; tr.append(td); tbody.append(tr);
  } else {
    for (const e of entries) {
      const tr = document.createElement('tr');
      const t = new Date(e.timeUtc).toLocaleString('zh-CN', { hour12: false });
      const vals = [t, e.action, e.status, e.account || '—', e.characterName || (e.characterId ? `#${e.characterId}` : '—'), e.summary || '—', e.detail || '—'];
      vals.forEach((v, i) => {
        const td = document.createElement('td');
        if (i === 0) td.className = 's9-num';
        td.textContent = v;
        tr.append(td);
      });
      tbody.append(tr);
    }
  }
  const maxPage = Math.max(1, Math.ceil(auditTotal / pageSize));
  if ($('audit-total')) $('audit-total').textContent = `共 ${auditTotal.toLocaleString()} 条 · 第 ${auditPage + 1} / ${maxPage} 页`;
  if ($('audit-prev')) $('audit-prev').disabled = auditPage === 0;
  if ($('audit-next')) $('audit-next').disabled = (auditPage + 1) * pageSize >= auditTotal;
}

async function exportAuditCsv() {
  if (typeof URL === 'undefined' || !document.body) return;
  try {
    const query = new URLSearchParams({
      account: ($('audit-account')?.value || '').trim(),
      action: $('audit-action')?.value || '',
      q: ($('audit-q')?.value || '').trim()
    });
    const resp = await fetch('/api/s9a1/audit/csv?' + query, { credentials: 'same-origin', cache: 'no-store' });
    if (!resp.ok) throw Error(`导出失败 (${resp.status})`);
    const blob = await resp.blob();
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `gm-audit-${new Date().toISOString().slice(0,19).replace(/[:T]/g,'-')}.csv`;
    document.body.append(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 5000);
  } catch (e) { show(e.message, true); }
}

// ===== 批量执行与本地回执 =====
function targetPreview(batch) { return batch.slice(0,8).map(row => row.target).join('\n') + (batch.length > 8 ? `\n…另 ${batch.length - 8} 个目标` : ''); }
function progressText(value) {
  return `已处理 ${value.completed} / ${value.total} · 已确认 ${value.confirmed} · 排队 ${value.queued} · 待核对 ${value.unknown} · 拒绝 ${value.rejected} · 待提交 ${value.prepared}`;
}

async function runBatch(batch, opts = {}) {
  if (!canDeliver()) return;
  if (batch.some(record => !GmBatch.belongs(record, state))) throw Error('此请求属于另一套服务端资源；请返回原数据源核对。');
  busy = true;
  updateSendButtons(); renderRecords();
  if ($('batch-progress')) $('batch-progress').hidden = false;
  const useMailBatch = opts.useMailBatch === true && batch.every(row => GmBatch.kindOf(row) === 'mail');
  const useCreditBatch = opts.useCreditBatch === true && batch.every(row => GmBatch.kindOf(row) === 'credit');
  try {
    const result = await GmBatch.sendBatch(batch, {
      storage: localStorage,
      send: (path, request) => {
        if (request.sourceIdentity !== GmBatch.sourceFor(state, path === '/api/s9a1/credit' ? 'credit' : 'mail'))
          throw Error('连接的数据源已改变，请返回原数据源重试原请求。');
        return api(path, request);
      },
      sendMailBatch: useMailBatch ? requests => {
        if (requests.some(request => request.sourceIdentity !== state?.sourceIdentity))
          throw Error('连接的数据源已改变，请返回原数据源重试原请求。');
        return api('/api/s9a1/grant-batch', { requests });
      } : undefined,
      sendCreditBatch: useCreditBatch ? requests => {
        if (requests.some(request => request.sourceIdentity !== state?.creditSourceIdentity))
          throw Error('连接的数据源已改变，请返回原数据源重试原请求。');
        return api('/api/s9a1/credit-batch', { requests });
      } : undefined,
      onProgress: value => { if ($('batch-progress')) $('batch-progress').textContent = progressText(value); renderRecords(); }
    });
    show(progressText(result) +
      (result.queued ? '\n其中部分账号正在刷图/换线中，已自动入队等待服务端安全投递（不影响继续发新物品或点券）。' : '') +
      (result.unknown ? '\n存在结果不明条目，可在“回执与审计”按需核对或清理。' : ''),
      !!(result.unknown || result.rejected));
  } catch (error) {
    show(error.message + '\n本批已停止，可在“回执与审计”查看或重试。', true);
  } finally {
    busy = false;
    renderRecords();
    updateSendButtons();
  }
}

function retryBatch(batch) {
  if (!canDeliver()) return;
  if (!fastConfirm(`使用原始参数核对 / 重试 ${batch.length} 个请求？\n${targetPreview(batch)}\n保留原请求编号；已成功的请求不会重复发放。`)) return;
  const canMailBatch = batch.length >= 2 && batch.every(r => GmBatch.kindOf(r) === 'mail' && !r.request?.weiyang);
  const canCreditBatch = batch.length >= 2 && batch.every(r => GmBatch.kindOf(r) === 'credit');
  runBatch(batch, { useMailBatch: canMailBatch, useCreditBatch: canCreditBatch }).catch(error => show(error.message, true));
}

function receiptText(record) {
  if (record.status === 'confirmed') return GmBatch.kindOf(record) === 'credit' ? `已到账并回读 · 当前点券 ${record.result?.currentCera ?? '—'}` : `邮件已保存并回读 · 邮件 #${record.result?.messageId ?? '—'}`;
  if (record.status === 'queued') return '请求已保存，等待发放或核对回执';
  if (record.status === 'rejected') return '服务端拒绝 · 未发放';
  if (record.status === 'prepared') return '已保存 · 待提交';
  return '结果不明 · 待核对原请求';
}

function renderRecords() {
  const panel = $('requests');
  if (!panel) return;
  panel.replaceChildren();
  let rows;
  try { rows = records().filter(row => GmBatch.belongs(row, state)); }
  catch (error) { panel.textContent = error.message; return; }
  const pendingCount = rows.filter(GmBatch.pending).length;
  const badge = $('tab-pending-badge');
  if (badge) {
    badge.hidden = pendingCount === 0;
    badge.textContent = String(pendingCount);
  }

  const hideDone = !!$('records-hide-done')?.checked;
  const groups = new Map();
  for (const row of rows) {
    const key = row.batchId || row.request.requestId;
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(row);
  }
  let shown = 0;
  for (const batch of [...groups.values()].reverse()) {
    const retryable = batch.filter(GmBatch.pending);
    if (hideDone && !retryable.length) continue;
    shown++;
    const first = batch[0], summary = GmBatch.summarize(batch, batch.filter(row => row.status !== 'prepared').length);
    const box = document.createElement('article'); box.className = 's9-batch';
    const head = document.createElement('div'); head.className = 's9-batch-header';
    const title = document.createElement('strong');
    const distinctTemplates = new Set(batch.map(r => r.request.templateId));
    title.textContent = GmBatch.kindOf(first) === 'credit'
      ? `点券充值 · ${first.request.amount.toLocaleString()} / 账号 · ${batch.length} 个账号`
      : distinctTemplates.size > 1
        ? `清单批量发物 · ${distinctTemplates.size} 种物品 · 共 ${batch.length} 封邮件`
        : first.request.templateId === 0
          ? `${first.name} · ${batch.length} 个角色`
          : `${first.name} (#${first.request.templateId}) × ${first.request.count} · ${batch.length} 个角色`;
    head.append(title);
    const actions = document.createElement('div'); actions.className = 's9-batch-actions';
    if (retryable.length) {
      const retry = document.createElement('button'); retry.type = 'button'; retry.className = 'small'; retry.textContent = `核对 / 重试 ${retryable.length} 条`;
      retry.disabled = !canDeliver(); retry.onclick = () => retryBatch(retryable); actions.append(retry);
    }
    const delBatch = document.createElement('button'); delBatch.type = 'button'; delBatch.className = 's9-btn-ghost small'; delBatch.textContent = '移除记录';
    delBatch.onclick = () => {
      const ids = new Set(batch.map(r => r.request.requestId));
      GmBatch.removeRecords(localStorage, r => ids.has(r.request.requestId));
      renderRecords();
    };
    actions.append(delBatch);
    head.append(actions);
    const status = document.createElement('p'); status.className = 'hint'; status.textContent = progressText(summary);
    const details = document.createElement('details'); details.open = retryable.length > 0 && batch.length <= 12;
    const toggle = document.createElement('summary'); toggle.textContent = `${batch.length} 条目标明细 · ${new Date(first.created).toLocaleString('zh-CN', { hour12: false })}`;
    details.append(toggle);
    if (first.configuration) {
      const cfg = document.createElement('p'); cfg.className = 's9-configuration'; cfg.textContent = first.configuration; details.append(cfg);
    }
    for (const row of batch) {
      const item = document.createElement('div'); item.className = 's9-record';
      const target = document.createElement('p'); target.textContent = `${row.target} · ${row.name} · ${receiptText(row)}`;
      const meta = document.createElement('small'); meta.textContent = `请求号：${row.request.requestId}`;
      item.append(target, meta);
      if (row.error) { const err = document.createElement('p'); err.className = 'error'; err.textContent = row.error; item.append(err); }
      if (GmBatch.pending(row)) {
        const one = document.createElement('button'); one.type = 'button'; one.className = 'small'; one.textContent = '重试此条';
        one.disabled = !canDeliver(); one.onclick = () => retryBatch([row]); item.append(one);
      }
      details.append(item);
    }
    box.append(head, status, details);
    panel.append(box);
  }
  if (!shown) {
    const empty = document.createElement('p'); empty.className = 'hint';
    empty.textContent = hideDone ? '没有待处理或未完成的本地批次。' : '当前数据源尚无本地批量发放记录。';
    panel.append(empty);
  }
}

// ===== 全量刷新 vs 轻轮询（不打断滚动和输入）=====
function applyStatusHeaders(next) {
  const clientVer = next.clientVersion === '110' ? '110' : '100';
  if (document.title !== undefined) document.title = `DNF${clientVer} · GM 运营工作台`;
  if ($('brand-version')) $('brand-version').textContent = clientVer;
  if ($('version-tag')) $('version-tag').textContent = clientVer === '110' ? '110CN 在线 + 离线运维' : 'S9A1 在线 + 离线运维';
  const conn = $('connection');
  if (conn) {
    conn.textContent = next.serverRunning
      ? (clientVer === '110' ? '110CN 服务端运行中' : 'S9A1 服务端运行中')
      : (clientVer === '110' ? '110CN 服务端尚未就绪' : 'S9A1 服务端尚未就绪');
    conn.className = 's9-conn ' + (next.serverRunning ? 'ok' : 'err');
  }
  if ($('database')) $('database').textContent = next.databaseId || '—';
  if ($('pvf')) $('pvf').textContent = next.pvf || '—';
  const catText = next.catalogError ? '索引加载失败：' + next.catalogError : next.ready ? `物品索引已就绪 · ${next.loaded.toLocaleString()} 项` : `正在建立物品索引 · 已加载 ${next.loaded.toLocaleString()} 项`;
  if ($('catalog-state')) $('catalog-state').textContent = catText;
  if ($('catalog-pill')) $('catalog-pill').textContent = next.ready ? `索引 ${next.loaded.toLocaleString()} 项` : '索引加载中…';
}

async function refreshFull() {
  clearTimeout(poll);
  try {
    const next = await api('/api/s9a1/status');
    const becameReady = next.ready && !state?.ready;
    const prevSource = state?.sourceIdentity;
    state = next;
    applyStatusHeaders(state);
    const [data] = await Promise.all([
      api('/api/s9a1/characters'),
      loadWeiyangCatalog(),
      loadQuestChapters(),
      loadOnline().catch(() => {})
    ]);
    state.directoryStatus = data.status;
    if (selectionIdentity !== state.sourceIdentity) {
      selectedIds.clear();
      focusedCharId = 0;
      categoriesLoaded = false;
    }
    selectionIdentity = state.sourceIdentity;
    directory = data.characters || [];
    selectedIds = new Set([...selectedIds].filter(id => directory.some(row => row.characterId === id)));
    if (focusedCharId && !directory.some(row => row.characterId === focusedCharId)) focusedCharId = 0;
    renderCharacters(true);
    renderRecords();
    if (state.ready && (!categoriesLoaded || prevSource !== state.sourceIdentity)) await loadCategories();
    if (becameReady) await search(0);
    updateSendButtons();
  } catch (error) {
    if (state) state.directoryStatus = 'Unavailable';
    if ($('connection')) { $('connection').textContent = '适配器连接失败'; $('connection').className = 's9-conn err'; }
    show(error.message, true);
    updateSendButtons();
  } finally {
    poll = setTimeout(pollLive, state?.ready || state?.catalogError ? 10000 : 2500);
  }
}

async function pollLive() {
  clearTimeout(poll);
  try {
    const next = await api('/api/s9a1/status');
    const sourceChanged = !state || next.sourceIdentity !== state.sourceIdentity;
    const becameReady = next.ready && !state?.ready;
    if (sourceChanged || becameReady) {
      await refreshFull();
      return;
    }
    next.directoryStatus = state.directoryStatus;
    state = next;
    applyStatusHeaders(state);
    await loadOnline().catch(() => {});
    updateSendButtons();
  } catch {
    if ($('connection')) { $('connection').textContent = '适配器连接中断'; $('connection').className = 's9-conn err'; }
  } finally {
    poll = setTimeout(pollLive, state?.ready || state?.catalogError ? 10000 : 2500);
  }
}

// ===== 事件绑定（兼容原生浏览器与轻量级 Node DOM 沙箱）=====
document.querySelectorAll('.s9-tab').forEach(btn => {
  if (btn.dataset?.pane) btn.onclick = () => switchPane(btn.dataset.pane);
});
document.querySelectorAll('.s9-subtab').forEach(btn => {
  if (btn.dataset?.sub) btn.onclick = () => switchSubPane(btn.dataset.sub);
});

if ($('online-pill')) $('online-pill').onclick = () => switchPane('pane-online');
if ($('cart-pill')) $('cart-pill').onclick = () => {
  switchPane('pane-items');
  if (batchCart.length) $('cart-panel')?.scrollIntoView?.({ behavior: 'smooth', block: 'start' });
  else show('当前待发清单为空；请在物品表右侧点击「+清单」添加多种物品。');
};
if ($('focus-goto-inspect')) $('focus-goto-inspect').onclick = () => switchPane('pane-inspect');
if ($('focus-goto-maint')) $('focus-goto-maint').onclick = () => switchPane('pane-wallet');

if ($('refresh')) $('refresh').onclick = refreshFull;
if ($('character-filter')) $('character-filter').oninput = () => renderCharacters(false);
if ($('filter-online-only')) $('filter-online-only').onchange = () => renderCharacters(false);
if ($('select-visible')) $('select-visible').onclick = () => {
  if (!canSelectCharacters()) return;
  for (const row of visibleCharacters()) selectedIds.add(row.characterId);
  renderCharacters(true);
  show(`已全选当前筛选的 ${selectedIds.size} 个角色（自动按批并发发送）。`);
};
if ($('clear-selection')) $('clear-selection').onclick = () => { if (!busy) { selectedIds.clear(); renderCharacters(true); } };

// 物品表多选与快速批量粘贴
if ($('items-check-all')) $('items-check-all').onchange = () => {
  const checked = $('items-check-all').checked;
  $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => {
    if (cb.disabled) return;
    if (cb.checked !== checked) {
      cb.checked = checked;
      cb.onchange?.();
    }
  });
  updateTableBatchBar();
};
if ($('table-clear-selected')) $('table-clear-selected').onclick = () => {
  selectedTableItems.clear();
  $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => { cb.checked = false; });
  updateTableBatchBar();
};
if ($('table-cart-selected')) $('table-cart-selected').onclick = () => {
  const entries = [...selectedTableItems.values()];
  if (!entries.length) return;
  for (const e of entries) addToCart(e, e.count, true);
  renderCart();
  selectedTableItems.clear();
  $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => { cb.checked = false; });
  updateTableBatchBar();
  show(`已将选中的 ${entries.length} 种物品全部加入待发清单。`);
};
if ($('table-send-selected')) $('table-send-selected').onclick = async () => {
  const entries = [...selectedTableItems.values()];
  if (!entries.length) return;
  try {
    const sent = await sendItemsBatch(entries, '多选批量发物');
    if (sent) {
      selectedTableItems.clear();
      $('items')?.querySelectorAll('input[data-row-check]').forEach(cb => { cb.checked = false; });
      updateTableBatchBar();
    }
  } catch (error) { show(error.message, true); }
};
if ($('paste-send-now')) $('paste-send-now').onclick = () => resolveAndRunPaste(true);
if ($('paste-add-cart')) $('paste-add-cart').onclick = () => resolveAndRunPaste(false);
if ($('paste-clear')) $('paste-clear').onclick = () => {
  if ($('paste-items-input')) $('paste-items-input').value = '';
  if ($('paste-status')) $('paste-status').textContent = '';
};

// 物品筛选与搜索
if ($('search-form')) $('search-form').onsubmit = e => { e.preventDefault(); search(0); };
['filter-tag','filter-sub','rarity','sort-by','page-size','real-only'].forEach(id => {
  if ($(id)) $(id).onchange = () => { if (state?.ready) search(0); };
});
if ($('categories')) $('categories').onclick = e => {
  if (e.target.tagName !== 'BUTTON') return;
  kind = e.target.dataset.kind;
  $('categories').querySelectorAll('button').forEach(b => b.classList.toggle('active', b === e.target));
  if (kind === 'stackable' && $('filter-sub')) $('filter-sub').value = '';
  search(0);
};
if ($('previous')) $('previous').onclick = () => search(Math.max(0, page - 1));
if ($('next')) $('next').onclick = () => search(page + 1);

// 批量待发购物车
if ($('cart-send')) $('cart-send').onclick = sendCartBatch;
if ($('cart-clear')) $('cart-clear').onclick = () => { batchCart = []; renderCart(); };

// 高级邮件与打造
['mail-sender','mail-title','mail-body','mail-gold','craft-quality','craft-reinforce','craft-forge','craft-amp-type','craft-amp-val']
  .forEach(id => {
    const el = $(id);
    if (el) { el.oninput = updateAdvancedSummary; el.onchange = updateAdvancedSummary; }
  });
document.querySelectorAll('[data-gold-preset]').forEach(btn => {
  if (btn.dataset?.goldPreset) btn.onclick = () => { $('mail-gold').value = btn.dataset.goldPreset; updateAdvancedSummary(); };
});
if ($('craft-preset-top')) $('craft-preset-top').onclick = () => { $('craft-quality').value = '100'; updateAdvancedSummary(); };
if ($('craft-preset-12')) $('craft-preset-12').onclick = () => { $('craft-quality').value = '100'; $('craft-reinforce').value = '12'; updateAdvancedSummary(); };
if ($('craft-preset-12-8')) $('craft-preset-12-8').onclick = () => { $('craft-quality').value = '100'; $('craft-reinforce').value = '12'; $('craft-forge').value = '8'; updateAdvancedSummary(); };
if ($('craft-reset')) $('craft-reset').onclick = () => {
  $('mail-sender').value = ''; $('mail-title').value = ''; $('mail-body').value = ''; $('mail-gold').value = '0';
  $('craft-quality').value = ''; $('craft-reinforce').value = '0'; $('craft-forge').value = '0';
  $('craft-amp-type').value = '0'; $('craft-amp-val').value = '0';
  updateAdvancedSummary();
};
if ($('send-gold-only')) $('send-gold-only').onclick = createGoldOnlyGrant;
if ($('fav-clear')) $('fav-clear').onclick = () => { if (confirm('确定清空本地收藏夹？')) saveFavs([]); };

// 检视与邮箱清理
if ($('inspect-refresh')) $('inspect-refresh').onclick = () => { const ch = focusedCharacter(); if (ch) loadInspect(ch.characterId); };
if ($('inspect-goto-maint')) $('inspect-goto-maint').onclick = () => switchPane('pane-wallet');
if ($('mail-select-safe')) $('mail-select-safe').onclick = () => {
  if (!currentInspect) return;
  selectedMailIds.clear();
  for (const m of currentInspect.mails) if (m.safeDeletable) selectedMailIds.add(m.mailId);
  $('tbody-mails')?.querySelectorAll('input').forEach(cb => { if (cb.dataset?.mailId) cb.checked = selectedMailIds.has(cb.dataset.mailId); });
  updateMailDeleteButtons();
};
if ($('mail-select-clear')) $('mail-select-clear').onclick = () => {
  selectedMailIds.clear();
  $('tbody-mails')?.querySelectorAll('input').forEach(cb => { if (cb.dataset?.mailId) cb.checked = false; });
  updateMailDeleteButtons();
};
if ($('mail-delete-safe')) $('mail-delete-safe').onclick = () => {
  const ids = [...selectedMailIds];
  runMaintenance({ kind: 'DeleteMails', mailIds: ids, forceDelete: false },
    `确定安全删除选中的 ${ids.length} 封已领/过期邮件？`);
};
if ($('mail-delete-force')) $('mail-delete-force').onclick = () => {
  const ids = [...selectedMailIds];
  runMaintenance({ kind: 'DeleteMails', mailIds: ids, forceDelete: true },
    `【高危确认】强制删除选中的 ${ids.length} 封邮件（包含可能未领取的附件/金币或异常占位邮件）？删除后不可恢复！`);
};

// 点券、110主线与单角色运维
if ($('credit-form')) $('credit-form').onsubmit = e => { e.preventDefault(); createCredit(); };
document.querySelectorAll('[data-credit-preset]').forEach(btn => {
  if (btn.dataset?.creditPreset) btn.onclick = () => { $('credit-amount').value = btn.dataset.creditPreset; };
});
if ($('quest-chapter-select')) $('quest-chapter-select').onchange = () => { updateQuestChapterSummary(); updateSendButtons(); };
if ($('quest-chapter-form')) $('quest-chapter-form').onsubmit = e => { e.preventDefault(); applyQuestChapter(); };

document.querySelectorAll('[data-maint-fill]').forEach(btn => {
  if (btn.dataset?.maintFill) {
    btn.onclick = () => {
      const [field, val] = btn.dataset.maintFill.split(':');
      if ($('maint-' + field)) $('maint-' + field).value = val;
    };
  }
});
if ($('maint-wallet-form')) $('maint-wallet-form').onsubmit = e => {
  e.preventDefault();
  const ceraDelta = Number($('maint-cera').value || 0);
  const goldDelta = Number($('maint-gold').value || 0);
  const coinDelta = Number($('maint-coin').value || 0);
  if (!ceraDelta && !goldDelta && !coinDelta) { show('点券、金币、复活币变动不能全为 0。', true); return; }
  const ch = focusedCharacter();
  runMaintenance({ kind: 'WalletDelta', ceraDelta, goldDelta, coinDelta },
    `确定对角色「${ch?.name}」(#${ch?.characterId}) 执行货币变动？\n点券 ${ceraDelta >= 0 ? '+' : ''}${ceraDelta} · 金币 ${goldDelta >= 0 ? '+' : ''}${goldDelta} · 复活币 ${coinDelta >= 0 ? '+' : ''}${coinDelta}`);
};
if ($('maint-fatigue-submit')) $('maint-fatigue-submit').onclick = () => {
  const ch = focusedCharacter();
  runMaintenance({ kind: 'RestoreFatigue' }, `确定将角色「${ch?.name}」(#${ch?.characterId}) 恢复至满疲劳？`);
};
document.querySelectorAll('[data-contract-days]').forEach(btn => {
  if (btn.dataset?.contractDays !== undefined) btn.onclick = () => { $('maint-contract-days').value = btn.dataset.contractDays; };
});
if ($('maint-contract-form')) $('maint-contract-form').onsubmit = e => {
  e.preventDefault();
  const contractType = Number($('maint-contract-type').value);
  const contractDays = Number($('maint-contract-days').value);
  const label = $('maint-contract-type').selectedOptions?.[0]?.textContent || contractType;
  const ch = focusedCharacter();
  runMaintenance({ kind: 'SetContract', contractType, contractDays },
    `确定为账号「${ch?.account}」（经由角色 ${ch?.name}）设置 ${label} 为 ${contractDays === 0 ? '立即清空' : contractDays + ' 天'}？`);
};

// 未央定制
if ($('weiyang-template')) $('weiyang-template').onchange = renderWeiyangSlots;
if ($('weiyang-form')) $('weiyang-form').onsubmit = e => { e.preventDefault(); createWeiyangGrant(); };

// 在线与公告
if ($('online-refresh')) $('online-refresh').onclick = () => loadOnline().catch(e => show(e.message, true));
document.querySelectorAll('[data-notice-tpl]').forEach(btn => {
  if (btn.dataset?.noticeTpl) {
    btn.onclick = () => {
      $('notice-text').value = btn.dataset.noticeTpl;
      if ($('notice-bytes')) $('notice-bytes').textContent = `${$('notice-text').value.length} / 256 字`;
    };
  }
});
if ($('notice-text')) $('notice-text').oninput = () => {
  if ($('notice-bytes')) $('notice-bytes').textContent = `${$('notice-text').value.length} / 256 字`;
};
if ($('notice-form')) $('notice-form').onsubmit = async e => {
  e.preventDefault();
  const text = $('notice-text').value.trim();
  const characterId = Number($('notice-target').value || 0);
  if (!text) { show('公告内容不能为空。', true); return; }
  const targetLabel = characterId === 0 ? '全服所有在线玩家' : ($('notice-target').selectedOptions?.[0]?.textContent || `#${characterId}`);
  if (!confirm(`确定向「${targetLabel}」发送系统弹窗公告？\n\n${text}`)) return;
  try {
    const res = await api('/api/s9a1/notice', { text, characterId });
    show(`系统公告发送完成：已送达 ${res.sentCount} 人${res.failedCount ? `（失败 ${res.failedCount}）` : ''}`);
  } catch (err) { show(err.message, true); }
};

// 审计与本地记录
if ($('audit-filter-form')) $('audit-filter-form').onsubmit = e => { e.preventDefault(); loadAudit(0).catch(err => show(err.message, true)); };
if ($('audit-prev')) $('audit-prev').onclick = () => loadAudit(Math.max(0, auditPage - 1)).catch(err => show(err.message, true));
if ($('audit-next')) $('audit-next').onclick = () => loadAudit(auditPage + 1).catch(err => show(err.message, true));
if ($('audit-export-csv')) $('audit-export-csv').onclick = exportAuditCsv;
if ($('records-hide-done')) $('records-hide-done').onchange = renderRecords;
if ($('records-clear-done')) $('records-clear-done').onclick = () => {
  GmBatch.removeRecords(localStorage, r => !GmBatch.pending(r));
  renderRecords();
  show('已清理已完成的本地回执记录。');
};
if ($('records-clear-all')) $('records-clear-all').onclick = () => {
  if (!confirm('确定清空浏览器本地保存的全部发放回执记录？（不影响已发放的邮件/点券与服务端审计日志）')) return;
  localStorage.removeItem(GmBatch.storageKey);
  renderRecords();
  show('已清空全部本地回执缓存。');
};

// 启动初始化
initFastToggle();
const initHash = typeof location !== 'undefined' && location.hash ? location.hash.slice(1) : 'pane-items';
switchPane(initHash, false);
renderFavs();
renderCart();
updateAdvancedSummary();
refreshFull();
}
