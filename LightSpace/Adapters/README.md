# 可选的应用画面与文档适配

## Qt Widgets 原生程序

此路径面向独立标准账户新启动的可信 x64 程序。本人选择扩展，程序在自己的进程中用 Qt 标准插件机制加载它。轻境只为这次子进程设置插件目录，检查模块摘要和通信对端。菜单、读控件、执行动作、读画面、按键与指针均按任务授权。没有针对任意进程加载 DLL 的 MCP 接口。

| 测试对象 | 开发环境 | 实际结果 |
| --- | --- | --- |
| Packet Tracer 8.2.2 | Qt 5.15.2 MSVC x64，Windows SDK，MSVC x64 工具 | 工具栏、标签页、图形场景、连接、IP 配置、保存与重开后模拟 ICMP |
| Qalculate! Windows 5.13.2（运行库 Qt 6.11.2） | 用 Qt 6.9.1 MinGW x64 和匹配的 MinGW 工具链编译扩展 | 操作计算面板并核对算式结果区域 |

在源码仓库根目录用 PowerShell 构建。下面的路径为示例。只编其中一套时，保留该套参数即可。普通构建不嵌入原生 Qt 扩展。需要实验室运行包时，先按源码仓库的 `DEVELOPMENT.md` 准备。

```powershell
$out = 'bin/qt-local-' + [Guid]::NewGuid().ToString('N')
& ./LightSpace/Build.ps1 -OutputDirectory $out `
  -Qt5Root 'C:\Qt\5.15.2\msvc2019_64' `
  -Qt6Root 'C:\Qt\6.9.1\mingw_64' -QtMinGW 'C:\Qt\Tools\mingw1310_64\bin'
```

测试构建另加 `-CheckBuild` 并换一个输出目录。Qt 5 需 5.15 系列，Qt 6 需 6.9 或以上。轻境根据应用目录内的 Core、Gui、Widgets 和运行库初筛兼容性。编译器、ABI 或插件加载限制仍可能导致失败。只应使用来源可信且许可允许的开发文件及目标程序。自行分发时核对 [NOTICE](https://github.com/o1-ship-it/light-space/blob/main/NOTICE) 和依赖许可证。

应用库中启用匹配的扩展后，新任务可按需绘制 QWidget 客户区，或在唯一可用的 QGraphicsView 上单独取画布。隐藏、重建、坐标变化、授权已过期等情况会导致拒绝。无法保证视频、OpenGL、WebEngine、非 Qt 子窗口或外部进程的内容可用。不能用桌面截图补缺。详细步骤见[独立账户使用说明](../Independent.md)。

## VS Code 专用模式

专用扩展只在本人批准的新任务配置内加载，操作一个临时文档或一对 Python 练习文件。图像来自该次工作台的专用管道。查询不到唯一、匹配的工作台时停止。执行另需审批，不能通过编辑器打开其他工作目录或任意执行命令。

## PyQt5 源码适配

适用于能自行修改源代码、打包成 Windows GUI 程序、由独立账户直接启动的 PyQt5 Widgets 应用。原程序已有 PyQt5 时只需带上同目录的 `qt_widgets.py`。本项目不分发 PyQt5 或 Qt，请自行核对应用的依赖许可证。

将下列调用放在应用 GUI 线程、主窗显示之后、进入事件循环之前。只在轻境独立账户启动方式下启用，保留 `bridge` 引用至应用退出。

```python
from qt_widgets import QtFrames

form.show()
bridge = QtFrames(form)
app.exec_()
```

用户在轻境中选择可信的应用，保留独立账户。若框架需要，请开启「消息兼容」。读取画面和画面操作各自需要授权。该模块不代用户审批，也不会向已在运行的第三方程序注入代码。

适配器逐次调用 QWidget 的 render 绘制当前客户区。每个进程只注册一扇顶层窗口。通信走现有的本地管道，双方校验进程号，且应用一端核对父进程名称、私有非输入桌面及窗口句柄。失效、尺寸异常和空白图都不能用来点击。窗口画面仍可能包含用户提供的敏感内容。

此 Python 接口仅验证了 Qt 5.15.2 与 PyQt5 5.15.11 的普通 Widgets 示例。需要原生 GPU、WebEngine、独立子窗口、额外启动器或多个顶层窗口的场景均未验证。不能据此推断任意现成 Qt 软件可用。

开发测试 `--qt` 会先验证未加适配的独立账户与当前账户样例，再对独立账户加适配的样例核实客户区尺寸、拖动后的实际像素和文字结果。运行条件见源码仓库根目录的 `DEVELOPMENT.md`。本地包内含适配器，不含 Qt 和测试用解释器。
