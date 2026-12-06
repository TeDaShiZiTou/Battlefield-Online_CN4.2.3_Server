# 部署与运行指南

[返回首页](../README.md) · [构建与测试](../BUILDING.md) · [项目结构](ARCHITECTURE.md)

## 运行前准备

先完成[源码构建](../BUILDING.md)，再准备与 `offline/version.txt` 一致的完整客户端运行环境。目标版本标识为 `kr.4.2.3.265056.20121129.013508.Final`。

普通客户端安装目录未必已包含本项目需要的 `offline/runtime/`、`offline/Data/` 和脚本缓存布局。不要仅复制一个 EXE 后直接运行；本指南要求已有下述匹配布局。本仓库提供其中的源代码和默认配置，不生成原版二进制、VFS 或私有 Python 缓存。

## 客户端部署

推荐在单独的游戏副本中部署，保持以下结构：

```text
Battlefield Online/
├─ GameLauncher.exe
├─ GameLauncher.exe.config
├─ e_sqlite3.dll                 # 匹配运行包的 x86 原生库
├─ *.dll                        # 构建输出中的托管依赖
└─ offline/
   ├─ Data/
   │  ├─ ui.vfs
   │  ├─ script.vfs
   │  └─ sound.vfs
   ├─ runtime/
   │  ├─ BFOClient.exe
   │  ├─ BFO.MainDLL.dll
   │  ├─ BFO.EmbeddedPython.dll
   │  ├─ 其他原版运行库、依赖与资源
   │  ├─ pylib-2.3.4.zip
   │  └─ python/bf2/              # .py 及对应的客户端专用 .pyc
   ├─ config/
   ├─ launcher-settings.json
   └─ version.txt
```

完整原生文件列表以 [LaunchPreflight.cs](../offline/launcher-csharp/LaunchPreflight.cs) 为准。上面的目录树用于说明结构，不是完整游戏文件清单。

下例从仓库根目录将启动器输出部署到已具备完整布局的游戏副本。将 `$client` 修改为实际目标路径；命令会覆盖该副本中的同名启动器文件：

```powershell
$client = 'D:/Games/Battlefield Online'
$runtime = Join-Path $client 'offline/runtime/BFOClient.exe'
$data = Join-Path $client 'offline/Data/ui.vfs'
if (-not (Test-Path -LiteralPath $runtime) -or -not (Test-Path -LiteralPath $data)) {
    throw '请先准备具有 offline/runtime 和 offline/Data 布局的完整游戏副本。'
}
Copy-Item -Path './offline/launcher-csharp/bin/Release/net48/*' -Destination $client -Force
if (-not (Test-Path -LiteralPath (Join-Path $client 'e_sqlite3.dll'))) {
    throw '还需在游戏根目录放置与运行包匹配的 x86 e_sqlite3.dll。'
}
Set-Location $client
./GameLauncher.exe --check --report ./check.json | Out-Null
if ($LASTEXITCODE -ne 0) { throw '预检失败，请查看 check.json 中的具体文件或依赖错误。' }
./GameLauncher.exe
```

如果需要同步仓库默认配置，可将 `offline/config/`、`offline/launcher-settings.json` 和 `offline/version.txt` 复制到游戏副本的对应位置；先保留已有配置。Python 脚本更新需连同重建后的匹配缓存一起部署，不能只覆盖 `.py` 而继续使用旧缓存。

## 启动方式与服务

无参数运行 `GameLauncher.exe` 打开图形启动器。启动游戏时，程序检查资源与本机依赖、准备兼容项、管理本地服务，再启动 `offline/runtime/BFOClient.exe`。保持启动器运行以管理服务与游戏生命周期。

| 服务 | 地址 | 用途 |
| --- | --- | --- |
| 大厅 TCP | `127.0.0.1:4500` | 本机客户端协议与大厅会话 |
| 钱包 HTTP | `http://127.0.0.1:4501` | 本地钱包页面和相关回调 |

本仓库这份实现使用 `IPAddress.Loopback`，没有独立的公网服务部署步骤或 `--lan-host` / `--lan-join` 参数。不要把其他项目的联机指令直接套用到本项目。

## 配置与数据

| 路径 | 用途 |
| --- | --- |
| `offline/version.txt` | 目标客户端构建标识 |
| `offline/launcher-settings.json` | `disable_vsync`、`disable_mouse_smoothing` 等选项 |
| `offline/config/video-extra.ini` | `[Display] FrameLimit` 帧率上限 |
| `offline/config/enchant-policy423.json` | 4.2.3 附魔策略 |
| `offline/config/item-packages.json` | 礼包展开规则 |
| `offline/save/` | 本地生成的角色与持久化数据 |
| `offline/evidence/` | 本地日志、诊断及兼容补丁备份 |

`FrameLimit` 支持 `60 / 100 / 120 / 144 / 165 / 240`，仓库默认值为 `165`；未配置或值无效时启动逻辑回退到 `120`。显示设置与兼容项以源代码和实际客户端行为为准。

## 检查与维护命令

在完整客户端目录中执行，报告参数应给出可写路径：

```powershell
./GameLauncher.exe --check --report ./check.json | Out-Null
./GameLauncher.exe --self-test --report ./self-test.json | Out-Null
./GameLauncher.exe --consistency-test --report ./consistency.json | Out-Null
./GameLauncher.exe --verify-bots --report ./verify-bots.json | Out-Null
./GameLauncher.exe --native-fragment-test --report ./native-fragment.json | Out-Null
./GameLauncher.exe --shop-audit --report ./shop-audit.json | Out-Null
./GameLauncher.exe --wallet-http-test --report ./wallet-http.json | Out-Null
```

构建与纯源码基础自检的方法见 [BUILDING.md](../BUILDING.md#测试分层)。完整测试可能启动本地临时服务或使用资源相关路径，建议在独立副本中运行并检查 JSON 结果。

下列是已有补丁维护入口示例。先退出游戏，在独立副本中执行所需的一项；没有要求时无需全部安装：

```powershell
./GameLauncher.exe --install-client-ui-cleanup
./GameLauncher.exe --restore-client-ui-cleanup

./GameLauncher.exe --install-clothing
./GameLauncher.exe --restore-clothing

./GameLauncher.exe --install-weapon-enchants
./GameLauncher.exe --restore-weapon-enchants
```

部分补丁支持 `--install-*` 与 `--restore-*` 成对入口，具体哈希识别、备份及支持版本以对应 `*Patch.cs` 为准；不能假定每项安装命令都有同名还原参数。跨版本文件应先停止并检查，避免手工覆盖已有备份。

## 常见问题

| 现象 | 检查方法 |
| --- | --- |
| 提示未找到 offline 运行目录 | 启动器应在含 `offline/runtime/` 的游戏根目录，保留整个目录结构 |
| 提示缺少 `e_sqlite3.dll` | 放置匹配运行包的 x86 原生 SQLite 库，并保持它与启动器同级 |
| 提示原生运行文件损坏或架构错误 | 确认是相应版本的完整 x86 客户端，先检查预检报告 |
| 提示 Python 缓存缺失或损坏 | 检查全部源码对应缓存及客户端私有封装格式，不要用 Python 3 编译替代 |
| 大厅 4500 端口占用 | 先退出旧启动器或本机测试服务，再重试 |
| 钱包回调失败 | 确认本机 4501 端口可用，并使用启动器提供的本地入口 |
| UI 为普通 WinForms 窗口 | 这是未包含原版皮肤资源时的默认构建，见[可选皮肤](../BUILDING.md#可选原版皮肤) |
| 构建成功却不能直接进入地图 | 构建只生成启动器；原版资源、运行库及脚本缓存仍需配齐 |

反馈时请附源码提交号、完整客户端版本、错误信息和重现步骤；日志内容如需公开，请自行确认其中没有个人数据。
