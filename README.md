![战地风云：复活之战](docs/assets/Battlefield_Online_Banner.png)

# Battlefield Online CN4.2.3 Server

**面向《战地风云 Online》4.2.3 客户端的 Windows 本地大厅、启动器与游戏兼容项目。**

本地游戏 · 角色与装备 · 商城与成长 · BOT 与任务脚本 · 原生客户端兼容

[![构建与基础自检](https://github.com/TeDaShiZiTou/Battlefield-Online_CN4.2.3_Server/actions/workflows/build.yml/badge.svg)](https://github.com/TeDaShiZiTou/Battlefield-Online_CN4.2.3_Server/actions/workflows/build.yml)
![平台：Windows x86](https://img.shields.io/badge/Windows-x86-0078D4)
![语言：C%23](https://img.shields.io/badge/C%23-.NET_Framework_4.8-512BD4)
![脚本：Python 2.3.4](https://img.shields.io/badge/Embedded_Python-2.3.4-3776AB)

[快速上手](#快速上手) · [构建指南](BUILDING.md) · [部署与运行](docs/USAGE.md) · [项目结构](docs/ARCHITECTURE.md) · [改动记录](CHANGELOG.md)

## 项目介绍

项目由 **C# / .NET Framework 4.8 启动器与本地大厅服务**、客户端兼容补丁，以及游戏引擎内执行的 **Python 2.3.4 模式与 BOT 脚本**组成。大厅负责协议交互、角色、仓库、商城及成长数据；原版客户端继续承担画面、物理、地图和局内游戏执行。

目标客户端版本标识为 `kr.4.2.3.265056.20121129.013508.Final`，对应 `offline/version.txt`。仓库名称中的 CN 表示本项目的中文适配用途；客户端是否兼容仍需以具体构建和文件校验为准。

仓库提供源码、默认配置和文档。运行游戏需自行准备版本匹配的完整客户端及运行布局；仅克隆仓库和编译启动器，还不能直接进入游戏。启动器管理的是本机服务：大厅 TCP `127.0.0.1:4500`，本地钱包 HTTP `127.0.0.1:4501`。

## 功能概览

| 模块 | 源码覆盖范围 |
| --- | --- |
| 启动器 | Windows 图形入口、纯源码构建时的内置 WinForms 界面、运行前检查、启动与退出管理 |
| 本地大厅 | 大厅与分组、协议帧编解码、角色会话、本机服务生命周期 |
| 角色与装备 | SQLite 持久化、物品目录、仓库、装备、称号、兵种与外观 |
| 商城与成长 | 本地钱包、商城、礼包、抽取、经验、结算及活动道具处理 |
| BOT | BOT 规划、名称、地图审计、阵营人数和出生点链接脚本 |
| 游戏脚本 | 征服、团队死斗、护送、坦克等模式，以及教学 / PvE 关卡与统计脚本 |
| 客户端兼容 | 帧率与输入选项、弹药 HUD、出生武器、服装与武器附魔、界面及结算相关补丁 |
| 诊断与维护 | 资源检查、基础自检、完整环境审计、补丁哈希备份及部分补丁还原入口 |

这些条目描述已有代码的职责，不等于全部模式、地图和兼容场景均已通过完整实机验收。源码导航见[项目结构](docs/ARCHITECTURE.md)。

## 快速上手

### 1. 获取源码与准备环境

使用 Windows 10 / 11、Git 和 **.NET 10 SDK**。工程目标是 **.NET Framework 4.8 / x86**；64 位系统也保持 x86。首次构建需要访问 NuGet 还原依赖。目标框架和可选 Targeting Pack 的说明见[构建指南](BUILDING.md#环境要求)。

在 PowerShell 中执行：

```powershell
git clone https://github.com/TeDaShiZiTou/Battlefield-Online_CN4.2.3_Server.git
Set-Location ./Battlefield-Online_CN4.2.3_Server

dotnet build ./offline/launcher-csharp/BfoLauncher.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw '构建失败，请检查编译输出。' }
```

### 2. 执行基础自检

以下两项使用临时文件和合成 PE 测试数据，可直接从源码仓库运行，不需要启动游戏，也不会启动大厅服务：

```powershell
$launcher = './offline/launcher-csharp/bin/Release/net48/GameLauncher.exe'

& $launcher --atomic-write-test --report ./atomic-write.json | Out-Null
if ($LASTEXITCODE -ne 0) { throw '原子写入测试失败。' }

& $launcher --laa-test --report ./laa.json | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'LAA 基础测试失败。' }
```

完整 `--self-test`、`--check`、BOT 与商城检查需要配齐原版资源，条件不同，详见[测试分层](BUILDING.md#测试分层)。

### 3. 部署到匹配客户端

构建产物在 `offline/launcher-csharp/bin/Release/net48/`。将该目录的 **GameLauncher.exe、配置文件和托管依赖 DLL 一并复制**到完整游戏根目录，并准备同目录下的 x86 `e_sqlite3.dll`。

运行布局还需要 `offline/runtime/`、`offline/Data/` 和默认配置。Python 源码需有与客户端嵌入式 Python 2.3.4 匹配的缓存；普通 Python 3 不能生成该客户端需要的缓存。详细目录树和 PowerShell 部署示例见[部署与运行](docs/USAGE.md#客户端部署)。

从完整游戏根目录启动：

```powershell
./GameLauncher.exe --check --report ./check.json | Out-Null
if ($LASTEXITCODE -ne 0) { throw '运行环境不完整，请查看 check.json。' }

./GameLauncher.exe
```

首次启动建议保留默认配置，先完成运行前检查，再通过启动器进入游戏。

## 项目结构

```text
Battlefield-Online_CN4.2.3_Server/
├─ offline/
│  ├─ hud-native/           # 可选 C++20 x86 原生 D3D9 帧率/负载浮窗 (bfol_hud.dll)
│  ├─ launcher-csharp/       # C# 启动器、本地/局域网大厅、持久化、兼容补丁与测试
│  │  └─ BfoLauncher.csproj  # .NET Framework 4.8 / x86 工程
│  ├─ launcher-framework/   # CLR4 兼容层、依赖装载入口与框架检查
│  ├─ runtime/python/bf2/   # 客户端内嵌 Python 模式、BOT、任务与统计脚本
│  ├─ config/               # 附魔策略、礼包与帧率默认配置
│  ├─ launcher-settings.json
│  └─ version.txt
├─ docs/                    # 部署、架构与 README 图片
├─ .github/workflows/       # Windows 构建与基础自检
├─ BUILDING.md
└─ CHANGELOG.md
```

## 验证状态

- 本次公开源码已在 Windows 本地完成 Release 构建，零警告、零错误。
- 原子写入测试与 LAA 合成 PE 测试通过；GitHub Actions 使用相同的构建和两项基础自检，最新结果见顶部状态。
- 完整游戏资源未纳入源码构建验证；游戏启动、全部自检、所有地图与模式、长期运行和跨机器通信不能由上述基础检查推定为通过。

## 文档与反馈

| 文档 | 内容 |
| --- | --- |
| [构建与测试](BUILDING.md) | SDK、依赖还原、构建产物、可选皮肤和测试条件 |
| [部署与运行](docs/USAGE.md) | 客户端目录、部署步骤、配置、维护命令与排障 |
| [项目结构](docs/ARCHITECTURE.md) | C# 与 Python 的职责、源码入口及开发注意事项 |
| [改动记录](CHANGELOG.md) | 当前源码功能、文档整理与验证范围 |

提交 [Issue](https://github.com/TeDaShiZiTou/Battlefield-Online_CN4.2.3_Server/issues) 时，请提供客户端完整版本、源码提交号、启动方式、复现步骤、模式与地图，以及实际错误信息。欢迎可复现的问题报告和 Pull Request。

## 权利说明

启动器与本地化代码保留既有声明：**© Copyright 特大狮子头开发 免费使用 不得倒卖**。本仓库未另行附加 MIT / GPL 等项目许可证。

游戏名称、商标、原版程序和美术资源的权利归各自权利人所有，本项目不是官方服务。SQLite 原生组件的既有许可文本见 [LICENSE-Apache-2.0.txt](offline/launcher-csharp/Assets/Native/LICENSE-Apache-2.0.txt)；NuGet 组件遵循各自上游许可证。
