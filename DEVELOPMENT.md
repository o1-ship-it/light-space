# 开发与验证

## 目录和执行方式

| 目录 | 责任 |
| --- | --- |
| [LightSpace/UI](LightSpace/UI/) | 本机创建任务、确认权限、预览、暂停、停止 |
| [LightSpace/Mcp](LightSpace/Mcp/) 和 [Core](LightSpace/Core/) | stdio、同机命名管道、审批、到期和撤权。实际操作前与交付结果前分别核查授权 |
| [Identity](LightSpace/Identity/)、[Station](LightSpace/Station/) 和 [Runtime](LightSpace/Runtime/) | 身份绑定、私有窗口站、任务目录、进程和作业对象 |
| [Live](LightSpace/Live/) | Firefox WebDriver BiDi、Chromium 调试管道、站点范围和 Win32 标准控件 |
| [AgentData](LightSpace/AgentData/) 和 [Files](LightSpace/Files/) | 跨账户任务协议、只读输入快照、暂存输出和本机导出 |
| [Windows](LightSpace/Windows/) 和 [LightCapture](LightCapture/) | 指定窗口的采集、身份复核与独立轻截图 |
| [Tests](LightSpace/Tests/) | 专用非输入桌面、测试窗口、模拟文件、跨账户与 MCP 验证 |

源码使用 Windows 随附的 .NET Framework C# 编译器。安装合适的 Windows SDK（19041 或更新版本）后可编译 Windows Graphics Capture 后备路径。没有 SDK 时仍可用 PrintWindow。两种捕获机制都受应用渲染方式与系统环境影响。

## 构建与测试

从仓库根目录逐项运行。以下命令的执行策略参数只作用于本次 PowerShell 进程。请勿并行运行共用同一输出目录或独立账户的测试。

```powershell
# 单独构建轻截图并验证核心逻辑
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightCapture\build.ps1 -OutputDirectory dist
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightCapture\test.ps1

# 编译轻境与测试程序，运行常规回归
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Test.ps1 -AllScales -Rounds 2

# 在本机生成 ZIP、文件摘要，随后从压缩包验证构建
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Package.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\PackageSmoke.ps1
```

常规回归默认使用模拟内容，包含真实 Windows 应用及本机浏览器。完整覆盖需要系统自带的示例程序、Edge 和 Chrome。测试管理器输出到 `bin\LightSpace.tests`，正式构建位于 `dist\LightSpace-0.4.0`。打包脚本只生成本地文件。

### 可选的独立账户验证

只有本人已经配置专用账户、安装 Firefox 并停止所有轻境任务后，才运行以下跨账户检查。测试脚本不会创建账户。最后一条还需要 Python 3、已安装的 Codex CLI 和前一步的打包产物。它使用临时客户端配置和测试管理器，不调用在线模型。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Test.ps1 -Agent -AllScales -Rounds 2 -ProbeGraphics
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\PackageSmoke.ps1 -Agent
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\PrivateGraphics.ps1
& '.\bin\LightSpace.tests\轻境.exe' --live-speed
python .\LightSpace\Tests\CodexSmoke.py all
```

## 如何解读结果

- **窗口采集**　测试程序生成可区分的像素标记，覆盖同名、找不到、最小化、被遮挡、内容变化及无效输出。可选探针的 `UNVERIFIED` 或 `OBSERVED` 只记录观察。脚本成功退出不代表对应捕获方式可用。
- **独立身份**　检查登录令牌、通信对端、任务进程、生成文件的访问权限以及任务结束后的句柄和进程。单独的 Desktop 只用于窗口管理。文件权限依赖实际运行进程的令牌和资源访问控制。
- **授权**　验证待批准时拒绝、单帧限制、过期控件编号、等待预览期间撤权以及断开后拒绝。测试只使用给测试管理器创建的模拟任务。
- **性能**　离线计时轮换三种浏览器的启动顺序，每种新建 6 个任务、执行 18 次查找、读取 12 帧。比较同时包含浏览器和执行身份的差异，无法单独推算跨账户的成本。

在 Windows 11 家庭中文版 23H2 x64 的开发机上，Firefox 独立账户完成了离线交互与视口截图。相同身份下，字符映射表与字体查看器的 PrintWindow 调用虽返回成功，却未得到有效画面，因此通用后台应用目前保留在当前账户模式。该系统版本已经[结束常规更新](https://learn.microsoft.com/en-us/lifecycle/announcements/windows-11-23h2-end-of-updates-home-pro)，联网使用请选受支持的系统和浏览器。
