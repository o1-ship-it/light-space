# 轻境 · 授权窗口观察

## 集成接口

从 [LightSpace/Build.ps1](../Build.ps1) 构建。管理器编入 `WindowIdentity.cs`、`WindowLease.cs`。另将 `WindowIdentity.cs`、`WindowWorker.cs` 编译为同目录的 `LightSpace.Capture.exe`。两个目标使用 .NET Framework x64 自带的 csc，引用 System.Drawing、System.Windows.Forms、System.Core。可选 WGC 复用原项目的 [GraphicsWindow.cs](../../LightCapture/GraphicsWindow.cs)，需要匹配的 Windows SDK 元数据并定义 `GRAPHICS_CAPTURE`。基础版仅调用 PrintWindow。

1. 仅当用户打开本地选择器时调用 `WindowLease.Candidates()`。标题、进程名、窗口编号、位置和尺寸只供本人辨认。编号可能被系统重用，不能用作授权凭据。候选记录在 120 秒后过期。
2. `WindowLease.Open(target)` 校验候选身份，建立仅限目标进程和 GUI 线程的事件观察。后台线程调用 `Capture()` 获取一帧，调用方负责释放 Bitmap。Source 和 Quality 描述最近成功的一帧。IsValid 记录租约是否仍存活，实际取帧还会重新核对目标。
3. 管理器负责随机 ID、任务绑定、有效期、限频、授权代次以及投递前的最终检查。停止、过期、目标失效或退出时 Dispose 并清空旧帧。撤销助手连接后，本机仍可预览。MCP 只能使用已授权 ID，不能获取本机候选列表。

窗口采集程序与独立轻截图共用 [WindowPixels.cs](../../LightCapture/WindowPixels.cs) 中的单色检查。独立轻截图的旧返回格式没有画质字段，无法确认的持续单色帧会返回失败。

## 边界

- 采集端只接受指定窗口。比较 HWND、PID、进程启动时间、线程、窗口类、标题、进程名和 Win32 Desktop。使用 [进程外 WinEvent 通知](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwineventhook) 跟踪授权后窗口的隐藏、销毁、重建和标题变化。事件异步到达，截图前后还要校验身份、尺寸与事件线程。系统没有提供原子化的永久窗口身份，列表生成到授权之间若所有元数据都被完全复用，仍有理论上的误认风险。
- [PrintWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-printwindow) 可能阻塞。每帧启动一个短命进程，创建时通过 [进程属性](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute) 加入单进程 Job，只继承本帧匿名共享内存句柄。辅助进程启动后等待最多 5 秒，超时或撤销时关闭 Job 并确认退出。清理另有等待时间。异常、超时、取消、清理失败都不交付这一帧。该机制用于回收采集进程，不提供独立文件身份。
- 单帧上限 3200 万像素。读坐标时短暂设置并恢复本线程的 [DPI 感知上下文](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setthreaddpiawarenesscontext)，避免 [GetWindowRect 的 DPI 虚拟化](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect) 让两个进程报告不同尺寸。未实测跨显示器缩放切换。
- 不还原最小化窗口。系统标为 cloaked、隐藏、无可读标题、无法核实身份或已报告截图保护的目标均拒绝。[GetWindowDisplayAffinity](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowdisplayaffinity) 并非对所有窗口都有可用结果。不能据此保证识别所有受保护内容。
- PrintWindow 返回单色时最多尝试三次。持续纯黑、纯白最终无法确认时丢弃，正常全白文档也可能被拒绝。其他单色内容会标注需确认。无法据此保证非单色画面是最新的。WGC 只允许 [CreateForWindow](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow) 对同一目标重试，所有路径都没有全屏或区域兜底。

## 独立复验

在项目根目录执行，两个命令可分别运行。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\WindowTests.ps1 -Rounds 8 -BasicCapture
powershell -NoProfile -ExecutionPolicy Bypass -File .\LightSpace\Tests\WindowTests.ps1 -Rounds 8 -ProbeGraphics
```

脚本在随机临时目录编译。测试进程创建从未切换到前台的 Win32 Desktop。独立测试进程在该桌面创建两个完全重叠、标题相同的自绘窗口，按进程过滤候选。两窗的红绿背景与白色标记、变色后的蓝色画面需逐一匹配。另测短暂改名、重建句柄、最小化、隐藏、截图保护、纯色、退出及主动取消。监督进程只比较前台句柄采样值，不取标题、图像和输入。采样发生变化时结果不确定，脚本会报错，不能据此推断是哪一个进程引起变化。

阻塞用例仅在临时测试构建中包装真实取帧程序。写完图像后故意延迟退出，分别验证超时、并发请求、改名和撤销，检查请求失败并确认辅助进程消失。该用例验证进程生命周期，没有让目标应用真实死锁。脚本还检查独立 Desktop 已销毁并删除自己的已知输出文件。

`-ProbeGraphics` 另行验证 WGC，不使用 PrintWindow。只在独立测试窗像素一致时记录通过。未取得帧会单独报告 `UNVERIFIED`，不能把整个脚本退出码当成 WGC 成功。缺少 SDK 时该探针跳过。

### 本机复验结果

两种构建各 8 轮基础测试通过。最后一轮运行分别还完成了 1 组阻塞测试，所有这些运行的前台句柄采样均一致，临时 Desktop 均已销毁。早期有一次绿色背景正确但白色标记缺失，改为对所有单色帧做有限重试后，在上述复验中没有再出现。此前也有前台采样变化的运行，按无法判断处理。

已核对像素的有效画面均由 PrintWindow 提供。两次独立 WGC 探针分别针对两扇测试窗，在 `CreateForWindow` 返回 `ArgumentException 0x80070057`。本机这种非输入桌面上的测试窗口不能依赖 WGC。没有测试用户正在使用的窗口、浏览器视频、不同 Win+Tab 桌面或真实游戏，不据此判断它们的可用性。
