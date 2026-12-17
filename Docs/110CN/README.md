# 110CN 客户端逆向基线与协议索引导航

本目录存放 **110CN 客户端与 `feat/110cn-bridge` 服务端联调** 的纯文本脱敏参考文档，用于加速日常协议适配与逆向定位。

> **安全边界**：本目录仅收录纯文本索引、基线摘要与工作流说明；绝不包含任何客户端二进制、PVF、密钥/`sk.dat` 或 Ghidra 工程大文件。原始分析产物与持久化 Ghidra 工程保存在本机外部目录 `C:\Games\110CN\analysis-20261123\index-110cn\` 与 `C:\Games\110CN\ghidra-project\`。

## 文档索引

1. **[UNPACK_AND_BASELINE.md](UNPACK_AND_BASELINE.md)** — 版本基线核对总表、现有解包产物全景地图、不同场景选图决策矩阵、100 vs 110 PVF 错位说明，以及**阶段四：定点脱虚拟化 / 去混淆准入规范与登记模板**。
2. **[PROTOCOL_INDEX_110CN.md](PROTOCOL_INDEX_110CN.md)** — 12 大功能域“触发入口/按钮 → C2S 请求包 → 服务端处理 → S2C 回包 → 客户端消费者 RVA → 实测帧与测试覆盖”全链路协议总览，以及基于实测 `frames.jsonl` 的未适配/静默旁路高频缺口清单。
3. **[GHIDRA_WORKFLOW.md](GHIDRA_WORKFLOW.md)** — Ghidra 12.1 持久化分析工程 `DNF110CN.gpr`（ImageBase `0x140000000`）的打开方式、按需局部反编译（防 232MB 全量分析卡死）技巧，以及符号批量导入/导出操作手册。

## 110CN 终局玩法协议与模块速查（81/82/83/84）

- **二进制精拆规范（本机机读）**：
  - 军团本（81 伊斯大陆四小龙、84 次元回廊）与机械崛起：开战（82）：`C:\Games\110CN\analysis-20261123\index-110cn\spec-m0-legion-prebakal.json`
  - 机械崛起：巴卡尔攻坚战（83，`RaidType=8`，17 图 `100003149~100003165`）：`C:\Games\110CN\analysis-20261123\index-110cn\spec-m0-bakal-raid.json`
- **服务端实现文件**：
  - PVF 目录解析与降级：`Server/src/Serve100.Infrastructure/Resources/Client110LegionBakalCatalog.cs`
  - 协议编解码器：`Server/src/Serve100.Protocol/Client110LegionPreBakalPackets.cs`、`Server/src/Serve100.Protocol/Client110BakalRaidPackets.cs`
  - 状态机与路由：`Server/src/Serve100.Host/Client110LegionPreBakalModule.cs`、`Server/src/Serve100.Host/Client110BakalRaidModule.cs`
  - 宽松/严格门槛开关：`ServerOptions.Client110StrictEndgameGates`（默认 `false`，测试服允许 1 人单刷并放宽名望/周次数硬门槛；设 `true` 恢复原厂严格门槛）

## 常用一键刷新命令（本机执行）

- **代码提交后刷新协议索引**：
  ```powershell
  python "C:\Games\110CN\analysis-20261123\index-110cn\build_protocol_index.py"
  ```
- **把新提取的协议 RVA 同步进 Ghidra 工程并导出符号备份**：
  ```powershell
  powershell -ExecutionPolicy Bypass -File "C:\Games\110CN\analysis-20261123\index-110cn\init_ghidra_project.ps1" -ImportSymbols -ExportSymbols
  ```
## 回归活动

**34.3.5.6** 的 `chn_returnsystem.evt` 只有 23 个回归主任务，无每日任务和独立新人任务组。累计奖励段以 `[/return mission clear reward]` 结束，六档门槛为 3、6、10、15、20、23。服务端校验任务和奖励模板，不再为该布局查找旧版每日副本。旧版 N1977 要求一条每日任务，N1978 只有三档，领取参数也按旧门槛解释。新版报文及活动存档迁移规则核实前，启动记录 `Client110ReturnDisabled` 和 `SixMilestonesWithoutDaily`，不注册旧版领奖入口、不下发旧版面板、不初始化或改写旧活动存档。旧版缺每日段、混用两种布局或新版缺失累计档位仍会报错。

### 旧版 CLIENT

110CN 的 C1758 使用一次性活动资格。服务端首次启用时在 MySQL 记录注册账号的时间和 ID 边界。边界内的账号即使尚未进入过游戏也具备本次资格。首次成功进入可交互的城镇时开始计算真实 PVF 声明的 28 天期限，活动后注册的账号不会获得本次回归资格。换角和重登读取账号原有期限、进度与领取记录。

活动加载 PVF 的回归任务组，以及欢迎、每日和三档累计奖励。欢迎道具为 490017645。C1758 按已保存装备、角色和活动记录复核任务，再用同一个资产事务保存奖励、账号领取状态和实例。已有三枚同护石匹配的符文时可以完成任务 218，旧客户端带入的新人任务 243 报告会按同一条件复核。任务 203 的 500 枚公会硬币发放到公会成员余额，与领取记录在同一数据库事务提交。余额上限不足时可在腾出空间后重试。累计奖励按已完成的普通任务数计算。独立新人组只用于识别和区分原生资源。

本服回归日常使用实际 PVF 标注的 16 个 110 级常规或英雄地下城。110 级及以上角色每次完成一次服务器正式结算记一次，每天北京时间 06:00 重置，累计三次后可领取一次当日奖励。原服完整的推荐地下城条件仍待核实。普通任务从已保存状态及原始事务取得进度，覆盖角色和任务状态、装备、护石、符文、名望、技能加点、分解、出售、拍卖、装备修理、材质转换和指定副本结算。原生界面与文字命令报告只接受各自的回归任务 ID，并校验活动资格和角色等级。33 个回归主任务中，219、220 分别依赖独立的畅玩每日、每周任务完成并领奖（C1981），221 依赖独立冒险团成就点达到 1000（C1982）；这三个任务仍缺对应的服务端进度，当前不能完成，不借用 BattlePass、旧任务或其他玩家成就值替代。

客户端以 N1807 接收资格与期限，N1808 在 N1807 刷新面板前写入任务表，N1977 与 N1978 同步每日和累计资格。入城和已证实的活动相关动作触发同步，重复投影按有效会话的内容去重。游戏内界面与任务交互待验收。
