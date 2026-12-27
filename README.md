# BatteryCare · 笔记本电池养护中心

面向 **Redmi G 2022（TM2135）** 的原生 Windows 托盘电池养护工具。使用 C#、WPF 与 .NET Framework 4.8 编写，不依赖 NuGet 或额外运行时；将固件限充、充电上限提醒、性能档位和 Windows 电源超时集中到一个界面中。

![BatteryCare 总览](docs/screenshots/01-overview.png)

> **使用前必读**：EC 原生限充会写入笔记本嵌入式控制器的 XRAM。本项目在 Redmi G 2022 / A11 EC `01.13.00.00` 上实机验证；其他机型/固件、其他方案的兼容性和恢复能力未获实机验证。硬断电、驱动异常或第三方工具干扰后的 ECU 状态需要自行检查。请先阅读下方的[依赖与声明](#依赖与声明)。

## 下载

- 当前版本：**1.0.1**。成品通过 [GitHub Releases](https://github.com/Minios-star/BatteryCare/releases/latest) 发布；`BatteryCare.exe` 为 Windows x64 单文件成品，同页提供 `SHA256SUMS.txt` 供下载后校验。
- 成品未进行商业代码签名，首次运行可能触发 Microsoft Defender SmartScreen 提示；请核对下载文件名、版本号和 SHA-256。运行硬件限充仍需系统中已安装的 WinRing0 驱动及管理员权限，详见[依赖与声明](#依赖与声明)。

## 功能

### 电池保护

- **EC 原生硬件限充**：默认开启，充电上限 50–100%，默认 80%；回充阈值自动取 `max(30%, 上限 − 20%)`，默认窗口为 60–80%。达到上限后由 EC 保持，不依赖软件持续运行。
- **可读状态**：保护页显示电量、模式、子状态、阈值副本、请求电流和通信错误；可手动「立即应用上限」或「恢复原厂策略」。
- **充电上限提醒**：独立开关，默认开启。首次达到上限即提醒；重复间隔可调，默认 2 小时，`0` 表示每轮仅提醒一次。拔电或回落到上限以下后重新计次。
- **到限自动降档降耗**：默认关闭。到限仍插电时切换至静谧档并降低屏幕亮度；条件解除后恢复原亮度。亮度控制只对支持 `WmiMonitorBrightnessMethods` 的显示器生效。

### 性能与电源

- **性能三档**：静谧 / 平衡 / 性能。可手动切换并回读确认，也可按 AC/DC 供电来源自动切换；自动策略默认关闭，手动选择可优先，且可一键恢复自动。
- **Windows 电源超时**：AC、DC 各自设置关闭显示、睡眠和休眠时间；`0` 表示从不。首次修改前保存系统原值快照，可一键恢复。写入不完全成功时会尝试回滚并提示。
- 只有声明支持性能控制的硬件方案才开放主档位控制；Windows 超时设置始终可独立使用。

### 总览、设置与托盘

- 总览页以一张状态卡呈现电量环、供电/充电状态、电压、EC 状态、当前档位及 SOH、满充容量、设计容量、循环次数。
- 电池状态日志默认每 60 分钟一条，包含电量、SOH、容量、循环、剩余容量、电压、功率与充放电状态；关闭定时快照后，启停、切档和异常等关键事件仍会记录。
- 深浅主题、关闭窗口提示（退出或最小化到托盘）、开机自启（仅托盘驻留）和单实例唤醒。
- 托盘、Windows 任务栏按钮、Alt+Tab 切换器和 EXE 文件图标统一采用「玻璃能量仓」：青绿液面表示日常电量，达到上限后变为琥珀橙；应用内标题区保留蓝色 B 标识，托盘图标按系统 DPI 和小图标尺寸矢量绘制，透明度和轮廓适配深浅任务栏。

### 界面预览

| [![电池保护](docs/screenshots/02-protection.png)](docs/screenshots/02-protection.png) | [![性能与电源](docs/screenshots/03-power.png)](docs/screenshots/03-power.png) |
|---|---|
| 电池保护 | 性能与电源 |

[设置页](docs/screenshots/04-settings.png)

## 机型与方案

| 机型 | 行为 |
|---|---|
| Redmi G 2022 / Redmi G 2022 系列（SKU 或主板代号以 `TM2135` 开头） | 直接执行已适配的 `Redmi G 2022 · EC 原生限充`（ID `a11-ec-0113`），不显示手选按钮 |
| 其他机型 | 默认不使用任何硬件方案、不写入硬件，仅提供软件保护与 Windows 电源管理；设置页可明确选择当前唯一已注册方案 |

## 构建与运行

环境：Windows 10/11 x64、.NET Framework 4.8（系统自带 `csc.exe` 4.0 与 WPF 程序集）、PowerShell。硬件限充还需管理员权限和系统已安装的 WinRing0 驱动。

```powershell
# 在仓库根目录编译；生成 bin\BatteryCare.exe
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# 运行两套回归测试（不执行 EC 写入或修改 Windows 超时）
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\run-tests.ps1

# 正式运行；应用清单请求管理员权限，UAC 确认后启动
& .\bin\BatteryCare.exe
```

- `csc.exe` 4.0 在包含中文的路径上处理 `/out:` 和 `/win32manifest:` 可能失败，因此构建脚本先将 `src` 与清单复制到纯 ASCII 暂存目录 `C:\BatteryCareBuild`，编译后再复制回 `bin\`。运行脚本的账户需要能创建该目录；回归测试编译到其 `tests-bin` 子目录。
- `--minimized`（或 `--tray`、`--startup`）静默驻留托盘；`--verify` 是不启动界面的只读诊断（MIFS GET、电池 WMI、`powercfg /q`）。诊断通过 `Console.WriteLine` 输出，项目清单仍为 `requireAdministrator`。
- `bin/`、可执行文件、日志、固件转储和本地研究资料已在 `.gitignore` 中排除；克隆后请按上面的命令自行构建。仓库不附带安装器或数字签名证书。

## 目录结构

```text
BatteryCare/
├─ src/
│  ├─ Battery.cs                 电池 WMI 快照
│  ├─ Config.cs                  配置、边界收敛、原子保存与日志
│  ├─ EcChargeClient.cs          WinRing0 端口 I/O、XRAM 读写、限充/恢复状态机
│  ├─ Mifs.cs                    MIFS 性能三档
│  ├─ Policy.cs                  定时轮询、保护策略、性能/电源调度
│  ├─ PowerSettings.cs           powercfg 读写与超时恢复
│  ├─ Program.cs                 入口、单实例唤醒、只读诊断
│  ├─ TrayApp.cs                 托盘、气泡、生命周期
│  ├─ TrayIconRenderer.cs        矢量玻璃能量仓 HICON 渲染
│  ├─ Hardware/
│  │  ├─ HardwareAbstractions.cs 硬件能力接口与可读机型标识
│  │  ├─ HardwareManager.cs      机型路由、方案选择与探测
│  │  └─ A11EcHardwarePlan.cs    Redmi G 2022 的 A11 EC 方案
│  └─ UI/                        WPF 主题、对话框、主窗口
├─ tests/
│  ├─ HardwareRoutingTests.cs    方案路由与零写入边界
│  ├─ CoreBehaviorTests.cs       配置、调度、文本与快照格式
│  └─ run-tests.ps1              编译并运行两套测试
├─ docs/screenshots/             公开界面截图
├─ build.ps1
├─ probe-mifs.ps1                只读 MIFS GET 探测脚本
├─ probe-mifs2.ps1               ACPI 表导出 + 只读 MIFS 探测脚本
└─ app.manifest
```

两个 `probe-mifs*.ps1` 是管理员诊断脚本，结果只写入 `%TEMP%\batterycare-probe`，其中可能包含本机型号、用户名、ACPI 表或电池遥测；公开分享输出前请自行检查。它们不属于正常运行路径。

## 测试与验证

- **自动回归：54 项断言全部通过。** 机型路由 19 项：按产品名或 `TM2135` 代号直接路由、忽略遗留手选、只读预检失败不回退、未适配机型默认零方案、手选需兼容预检、大小写与未知 ID、解析阶段零写调用、生产注册表仅 `a11-ec-0113`。核心行为 35 项：配置边界、提醒与日志调度（开关、拔电、回落、仅一次、重复、时钟回拨）、托盘 63 字符截断、机型摘要和电池日志格式，以及版本号、窗口图标、托盘渲染和 EXE 嵌入图标。
- **实机启动与硬件回读**：在 Redmi G 2022、主板 TM2135、EC `01.13.00.00`、BIOS `RMGAD6T0P1313` 上，程序读取到 `modelMatched=True`、`protocolCompatible=True`，自动进入 `a11-ec-0113`；EC 状态为电量约 75%、模式 `0x48`、子状态 2、阈值副本 `80/60`、请求电流 `0 mA`，达到设定上限后保持不充。
- **1.0.1 成品校验**：成品嵌入 9 档尺寸（16–256px）的玻璃能量仓图标，窗口运行时同时向 Windows 提供小/大图标句柄；窗口实拍、系统任务栏和 EXE 图标提取均已检查。此补丁版修复 1.0.0 仅有托盘图标、窗口任务栏回退为通用图标的问题；正式发布包的大小、版本和 SHA-256 以对应 GitHub Release 附件及 `SHA256SUMS.txt` 为准。
- **界面验证**：浅色/深色主题、四页布局、按钮选中态、滑块与数值输入、托盘图标和关闭/重启行为均在目标机实拍检查。截图位于 [`docs/screenshots/`](docs/screenshots/)。
- **验证边界**：只有一台兼容实机。非适配机型的默认零写入、手选方案、预检失败和取消切换由注入替身方案的自动测试覆盖；未声称在其他真实笔记本上验证过固件写入、睡眠恢复或回滚。

## 依赖与声明

- 硬件访问依赖第三方内核驱动 WinRing0；仓库**不再分发驱动二进制、固件或相关提取文件**。你需要自行确认驱动来源、签名、许可证与系统安全策略是否允许。Windows 可能基于其易受攻击驱动名单阻止加载，程序会在界面与日志中显示驱动不可用。
- BatteryCare 的 Redmi G 2022 方案为独立实现，与本项目无隶属或背书关系。
- 这是直接操作硬件的工具，按“现状”提供，不保证适用于所有固件批次。请自行评估风险，重要数据保持备份。

## 许可证

本项目采用 [MIT License](LICENSE)，版权所有 © 2026 Minios-star。你可以在遵守许可证条款（保留版权声明与许可声明）的前提下使用、复制、修改、合并、发布、分发、再许可或销售本软件的副本。
