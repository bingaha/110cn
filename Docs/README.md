# 文档导航

想理解项目，先看[仓库首页](../README.md)。想直接操作，查[BAT速查](../开始使用.md)。准备修改代码，按下表阅读；无需先读全部资料。

| 目的 | 必读 | 根据影响继续读 |
| --- | --- | --- |
| 编译/启动服务端 | [Setup](Setup.md) | [Testing](Testing.md)、[排错](Troubleshooting.md) |
| 配套资源、完整下载与校验 | [BundledResources](BundledResources.md) | [资源模块](Modules/Resources.md) |
| 在客户端目录独立启动 | [ClientStartup](ClientStartup.md)、[ClientTools](../ClientTools/README.md) | [排错](Troubleshooting.md) |
| 抓包、分析“点击后无变化” | [Capture](Capture.md) | [Protocol](Protocol.md)、对应模块 |
| 客户端闪退、服务端异常与分析包 | [Diagnostics](Diagnostics.md) | [完整帧](Capture.md)、[Testing](Testing.md) |
| 了解架构与功能范围 | [Architecture](Architecture.md)、[Features](Features.md) | [框架](Modules/Framework.md) |
| 修复账号/创建/选择/退出 | [账号角色](Modules/Entry.md) | [协议依据](Protocol.md)、[存储](Modules/Storage.md) |
| 修复房间/艾尔文/格兰入口进出与移动 | [城镇](Modules/Town.md) | [资源](Modules/Resources.md)、[存储](Modules/Storage.md) |
| 城镇组队、邀请/申请、队长、断线重连与P2P直连 | [组队](Modules/Party.md) | [组队协议](Protocols/Party.md)、[账号角色](Modules/Entry.md)、[并发与延迟](ConcurrencyAndLatency.md) |
| 格兰选图/普通房间与死亡复活 | [副本](Modules/Dungeon.md) | [副本协议](Protocols/Dungeon.md)、[资源](Modules/Resources.md) |
| 洞察之眼资源、队伍与专属协议 | [副本范围](Modules/Dungeon.md#洞察之眼资源与接入边界) | [Oculus协议](Protocols/Oculus.md)、[副本事件约束](DungeonEventRules.md) |
| 黑鸦之境与流放者山脉 | [黑鸦](Modules/BlackPurgatory.md)、[流放](Modules/Exile.md) | [专属协议](Protocols/BlackExile.md)、[副本事件约束](DungeonEventRules.md) |
| 普通普雷、希洛克、奥兹玛多人招募、阶段和结算 | [团本](Modules/Raids.md) | [团本协议](Protocols/Raids.md)、[存储](Modules/Storage.md)、[副本事件约束](DungeonEventRules.md) |
| 命运的抉择Ⅱ入口、路线、养成与奖励 | [命运活动](Modules/Fate.md) | [活动协议](Protocols/Fate.md)、[资产约束](AssetRules.md) |
| 普通与特殊穿戴的装备显示与恢复 | [装备](Modules/Equipment.md) | [账号角色](Modules/Entry.md)、[存储](Modules/Storage.md)、LocalEntryPackets |
| 商店、点券购买、分解与系统邮件 | [商务](Modules/Commerce.md) | [资产](Modules/Assets.md)、[存储](Modules/Storage.md) |
| 普通药水恢复、扣除与冷却 | [药水](Modules/Potions.md) | [资产](Modules/Assets.md)、[44协议](Protocol.md#普通恢复药剂44) |
| 固定、百分比及等级表经验道具 | [经验道具](Modules/ExperienceItems.md) | [资产](Modules/Assets.md)、[44协议](Protocol.md#普通恢复药剂44) |
| 直升目标等级胶囊及职业选择 | [等级胶囊](Modules/LevelCapsules.md) | [经验道具](Modules/ExperienceItems.md)、[507协议](Protocol.md#直升100胶囊507action193) |
| 同账号玩家寄信、邮箱管理与附件合堆 | [邮箱](Modules/Mailbox.md) | [商务](Modules/Commerce.md)、[资产](Modules/Assets.md)、[协议](Protocol.md) |
| 四副职业转职、配方学习、制作与机器维护 | [四副职业](Modules/ExpertJobs.md) | [副职业协议](Protocols/ExpertJobs.md)、[商务](Modules/Commerce.md) |
| 技能学习、普通任务与成长 | [技能](Modules/Skills.md)、[任务](Modules/Quests.md) | [资源](Modules/Resources.md)、[存储](Modules/Storage.md) |
| 时装、宠物与宠物装备移动及投影 | [特殊资产](Modules/SpecialAssets.md)、[光环幻化栏](Modules/AuraSkin.md) | [资产](Modules/Assets.md)、[装备](Modules/Equipment.md) |
| 死亡、复活币与回城恢复 | [复活](Modules/Revival.md) | [副本](Modules/Dungeon.md)、[框架](Modules/Framework.md) |
| 借鉴Serve100并迁入Next | [迁入范围与依赖](Serve100Migration.md)、[玩法迁移](GameplayMigration.md) | 所属模块及协议证据 |
| 面板、普通攻击与伤害压缩 | [Combat](Modules/Combat.md) | [装备](Modules/Equipment.md)、[副本](Modules/Dungeon.md)、[资源](Modules/Resources.md) |
| 改拆包/CRC/队列/owner/取消 | [框架](Modules/Framework.md) | [Protocol](Protocol.md)、[并发与延迟](ConcurrencyAndLatency.md)、[Testing](Testing.md) |
| 改SQLite、共享事务或结构升级 | [存储](Modules/Storage.md) | 所属业务模块、[并发与延迟](ConcurrencyAndLatency.md) |
| 改请求等待、长规划、广播或后台工作 | [并发与延迟](ConcurrencyAndLatency.md) | [框架](Modules/Framework.md)、[资源](Modules/Resources.md)、[Testing](Testing.md) |
| 接入物品、容器、钱包、奖励或改造 | [资产约束](AssetRules.md) | [装备](Modules/Equipment.md)、[存储](Modules/Storage.md)、[并发与延迟](ConcurrencyAndLatency.md) |
| 离线改角色、修复存档或恢复数据库 | [维护与审计](OfflineMaintenance.md) | [存储](Modules/Storage.md)、[资产约束](AssetRules.md) |
| 接入副本命中、死亡、掉落或结算 | [副本事件约束](DungeonEventRules.md) | [副本](Modules/Dungeon.md)、[Combat](Modules/Combat.md)、[存储](Modules/Storage.md) |
| 改PVF读取、目录、缓存或批量算法 | [资源](Modules/Resources.md) | 所属业务模块及实际资源验证 |
| 背包/技能/任务/副本战斗等缺失功能 | [RepairGuide](RepairGuide.md)、[Development](Development.md) | 已有依赖模块，先补证据和真正前置能力 |
| 协作、AI任务、PR与交接 | [CONTRIBUTING](../CONTRIBUTING.md)、[AGENTS](../AGENTS.md) | [执行范围与联合交付](../CONTRIBUTING.md#执行范围与联合交付)、[任务模板](Templates/FeatureTask.md)、[交接模板](Templates/Handoff.md) |
| 同步平台模板、配置或运行CI | [CI](CI.md) | [Testing](Testing.md)、[模板校验工具](../Tool/Check-Templates.py) |
| 源码上传、文件集合与校验 | [RepositoryUpload](RepositoryUpload.md) | [配套资源](BundledResources.md)、[许可](../LICENSE_STATUS.md) |
| 程序包分发 | [Distribution](Distribution.md) | [发布范围](PublicationScope.md)、[许可](../LICENSE_STATUS.md) |

模块文档保存当前行为、责任、接口和限制；协议依据记录字节与消费者；入口文档记录实际操作。实现变化同步所属文件，不把一次小功能完成写成整个系统完成。现场原始日志、抓包和聊天记录留外部目录。

## 文档归属与修改规则

| 唯一来源 | 负责的内容 | 修改时机 |
| --- | --- | --- |
| README / 本索引 / Setup | 项目入口、阅读导航 / 安装和操作 | 入口、主题或配置发生变化 |
| AGENTS / CONTRIBUTING | agent工作边界 / 协作与交付流程 | 工作规则本身变化 |
| Architecture / 并发与延迟 / 资产约束 | 分层依赖、跨模块一致性、生命周期和扩展合同 | 公共规则变化，不跟随每次功能重复更新 |
| OfflineMaintenance / DungeonEventRules | 离线维护审计 / 副本事件身份与权威事实合同 | 相应公共规则变化；实现状态仍由Modules维护 |
| Modules | 当前行为、状态owner、持久化、限制、测试和验收边界 | 对应业务或状态模型变化 |
| Protocol / Protocols | 匹配版本的字节、包序、消费者和依据分类 | 字段、顺序或证据变化 |
| Resources / BundledResources | 资源职责与解释 / 配套文件来源及精确交付范围 | 相应语义、输入或交付规则变化 |
| Testing | 实际测试入口、覆盖分工、结果身份与执行预算 | 测试合同或入口变化 |
| CI / Docs/Templates / Capture | 平台执行要求 / 任务填写字段 / 诊断记录与故障语义 | 工作流、平台模板或诊断行为变化 |
| Diagnostics | 运行事件、退出监视、dump与AI证据包 | 诊断收集、完整性或事故分析边界变化 |
| Features | 当前支持范围与对应验收状态 | 支持范围或验收状态变化，不作为任务进度看板 |

一般功能改动维护所属模块；字节合同变化再改对应协议。这是默认范围，不是文件数上限：确实改变多个模块或公共规则时同步各自唯一来源。纯内部整理且行为不变时不机械追加说明，也不要求每次修改README、Features或公共规范。

跨页用链接引用，允许一句关联说明，不复制整份schema版本、字段表、测试命令或状态表。数据库结构与迁移以Storage及实际schema为准，不在贡献指南硬编码易漂移的版本号；代码、匹配客户端与可复核实测冲突时核对并修正所属正文，不保留两套相反结论。

正式文档保存当前事实、必要原因和可复核证据；新约束明确适用范围，不能把计划写成已实现。任务范围、认领、依赖、进展、交接和逐轮结果写Issue/PR或本地材料，原始日志、会话笔记、玩家库与现场运行身份保留仓库外。新增页须有独立维护责任，不把清晰的一篇模块文档继续拆成许多小页。检查相对路径和标题锚点；命令从仓库根运行。
