# MaaYYS 开发流程表（v7.0 重订，v7.1 增补 R1–R15）

> 日期：2026-12-18　｜　性质：**全新重订**，不沿用旧流程表的结论与阶段划分
> 依据：当前工程（`MaaYYS/`）代码与资源清点 + `references/` 三套参考产品
> 最高原则：**本表只是计划。任何实际开发（改代码、资源、配置、测试、文档、提交、实机运行）都必须先经你同意；未获同意不实施。**

---

## 0. 协作铁律（审批门禁）

1. **先申请，后开发。** 每次动手前先给「变更申请单」（§1），写清目标、参考依据、改动文件、验证方式、风险回滚，等你明确同意才执行。
2. **只做批准范围内的事。** 批准 A 不做 B，不"顺手"改格式、重命名、重构或清理无关文件。
3. **每一步停下来汇报。** 完成一个可验证小步即汇报结果；你说停立即停，不继续下一步。
4. **只读不算开发。** 我可以在未经批准时读代码、查参考、做盘点与方案提报；但不得改文件、跑构建、跑实机、发命令改变工作区状态。
5. **实机测试单列批准。** 编译/单测之外的实机点击、启动游戏、改临时配置等，每次单独申请，并允许你随时中止。
6. **提交、删除、覆盖历史单独批准。** `git commit`、删除文件、覆盖旧文档都必须另行确认。
7. **不参考旧流程表。** 本表按当前代码与三套参考重新推导；旧表保留不动，是否归档由你决定。

### 1. 变更申请单模板

| 字段 | 内容 |
| -- | -- |
| 编号 / 名称 | 如 `C1 两帧稳定识别门` |
| 目标 | 一句话说明要解决什么问题 |
| 参考依据 | 写明 `references/` 中的具体文件（如 `OAS/.../GameUi/navigator.py`）或当前工程代码位置 |
| 改动范围 | 逐个文件列出（`src/...`、`agent/...`、`resource/...`、`docs/...`），标明新增 / 修改 |
| 实现步骤 | 1、2、3…（每步可单独验证） |
| 验证方式 | 构建 / 单元测试 / JSON Schema / 离线图像 / 实机（实机需另批） |
| 风险与回滚 | 可能影响的任务、回滚方式 |
| 状态 | 待你批准 → 已批准 → 进行中 → 完成（未批准项永远停在「待批准」） |

---

## 2. 参考基准与分工

| 参考对象 | 定位 | 主要参考内容 | 使用边界 |
| -- | -- | -- | -- |
| **当前工程 `MaaYYS/`** | 产品本体（.NET 9 WPF + MaaFramework + Go agent） | 现状基线、待补能力 | 以当前代码为准，不凭旧文档推断 |
| **`references/MAA/`** | 基于 MaaFramework 的《明日方舟》脚本软件 | **UI 设计与好用的程序设置**：页面结构、任务队列、设置目录、配置组、定时、通知、托盘/窗口、引导、更新等 | 只借鉴交互与设置思路，不搬图标、文案和无关业务逻辑 |
| **`references/MaaYYs-v3.13.6-MXU/`** | 基于 MaaFramework 的《阴阳师》Win32 桌面端脚本软件 | **task 实现流程**：任务定义 JSON、`interface.json` 导入与选项、`resource_pack` 管线拆分、agent 组织 | 流程可对照，Windows 实现与 agent 代码不复制；任务需按本工程规范重新验证 |
| **`references/OAS/OnmyojiAutoScript-master/`** | 基于 Python 的《阴阳师》自动化脚本 | **task 实现流程 + 优秀方法论**：61 个任务模块的流程设计；**两帧稳定识别**、**随机延迟/随机点击防封**、**收益阈值筛选** | 只借鉴流程与思路，代码/图片/坐标全部重写为 MaaYYS 的 pipeline/Go 实现 |
| **同类项目调研（外部参考，2026-12-18）** | `OnmyojiDesktopAssistant`（GPL-3.0）、`OnmyojiAuto`（GPL-3.0）、`YYS-AUTO`（PolyForm Noncommercial） | 通用能力与工程实践（多主题结算、点击后确认、随机点/随机延迟、卡死守卫、全局异常拦截等）；调研报告 `docs/同类项目调研-2026-12-18.md`，条目见 §5.4 的 R1–R15 | **只借鉴思路，不复制代码/模板/图片/文案**；Win32 桌面端相关优先（ODA ≈ OAT > YYS-AUTO） |

---

## 3. 当前工程基线（2026-12-18 按代码清点）

### 3.1 工程与界面

- 解决方案 `MaaYYS.sln`：`src/MaaYYS.App`（WPF）、`src/MaaYYS.Engine`（引擎封装）、`src/MaaYYS.P1Probe`（链路探针），`tests/MaaYYS.Engine.Tests`。
- 规模：`src` 下 219 个 `.cs`；测试 39 个文件（456 个 `[Fact]` + 21 个 `[Theory]` 特性）；agent Go 源码 19 个文件。
- 主页面（`Views/Pages`）：`Connection`、`Instances`、`Tasks`、`Timers`、`Logs`、`Tools`、`Settings`。
- 设置子页（`Views/Pages/Settings`，15 个）：`About`、`AccountManagement`、`Announcement`、`Appearance`、`Connection`、`Guide`、`Notification`、`Remote`、`Run`、`ScheduledRun`、`Startup`、`Storage`、`SwitchConfiguration`、`Update`、`Window`。
- 引擎模块（`src/MaaYYS.Engine`）：`Agent`、`Announcement`、`Cleanup`、`Config`、`Devices`、`Execution`、`Localization`、`Logging`、`Native`、`Notification`、`Remote`、`Resources`、`Scheduling`、`Session`、`Ui`、`Update`。
- App 服务（`src/MaaYYS.App/Services`）：队列运行、实例工作区、启动、通知、远程控制、定时执行、托盘、更新、单实例、截图/窗口恢复等 24 个文件。

### 3.2 agent（Go 自定义能力，23 个动作 + 2 个识别）

| 状态 | 名称 | 说明 |
| -- | -- | -- |
| 有实际逻辑（14 动作） | `RandomWait`、`ClearHitCount`、`TimeCheck`、`RandomTask`、`HumanTouch`、`RandomTouch`、`RandomSwipe`、`ReStartGame` | 通用动作，`actions.go` |
| | `DelegationFlicker`、`DelegationRecommend`、`DelegationDispatch`、`DelegationPickTask`、`DelegationListScroll`、`DelegationRequireSoulGate` | 式神委派专用链路，`flicker.go` / `recommend.go` / `delegation_*.go` |
| **仅日志占位（9 动作）** | `RepeatChallengeNTimes`、`BonusToggleAction`、`SwitchSoul`、`BattleTeam`、`AutoBattle`、`ChallengeDungeonBoss`、`AutoFoster`、`QuestionMatcher`、`Guess` | 源码中仍带 `TODO on device`，只打印参数，未实现真实 UI/战斗循环 |
| 自定义识别（2） | `CoBattleTargetRecognition`、`TaskCounterRecognition` | `recognitions.go` |

> 备注：`agent/main.go` 注释仍写「注册 20 个自定义动作」，实际注册 23 个；属于待核对的注释问题，未获批准不改。

### 3.3 资源与任务

- `resource/tasks/`：32 个任务 JSON + `_global_options.json`（共 33 个）。
- `resource/interface.json` 已 `import` 29 个任务 JSON + 全局选项（30 条）；**未挂载 3 个**：`活动-小超鬼王.json`、`自动业原火.json`、`限时活动.json`。
- 管线 `resource/resource_pack/base/pipeline/`：顶层 `启动游戏.json`、`登录.json`、`debug.json`；子目录 `战斗/`、`日常/`、`通用/`，对应任务已有管线文件。
- 识别资产：`resource/resource_pack/`（模板/OCR/资源层）与 `data/`（式神图库、半身像库、官方头像等）在库。
- 工作区状态：`git status` 有 46 个已修改文件 + 71 个未跟踪项（当前开发过程产物），本轮未动。
- 已核查：当前代码/资源中**没有**「两帧稳定识别」「收益阈值筛选」的实现；`RandomWait` 等仅覆盖既有随机动作，未接 OAS 式区间延迟与安全点击策略（见 §5 域 C，均为待批候选）。

---

## 4. 标准开发流程（每个工作项都走同一条链）

```
S0 需求/建议 → S1 只读调研 → S2 方案 + 变更申请单 → S3 用户批准
   → S4 实现（小步） → S5 验证 → S6 文档/记忆 → S7 交付确认
```

| 阶段 | 做什么 | 产出 | 门禁 |
| -- | -- | -- | -- |
| S0 立项 | 你提需求，或我从清点中提候选；确认问题与边界 | 一句话目标 | 只登记，不动手 |
| S1 只读调研 | 读本工程代码 + 三套参考对应位置，确认现状与差异 | 现状结论（带文件路径） | 只读；不写任何文件 |
| S2 方案 | 拆步骤、列改动文件、定验收标准、风险与回滚 | **变更申请单** | 等你审阅 |
| S3 批准 | 你明确同意（可限定范围，如"只改 pipeline""只写单测"） | 批准记录 | **未批准不得进入 S4** |
| S4 实现 | 只改批准范围，小步推进，编译/校验通过再进下一步 | 代码/资源改动 | 每步汇报；停令立即停 |
| S5 验证 | 构建 0 错误 0 警告、单元测试、JSON/Schema 校验、离线样本；实机测试另批 | 验证结果（真实输出） | 未验证不算完成 |
| S6 文档 | 更新 `docs/` 与本表状态；记录踩坑 | 文档同步 | 改文档也属改动，随申请单一起批 |
| S7 交付 | 列改动文件、验证结论、遗留问题 | 交付清单 | `git commit` 需另行批准 |

**通用约束**

- 构建/改文件遇到占用、锁文件时先问，不擅自结束你的进程。
- UI 类改动须先给出对照依据（MAA 页面或现有截图）再改；改后自己先验证效果。
- 任务流程类改动须按「MaaYYs 任务定义 → 本工程 pipeline → 模板/ROI → agent 动作 → 验收」闭环，不允许只改一半。
- 实机验证按小步骤停下来确认，你说停就停；测试号/配置修改要能恢复。

---

## 5. 工作域与待批候选（全部「待批准」，未批准不实施）

### 5.1 域 A — agent 动作补齐（参考 MaaYYs 的任务实现流程）

| 编号 | 范围 | 说明 | 状态 |
| -- | -- | -- | -- |
| A1 | 7 个战斗/养成占位动作：`AutoBattle`、`BattleTeam`、`SwitchSoul`、`BonusToggleAction`、`RepeatChallengeNTimes`、`ChallengeDungeonBoss`、`AutoFoster` | 按 MaaYYs 任务流程逐个确认调用场景与参数，再实现真实 UI 点击/战斗循环 | 待批准 |
| A2 | 2 个识别/答题占位动作：`QuestionMatcher`、`Guess` | 接入 OCR/题库/答案逻辑（OAS 的 Quiz 可作流程参考） | 待批准 |
| A3 | 14 个已有动作的实机行为复核 | 代码有逻辑 ≠ 已实机通过；逐个出验证方案，需实机时另行申请 | 待批准 |

### 5.2 域 B — 任务流程接入（主参考 MaaYYs，补充参考 OAS）

| 编号 | 范围 | 说明 | 状态 |
| -- | -- | -- | -- |
| B1 | 挂载 3 个未导入任务：`活动-小超鬼王.json`、`自动业原火.json`、`限时活动.json` | 补 `interface.json` 的 `import` / 分组，跑 Schema 与资源校验；先确认对应 pipeline 是否齐全 | 待批准 |
| B2 | 29 个已挂载任务的实机验收记录 | 逐任务建立「MaaYYs 流程对照 → 已验证/问题」记录；实机分批申请 | 待批准 |
| B3 | OAS 候选任务池（未排期、未承诺） | 见下表，只在你要做某一项时再调研并出申请单 | 候选 |

**OAS 候选任务池（仅登记，不代表要做或先后顺序）**

| OAS 模块 | 玩法 | 与当前 MaaYYS 的关系 |
| -- | -- | -- |
| `TrueOrochi` | 真·八岐大蛇（周常） | 当前无对应任务；可复用自动御魂流程 |
| `SixRealms` | 六道之门·月之海 | 当前无对应任务 |
| `SoulsTidy` | 御魂整理（奉纳/贪吃鬼） | 当前无对应任务 |
| `EvoZone` | 觉醒材料副本 | 当前无对应任务（组队副本仅部分） |
| `DyeTrials` / `KittyShop` | 灵染试炼 / 猫咪商店 | 当前无对应任务，偏纯 UI |
| `KekkaiActivation` / `KekkaiUtilize` | 结界挂卡 / 蹭卡 | 当前有 `结界奖励领取`，缺收益阈值与选卡策略（见 C3） |
| `WeeklyTrifles` / `DailyTrifles` | 每周/每日琐事补全 | 当前有 `日常奖励领取` 等，需对照缺口 |
| `TalismanPass` | 花合战 1500 签自选御魂等分支 | 当前有 `花车`，分支可能缺 |
| `MetaDemon` / `Quiz` | 超鬼王 / 限时答题 | 当前有 `活动-小超鬼王` 管线但未挂载；答题动作是占位 |
| `GuildBanquet` / `DemonRetreat` / `AbyssShadows` | 寮宴会 / 首领退治 / 狭间暗域 | 当前无对应任务 |
| `MysteryShop` / `Nian` / `Tako` / `OtherWorldTwilight` | 神秘商店 / 年兽 / 石距 / 彼世逢魔 | 当前无对应任务 |
| `Orochi`/`EternitySea`/`FallenSun`/`Sougenbi` | 御魂类副本 | 当前 `自动御魂` 已覆盖等价能力 |

### 5.3 域 C — OAS 方法论吸收（三项均待批）

| 编号 | 方法 | OAS 出处 | 拟在 MaaYYS 的落点（待批） | 验收要点 | 状态 |
| -- | -- | -- | -- | -- | -- |
| C1 | **两帧稳定识别判断页面切换** | `tasks/GameUi/navigator.py` `confirm_page()`：先匹配一次 → 重新截图 → 再匹配同一页，两次都中才算到达/稳定 | 新增通用 Go 识别/动作「两帧稳定门」（可配间隔 150–300ms、重试次数）；只挂页面切换到达节点（如 `导航-庭院`、启动确认、退出战斗、委派跳页），不对每张卡/每次 OCR 启用 | 过场/加载帧不再单帧误判；正常切换只多一次截图识别耗时 | 待批准 |
| C2 | **随机延迟与随机安全点击防封** | `tasks/RyouToppa/script_task.py` `random_delay()`（函数默认 1–2s，注释写 2–10s，落地需显式配区间）；`Dokan` `anti_detect()`；多个战斗模块的随机点击/滑动 | 扩 `RandomWait`/新增统一防封等待支持区间随机；战斗/结算期按需插入 1–3 次安全区随机点击（复用 `RandomTouch`/`RandomSwipe`）；做成任务 option，可关闭 | 长循环/进攻/结算间隔非固定；开关可配；不误点关键按钮 | 待批准 |
| C3 | **收益阈值筛选** | `tasks/KekkaiActivation/config.py` `min_taiko_num=8`、`min_fish_num=16`；`script_task.py` `check_card_num()`：OCR → 过滤「勾玉/体力」→ 取数字 → 低于阈值丢弃 → 降序取最大 → 点选 | 为结界挂卡加「识别收益 → 按卡类型过滤 → 阈值判断 → 取最大 → 点击」的 Go 动作/逻辑，卡类型与每小时下限做成 option；全部低于阈值则不挂卡并记日志 | 低于阈值的卡不被选；无合格卡有明确日志；参数可配 | 待批准 |

### 5.4 域 F — 同类项目借鉴项（R1–R15，来源 ODA / OAT / YYS-AUTO）

> 来源：`docs/同类项目调研-2026-12-18.md`（只读调研）。**全部为待批候选，未排实机/开发顺序**；实施前须按 §1 出变更申请单。许可边界：仅借鉴思路，不复制代码、模板图片与 assets 坐标（基准分辨率 1136×640/1280×720 与本工程不同）。
>
> 与已有编号的关系：`R4` 与 `C2` 合并考虑；`R14` 与 `C1` 可配合（单帧结果复用）；`R1`/`R2`/`R5`/`R9` 属战斗与页面切换通用能力，先核对现有 `max_hit`/`on_error`/模板覆盖再定改动面。

| 优先级 | 编号 | 借鉴点 | 来源（调研编号） | 拟落点（待批） | 备注 | 状态 |
| -- | -- | -- | -- | -- | -- | -- |
| 高 | R1 | **多战斗主题结算/胜负模板 + 开关** | ODA-1 | `pipeline/通用/战斗.json` 及战斗类任务结算节点补多套胜负/结算模板 | 先核对现有模板是否只覆盖默认主题 | 待批准 |
| 高 | R2 | **点击后二次确认**：点完重识别同一按钮，未消失则等待重试直到超时（`auto_ready` / `ensure_finish`） | ODA-2 | 通用 Go 动作（如 `ClickUntilGone`）或 pipeline 重试模板；先用于确认/准备/出发/领奖 | 解决按钮灰、点空、出发/领奖卡住 | 待批准 |
| 高 | R3 | **随机点点击**：匹配框内随机 / OCR 框内随机 / OCR 中心 ±1/3 / ±10px 抖动 | ODA-4、OAT-3、YYS-8 | Go 公共点击 helper，现有动作统一支持「矩形内随机点」 | 兼顾稳健性与操作分散化 | 待批准 |
| 高 | R4 | **随机延迟 + 随机长暂停（走神）**：区间可配、白名单、独立开关 | OAT-3、YYS-5 | 扩 `RandomWait` / 新增统一防封等待（与 **C2** 合并实施） | 显式配区间，默认保守；不承诺规避检测 | 待批准 |
| 高 | R5 | **卡死守卫**：同一任务连续命中 `max_consecutive`（默认 5）、重试预算、`next` 等待超时回退 | OAT-1 | 通用 Go 动作 / pipeline 校验 | 现有 `max_hit` 零散，缺统一策略；先统计影响面 | 待批准 |
| 中高 | R6 | **全局异常模板优先拦截**：顶号/拒绝/门票等弹窗注入所有场景，顶号优先处理并跳过本轮 | YYS-3、ODA 全局 | 通用全局节点 + `on_error` | 先盘点现有弹窗与 `on_error` 覆盖 | 待批准 |
| 中高 | R7 | **自定义素材覆盖目录** `myresource` + 资源索引（`assets.json` 描述/检查） | ODA-6、ODA-9 | `ResourceProvider` 加载优先级加一层用户可写目录 + 设置页说明；`tools/` 加模板索引检查 | 排障/游戏更新友好 | 待批准 |
| 中 | R8 | **场景状态机规范**：`SceneState` / `SceneOptions` / `SceneResult(stop, need_wait, switch_to)` 与 `stop_reason` 分类 | YYS-1、YYS-2 | Go agent 复杂动作设计规范 | 先写规范，不急着重构已实装动作 | 待批准 |
| 中 | R9 | **识别失败兜底**：未识别轮询 1s、累计 N 次（如 5 次）才滑屏/回退、无匹配重置连续点击计数 | YYS-4、OAT-6 | pipeline / Go 识别 | 可与 **C1** 两帧稳定识别配合 | 待批准 |
| 中 | R10 | **窗口管理细节**：1s 轮询跟踪、尺寸迭代修正（PC 容差 5px / 模拟器 2px）、PC/MuMu 判定、后台不可最小化与黑屏提示 | ODA-7、ODA-8 | `GameWindowVisibility` / `FramePump` / `PreviewSuspension` / `InstanceWorkspace` 对照核查 | 只读核查后有缺口再提申请 | 待批准 |
| 中 | R11 | **多窗口同步器**：主/副窗口、`exactly_sync` / `input_sync` / `program_sync`、坐标 clamp、仅后台模式 | OAT-4 | 未来多实例功能 | 需求未定，仅登记 | 待批准 |
| 中 | R12 | **多实例组队联动**：队员就绪/取消就绪、司机点挑战前确认全员就绪、队长停止连带队员 | YYS-10、YYS-2 | 未来多开组队任务（与 R11 配套） | 需求未定，仅登记 | 待批准 |
| 中低 | R13 | **配置保真**：单一声明表读写共用、保留未知键、JSON 损坏回退默认、保存失败不影响运行 | YYS-6 | `ConfigurationStore` 核查 | 先核对现状再定是否有缺口 | 待批准 |
| 中低 | R14 | **单帧 OCR 复用/缓存**：一次 OCR 结果匹配多关键词（确定/确认）、1s TTL 缓存、区域取点带边缘偏移 | ODA-3、OAT-7 | Go OCR helper / 识别侧帧级缓存 | 小优化；与 C1 配合 | 待批准 |
| 中低 | R15 | **识别诊断**：逐模板置信度与耗时日志、匹配框/ROI 调试预览 | YYS-8、ODA-5 | 日志 / 工具页 | 提升排障效率 | 待批准 |

**不纳入的调研项**：MuMu 句柄树 / NemuIPC / SendMessage 降级矩阵、ADB raw 截图 / Numba / TurboJPEG（桌面版链路不需要，扩展模拟器时再评估）；具体任务流程（六道之门速刷、百鬼夜行清票、斗技自动上阵、英杰试炼等）只作流程参考，归入 **B3 OAS 候选任务池**，不单列编号。

### 5.5 域 D — UI / 设置对标 MAA

- 现状：主页面 7 个、设置子页 15 个（见 §3.1）已具备；后续以 MAA 为交互与版式参照逐页核对。
- 规则：每次 UI 改动先在申请单里写「参考 MAA 的哪一项 / 当前差异 / 改后预期」，必要时附对照截图；不擅自改版。
- 候选（待批准，未排期）：`D1` 任务页与任务队列交互核对、`D2` 设置目录与各设置页细节核对、`D3` 切换配置/定时执行/通知/引导核对、`D4` 主题与窗口/托盘行为核对、`D5` 更新与关于页核对。

### 5.6 域 E — 工程基线、质量与发布

| 编号 | 内容 | 说明 | 状态 |
| -- | -- | -- | -- |
| E1 | 基线校验 | 每轮实现后跑 `dotnet build`、`dotnet test`、interface/pipeline JSON Schema 校验、agent Go 测试；真实结果记录 | 待批准（随各申请单附带） |
| E2 | 验收/回归记录 | 输出统一的验证模板，避免"代码写了但没实测"；实机项单独列 | 待批准 |
| E3 | 文档与记忆 | 完成项同步到 `docs/`；踩坑记录到项目记忆 | 待批准（随单） |
| E4 | 发布与更新链 | 更新端到端、打包与发布检查 | 待批准（后续） |

---

## 6. 下一步怎么开始

我不会自动开工。你可以任选其一：

1. 直接指定一个编号（如 `B1`、`C1`、`A1`）→ 我先做只读调研并提交**变更申请单**（S1–S2），等你批准后才进入实现。
2. 先只审阅本流程表，指出要增删的条目，我据此改表。
3. 你已经有了具体需求 → 直接说需求，我按 S0–S2 先出申请单。

---

## 7. 修订记录

| 版本 | 日期 | 说明 |
| -- | -- | -- |
| v7.0 | 2026-12-18 | 全新重订：基于当前代码清点与 MAA / MaaYYs / OAS 三套参考；新增审批门禁与申请单模板；列出 A–E 域待批候选。旧流程表未修改。 |
| v7.1 | 2026-12-18 | 纳入同类项目调研结果：§2 增外部参考来源；新增 §5.4 域 F（R1–R15，全部待批准，未排顺序）；原域 D/E 顺延为 §5.5/§5.6。 |
