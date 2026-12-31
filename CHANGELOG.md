# 改动记录

[返回首页](README.md) · [构建指南](BUILDING.md) · [部署与运行](docs/USAGE.md)

## v1.3（2027-01-01）

### 核心更新

- **原生进程内 D3D9 帧率与负载浮窗（`offline/hud-native/`）**：新增 `bfol_hud.cpp`、`build.cmd`、`test_hud_d3d9.cpp`（零第三方依赖、C++20 x86 `/MT`），hook 静态 `IDirect3D9::CreateDevice`、`IDirect3DSwapChain9::Present` 与实时设备 vtable `Reset` / `Present`；游戏内按 `Insert` 在精简条 / 展开面板 / 隐藏间切换，采集 FPS、1% Low、帧时间折线、CPU、GPU 3D 与内存占用，并注册 MMCSS (`"Games"`)；`LaunchSession.cs` 支持缺失 DLL 时回退原生 `+renderer.drawFps 1`。
- **彻底移除 DXVK / Vulkan 转译组件**：删除 `VulkanMode.cs`，清理启动器遗留开关迁移逻辑（`enable_vulkan` / `enable_gpu_enhanced`），避免旧转译兼容性问题。
- **性能与 BOT 稳定性优化（`BFOL_PERF_V4`）**：`PerformanceMode.cs` 补充 `SetProcessPriorityBoost(false)`；`BotPerfPatch.cs` 保持音效射线、布娃娃、武器/载具/士兵动态阴影优化，并将 `BFO.AIDLL.dll` 恢复为原生 `0.15` 调度预算与不限队列，避免大规模对局 BOT 原地打转。
- **大厅稳定性与大规模对局优化**：`Lobby.cs` 新增 `Guarded(...)` 请求/定时器异常隔离保护与 `BotClassPlans` 后台兵种预生成（`capacity >= 64`）；`Inventory.cs` 新增 `TableOffset` 按名动态定位 `script.vfs` CSV 偏移。
- **坦克战 HUD 与测试同步**：`TankHudPatch.cs` 调整为严格保持原版 3P/1P 准星并修复 `VerifySlotRoundtrip`；同步 3 个隐藏女角色（`611600/611620/611630`）未上架后的 `SelfTests*.cs` 断言（`355/218`、`622` 上架、`597` 复连项，并显式校验这 3 项保持未上架）；同步 `offline_bots.py`、`PlayerManager.py`、`stats.py`。

## 初始公开版本

### 源码范围

- C# / .NET Framework 4.8 / x86 启动器、本地大厅、协议、角色与装备持久化。
- 本地商城、钱包、礼包、成长、结算和活动道具相关模块。
- BOT 规划、地图审计、运行预检及客户端兼容补丁实现。
- 客户端内嵌 Python 2.3.4 使用的 46 份模式、教学 / PvE、BOT、统计和战绩脚本。
- 公开默认配置、可选界面布局元数据和既有第三方许可文本。

### 构建与文档

- 采用纯源码可编译的 SDK 工程；未提供原版皮肤时使用内置 WinForms 界面。
- README 顶部加入“战地风云：复活之战”Banner，按项目介绍、功能、快速上手、结构与验证状态组织。
- 补充中文构建、部署、命令行、自检条件、目录布局和源码导航说明。
- 加入 Windows GitHub Actions 构建和两项基础自检。

### 已验证与边界

- 当前公开源码在 Windows 上完成 Release 构建，零警告、零错误。
- 原子写入与 LAA 合成 PE 基础测试通过。
- 上述构建不包含原版资源；完整客户端启动、全部测试入口、地图与模式验收、长期运行仍需对应环境验证。

文档整理和 Banner 展示未修改已有游戏逻辑源码。
