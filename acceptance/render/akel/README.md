# AkelPad 私有窗口站分页绘制对照

这项可选的组件实验只检验 AkelPad x64 v4.10.0.9 的文档绘制。自编的 ViewProbe 通过 AkelPad 官方插件接口在一次性副本内运行。两次均使用已配置的 LightSpaceAgent、私有窗口站和非输入桌面。测试程序直接建立 Workspace，使用合成文本，没有真人审批或模型操作。保留原版无插件测试。

## 准备和运行

仅测试构建包含 [AkelPageTests.cs](../../../LightSpace/Tests/AkelPageTests.cs)，入口为 `--akel-page`。代码由 `LIGHTSPACE_CHECKS` 保护。正式程序集及发布包均不包含本实验。

从仓库根目录使用 PowerShell。先将 `$compiler` 指向已备好的 x64 MinGW g++.exe，将 `$sdk` 指向独立 SDK 目录，将 `LIGHTSPACE_TEST_AKELPAD_ZIP` 设为原无插件测试使用的本地压缩包绝对路径。只允许已获准的专用测试材料。已有 AkelPad 进程会触发原启动保护，保持该进程原状。每次构建都用新目录。

```powershell
$id = [Guid]::NewGuid().ToString('N')
$base = (Resolve-Path -LiteralPath .\bin).Path
$probe = Join-Path $base "akel-probe-$id"
$qa = Join-Path $base "akel-checks-$id"
$digest = & .\acceptance\render\akel\Build.ps1 -Compiler $compiler -Sdk $sdk -OutputDirectory $probe
& .\LightSpace\Build.ps1 -CheckBuild -OutputDirectory $qa
[IO.File]::Copy((Join-Path $probe 'ViewProbe.dll'), (Join-Path $qa 'ViewProbe.dll'), $false)
$previous = $env:LIGHTSPACE_TEST_AKEL_VIEW_SHA256
try {
    $env:LIGHTSPACE_TEST_AKEL_VIEW_SHA256 = $digest
    & (Join-Path $qa '轻境.exe') --akel-page
    if ($LASTEXITCODE -ne 0) { throw 'AkelPad comparison failed' }
} finally {
    $env:LIGHTSPACE_TEST_AKEL_VIEW_SHA256 = $previous
}
```

插件构建脚本校验并保持打开外部 `AkelEdit.h` 和 `AkelDLL.h`，不复制头文件。只在新目录生成 ViewProbe.dll 并输出 SHA256。编译器搜索路径仅对其子进程生效。QA 程序通过 AuthorizedFolder.SnapshotFile 在自身目录读取 DLL，按构建时给出的摘要核对后复制同一批字节。AkelPad 压缩包使用 PortableEditorTests 的固定摘要，仅取 AkelPad.exe 与 akeledit.dll。来源不符、缺文件或身份不符均终止。

## 如何判断结果

两个临时目录分别启动新进程。A 的前两行分别有 12 个和 2 个用空格分隔的 H，B 互换两行。末行固定为 `PAGE 4816`。插件核对账户、Job、站、桌面、模块路径、主窗和 AkelEditW 的 PID 与线程、活动文档、文件路径及精确正文。宿主另验唯一主窗、选中状态、文本框值、完整正文及磁盘字节。

1. WM_PRINTCLIENT 的客户区 DIB 保留全部洋红哨兵。绘制回调须已注册，RedrawWindow 须成功，BEGIN、DRAWLINE、END 以及其他事件计数均须为零。只登记这一次同步重绘，不推断所有时刻。
2. AEM_PRINTPAGE 使用编辑器字体与独立的 730 × 420 内存 DIB，不调用打印机。必须从文首推进至第 3 行末，只有一页，输出高度恰为 3 倍行高。取该高度内完整 730 像素宽的行带，保留原哨兵颜色。哨兵数表示未覆盖范围，不能据此认为整片背景都已绘制。
3. 固定头和字节数核对后仅解析 BGRX。按 RGB 均值小于 135 识别深色列，要求 12 组与 2 组、长行墨量和右界均超过短行四倍、两行共有的前缀逐像素相符，固定行右界介于两者之间。两次客户区及页尺寸须相等，前两行完整 RGB 必须随文本换位，末行保持不变。其他字体、折行或主题可能导致本对照失败，不能据此断言接口不可用。
4. 日志保留各路计数、行高、范围、墨量及记录摘要。两页像素核对通过后，在 QA 目录新建 `akel-page-<随机标识>`，输出 page-a.png 和 page-b.png 供目视复核。即使存在两张图，若对照组行为变化，仍以非零退出。只认最后的 PASS 和零退出。

未生成 probe.bin 时先检查插件加载、环境边界和启动时限。已生成但失败时，stage 0 至 5 依次定位文档、客户区、回调、分页初始化、分页结果、事后复核。6 只表示原生侧完成，仍须通过宿主断言。主程序退出时既有任务清理逻辑回收临时副本。前台采样只覆盖已记录的样本。

输出为指定合成文档的打印布局。它不能证明窗口截图、可见视口、菜单、全景、指针坐标、通用后台输入或完整审批流程可用。不得将页图送入窗口取帧、交互凭据或坐标操作。
