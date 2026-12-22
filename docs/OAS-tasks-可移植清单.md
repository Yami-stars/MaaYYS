# OAS tasks 用途与可移植清单

> 调研对象：`D:\MaaYYS\OnmyojiAutoScript-master\tasks`（调研时路径；现行位置 `<workspace>\references\OAS\OnmyojiAutoScript-master\tasks`）（61 个一级模块目录 + `base_task.py`）
> 对比基准：MaaYYS `resource/tasks/` 33 个 JSON（30 条 import = 29 任务 + 全局选项）
> 日期：2026-11-22 ｜ 性质：只读调研，未改动 OAS 或 MaaYYS 任何文件
> 2026-12-18：本清单已全文收录进 `docs/MaaYYS-开发流程表.md` §7，三条可借鉴方法论（两帧稳定识别 / 随机延迟防封 / 收益阈值筛选）见该表 §8。

## 一、先明确三件事

1. **两套系统抽象不同，只能搬流程、不能搬代码。** OAS 是 Python 状态机 + `GameUi`（Page/Transition 有向图 + Dijkstra + 两帧稳定识别）+ `RuleImage/RuleOcr` asset 体系 + pydantic config + `Scheduler`；MaaYYS 是 JSON pipeline（`next` / `[JumpBack]` / `on_error` / `pipeline_override`）+ 内置 OCR / TemplateMatch / FeatureMatch + Go agent Custom。图片、坐标、状态类都必须重写。
2. **MaaYYS 的 Go agent 已有 17 个动作 + 2 个识别**（`AutoBattle`、`SwitchSoul`、`RepeatChallengeNTimes`、`TaskCounterRecognition`、`TimeCheck`、`QuestionMatcher`、`Guess`、`AutoFoster`、`BonusToggleAction`、`BattleTeam`、`ChallengeDungeonBoss`、`CoBattleTargetRecognition`、`RandomTouch/HumanTouch/RandomWait/RandomTask`、`ReStartGame`、`ClearHitCount`），多数 B 级任务只需组合现有动作，不必从零写 Go。
3. **优先扩现有任务的 option，而非按 OAS 目录 1:1 新建任务。** 例：OAS 的 `Orochi`+`EternitySea`+`FallenSun`+`Sougenbi` 四个模块，MaaYYS 用 `自动御魂.json` 的「御魂挑战目标」一个 select 覆盖。

## 二、分级统计

| 级别 | 定义 | 数量 | MaaYYS 已覆盖 |
| -- | -- | -- | -- |
| A | 纯 UI 流程，可直接翻成 JSON pipeline | 11 | 8 |
| B | 需要逻辑判断，需新增/组合 Go agent 动作或识别 | 38 | 约 21 等价覆盖（`BondlingFairyland` 部分） |
| C | 不建议移植（强依赖 OAS 生态或检测模型） | 12 | — |

## 三、全量 61 模块表

| 模块 | 用途（触发场景 + 核心行为） | 依赖 | 级别 | MaaYYS 现状 |
| -- | -- | -- | -- | -- |
| AbyssShadows | 周五/六寮限时「狭间暗域」：四暗域切换、找首领/副将/精英、统计次数排下次 | 逻辑 | B | 缺失 |
| ActivityShikigami | 活动爬塔通用框架：门票塔/体力塔/Boss/100 体力按次数与时长切换，锁阵容、切御魂 | 逻辑 | B | 已覆盖（活动爬塔系列） |
| AreaBoss | 每日地域鬼王：OCR 声望决定挑战 1–3 只，选鬼王、识别名称、逐只挑战领奖 | 逻辑 | B | 已覆盖（自动地鬼） |
| AutoCheckinBigGod | 网易大神签到：ADB + Frida Hook 提取 token（HTTP API 回退）完成签到 | 生态 | C | 已有替代实现 |
| BondlingFairyland | 契灵：按探查/低中高级式盘切换、组队求援、探查、捕捉、管理契忆 | 逻辑 | B | 部分（仅契灵探查） |
| BudokaiTournament | 武道大会爬塔：日常训练/修行合训切换、绿标、预设御魂、随机点击防封 | 逻辑 | B | 已覆盖 |
| CollectiveMissions | 寮集体任务：OCR 识别三个任务按优先级选最优，捐材料/喂 N 卡/契灵/结伴 | 逻辑 | B | 已覆盖（寮三十） |
| Component | 非独立任务：通用组件库（战斗/邀请/房间/换御魂/切账号/召唤/购买） | 生态 | C | 框架层 |
| DailyTrifles | 每日琐事：每日召唤、画神秘图案、友情点、吉闻、商店签到、买体力 | 逻辑 | B | 部分 |
| Delegation | 式神委派：逐个委派 6 个固定高收益任务并领奖 | 纯 UI | A | 已覆盖 |
| DemonEncounter | 每日逢魔：排除法识别 7 类事件，找集结 Boss、开箱、答题、校验次数 | 逻辑 | B | 已覆盖 |
| DemonRetreat | 周六寮「首领退治」：判断可进入/迟到领奖，进集结战斗后回寮领奖 | 逻辑 | B | 缺失 |
| Dokan | 寮道馆突破：场景检测、按攻击优先级与馆主策略攻两轮，含放弃/助威/次数恢复 | 逻辑 | B | 已覆盖 |
| Duel | 自动斗技：按目标分数/荣誉/名仕停止，处理 Ban/Pick、结算、切阴阳师与御魂 | 逻辑 | B | 已覆盖 |
| DyeTrials | 灵染试炼：换御魂后进入并一键领取全部奖励 | 纯 UI | A | **缺失（零成本）** |
| EternitySea | 永生之海：队长/队员/单人、选层、锁阵容、建房邀请、奖励弹窗 | 逻辑 | B | 已覆盖（自动御魂选项） |
| EvoZone | 觉醒材料副本：选层（壹–拾）、四种麒麟、组队三身份与 buff 开关 | 逻辑 | B | **缺失** |
| ExperienceYoukai | 组队经验妖怪：开加成、等队友、限时挑战、随机点击 | 纯 UI | A | 已覆盖（组队副本） |
| Exploration | 探索（困 28）：三身份、buff 与绘卷模式、按章节刷 | 逻辑 | B | 已覆盖 |
| FallenSun | 卑弥呼/日轮之陨：选层、组队、锁阵容、真蛇检测 | 逻辑 | B | 已覆盖（自动御魂选项） |
| FindJade | 找勾玉：维护多小号信息与邀请时间，登录小号发起协作 | 生态 | C | 多账号状态机 + 额外模拟器 |
| FloatParade | 花车：一键收取里程与花合战等级奖励 | 纯 UI | A | 已覆盖 |
| FrogBoss | 对弈竞猜：抓取 B 站/大神预测并自动下注 | 生态 | C | 部分（`Guess` 动作已有轻量版） |
| GameUi | 非独立任务：页面有向图 + Dijkstra + 两帧稳定识别的全游戏导航 | 生态 | C | 用 `通用/导航.json` 替代 |
| General | 非独立任务：通用 config 与 assets 占位 | 生态 | C | 空壳 |
| GlobalGame | 非独立任务：应急弹窗、时装、TeamFlow(MQTT) 组队通信 | 生态 | C | 框架层 |
| GoldYoukai | 组队金币妖怪：开加成、等队友、限时挑战 | 纯 UI | A | 已覆盖 |
| GoryouRealm | 御灵副本：选类型（随机/四暗神），限次循环挑战 | 纯 UI | A | 已覆盖 |
| GotoMain | 任意界面导航回庭院 | 纯 UI | A | 已覆盖（导航-庭院） |
| GuildActivityMonitor | 常驻监控：读通知或 OCR 关键字，自动拉起对应任务 | 生态 | C | 系统通知 + 调度器 |
| GuildBanquet | 每周两次寮宴会：按配置星期/时间检测 FLAG 并进入，超时延后 | 逻辑 | B | **缺失** |
| HeroTest | 英杰试炼：按技能优先级选祝福、切英杰、查满级、开加成、锁阵容 | 逻辑 | B | 已覆盖 |
| Hunt | 每日 19:00 狩猎战：按日期判断麒麟日/阴界之门日，安排次日 | 逻辑 | B | 已覆盖（麒麟/阴界之门） |
| Hyakkiyakou | 百鬼夜行：ONNX 检测 + 跟踪 + 强化学习撒豆，按稀有度选鬼王 | 生态 | C | 深度学习栈，不建议 |
| KekkaiActivation | 结界挂卡：按收益阈值筛卡、OCR 剩余时间、激活并收经验/体力 | 逻辑 | B | 部分（缺收益筛选） |
| KekkaiUtilize | 结界蹭卡：收寮资金体力、查满级式神、挑最优太鼓斗鱼寄养 | 逻辑 | B | 部分（缺选卡策略） |
| KittyShop | 猫咪商店：哪里亮了点哪里，循环点击高亮目标 | 纯 UI | A | **缺失（零成本）** |
| MemoryScrolls | 追忆绘卷：进分卷、捐碎片、95% 进度通知、满 50 结束探索 | 逻辑 | B | 已覆盖（肝绘卷） |
| MetaDemon | 超鬼王：OCR 识别高星鬼王按策略切阵容、喝茶、合成、召唤标记 | 逻辑 | B | 部分（pipeline 已有，未暴露 task） |
| MysteryShop | 好友神秘商店：遍历好友商店购买指定商品、分享、邀请 | 逻辑 | B | **缺失** |
| Nian | 组队年兽：进入匹配、判断 CD、等房间、开 buff 战后回庭院 | 逻辑 | B | **缺失** |
| Orochi | 八岐大蛇：选层、锁阵容、三身份组队、结束后检测真蛇 | 逻辑 | B | 已覆盖（自动御魂选项） |
| OrochiMoans | 占位模块：仅 config + 空 assets，无实现 | 生态 | C | 空骨架 |
| OtherWorldTwilight | 彼世逢魔：三身份建房邀请、检测房间存活、未知页拉回 | 逻辑 | B | **缺失** |
| Pets | 宠物小屋：投喂一次（判重）+ 玩耍三次 | 纯 UI | A | 已覆盖 |
| Quiz | 限时答题：OCR 题干与四选项、按倒计时判断新题、最后 2 秒作答 | 逻辑 | B | 部分（有 QuestionMatcher，缺独立 task） |
| RealmRaid | 个人结界突破：识别勋章/呱太、退四打九、检查票数与刷新 | 逻辑 | B | 已覆盖 |
| Restart | 启动/重启/关闭客户端并登录，含登录后事务 | 逻辑 | B | 已覆盖（打开/关闭/启动游戏） |
| RichMan | 多商店采购：千物宝箱/寄售屋/密卷屋/杂货铺/神龛/契灵/寮商店 | 逻辑 | B | 已覆盖（自动购物） |
| RyouToppa | 阴阳寮突破：判断开启、逐区域进攻、失败跳过、随机延迟防封 | 逻辑 | B | 已覆盖 |
| Script | 非独立任务：设备/桌面/反封/错误/优化配置聚合 | 生态 | C | 框架配置 |
| Secret | 秘闻副本：找未通关层（OCR 中文数字）、开加成、逐层挑战 | 逻辑 | B | 已覆盖 |
| SixRealms | 六道之门「月之海」：按印记/技能与事件选择走图 | 逻辑 | B | **缺失（周常高价值）** |
| Sougenbi | 业原火：贪/嗔/痴选阵、金币/经验 buff、限次循环 | 纯 UI | A | 已覆盖 |
| SoulsTidy | 御魂整理：贪吃鬼吞溢出、招财猫仅 +0 奉纳并 OCR 校验 | 逻辑 | B | **缺失（爆仓刚需）** |
| Tako | 组队石距（周末）：进房等队友、开加成、限时挑战 | 逻辑 | B | **缺失** |
| TalismanPass | 花合战通行证：一键收全部奖励、等级奖励三选一、1500 签自选御魂 | 纯 UI | A | 部分（缺 1500 签自选） |
| TrueOrochi | 真·八岐大蛇：判断本周次数、十层触发真蛇、连战两次、排下周 | 逻辑 | B | **缺失（周常高价值）** |
| Utils | 非独立任务：枚举定义与运行后诊断 | 生态 | C | 框架层 |
| WantedQuests | 悬赏封印：OCR 任务/数量/地点、按协作类型邀请、去探索/秘闻刷怪 | 逻辑 | B | 已覆盖 |
| WeeklyTrifles | 每周事务：惠比寿摸鱼、图鉴/地鬼/秘闻分享、破碎符咒召唤 | 逻辑 | B | 部分（仅图鉴分享） |

## 四、可移植清单与落地顺序

### A 级（11 个，真正待补 3 个）

`Delegation`、`DyeTrials`、`ExperienceYoukai`、`FloatParade`、`GoldYoukai`、`GoryouRealm`、`GotoMain`、`KittyShop`、`Pets`、`Sougenbi`、`TalismanPass`。

已覆盖 8 个；待补：

1. `DyeTrials` 灵染试炼（进入 → 一键领奖 → 退出）
2. `KittyShop` 猫咪商店（高亮点击循环）
3. `TalismanPass` 的「1500 签自选御魂 + 等级奖励」分支（补进 `日常奖励领取.json`，不必新建任务）

### B 级（38 个）落地顺序

**第一梯队（周常刚需）**

1. `TrueOrochi` 真蛇 — 复用 `自动御魂.json` + `RepeatChallengeNTimes`，加真蛇入口检测与两战分支
2. `SixRealms` 六道之门 — 复用 `通用/战斗.json`，新增印记/技能选择识别
3. `SoulsTidy` 御魂整理 — UI 序列 + 一处 `+0` OCR 校验
4. `EvoZone` 觉醒副本 — 套 `组队副本.json` 模板扩副本类型

**第二梯队（低成本补全）**

5. `WeeklyTrifles`（摸鱼/破碎符咒/地鬼·秘闻分享）
6. `DailyTrifles` 补全（每日召唤/友情点/吉闻/买体力/神秘图案）
7. `MetaDemon` 超鬼王（pipeline 已有，补 task JSON 暴露参数）
8. `Quiz` 答题（`QuestionMatcher` 已有，补 task 定义）

**第三梯队（寮限时活动，依赖 `TimeCheck`）**

9. `GuildBanquet` 寮宴会 → 10. `DemonRetreat` 首领退治 → 11. `AbyssShadows` 狭间暗域（三者可共用定时检测节点）

**第四梯队（结界与零散组队副本）**

12. `KekkaiActivation` 挂卡 / `KekkaiUtilize` 蹭卡（扩 `结界奖励领取.json`，复用 `AutoFoster`）
13. `MysteryShop` 神秘商店
14. `Nian` 年兽 / `Tako` 石距 / `OtherWorldTwilight` 彼世逢魔（并入 `组队副本.json`）

**其余 21 个 B 级已等价覆盖**，不建议重做，只需回归核对：`ActivityShikigami`、`AreaBoss`、`BondlingFairyland`（部分）、`BudokaiTournament`、`CollectiveMissions`、`DemonEncounter`、`Dokan`、`Duel`、`EternitySea`、`Exploration`、`FallenSun`、`HeroTest`、`Hunt`、`MemoryScrolls`、`Orochi`、`RealmRaid`、`Restart`、`RichMan`、`RyouToppa`、`Secret`、`WantedQuests`。

### C 级（12 个，不建议移植）

- 框架/配置/空骨架 7 个：`Component`、`GameUi`、`General`、`GlobalGame`、`Script`、`Utils`、`OrochiMoans`
- 强生态 5 个：`Hyakkiyakou`（ONNX + Tracker + RL）、`FrogBoss`（外部网络爬取）、`FindJade`（多账号 + 额外模拟器）、`AutoCheckinBigGod`（Frida/ADB token）、`GuildActivityMonitor`（系统通知 + 调度器）

## 五、高价值缺口（按优先级）

| 优先级 | 缺失任务 | 价值 |
| -- | -- | -- |
| 高 | `TrueOrochi` 真·八岐大蛇 | 每周限定高价值御魂，可完全复用自动御魂 |
| 高 | `SixRealms` 六道之门 | 周常核心产出，MaaYYS 完全空白 |
| 高 | `SoulsTidy` 御魂整理 | 御魂爆仓刚需 |
| 中高 | `AbyssShadows` / `DemonRetreat` / `GuildBanquet` | 每周固定时点，错过不可补 |
| 中 | `EvoZone` / `Nian` / `Tako` / `OtherWorldTwilight` | 组队副本目前仅开放金币/经验 |
| 中 | 结界选卡策略、`MysteryShop`、琐事补全 | 现有一键领取，缺策略 |
| 低 | `MetaDemon` / `Quiz` / `FrogBoss` | pipeline 与动作已有，只差 task 暴露 |

## 六、方法与可信度

- 逐模块读取 `README.md`、`config.py`、`script_task.py`、子目录命名；无 README 的模块（如 `SoulsTidy`、`TrueOrochi`、`EvoZone`、`DyeTrials`、`KittyShop`）依据脚本结构与资源目录推断。
- 已抽查 `SixRealms`（README 明确「月之海 / 印记 / 技能」）、`TrueOrochi`（`st` 子目录）、`EvoZone`（`res`/`o` 资源）等，与结论一致。
- 级别判定依据「剥离 OAS 框架后的玩法本质复杂度」，不是代码相似度；所有模块都不可能直接复用 Python 代码。
