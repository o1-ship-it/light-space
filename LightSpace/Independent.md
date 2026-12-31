# 独立账户开发记录

以下为当前源码提供的功能。已经安装的 MCP 或旧版可执行程序不会随 GitHub 更新。所述操作均为测试端代批，仅用于定位问题。真实审批、长时间不干扰、跨应用任务和同账户对照仍以源码仓库中的验收契约 `acceptance/CONTRACT.md` 为准。

## 浏览器

默认独立浏览器是 Firefox。需要浏览器进程启用窗口时，在首次申请中明确指定 `browser_engine=firefox_windowed`。测试确认了非无头进程和实际网页视口，只开放经批准的网页操作，未开放浏览器工具栏或原生对话框。需要另一种渲染引擎时，可以明确申请 Google Chrome Headless Shell。以下示例只适用于已支持该参数的连接器。

```json
{"mode":"browser","execution_mode":"independent","require_agent":true,"prepare":true,"browser_engine":"chromium_shell","start_url":"https://example.org/","network_scope":"public_https","permissions":["read","interact"],"duration_minutes":3,"purpose":"沿示例域名说明链接查看 IANA 原文"}
```

核对实际身份、引擎、站点、代理和时长。需要取图时在同一连接上申请追加 view，保留已有权限且设置 one_frame。跨站授权允许访问其他公开 HTTPS 站点，单站任务省略 network_scope。独立模式没有真人验证接管功能，遇到 verification_unavailable 后停止。不能自动切到当前账户或改用其他浏览器。

运行包为[Google Chrome for Testing 发布的 win64 归档](https://storage.googleapis.com/chrome-for-testing-public/159.0.8154.112/win64/chrome-headless-shell-win64.zip)。本地程序目录约定文件名 LightSpace.Chromium.zip，长度 130120919 字节，固定 SHA-256 为 7AD3B156FFC0C19E6CB6ECB2767C00B4D97496425D1792688E1A98BED58E8CCD。版本和摘要不符时拒绝启动。程序不自动下载。原包及其声明不属于本项目 MIT 源码，未打入发行版。每次运行另需约 301 MB 临时磁盘空间。

仅提供网页视口。完整 Edge 和 Chrome 在本机独立环境曾退出 21。不得据此声称可以操作其外壳、扩展或日常配置。

## 独立账户下的 Qt Widgets

本地构建可选包含轻境自己编写的绘制扩展。在「应用库」中登记可信程序，或在「后台应用」选择程序。匹配时可由本人启用「Qt 5 绘制扩展」或「Qt 6 绘制扩展」。Packet Tracer 实验还启用了「消息兼容」。只有本人选择的程序在新任务中通过 Qt 的标准插件接口加载该组件。助手不能提交 DLL、可执行路径或启动参数。旧登记不会自动启用扩展。未启用时仍可尝试普通控件操作。

启动前核对程序版本、摘要和身份。启用扩展会改用 Qt 自带的文件对话框。文件选择、保存和菜单命令可能影响这个账户能访问的文件。应用本身可能联网，不能把审批理解为文件系统沙箱。不要加载未知软件、真实账户资料或敏感文件。

1. 先用应用库别名申请 `mode=application`、`execution_mode=independent`、`require_agent=true`，明确最小权限及用途。获准后核对 `engine=qt_widgets` 及 `executionIdentity=light_space_agent`。不匹配就停止，不能改用同账户。
2. `read` 允许查看应用窗口和控件。只要看图，可单独申请 `view`。默认单张。切窗后重新获取清单和图像。窗口图由 QWidget 按需绘制客户区，不能推断原生边框、外部进程、视频或 GPU 表面的内容。总览来自分别绘制的任务窗，可能有时间差，不能用于操作坐标。
3. 复杂画布可以在 `capture_workspace` 加 `canvas_only=true`，要求所选窗口有唯一可见的 QGraphicsView 场景。控件或任务变化、遮挡、空白和多个候选可能导致明确拒绝。失败不转整窗或桌面。批准 `view, read, interact, pointer` 和多帧后，按返回 PNG 左上角和原始分辨率使用一次性 `frame_id`。原图与画布的坐标不能混用。场景重建、窗口切换或操作后重新核对。
4. 按需在原连接追加 `menu` 或 `keyboard`，分别要求 `read, interact`。保留仍需要的权限。核对实际获批范围，再取新的命令或输入目标编号。菜单中 Ctrl+S 等字样仅供识别，调用的是核验过的菜单动作。临时票据只用一次。键盘接口只接受列出的键，禁止密码、系统热键及剪贴板。动作入队后核对结果，未知或已部分执行时不要重试。

本机以 Packet Tracer 8.2.2 测试了主窗口、弹窗、端口、拖动、连线、文件选择、保存与新进程重开。在 PC0 和 PC1 的 Desktop → IP Configuration 填写 `192.0.2.10` 和 `192.0.2.11`，掩码均为 `255.255.255.0`。重开后再次读取两台设备配置，使用 Add Simple PDU 并两次核对结果行 `Successful / PC0 / PC1 / ICMP`。该通信只发生在模拟器中。测试额外准备了一个两轮均可访问的专用临时目录，验证后清除。没有测设备启动、登录或联网，产品也不会自动把拓扑保存至用户电脑上的指定目录。Qalculate! 测了 Qt 6 页面、结果与一次性取图。详见[组件边界](Adapters/README.md)。

## Qt 工具栏

有些 Qt 工具按钮以 checkbox 形式出现。普通 invoke_control 可能仅改变勾选外观。Packet Tracer 8.2.2 中曾出现“检查”和“选择”同时选中的错误状态。任务需要切换此类工具时，可明确说明用途并申请单独的 `press`。初次申请或在原连接上追加都要明确 `execution_mode=independent`、`require_agent=true`，且同时保留 `read` 和 `interact`。**授权范围包括该任务内的普通 Qt 设置复选框，可能改变程序状态。** 该权限不授予画面、键盘、菜单、任意点击或拖动。

- 获准后重新调用 `inspect_controls`。仅对当前窗口内清单标记为 press_candidate 的唯一具名 Qt 复选框，使用 `press_app_control`，参数只有 workspace_id 和 control_id。编号限用一次，最长 30 秒。原 `app_pointer` 仍要求新的有效画面。
- 轻境复核任务、窗口、控件运行时标识、名称、状态和区域，拒绝已知遮挡与歧义。收到 press_target 时请重新读取并核对目标。授权确认保留 200 毫秒时限。无扩展时，额外核对同一窗口内的辅助功能对象身份、结构和命中，最后一次确认与复查合计超时也拒绝。有扩展时，应用在自己的事件循环再次核对对象和状态后调用该按钮。可访问性检查和消息送达之间仍可能发生短时布局变化，无法排除未暴露给系统的自绘遮罩。由于应用可能随时重绘，操作后必须重新读取目标与关联控件。没有后续证据、返回错误或状态矛盾时停止，不重复操作。
- 新增权限只针对独立账户启动的外部应用。共享窗口、同账户、浏览器和 VS Code 临时文档不接受该权限。撤销读取或操作控件也会撤销 press。
- Packet Tracer 测试已打开 Workspace List、切回主窗口，并在切换 Inspect 和 Select 后读回两个按钮的互斥状态。列表区域未读到设备数据，尚不能从中推断拓扑、登录或模拟结果。

## VS Code

仅支持本人选定或事先登记的 Code.exe。核对程序指纹和身份，已有实例占用时拒绝启动。独立账户通过临时开发扩展处理本任务的 LightSpace.txt。扩展连接由工作进程检查客户端是否属于本次 Job。不会向模型提供执行扩展命令、访问任意路径、项目目录或终端的接口。

1. 使用应用库别名申请 application、independent、require_agent=true、read。状态中核对 engine=vscode_document。
2. 追加 interact 后重新 inspect_controls。全文在 text 中，控件值只作预览。set_control_text 替换全文，上限为 2000 个 UTF-16 代码单元。
3. 每次动作后重新读取。未保存时 invoke_control 对应保存，已保存时对应关闭标签并重开。重开前再次检查授权。VS Code 可能保留文本模型，因此另核对磁盘字节。中途暂停或撤权可能已经关闭标签。恢复授权后重新读取，核对已保存的文本。仅在清单列出「恢复 LightSpace.txt 标签页」时，以新的编号调用。读取不会自行重开，文件变化、工作台不再为空或丢失操作权时会拒绝。
4. 本人可点「另存文本」保留一份当前内容。该操作暂停已连接的助手，路径由本人选择。结束任务会清理临时目录。撤销助手访问和停止应用是两个不同操作。

单独批准 `view` 后可以取专用工作台页面的实际像素。通过临时进程专用管道校验窗口和页面，目标缺失或重复、页面切换及异常图像均拒绝。画面不包括原生对话框。该模式未开放终端、项目、按键、菜单、指针、切窗或总览。

### 可选的 Python 双文件练习

在应用库登记可信 Code.exe 时选择「Python 双文件（独立）」，也可在新任务中勾选「Python 练习（双文件，运行另审）」。这一选择只在任务启动前由本人决定。两个模式都使用全新的配置和任务目录，不连接日常编辑器。旧登记默认仍为单文档。

1. 确认 `engine=vscode_python`。用 `read` 查看两份临时文件。当前内容在 `active_file` 和 `text`，另一份已保存的内容在 `other_file` 和 `other_text`。追加 `interact` 才能编辑、保存或切换。逐次读回并使用新控件编号。
2. 写入并保存 `main.py` 和 `input.txt`。切换前先保存。若重开途中被暂停，恢复后重新读取 `closed_file`，对照两份内容，用本次清单的恢复操作重开。无法确认原文件或当前标签时停止。
3. 需要执行才申请 `execute`。保存两份文件后，重新核对内容并提交已保存的副本。本人在工作台逐次核对源码和标准输入，只批准本次运行。单独的受控进程执行审核过的 Python 副本，结果用本次 `run_id` 读取。不能借此提交额外脚本、命令、路径或访问编辑器终端。
4. 撤销、取消、超时或结束任务可能中断运行。先查状态再处理。需要保留副本时，由本人在结束前选「另存运行记录」。网络没有整体隔离，只运行可信代码。

## 复现开发测试

在仓库根目录使用已配置的测试标准账户、空闲的测试软件及专用样本。每次选用新输出目录。下列测试会实际运行目标程序，仅在测试构建上执行。

```powershell
$out = 'bin/acceptance/local-' + [guid]::NewGuid().ToString('N')
& ./LightSpace/Build.ps1 -CheckBuild -OutputDirectory $out
& "$out/轻境.exe" --closure
& "$out/轻境.exe" --live-agent
& "$out/轻境.exe" --test-windowed-firefox
# 在 $out 放入上文固定的运行包后
& "$out/轻境.exe" --test-chromium-shell
# 显式联网测试，访问 example.org 和 IANA，使用测试提案中核对的网络路线
& "$out/轻境.exe" --shell-public
```

其他入口必须显式设置环境变量。先独立核对本机安装文件和版本，再填写可信摘要，不能盲目信任未经核对的程序。

| 入口 | 前置条件 | 覆盖范围 |
| --- | --- | --- |
| --code-document | LIGHTSPACE_TEST_CODE 为可信 Code.exe 全路径，LIGHTSPACE_TEST_CODE_SHA256 为大写摘要 | 独立账户、只读拒绝、追加、两轮写入保存重开、暂停及清理 |
| --code-project | 同 --code-document，另需本地实验室运行包 | 双文件、部分完成恢复、拒绝未保存提交、运行报错与修正、独立核对、撤权与停止 |
| --serial-books | 独立新目录用 -CheckBuild -SerialBooks 编译，Firefox 与测试指定 AkelPad 归档 | 在离线测试页筛选和复核，关闭浏览器授权后用新任务编辑并重开核对 |
| --portable-editor | LIGHTSPACE_TEST_AKELPAD_ZIP 为测试指定的 AkelPad 归档 | 整词替换、保存、撤销与重做、提交前后中断、只读新进程重开 |
| --qal-press | LIGHTSPACE_TEST_QALCULATE_ZIP 指向固定 SHA-256 的 [Qalculate! Windows 5.13.2 便携归档](https://github.com/Qalculate/qalculate-qt/releases/expanded_assets/v5.13.0)（Qt 前端发布页 5.13.0，随包 Qt6Core 6.11.2） | 按下数字进制工具，真正打开后即撤权，核对 17 × 23 的八进制 607、十进制 391、十六进制 187 |
| --qt-press | 测试构建直接放在 bin 的一级子目录，需项目内嵌 Python 缓存，三份依赖可指定 LIGHTSPACE_TEST_QT_CACHE 离线目录，缺省使用 PyPI。均校验固定摘要 | 在专用 Qt 测试窗中核对静态与动态遮挡、同名、临界过期、正常按钮和移除遮挡后的事件 |
| --network-apps | LIGHTSPACE_TEST_PACKET 为 PacketTracer.exe 全路径，LIGHTSPACE_TEST_PACKET_SHA256 为大写摘要，LIGHTSPACE_TEST_ENSP 为 eNSP_Client.exe 全路径 | Packet Tracer 8.2.2 空白任务检查。仅在匹配已知多人联网提示时选择 No，不登录、不接受协议、不启动网络设备。eNSP 只读执行清单，要求提权时拒绝 |
| --network-edit | 同上，另需 Qt 5 扩展 | 含 --network-canvas 与 --network-menus 的图形验证，再单独申请键盘，完成临时 .pkt 保存、重开、画布与端口核对 |
| --network-config | 同 --network-edit，使用固定英文界面、测试布局与空白任务 | 两台模拟 PC 的独立 IP 配置、保存重开、逐页读回、模拟 ICMP 结果区域两次核对 |
| --qt6-calculator | 同 --qal-press，另需 Qt 6 扩展和中文测试布局 | 核对四个算式和结果区域。字体、尺寸或主题改变会触发人工复核 |
| --widget-live | Qt 5 构建及 LIGHTSPACE_TEST_QT5_ROOT | 专用控件、遮挡、对象替换、逐步撤权、模态菜单和拖动中断 |
| --akel-page | 独立编译的测试插件（见源码 `acceptance/render/akel/README.md`）及固定归档 | 仅分页输出的像素对照。未获得 AkelPad 交互窗口图 |

`LIGHTSPACE_TEST_LIFETIME=1` 可以在检查构建中记录 Job 生命周期内的前台归属采样、进程数、峰值提交量及累计 CPU 时间。不会记录个人窗口标题或内容。采样间隙仍有不确定性。

取图状态单独报告。VS Code、Packet Tracer 和 AkelPad 的通用窗口截图均曾返回 `pixels`。运行测试退出码为零不能代替图像验证或真实业务任务验收。
