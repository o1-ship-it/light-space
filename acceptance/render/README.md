# 独立账户取图的合成对照

这里的程序只用于定位 Windows 窗口站与绘制机制的差异，永不进产品包或 MCP。不得用第三方程序、用户窗口或日常桌面替换测试窗。运行前需另有针对专用测试进程和合成窗口的明确授权。不要在常规回归中自动执行。

## 控制变量

- [Marker.cs](Marker.cs) 在自己的后台桌面创建 480 × 300 的不激活窗口。每轮按顺序绘制两帧，72 × 55 的色块改变位置及颜色。通过自绘 WM_PRINT 对照、旧标记残留、预填哨兵、黑色及全部 144,000 像素判定结果。没有显示器截取或输入操作。
- [pair.py](pair.py) 仅在新临时副本链接 [RenderProbe.cs](RenderProbe.cs)，保留账户识别、私有管道、受限 Job。被测进程和查看进程均为独立标准账户，均不运行外部程序。用随机生成的 WinSta0 非输入 Desktop，互换两端的非继承窗口站句柄，分别为 0x002 和 0x202。两者只差 WINSTA_READSCREEN。临时 Job 对象授权仅针对已核验的测试窗，结束即撤销。操作员一侧的 WGC 对照也只面向同一个测试 HWND。
- [private_marker.py](private_marker.py) 只使用新建的不可见 Service 窗口站。保留相同的两帧标记和 Job 限制，去掉窗口站句柄传递。仅在临时构建中改变新私有站给测试工作进程的权限。用 NtQueryObject 记录当前进程窗口站句柄的实际访问掩码。记录 WS_VISIBLE、IsWindowVisible 的差别。此对照只测进程自身，没有跨进程查看端。
- 组合顺序往返。每个进程只有一个 Job 名额，无子应用。前台监测只比对测试 PID，不读窗口内容。抽样能发现持续干扰，无法证明两次采样之间从未发生瞬态变化。

## 本机观察

| 窗口站 | 被绘制进程 | 查看进程 | PrintWindow 结果 |
|---|---|---|---|
| WinSta0 的新非输入桌面 | 0x002 | 0x002 或 0x202 | 每种窗口样式均有 8/8 帧全黑 |
| 同上 | 0x202 | 0x002 或 0x202 | 每种样式均有 8/8 帧逐像素正确 |
| 任务私有站 | 默认 0x6006A 或 0x6026A，也测 0x002 及 0x202 | 自绘进程 | 20/20 帧保持哨兵未改写 |

三个批次 PrintWindow 的布尔返回值均为真。私有站的应用内 WM_PRINT 正对照 20/20 帧精确，窗口样式可见，IsWindowVisible 为假。WinSta0 两种窗口样式均保留 WS_EX_NOACTIVATE。工具窗口和普通应用窗口的自测与外部读者结果相同。独立账户调用 Windows Graphics Capture 在支持检查处得到 80070424，操作员对同一测试窗调用 CreateForWindow 得到 80070057。没有调整服务或系统设置，错误码不足以确定根因。

本机原始日志位于忽略目录 `bin/acceptance/renderCause/`。wgc6.log 与 wgc7.log 分别有 378、371 个前台采样，16 个桌面均确认释放。pvt04.log 有 371 个采样。各组未见测试进程抢前台。早期有一次自绘不符，随后补入刷新与结果校验。wgc5 是中断的非完整批次。pvt01 至 pvt03 先后因查询缓冲区和可见性假设不符而中止。保留失败记录，未计为通过。单独校验录制输出后再执行两种私有构建的编译检查，无需再次授予窗口站权限。

这些实验否定了“换成独立账户就必然无法渲染”的笼统结论。它们没有证明任意应用支持 PrintWindow，也没有给第三方软件开放交互站的读取权限。该权限作用于整个窗口站，不适合作为单窗授权的默认实现。产品继续使用独立账户私有站和应用内的显式渲染能力。

## 复现边界

Windows 上需已配置的专用标准账户、项目构建依赖和 Windows SDK。在仓库根目录分别运行。发生标记不符、清理失效或新的平台行为时保留完整输出并复查。脚本没有发布、安装或更改现用程序的步骤。

```powershell
python -I -B -X utf8 acceptance/render/pair.py --authorized-synthetic-pair --graphics
python -I -B -X utf8 acceptance/render/pair.py --authorized-synthetic-pair --graphics --app-window
python -I -B -X utf8 acceptance/render/private_marker.py --only-dedicated-private-marker
```

参考微软文档中的[窗口站权限](https://learn.microsoft.com/en-us/windows/win32/winstation/window-station-security-and-access-rights)、[PrintWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-printwindow)、[CreateForWindow](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow) 和 [NtQueryObject](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntqueryobject)。NtQueryObject 仅用于诊断，不能假定其内部接口跨版本固定。
