# 大头英雄（BigHead，`raceType = 2019 / 19`）模式完善设计参考材料

> 本文档面向方案设计与深度讨论，基于当前仓库 `blacksheep-lzx/SSJJ-Source`（分支 `local-dev`）源码、只读官方客户端契约 `SSJJ.Contract.dll` 及 `Game-SSJJ-Source` 反编译资料整理。所有文件行号与符号均与当前 `local-dev` 状态一致。

---

## 1. 背景与测试入口

- **服务端架构**：`SSJJ-Server`（.NET 10 Server-First 权威战斗服）+ 只读 4399 官方客户端（`Unity BattleClient` + `Flash AIR Lobby`）。
- **大厅测试入口**：
  1. 进入 **娱乐竞技 → 测试频道**（`channelId = 4`，`channelRule 9`，已解锁 T/CT 自由切换与双侧控制台占位 AI 展示），也可在 **经典竞技频道** 测试。
  2. 创建房间并选择模式 **大头英雄**（大厅侧 `raceType = 19`）。
  3. 开局桥接：`_work/launch_battle_from_lobby.py` 中的 `RACE_TYPE_CANONICAL`（已在 `15e0481` 补全）会自动将大厅传入的 `race_type = 19` 规范化为战斗服 `race_type = 2019` / `mode = "bighead"`；`LobbyLoginServer.java` 也会将 `19` 与 `2019` 一并匹配到 `tools/studio_overrides.local.json` 的 `mode_bot_counts.bighead`。
  4. **人机娱乐频道说明**：当前已在 `channelRule 9` 下支持双侧选边与占位 AI；测试频道验证完大头英雄玩法后，后续可按需独立调整正式频道或房间规则。

---

## 2. 当前实现全量盘点与 5 个现存 Bug

目前整个服务端中与大头英雄相关的代码仅散落在 **7 个文件、约 25 行**，本质只是“**普通团战壳 + 击杀视觉放大头**”。

### 2.1 当前代码清点

| 文件路径 | 行号 | 当前职责 |
| :--- | :--- | :--- |
| `SSJJ-Server/Data/battle_capabilities.json` | L17, L38 | 登记 `id=2019, key="bighead", aliases=["bighead_ai"]`，`coverage` 标记为 `experimental` |
| `SSJJ-Server/src/Config/ServerConfig.cs` | L409, L484-487 | `ModeBotCountsConfig.Bighead` 读取 `studio_overrides.local.json` 的 Bot 数量配置 |
| `SSJJ-Server/src/Config/GameTables.cs` | L614, L623, L626 | `SkillModeMatches` 放行 `"IsBighead"` 武器技能（如狂怒/虚空链接/狙击守卫） |
| `SSJJ-Server/src/GameModes/ModeCoordinator.cs` | L45, L596-608, L684-686 | **唯一核心玩法逻辑（共 13 行）**，见下方源码片段 |
| `SSJJ-Server/src/Network/TcpBattleGateway.cs` | L1186-1196 | `BroadcastBigHeadProgress(lv, progress, targetPlayerId)` 发送 Method 64 |
| `SSJJ-Server/src/Snapshot/DataContract.cs` & `SV_Snapshot.cs` | L155-157 / L484-485 | 定义并写入 `HeadEnlarge`、`OtherHeadEnlarge` 至 `PlayerEntityData` |
| `SSJJ-Server/Program.cs` | L1429 | 排除 `IsBigHead` 走经典团战可配置庆祝时长（保持固定 6 秒） |

当前 `ModeCoordinator.cs`（L596-608）全部大头逻辑如下：

```csharp
// 大头英雄模式体型放大
if (IsBigHead && killer.Id != victim?.Id)
{
    int xp = (_bigHeadXp.TryGetValue(killer.Id, out int cur) ? cur : 0) + 1;
    _bigHeadXp[killer.Id] = xp;
    int lv = Math.Clamp(xp / 2 + 1, 1, 4);
    float scale = (lv - 1) * 0.35f;
    killer.HeadEnlarge = scale;
    killer.OtherHeadEnlarge = scale;
    if (!killer.IsBot)
    {
        tcp.BroadcastBigHeadProgress(lv, (xp % 2) * 50, targetPlayerId: killer.Id);
    }
}
```

### 2.2 已确认的 5 个核心 Bug

1. **头缩放倍率双倍叠加 Bug**：
   - `DataContract.cs:155` 与 `Game-SSJJ-Source/Assets/Decompiled/OfflineModeTable.cs:56` 明确客户端 `HeadScalePlaybackSystem` 公式为：`scale = 1f + HeadEnlarge + OtherHeadEnlarge`。
   - 当前代码把 `HeadEnlarge` 和 `OtherHeadEnlarge` **同时设为 `scale`**，导致实际头部倍率翻倍（Lv2=1.7x、Lv3=2.4x、Lv4=3.1x），而非预期的 1.35x / 1.70x / 2.05x（或原版 1.6x 等）。
2. **头部命中盒未随视觉大头放大**：
   - `SSJJ-Server/src/QuakeServer/PlayerHitboxSystem.cs` 中 `Bip01_Head` OBB 计算完全未读取 `HeadEnlarge` / `OtherHeadEnlarge`。
   - 后果：玩家或 Bot 射击视觉放大后的大头边缘时，服务端判定为脱靶/空枪穿模，严重破坏大头模式核心打击感（头部放大本意是“更容易爆头但更容易被爆头”）。
3. **缺进图初始同步 + 满级进度条抽搐**：
   - 玩家出生、复活或重连时不主动下发 Method 64，客户端初期不显示当前等级进度。
   - `xp >= 6` 达到满级 `lv = 4` 后，`(xp % 2) * 50` 仍在 `0` 与 `50` 之间反复跳动，而不是停在 `100`（或触发大头王/英雄阈值）。
4. **死亡不降级 / 不重置**：
   - `RespawnHumanAtSpawn`（`Program.cs`）与 `BotAgent.Respawn` 从不重置或衰减 `_bigHeadXp` / `HeadEnlarge`。
5. **19 (PVP) 与 2019 (AI) 未区分**：
   - `launch_battle_from_lobby.py` 已把大厅 `19` 桥接为 `2019` 避免进图报错；但原版中 `19`（经典大头英雄，偏向回合制/终极时刻决战）与 `2019`（大头人机/团战）在回合、复活与英雄判定上是否存在差异，需要在设计时一并确定。

---

## 3. 官方客户端协议契约（已从 `SSJJ.Contract.dll` 反编译核验）

对照 `docs/PROTOCOL_HANDLER_MATRIX.md` 与 `ilspycmd` 反编译 `SSJJ.Contract.dll` 确认，客户端已内置完整的大头英雄 UI、音效、进度条、提示弹窗与快照字段接收链路：

### 3.1 TCP 协议：Method 64 — `NetData.BigHeadProgressData`

| 字段 | 类型 | ProtoMember | 说明 |
| :--- | :--- | :--- | :--- |
| `Lv` | `int` | 1 | 当前大头等级（影响客户端等级徽标、进化表现） |
| `Progress` | `int` | 2 | 当前等级进度百分比（`0` ~ `100`） |

### 3.2 TCP 协议：Method 65 — `NetData.BigHeadMessageData`（当前服务端完全未接入）

| 字段 | 类型 | ProtoMember | 说明 |
| :--- | :--- | :--- | :--- |
| `Type` | `BigHeadMessageType` | 1 | 大头模式提示/状态消息类型 |
| `MaxHeroNum` | `int` | 2 | 当前对局最大可存在大头英雄名额上限 |
| `BigHeadKingNum` | `int` | 3 | 大头王相关数量/计数参数 |

完整 `NetData.BigHeadMessageType` 枚举（共 10 项）：

| 值 | 枚举名 | 语义推断（需结合客户端实际表现验证） |
| :---: | :--- | :--- |
| `0` | `LASTTIME` | 进入终极时刻 / 大头决战倒计时 |
| `1` | `CANHERODEBUT` | 能量蓄满，提示当前玩家可按 E 变身大头英雄 |
| `2` | `MAXHERO` | 己方/全场大头英雄名额已达上限 |
| `3` | `HERODEBUT` | 玩家变身大头英雄登场广播 |
| `4` | `BIGHEADKING` | 大头王诞生 / 变更广播 |
| `5` | `SHOWTREATMENT` | 攻击队友触发治疗效果提示 |
| `6` | `WATEHERODEBUT` | 等待英雄登场阶段提示 |
| `7` | `SHOWHERO` | 展示/广播大头英雄状态 |
| `8` | `SELFLEAD` | 提示自己当前处于领先（大头王） |
| `9` | `NEARLEAD` | 提示接近领先/大头王 |

### 3.3 UDP 快照：`NetData.PlayerEntityData` 相关字段

- `HeadEnlarge` (`float`)、`OtherHeadEnlarge` (`float`)：客户端最终头缩放系数 `1f + HeadEnlarge + OtherHeadEnlarge`。
- `HeroPower` (`int`)、`HeroMaxPower` (`int`)：英雄能量值与上限（**当前 `PlayerBasicInfo`、`DataContract.cs` 与 `SV_Snapshot.cs` 尚未序列化这两个字段**）。
- `Career` (`string`)、`CareerSkin` (`string`)、`Hp` (`float`)、`MaxHp` (`float`)：英雄变身切职业模型/皮肤/血量。
- `CurrentWeapon` (`int`)、`CurrentWeaponName` (`string`)、`UsingBigSkill` (`bool`)：英雄武器切换与状态同步。

### 3.4 交互键、英雄模板与衍生协议

- **交互键 E**：`ButtonConstant.Demolition`（`Program.cs:1152` 已用于刀锋救人与爆破拆包），可直接复用作为按 E 变身按键。
- **生化英雄现成可复用范式**：
  - `BiohazardRound.cs:24-26, 174-200` 已有 `HeroCareer = "hero"`、`HeroWeapon = "hero_weapon_base"`、`HeroHp = 1000`、`PromoteToHero()` 变身逻辑。
  - `TcpBattleGateway.cs:458, 515` 已实现进图预加载英雄模型与武器资源（当前仅对生化模式生效，需按 `2019` 扩充）。
  - `Weapon.json` 内已有的英雄近战武器：`hero_weapon_base`、`hero_weapon_base_man`、`mirage_dou_blade_hero`（实际大头英雄贴图/武器名待结合资源包核验）。
- **其他大头衍生模式契约（建议一期暂不纳入，避免范围膨胀）**：
  - 疯狂大头：Method 269 `CrazyBigHeadChooseWeaponHandler` (`HeroWeaponData`)、Method 270 `CrazyBigHeadHandler` (`CrazyBigHeadMessageData`)
  - 保护大头王：Method 802 `ProtectBigHeadManMessageHandler` (`BigHeadManData`, `ProtectBigHeadMessageData`)

---

## 4. 服务端改造关键接入点总览

参照 `BiohazardRound.cs` 与 `BladeRound.cs` 的模块化拆分经验，建议新建独立状态机 `SSJJ-Server/src/GameModes/BigHeadMatch.cs` 并在以下接入点联动：

| 模块文件 | 需要承担的改造工作 |
| :--- | :--- |
| **新建** `SSJJ-Server/src/GameModes/BigHeadMatch.cs` | 集中管理大头能量/等级、团队共享进度条或个人成长、大头王评选、英雄名额/变身条件、终极时刻阶段切换与回合/胜负状态机 |
| `SSJJ-Server/src/GameModes/ModeCoordinator.cs` | 替换现有的 13 行裸逻辑，转发击杀、助攻、治疗充能、死亡衰减/禁复活、出生同步与帧 Tick 至 `BigHeadMatch` |
| `SSJJ-Server/src/QuakeServer/PlayerHitboxSystem.cs` | 读取目标当前生效的头部放大倍数（`1 + HeadEnlarge + OtherHeadEnlarge`），等比放大 `Bip01_Head` OBB（并做颈部衔接高度的中心偏移补偿） |
| `SSJJ-Server/src/QuakeServer/G_Weapon.cs` | 当前 L359 / L446 / L599 硬性跳过同队目标（`if (!freeForAll && target.Team == shooter.Team) continue`）；在大头模式下需放行“枪械/武器命中同队非满血队友”进入治疗与充能分支（爆炸溅射除外） |
| `SSJJ-Server/src/Snapshot/DataContract.cs` & `SV_Snapshot.cs` | 补齐 `HeroPower` / `HeroMaxPower` 字段及快照序列化，确保大头英雄变身能量条在客户端正常刷新 |
| `SSJJ-Server/src/Network/TcpBattleGateway.cs` | 新增 `BroadcastBigHeadMessage(...)`（发送 Method 65）；`BuildOnGameInitData` 为 `2019` 预加载大头英雄职业模型、英雄武器及治疗/大头特效资源 |
| `SSJJ-Server/Program.cs` | 出生/复活初始化 Method 64、死亡时通知 `BigHeadMatch` 降级或进入禁复活观战、处理 E 键（`ButtonConstant.Demolition`）触发英雄变身、评估 `WeaponDropSystem` 是否对 `2019` 开启；同时注意 `OfflineModeTable.cs` 中关于 2019 精英/敌方血条的客户端约定 |
| `SSJJ-Server/src/Bots/BotAgent.cs` & `BotDirector.cs` | 补充大头模式下 Bot 逻辑：识别残血队友并“射击奶血”、蓄满英雄能量后变身大头英雄并使用近战武器追击、优先集火高威胁大头王/敌方英雄 |

---

## 5. 建议重点讨论并拍板的核心设计问题

建议在与 Gemini 深入推演实现方案时，优先明确以下 8 个关键设计决策：

1. **能量与等级体系（个人驱动 vs 团队能量 + 个人等级）**：
   - 原版大头英雄是 **Lv1~Lv6 多档头围（小头→正常→大头→超大头→极巨/大头王→可进化英雄）** 还是简化为 **Lv1~Lv4 / Lv1~Lv5**？
   - 能量获取途径权重如何定（击杀 +20、爆头额外 +10、助攻 +10、治疗队友 +5/发 等），以及**死亡后如何处理**（降 1 级 / 清当前进度条 / 保底不低于某档）？
   - 团队阵营总能量是否联动 `BigHeadProgressData`，还是每名玩家各自同步 Method 64 + `HeroPower`？
2. **攻击队友回血（“奶队友”）的手感与数值防刷**：
   - 客户端在大头模式下是否允许对队友正常命中产生弹孔/治疗飘字与 `SHOWTREATMENT(5)`？
   - 治疗量按武器基础伤害比例折算（如 30%~50%）还是固定每发回血？对满血队友射击是否禁止充能（防止开局互刷能量）？是否限制仅主/副武器子弹有效、禁止手雷/近战误触？
3. **大头英雄变身机制**：
   - 触发条件：团队能量/个人能量达到满档后按 E（`ButtonConstant.Demolition`），还是终极时刻自动/按 E 晋升？`MaxHeroNum` 按人数动态计算（如每队最多 1~2 名）还是固定？
   - 英雄属性与武器配置：变身职业（`hero` 或专用模型）是否直接复用 `hero_weapon_base`？血量、护甲、移速、跳跃、近战攻击距离/范围/伤害如何设定？大头英雄头部是否保持普通尺寸或额外防爆头免伤？
4. **大头王机制**：
   - 大头王判定标准：全队最高等级/最高能量者还是全场唯一最高者（`BigHeadKingNum` 字段具体语义为何）？
   - 大头王的视觉反馈（专属最高头倍率 / Method 65 `BIGHEADKING(4)`、`SELFLEAD(8)`、`NEARLEAD(9)`）以及被击杀后对击杀者的额外奖励怎么设计？
5. **终极时刻与对局结构（单局团战 vs 回合制）**：
   - 大头模式是采用“**常规团战 → 进度达标进入终极时刻（全员大头/英雄诞生/禁止复活，全歼获胜）**”的多回合制（更贴近官方原版），还是保持 `team_ai` 的单局定时/定分团战 shell + 末期决战？
   - 回合制的话，如何复用或扩展 `ModeCoordinator` 现有的爆破/刀锋冻结倒计时与回合重置流程？
6. **头部碰撞盒精确放大细节**：
   - `PlayerHitboxSystem` 对 `Bip01_Head` 放大时，中心点沿骨骼局部方向（头顶方向）偏置多少可以避免放大后向下穿入脖子/胸口导致判定畸形？
   - 是否设置服务端判定上限保护？
7. **Bot AI 的大头专属行为树**：
   - `BotAgent` 当前以“索敌敌方”为核心循环。如何以最小侵入成本增加“友方残血检测与瞄准射击回血”“达到 `CanBecomeHero` 阈值时模拟按下 E 变身并在英雄态切换近战冲击模式”？
   - 人类变成英雄或大头王后，Bot 是否应调整目标优先级与交战距离？
8. **开发与验证里程碑拆解（P0 → P1 → P2）**：
   - **P0（打底纠偏）**：修复 `HeadEnlarge` 双倍 Bug、实现 `Bip01_Head` 动态命中盒、补齐出生 Method 64 与满级封顶、接入死亡降级、补充单元测试 + 无头验证。
   - **P1（核心循环）**：独立 `BigHeadMatch` + Method 65（10 类提示联调客户端）+ 射击队友回血 + `HeroPower` 快照 + E 键大头英雄变身 + 英雄模型/武器预加载 + 大头王评选。
   - **P2（决战与 AI）**：终极时刻（禁复活决战/回合制按需取舍）+ Bot 奶队友/变身/集火大头王 AI + `测试频道` 实机全流程验收后开放至正式娱乐频道。
