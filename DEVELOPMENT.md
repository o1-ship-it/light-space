# 开发与验证

先看[长期验收契约](acceptance/CONTRACT.md)和[验证结果与命令](acceptance/VALIDATION.md)。通过本页的开发测试不会解除交付阻断。默认内部构建不再写入已有发布目录。

## 目录和执行方式

| 目录 | 责任 |
| --- | --- |
| [LightSpace/UI](LightSpace/UI/) | 本机创建任务、确认权限、预览、暂停、停止 |
| [LightSpace/Mcp](LightSpace/Mcp/) 和 [Core](LightSpace/Core/) | stdio、同机命名管道、审批、到期和撤权。实际操作前与交付结果前分别核查授权 |
| [Identity](LightSpace/Identity/)、[Station](LightSpace/Station/) 和 [Runtime](LightSpace/Runtime/) | 身份绑定、私有窗口站、任务目录、进程和作业对象 |
| [Live](LightSpace/Live/) | Firefox WebDriver BiDi、Chromium 调试管道、站点范围、应用进程树、窗口、Win32 与 UI Automation 控件、客户端绘制和画面交互 |
| [AgentData](LightSpace/AgentData/) 和 [Files](LightSpace/Files/) | 跨账户任务协议、只读输入快照、暂存输出和本机导出 |
| [Windows](LightSpace/Windows/) 和 [LightCapture](LightCapture/) | 指定窗口的采集、身份复核与独立轻截图 |
| [Tests](LightSpace/Tests/) | 专用非输入桌面、测试窗口、模拟文件、跨账户与 MCP 验证 |

源码使用 Windows 随附的 .NET Framework C# 编译器。安装合适的 Windows SDK（19041 或更新版本）后可编译 Windows Graphics Capture 后备路径。没有 SDK 时仍可用 PrintWindow。两种捕获机制都受应用渲染方式与系统环境影响。

## 实验室执行链

- `Lab/LabTask.cs` 在管理器侧保留材料正文、待保存文件和本地审批快照。`Core/LabCoordinator.cs` 把一次批准绑定到当前工作空间、权限代次及同一份源代码和标准输入。连接变化会废弃待审内容、清除可查询结果并取消相关执行。MCP 没有批准接口。
- `Lab/LabService.cs` 仅在身份验证完成的独立账户进程中处理固定消息。运行包哈希编入本机构建的管理器。管理器只向已经加入外层作业的子进程复制不可继承、仅可等待的取消事件。代理不读取主账户的私人路径。
- `Lab/LabBox.cs` 先以受限令牌挂起创建进程，通过属性列表指定子作业和三个标准流，再核对用户 SID、限制 SID、低完整性和作业归属。编译器有固定的子进程上限，运行程序及文档助手各为 1。临时目录有单次运行的限制 SID，工具只读。外层作业随任务关闭。参见微软的[受限令牌](https://learn.microsoft.com/en-us/windows/win32/secauthz/restricted-tokens)、[完整性控制](https://learn.microsoft.com/en-us/windows/win32/secauthz/mandatory-integrity-control)与[作业对象](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)。
- 低完整性限制写入，不能封锁联网或所有公开可读路径。AppContainer 原型在本机独立登录环境创建进程时返回 Windows 5，未将其作为可用后端。不提供当前用户降级。仅以可信程序和自建数据测试。
- `Lab/lightspace_docs.py` 由包内隔离 Python 执行，读取指定副本，或生成并回读文档。`Lab/network_record.py` 是可见、可编辑的离线教学代码，嵌入管理器。它不会自动执行。参考 [Cisco IOS 统计说明](https://www.cisco.com/c/en/us/td/docs/ios-xml/ios/fundamentals/command/Cisco_IOS_Configuration_Fundamentals_Command_Reference.pdf#page=589)与[华为统计示例](https://info.support.huawei.com/network/ptmngsys/Web/tsrev_s/en/content/s/39_BGP_peer_setup_failure/BGP_peer_setup_failure_desk001.html)。

## 对话授权与后台操作

- `Core/AppLibrary.cs` 保存每个用户自己的命名记录。按名称准备任务时仅返回申请参数，管理器本地匹配，用户批准后才启动。名称不能用作路径。UI 选择的主文件每次启动都复核摘要。
- `Core/Consent.cs` 将审批绑定到连接和任务。追加申请轮换连接码，临时停止旧操作并作废旧控件、按键和图像编号，重新核对执行身份。超时或拒绝不会续期。等待由连接器轮询状态实现，不重放操作。
- `Windows/SharedWindowControls.cs` 仅服务当前用户明确选中的一扇窗口，默认禁用。界面选窗、读取、调用控件分别受限。窗口不会加入轻境作业。详见[适用范围](LightSpace/Applications.md)。
- `--shared-window` 使用临时非输入桌面、两个原本在运行的同名测试程序，验证真实 MCP 和直接调用的授权、读写、读回、撤销及关闭后存活。`--input` 验证组合键、权限独立的快捷菜单、跨控件拖动、全景、缺图和过期。`CodexSmoke.py grant` 通过本机 Codex app-server 固定工具序列与测试管理器检查首次批准启动、等待、追加、原截止时间、原任务与读回。真实对话由模型选择工具的表现仍需用户验证。
- [PyQt5 适配说明](LightSpace/Adapters/README.md)仅适用于能自行接入的程序。没有向任意外部程序附加代码。

## 构建与测试

- [可选的 Qt Widgets 原生扩展与 PyQt5 接口](LightSpace/Adapters/README.md)列出编译器和 SDK 路径参数。原生扩展按选择嵌入程序，不随源码下载第三方运行库。
- [独立账户模式与开发测试](LightSpace/Independent.md)包含 Firefox 有窗模式、Chromium Headless Shell、VS Code 双文件练习与网络模拟器的前置条件。测试构建只在专用目录运行，不作为常用 MCP。
- [组件验证记录](acceptance/render/RESULTS.md)区分了真实软件操作、合成测试与尚未取得的真人审批证据。

### 可选的在线跨站测试

用 `LightSpace/Build.ps1 -CheckBuild` 构建后，在测试目录运行 `.\轻境.exe --agent-public`。需要已配置的独立账户、Firefox 及可用网络。测试使用独立的 MCP 测试管道，模拟审批，从 example.org 跟随链接访问 www.iana.org，核对页面、追加单次截图权限并验证撤权清理。`--browser-public` 使用同账户 Edge 做对照。两项都会实际联网，不属于默认离线回归。遇到代理虚拟地址时仅使用已配置的可信本机代理。以上测试不能代替真人审批验收。

从仓库根目录逐项运行。以下命令的执行策略参数只作用于本次 PowerShell 进程。请勿并行运行共用同一输出目录或独立账户的测试。

```powershell
# 单独构建轻截图并验证核心逻辑
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightCapture\build.ps1 -OutputDirectory dist
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightCapture\test.ps1

# 编译轻境与测试程序，运行常规回归
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Test.ps1 -AllScales -Rounds 2

# 在准备完整实验室后重新编译，生成 ZIP、文件摘要，随后从压缩包验证构建
python -I -B .\LightSpace\Tools\PrepareLab.py --native
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Package.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\PackageSmoke.ps1
```

常规回归默认使用模拟内容，包含真实 Windows 应用及本机浏览器。完整覆盖需要系统自带的示例程序、Edge 和 Chrome。测试管理器输出到 `bin\LightSpace.tests`，普通内部构建位于 `bin\LightSpace.local\LightSpace-0.9.0`。打包脚本只生成本地文件。

### 可选的独立账户验证

只有本人已经配置专用账户、安装 Firefox 并停止所有轻境任务后，才运行以下跨账户检查。测试脚本不会创建账户。最后一条还需要 Python 3、已安装的 Codex CLI 和前一步的打包产物。它使用临时客户端配置和测试管理器，不调用在线模型。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Test.ps1 -Agent -Lab -AllScales -Rounds 2 -ProbeGraphics
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\PackageSmoke.ps1 -Agent
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\PrivateGraphics.ps1
& '.\bin\LightSpace.tests\轻境.exe' --live-speed
python .\LightSpace\Tests\CodexSmoke.py all
```

### 从对话开始

`python -I -B .\LightSpace\Tests\CodexSmoke.py chat` 使用临时客户端和只有固定样例的测试管理器，先申请应用和浏览器，确认选择目标前没有任务，选择后仍未授权，再完成双任务联调。`Tests/PackageSmoke.ps1` 在专用非输入桌面从正式连接器拉起隐藏的正式管理器，检查两个待批码、无授权、客户端断开和空闲退出。此项不创建真实桌面的托盘图标，需由用户确认实际托盘体验。

### 组合任务

`Tests/CodexSmoke.py combined` 通过本机 Codex app-server 分别申请浏览器和应用，确认未批的任务不出现在授权列表里，经过 Firefox 离线查找、收回浏览器权限、在应用里生成预览和分别清理。`--ui-agent 100` 在非输入桌面测试另一种启动顺序、双连接码、单侧暂停、停止、任务切换和界面取图。预览只由被选中面板按需刷新。`Core/AccessServer.cs` 按需建立第二条管道，首次申请确定任务，已连接的管道不跟随 UI 切换。`Mcp/Connector.cs` 按 ID 分发，保持工具总数不变。

### 单独验证后台应用

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Build.ps1 -CheckBuild
& '.\bin\LightSpace.tests\轻境.exe' --apps
& '.\bin\LightSpace.tests\轻境.exe' --background
& '.\bin\LightSpace.tests\轻境.exe' --mixed
& '.\bin\LightSpace.tests\轻境.exe' --native-frame
& '.\bin\LightSpace.tests\轻境.exe' --browser-forms
& '.\bin\LightSpace.tests\轻境.exe' --app-expiry
& '.\bin\LightSpace.tests\轻境.exe' --ui-agent 100
& '.\bin\LightSpace.tests\轻境.exe' --check-image (Resolve-Path -LiteralPath '.\bin\LightSpace.tests\FixtureAdmin.exe').Path
python -I -B .\LightSpace\Tests\CodexSmoke.py background
python -I -B .\LightSpace\Tests\CodexSmoke.py drawing
python -I -B .\LightSpace\Tests\CodexSmoke.py characters
```

- 运行 `--apps` 需要已绑定的独立账户和正常可用的系统示例。只使用临时目录、标准系统示例、项目自建 WinForms/WPF 测试程序。验证点拖前后的像素、控件结果、双身份、进程树、重名、授权竞态、无效画面和清理。`--app-expiry` 并行创建三个互相独立的模拟任务，等待真实 60 秒，确认旧画面、按键目标和菜单标识不再投递，并对重新获取的标识逐一核对结果。命令 `--check-image` 只检查绝对路径指向的程序，输出 `INSPECT ONLY` 代表完成静态预检，`BLOCKED` 和退出码 2 表示拒绝。上述管理员权限样本应被拒绝。
- 可选 `--qt` 需要已下载过实验室的 Python 3.13.17 嵌入包和本机 Python 3.11 以上。单独运行它会从 PyPI 下载固定版本的三个 wheel，验证 SHA-256 后仅在一次性合成任务目录解压所需文件。网络、平台依赖或下载不完整会使验证失败。测试使用 Qt 5.15.2 / PyQt5 5.15.11 的 Widgets 固定样例，Fusion 风格，输入、密码、按钮和自绘区域。PyQt5 是[另有许可的测试依赖](https://pypi.org/project/PyQt5/5.15.11/)，与轻境可执行文件分离，不随产品包分发。Qt 样例通过不能推出所有 Qt 程序可用。复测同时覆盖独立账户和明确选择的当前账户兼容模式。
- `CodexSmoke.py drawing` 要求先运行打包命令。它使用临时 CODEX_HOME 启动本机 Codex app-server，并复制校验过的正式版 MCP、账户执行器和 GUI 子程序，管理器使用只接受固定任务的测试入口。检查授权前拒绝、实际身份、列窗、选窗、拖动后回读、PNG 摘要一致、禁止重放和撤销。不会在正式管理器里批准任何申请。
- `CodexSmoke.py characters` 使用同一条链路，在独立账户下新开 Windows 字符映射表。仅申请 `read` 和 `interact`，确认没有取图授权也能填写合成文本、重新读取和撤权。要求字符映射表已安装且当前没有同名进程。不会调用「复制」或接触日常剪贴板。`all` 包含该项。
- 默认全套保留旧轻截图的前台句柄稳定性断言。若用户同时切换了前台，记录不可判定并单独重跑 `LightSpace\Tests\LegacyChecks.ps1 -Rounds 2`。不读取用户窗口标题，不尝试锁定前台。用户界面套件另行检查私有桌面的非输入属性和测试进程归属。

#### 约束与实现

1. `Live/ApplicationImage.cs` 在只读租约内按 [PE 结构](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format) 检查经典 GUI 子系统。用 [LoadLibraryEx 的资源映射选项](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryexw) 解析嵌入的[执行级别](https://learn.microsoft.com/en-us/windows/win32/sbscs/application-manifests)，拒绝提权和 UIAccess。预检不能推断应用能否运行或继承已有进程。选定文件时异步记录主程序的 SHA-256，启动前在只读租约中复核。独立账户执行器在自己的身份下再做一次核对。这些检查只覆盖主文件，不验证依赖和签名。
2. 内层[作业对象](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)与外层独立账户任务分别限制进程范围。新程序经 `PROC_THREAD_ATTRIBUTE_JOB_LIST` 在创建时加入作业。每次查窗核对身份、作业、窗标记和所有权，外部旧进程不在清单中。窗口显示编号仅供核对，短期随机编号用于操作。原目标失效不自动转移。
3. 默认不授予任务桌面的钩子权限。Qt 5 样例在初始化消息循环时报访问被拒。本人明确开启消息兼容时只在新建的非输入任务桌面上增加 [DESKTOP_HOOKCONTROL](https://learn.microsoft.com/en-us/windows/win32/winstation/desktop-security-and-access-rights)。权限粒度为该桌面，不是单一线程。未开启跨账户钩子标志，未修改已有窗口站或桌面，未授权切换桌面。浏览器、便笺、文件和实验室不使用这个选项。
4. 特定 Win32 控件使用定向消息，对可访问的整个窗口或嵌入控件宿主再尝试 [UI Automation 控件模式](https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/ui-automation-control-patterns-overview)。不遍历整个系统。自绘控件可能无语义。WinForms 和 WPF 绘制只在显式选择的兼容 GUI 子进程里进行。通用 [PrintWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-printwindow) 需核对绘制结果，函数返回成功不等于有像素。每帧不超过 2,200,000 像素，尺寸每边不超过 4096。
5. `pointer` 请求限定本地启用且明确授权的 application 任务，凭据与一帧 RGB、窗口、位置和期限绑定。识别目标、复画验证后，工作进程在同一次命名管道交换中向管理器再次核对权限代次。确认失败在提交前中止。已发送给程序的操作无法回滚，不在业务结果未知时重试。仅对已绑定的客户区发送有限窗口消息，控件边界以 HWND 和可识别的辅助功能节点为准。

### 与现有实现的对照

下面比较固定版本的接口和测试，未运行对方程序。轻境的通过范围只按下表所列的本地测试判断。没有将这些项目的源代码编入轻境。

| 对照样本 | 轻境 0.9 的处理 |
| --- | --- |
| [agent-workspace-windows 的截图、点击、拖动、滚动、按键和输入](https://github.com/agent-sh/agent-workspace-windows/blob/0b81dd383c0fb659f1e746fc9608c958ca6efe3d/src/server.rs#L1214-L1259) | 使用真实单窗截图和一次性画面标识，按键和文字落到在本任务内复核过的具体控件。不能承诺任意窗口或任意修饰键。启动程序由本人决定 |
| [Backdesk 的窗口、桌面、输入和可访问性接口](https://github.com/pithpusher/backdesk/blob/04e1375943d960e8a898b67c51c021df414e798b/src/Backdesk.Windows/HiddenDesktopBackend.cs#L128-L172) | 总览只合成本次任务的子集。点击、右击、双击、滚动与短距离拖动在已授权窗口内完成。可在同一窗口内拖至另一兼容子控件。不跨应用。缺图时保留可用控件和相对位置，不生成替代截图 |
| [IsolCUA 的控制权测试](https://github.com/DRo-2357/isolcua-mcp/blob/4ecb34dd16cf2d00afd51eb2d08e46b2d09ce9ef/tests/unit/test_control_consent.py) | 允许本人暂停助手后核对和操作任务。始终由本人确认连接，倒计时结束等于过期。不能代替用户授权，不切换输入桌面或接管日常窗口 |

无需驱动、管理员或额外登录会话即可验收上述内置示例。独立账户只约束轻境任务内的执行程序，不能改变其他工具的执行身份。需真实输入、完整系统桌面、独立 GPU 显示器、特殊驱动或提权的程序另行评估。

### 后台操作的验收范围

| 测试 | 关键断言 |
| --- | --- |
| `--background` | 独立账户和兼容身份分别执行。真实 stdio 连接器和独立的 WinForms 测试 EXE，按位置区分同名按钮，移动后拒绝旧目标。无取图授权时仍可编辑多行文字、导航列表、调用菜单和读取状态。拒绝已撤销、过期、停用或未授权的动作 |
| `--background` 中的工作台 | 不接受帮助提示中的关键词作为操作成功证据。核对单独的反馈行、图像标记、实际位置和其他卡片的内容。拖动及双击中途撤权、替换文本前撤权、授权更新和重放分别测试 |
| `--mixed` | 自建 WinForms 和 WPF 混合窗口。原生控件与辅助功能提供程序分别核对。检查重复条目、密码、禁用项、更换选项与操作结果。原生树检查多级展开、选择和折叠、同名替换及延迟更新。WPF 展开操作依赖明确的 ExpandCollapse 模式 |
| `--native-frame` | 受支持的 .NET Framework 子进程内按需获取原生窗口和弹窗像素。真实客户区标记、同一客户区的点选结果、空白内容、弹窗关闭和目标复查 |
| `--browser-forms` | 任务独立配置的浏览器和离线表单，字段、选项、复选和单选状态、隐藏内容、目标变化及拒绝授权。覆盖开放 Shadow DOM、插槽、可见性及重建后的目标拒绝 |
| `--ui-agent 100` | 申请独立账户时阻止选择当前账户，要求手动启用指针。控件位置示意、窗口总览、按键、菜单、人工接管和停止，测试只在非输入桌面运行 |
| `CodexSmoke.py background` | 用安装的 Codex app-server 调用正式版 MCP 和执行组件，由同源的隔离测试管理器模拟目标选择和本人批准。按预先编写的工具序列核对同名卡片、名称、PNG、撤权和身份。模型的自然语言选工具、托盘操作与本人决策需另外验收 |

运行 `CodexSmoke.py` 前先构建测试程序并打包。传入 `all` 可以依次验证所列全部场景。每次均用独立的临时客户端配置。应用测试只针对生成的程序、内置示例和指定系统样例，不能外推出某个版本的商业软件或需要驱动的程序一定适用。

**实现边界**

- 读取控件可附带相对位置和大小，范围仅限已经可读且能核对边界的条目。它不产生图片凭据。Win32 控件在投递前重核标记、身份、父级、样式、状态和可用的位置。UIA 目标再次查询运行时标识和支持的模式。同一控件在权限回调之后仍可能因外部程序自身动作发生变化。
- 原生树使用本机自带的辅助功能接口和 [TVM_EXPAND](https://learn.microsoft.com/en-us/windows/win32/controls/tvm-expand)、[TVM_SELECTITEM](https://learn.microsoft.com/en-us/windows/win32/controls/tvm-selectitem) 进行明确方向操作。UIA 通过 [ExpandCollapsePattern](https://learn.microsoft.com/en-us/dotnet/api/system.windows.automation.expandcollapsepattern?view=windowsdesktop-10.0) 判断可用动作。仅保留校验用的值和临时标识。
- 具体按键、菜单或指针请求携带的都是短时、一次性标识。工作进程可在同一次命名管道调用内多次核验原授权，每次重新检查任务、连接、权限代次和有效期。每个调用最多 12 次核验。拖动中途失去授权只尝试在最后一个获准的位置释放同一目标。已投递动作不能回滚。
- 原生文本编辑使用文本框选择与替换协议，核对 UTF-16 边界、文本、选区和密码标志。其他按键仅限可验证的导航控件和预设动作。标准菜单按路径和命令编号去重，不执行任意数字。[菜单消息入队](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew)、按钮消息送达及导航按键发送后另行读回程序状态。
- 总览在任务内逐窗取图，最多 6 扇。主进程和子进程选窗沿用原有窗口签名和临时编号，不使用前台 HWND 或主屏回退。捕获到的独立窗口合成后可能存在时间差。
- 对普通 Windows 程序保留跨进程直接取图。仅在本人明确开启兼容绘制的 .NET Framework 子进程内，对受支持的原生对话框调用 [WM_PRINT](https://learn.microsoft.com/en-us/windows/win32/gdi/wm-print)。[GDI 对象](https://learn.microsoft.com/en-us/windows/win32/sysinfo/gdi-objects)有进程边界，不能把内部 HDC 当成通用跨进程捕获接口。

### 单独验证实验室

先用 Python 3.11 或更高版本和 curl.exe 运行 `PrepareLab.py --native`。它读取 `Lab/runtime.lock` 和 `Lab/native.lock` 的 HTTPS 地址和 SHA-256，校验原始 Python x64 嵌入包、wheel、字体、LLVM-MinGW 后生成两个 ZIP。默认缓存位置为 `bin\LabKit\cache`，可以用 `--cache 路径 --offline` 强制离线重建。不会向系统安装包或修改 PATH。未准备工具包时可在新目录构建原有功能，完整打包会明确失败。构建同时核对压缩包内的锁文件、文档处理脚本和打包脚本摘要。修改这些文件后请先用 `--native --offline` 在原缓存重建，避免误用旧包。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Build.ps1 -CheckBuild
& '.\bin\LightSpace.tests\轻境.exe' --lab
& '.\bin\LightSpace.tests\轻境.exe' --ui-lab 100
& '.\bin\LightSpace.tests\轻境.exe' --lab-examples
python -I -B .\LightSpace\Tests\CodexSmoke.py lab
```

`--lab` 覆盖导入快照、单次审核、撤权、超时、输出和写入量上限、中文编译运行、5 MiB 输入及四种文档的生成与回读。`--lab-examples` 只使用内置模拟 Ping 数据，以独立账户执行后在测试目录下新建 `LabExamples-随机编号`，保留源码、日志和四份报告，便于用其他阅读器复核。`IdentityProbe.exe` 在有运行包时还会验证 Python 持有文件期间强制中断测试管理器后的进程与目录清理。

最后一项要求已打包并安装 Codex。测试使用专门的临时 CODEX_HOME、专用连接器与只接受固定示例的测试管理器，不写入正式配置，不调用模型。运行管理器测试时避免同时启动同一测试目录中的另一个实例。

## 如何解读结果

- **窗口采集**　测试程序生成可区分的像素标记，覆盖同名、找不到、最小化、被遮挡、内容变化及无效输出。可选探针的 `UNVERIFIED` 或 `OBSERVED` 只记录观察。脚本成功退出不代表对应捕获方式可用。
- **独立身份**　检查登录令牌、通信对端、任务进程、生成文件的访问权限以及任务结束后的句柄和进程。单独的 Desktop 只用于窗口管理。文件权限依赖实际运行进程的令牌和资源访问控制。
- **授权**　验证待批准时拒绝、单帧限制、过期控件编号、等待预览期间撤权以及断开后拒绝。测试只使用给测试管理器创建的模拟任务。
- **性能**　离线计时轮换三种浏览器的启动顺序，每种新建 6 个任务、执行 18 次查找、读取 12 帧。比较同时包含浏览器和执行身份的差异，无法单独推算跨账户的成本。

在 Windows 11 家庭中文版 23H2 x64 的开发机上，Firefox 独立账户完成了离线交互与视口截图。相同身份下，字符映射表与字体查看器的 PrintWindow 调用虽返回成功，却未得到有效画面，当前仅确认前者可独立读取、填写控件并回读。支持的 .NET Framework 程序可在独立子进程内按需绘制。该系统版本已经[结束常规更新](https://learn.microsoft.com/en-us/lifecycle/announcements/windows-11-23h2-end-of-updates-home-pro)，联网使用请选受支持的系统和浏览器。
