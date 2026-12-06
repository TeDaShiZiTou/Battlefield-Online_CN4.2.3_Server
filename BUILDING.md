# 构建与测试指南

[返回首页](README.md) · [部署与运行](docs/USAGE.md) · [项目结构](docs/ARCHITECTURE.md)

## 环境要求

| 项目 | 要求 |
| --- | --- |
| 构建系统 | Windows；本次验证使用 Windows 上的 .NET 10 SDK |
| SDK | .NET 10 SDK，提供现代 C# 编译器与 dotnet CLI |
| 目标框架 | .NET Framework 4.8，即 `net48` |
| 目标架构 | `x86`，由工程 `PlatformTarget` 指定 |
| 依赖还原 | 首次构建可连接 NuGet，或已有完整包缓存 |
| 可选工具 | Visual Studio 的 .NET 桌面开发组件与 .NET Framework 4.8 Targeting Pack |

构建所用 SDK 与程序运行时是两回事。产物使用 Windows 的 .NET Framework / CLR4，不是需要 .NET 10 Runtime 的应用。SDK 风格工程可通过 NuGet 还原框架引用程序集；若本机受限，可安装 4.8 Targeting Pack 后重试。

代码使用现代 C# 语法，单独运行系统自带的旧版 `csc.exe` 不等同于本指南中的构建流程。运行程序需要 .NET Framework 4.8；旧系统兼容性不能仅由构建成功来确认。

## 标准构建

从仓库根目录执行：

```powershell
dotnet --info
dotnet restore ./offline/launcher-csharp/BfoLauncher.csproj
if ($LASTEXITCODE -ne 0) { throw '依赖还原失败。' }

dotnet build ./offline/launcher-csharp/BfoLauncher.csproj -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw '构建失败。' }
```

也可合并为 `dotnet build ./offline/launcher-csharp/BfoLauncher.csproj -c Release`。构建会自动编译 `launcher-framework/` 兼容层，不需要另建工程。

### 输出文件

输出目录为 `offline/launcher-csharp/bin/Release/net48/`：

| 文件 | 用途 |
| --- | --- |
| `GameLauncher.exe` | x86 启动器、本地大厅与维护命令入口 |
| `GameLauncher.exe.config` | 自动生成的 CLR 配置与程序集绑定配置 |
| `*.dll` | 由 NuGet 复制的托管依赖；应随启动器一起部署 |
| `THIRD-PARTY-NOTICES.txt` | 工程中已有的第三方许可文本 |
| `e_sqlite3.dll` | 仅在本地提供对应原生文件时由工程复制；纯源码构建不会自动下载 |

主要直接 NuGet 依赖为 `SharpZipLib 1.4.2` 和 `System.Text.Json 8.0.6`，以 [BfoLauncher.csproj](offline/launcher-csharp/BfoLauncher.csproj) 为准。本仓库没有打包第三方原生 SQLite DLL；运行完整功能时应使用与原有运行包匹配的 x86 `e_sqlite3.dll`，不要用 x64 文件替换。

## 可选原版皮肤

没有原版皮肤资源时，工程自动使用内置 WinForms 启动器，纯源码也可构建。若本地提供以下两个文件，工程会启用 `PATCHER_SKIN`：

- `offline/launcher-csharp/Assets/Patcher/OfflineBackground.png`
- `offline/launcher-framework/Assets/VideoOptions.bin.gz`

使用原版皮肤还需准备该界面引用的其余 PNG 资源。其他可选输入包括根目录 `battlefieldonline.ico`、`Assets/Native/e_sqlite3.dll` 和 `launcher-framework/Assets/Dependencies/*.dll.gz`。具体内嵌规则见工程文件；未准备完整压缩依赖时，按标准方式部署外部托管 DLL 即可。

## 测试分层

### 纯源码基础检查

先完成构建，再从仓库根目录执行：

```powershell
$launcher = './offline/launcher-csharp/bin/Release/net48/GameLauncher.exe'
& $launcher --atomic-write-test --report ./atomic-write.json | Out-Null
if ($LASTEXITCODE -ne 0) { throw '原子写入测试失败。' }
& $launcher --laa-test --report ./laa.json | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'LAA 基础测试失败。' }
```

示例中的 `| Out-Null` 使 PowerShell 等待图形子系统 EXE 完成后再读取退出码，结果保存在 JSON 报告中。

原子写入检查创建、替换与临时文件清理；LAA 检查使用合成 PE32 文件，覆盖标志位、校验和、重复安装、备份和 DLL 拒绝。两者使用临时目录，不需要完整客户端，不启动游戏。保持仓库内的 `offline/runtime/` 目录，入口仍需据此定位项目根目录。

### 完整客户端环境检查

以下入口依赖 `offline/Data/`、原生 DLL、匹配客户端或 SQLite 等文件，需在独立、完整的运行目录执行：

| 参数 | 检查范围 |
| --- | --- |
| `--check` | 框架、原生 x86 文件、Python 缓存、资源及兼容补丁预检 |
| `--self-test` | 本地数据、协议、经济、装备及相关模块测试 |
| `--consistency-test` | 数据与模块一致性 |
| `--framework-test` | CLR4、依赖加载、资源与参数兼容 |
| `--verify-bots` | BOT 相关数据与地图条件 |
| `--native-fragment-test` | 原生补丁片段测试 |
| `--shop-audit` | 商城数据与规则审计 |
| `--wallet-http-test` | 本地钱包 HTTP 交互测试 |

这些入口不属于公开仓库 CI 的“两项基础自检”。具体资源要求和副作用应结合对应实现判断，不要直接在唯一一份个人游戏数据上运行整套维护操作。

## Python 游戏脚本

`offline/runtime/python/bf2/` 的 46 个 `.py` 文件面向客户端内嵌 Python 2.3.4，包含旧语法与引擎扩展。它们不参与 C# 工程编译，也不是启动器依赖的独立 Python 服务端。

原生运行环境使用客户端私有封装的 `.pyc`。启动前会检查缓存头、长度和源码对应缓存是否存在。普通 `python -m compileall`，特别是 Python 3，不能替代该格式的构建；本源码包没有提供完整缓存编译工具链。修改脚本后需使用与目标客户端匹配的流程重建缓存，再在独立客户端副本验证。

## 持续集成

[build.yml](.github/workflows/build.yml) 在 Windows 上构建 `Release / net48 / x86`，再执行原子写入与 LAA 基础测试。CI 不分发原版客户端，也不运行资源相关游戏验收。

## 常见构建问题

| 现象 | 处理方法 |
| --- | --- |
| 找不到 `dotnet` | 安装 SDK 后重新打开 PowerShell，以 `dotnet --info` 确认 |
| NuGet 还原超时 | 检查 NuGet 网络或已有包缓存，再执行 restore |
| 缺少 .NET Framework 4.8 引用程序集 | 安装 4.8 Targeting Pack，或允许工程还原框架引用程序集包 |
| 出现集合表达式等语法错误 | 使用本指南指定的新 SDK，不要直接调用旧版 Framework 编译器 |
| 编译通过但运行缺少 DLL | 一并部署整个输出目录中的托管依赖和正确的 x86 SQLite 原生库 |
| `--check` 提示缺少资源 | 按[部署指南](docs/USAGE.md)准备完整运行目录；源码编译不生成原版资源 |
