# 轻境后台便笺

管理器编入 `LightSpace/Desktop/DesktopTask.cs` 和 `LightSpace/Desktop/DesktopNative.cs`。后台程序单独编译为管理器同目录的 `LightSpace.Desktop.exe`，入口 `/target:winexe /main:LightSpace.DesktopWorker`，源文件为 `LightSpace/Desktop/DesktopWorker.cs`、`LightSpace/Desktop/NoteForm.cs`、`LightSpace/Desktop/DesktopNative.cs`。都使用 .NET Framework csc、C# 5、`/codepage:65001`、System.Drawing.dll 和 System.Windows.Forms.dll，无其他编译依赖。若统一收集源码，管理器可编入 Desktop 下所有 .cs 并指定自己的 /main。

管理器接口为 `LightSpace.DesktopTask.Start()`、`SetNote(string title, string body)`、`Bitmap Capture()`、`bool IsValid`、`string Status` 和 `Dispose()`。长便笺自动分页，`int Page` 和 `int PageCount` 从 1 开始，`Bitmap Capture(int page)` 在便笺中切换并返回指定页。更新后回到第一页。由调用者释放返回的 Bitmap。标题限单行，最多 80 个 UTF-16 代码单元，正文最多 2000 个，允许换行，采用纯文本显示。即使内容包含网址、文件路径或命令，也只会作为文字绘制。启动、更新、取帧和停止是同步操作，建议从后台线程调用。

本模块按需创建独立的 Win32 Desktop 和固定便笺程序进程，使用任务 Job 管理生命周期。它使用当前用户身份，不能当成独立账户或文件沙箱。程序退出时不保存便笺内容。

首次观察才启动同一 Job 中的取帧进程。管理器用 `STARTUPINFO.lpDesktop` 指定新桌面，便笺和取帧进程都先校验桌面名称和[输入状态](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getuserobjectinformationw)，再接受经 PID 核对的本地管道请求。取帧进程只绑定本次便笺的一个 HWND、PID 和线程，`PrintWindow` 返回的 RGB 必须与最新便笺绘制的逐像素摘要一致。系统首帧发黑或滞后时在同窗重试，未获得匹配画面则报错。没有全屏回退或输入模拟。

两个进程在[创建时就加入 Job](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute)，上限两个进程，使用[界面限制](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_basic_ui_restrictions)和最后一个句柄关闭时终止。主动停止、连接异常或超时会关闭 Job。空闲时每秒检查一次进程存活状态，不轮询画面。发现异常后 `IsValid` 变为 false，回收完毕后 `Status` 为「已停止」。宿主管理器线程不切换桌面。拆分取帧进程是为了避免宿主线程因 Win32 图形调用长期占用桌面，导致结束后无法回收。

## 独立验收

从仓库根目录运行以下 PowerShell 命令，使用本机 .NET Framework 64 位编译器。只创建测试专用的非输入桌面和模拟便笺，不截取或列举用户窗口。前台检查仅比较测试开始和结束时的窗口句柄，期间用户主动切换窗口也会影响该读数。

```powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = (New-Item -ItemType Directory -Path '.\bin\LightSpace.desktop-tests' -Force).FullName
$flags = @('/nologo','/optimize+','/platform:x64','/codepage:65001','/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll')
$src = '.\LightSpace\Desktop'
& $csc @flags /target:winexe /main:LightSpace.DesktopWorker "/out:$dir\LightSpace.Desktop.exe" "$src\DesktopNative.cs" "$src\DesktopWorker.cs" "$src\NoteForm.cs"
if ($LASTEXITCODE) { throw 'Worker build failed' }
& $csc @flags /target:exe "/out:$dir\DesktopTests.exe" "$src\DesktopNative.cs" "$src\DesktopTask.cs" .\LightSpace\Tests\DesktopTests.cs
if ($LASTEXITCODE) { throw 'Test build failed' }
& "$dir\DesktopTests.exe"
if ($LASTEXITCODE) { throw 'Desktop tests failed' }
& "$dir\DesktopTests.exe" --measure
```

如需保留一张模拟便笺，给 `DesktopTests.exe` 传入一个尚不存在的 PNG 文件路径。默认不保存图片。

本机连续三轮通过，覆盖取帧进程按需启动、中文与分页、非法输入保留原文、错误摘要拒绝与恢复、同名双工作区互不影响、取图中停止、便笺或取帧进程异常退出和管理端崩溃。结束时核对进程已退出，并尝试重新打开测试桌面，要求系统返回对象不存在。三轮前后台句柄首尾相同。以上结果仅验证内置便笺，无法外推到任意第三方程序。

一次本机样本中，启动用时 244 ms，首次取图用时 159 ms。随后 30 次 960 × 600 取图的中位数为 33 ms，P95 为 51 ms。该时点便笺进程、取帧进程、测试宿主的工作集分别为 34.7、34.1、32.4 MiB。工作集包含共享内存，测试宿主未加载正式界面，未计入 PNG 编码和 MCP 往返。
