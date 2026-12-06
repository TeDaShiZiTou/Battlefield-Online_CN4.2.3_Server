# 项目结构与开发导航

[返回首页](../README.md) · [构建与测试](../BUILDING.md) · [部署与运行](USAGE.md)

## 系统边界

```text
GameLauncher.exe（C# / .NET Framework 4.8 / x86）
  ├─ 图形启动器、运行预检、进程与服务管理
  ├─ 本地 TCP 4500 大厅、协议和会话
  ├─ SQLite 数据、角色装备、经济商城与成长
  ├─ 本地 HTTP 4501 钱包入口
  └─ 版本约束下的原生兼容补丁
         │ 启动并配合原版客户端
         ▼
offline/runtime/BFOClient.exe 与 BFO.* 运行库
  ├─ 原版画面、地图、物理和局内执行
  └─ 客户端内嵌 Python 2.3.4
       └─ 模式、BOT、关卡、战绩与结算脚本
```

本项目的“Server”主要指本地大厅与兼容逻辑。没有将原版客户端引擎整体重写为独立 C# 战斗服务器；Python 脚本也不是需要另开进程的 Web 服务。

## C# 入口与模块

目录：`offline/launcher-csharp/`。

| 源码 | 职责 |
| --- | --- |
| `Program.cs` | CLI 分派、根目录定位、无皮肤 WinForms 图形入口 |
| `PatcherWindow.cs` / `PatcherVideoOptions.cs` | 可选原版皮肤界面与显示配置 |
| `LaunchPreflight.cs` / `LaunchSession.cs` | 框架与文件检查、游戏参数、服务及进程生命周期 |
| `ProcessEnvironment.cs` / `Platform.cs` | 环境变量、系统 API 和跨框架兼容 |
| `Lobby.cs` / `Protocol.cs` | 本机大厅、TCP 会话、帧与协议数据 |
| `Inventory.cs` / `Database.cs` | 目录读取、角色装备和 SQLite 访问 |
| `Economy.cs` / `ShopWallet.cs` / `Gashapon.cs` | 经济、商城和抽取逻辑 |
| `Progression.cs` / `RoundEnd.cs` | 成长与结算 |
| `SessionServices.cs` / `SessionModals.cs` | 会话功能和界面消息 |
| `ActiveItems.cs` / `SpecialItems.cs` | 活动及特殊道具 |
| `LocalWallet*.cs` | 钱包 HTTP 服务与客户端入口适配 |
| `BotPlanner.cs` / `BotNames.cs` / `BotMapAudit.cs` | BOT 编排、名称与地图审计 |
| `Features.cs` / `GameplayMaintenance.cs` | 配置、原子写入和兼容项组织 |
| `*Patch.cs` | 对应功能的原生文件识别、修改、校验及备份逻辑 |
| `SelfTests*.cs` / `Native*Tests.cs` | 完整环境自检和各模块检查 |
| `AtomicWriteTests.cs` / `LargeAddressAwarePatchTests.cs` | 可用于纯源码 CI 的两项基础测试 |

框架层位于 `offline/launcher-framework/`：`FrameworkEntry.cs` 负责可选压缩依赖装载后再进入主程序；`FrameworkCompatibility.cs` 提供 CLR4 兼容实现；`FrameworkTests.cs` 检查框架与参数行为。它们由主工程直接包含。

## Python 脚本

目录：`offline/runtime/python/bf2/`，共 46 个 `.py` 文件。

| 位置 | 职责 |
| --- | --- |
| `offline_bots.py` | 单机 BOT 编排与兵力控制 |
| `offline_spawn_links.py` | 地图出生点和兵种 / 载具链接 |
| `game/gamemodes/` | 征服、团队死斗、护送、坦克等模式实现 |
| `game/levels/` | 地图教学与 PvE 任务 |
| `game/scoring*.py` | 模式对应的计分处理 |
| `stats/` | 战绩、快照、勋章、军衔与解锁 |
| `GameLogic.py` / `PlayerManager.py` | 游戏与玩家事件桥接 |

脚本依赖客户端引擎 API 和 Python 2.3.4，不能直接通过系统 Python 3 独立运行。源码与客户端专用缓存应一起维护，见[构建说明](../BUILDING.md#python-游戏脚本)。

## 配置与构建

- `BfoLauncher.csproj` 指定 `net48`、`x86`、NuGet 依赖和可选内嵌资源。
- `offline/config/` 是公开默认规则，不包含运行时生成的个人存档。
- `offline/version.txt` 记录目标客户端构建字符串；更新说明不能替代原生文件兼容验证。
- `.github/workflows/build.yml` 只覆盖源码构建和可独立运行的两项基础检查。

## 开发与反馈

提交信息使用中文，写清模块和行为变化；文档、资源展示和功能改动尽量分开说明。保留既有作者与许可声明，不将某个依赖的许可证扩大解释为整个项目的许可证。

涉及原生兼容逻辑时，应记录目标文件版本、原始哈希、匹配条件、实际改动和还原结果。涉及大厅或存档时，使用独立目录与测试数据，避免把正常运行数据混入源码。

问题报告应区分“构建成功”“基础自检通过”“完整客户端资源检查”“实际进入游戏”。没有相应运行证据时，不把某一层结果描述为全部功能已经通过。
