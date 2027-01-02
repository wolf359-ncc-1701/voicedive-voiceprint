# VoiceDive for Windows · M2.3

Windows x64 桌面预览版。需要 .NET 8 Desktop Runtime，开发需要 .NET 8 SDK。在普通用户桌面运行，不要以管理员身份启动。此目录与仓库根目录的 macOS 工程独立。

## 第一次使用

1. 在发布目录运行 `VoiceDive.App.exe`。默认选中「仅演练」，麦克风、语音播报和在线模型均默认关闭。
2. 试试「新建标签页」「往下翻一页」「切换到深色模式」。点示例填入文字，再按 Enter。演练只在本地给出预览，不执行桌面动作或修改记忆，仍会记入汇总用量。
3. 要操作窗口，取消「仅演练」，切到目标窗口，稍停后按住 **Q + 空格** 约 0.2 秒。输入指令后按 Enter。目标有效期两分钟，每次只执行一个动作。再次按快捷键可停止当前会话。主窗口内也可按 Esc。
4. 在「设置」中选择 Windows 本机语音或 sherpa-onnx。中文短指令可先试 Zipformer 中文 14M。首次使用离线模型时点「下载模型」，等待校验通过，再勾选「按 Q + 空格启动麦克风」并保存。看到「正在听」后再说话。每次只接收一句，20 秒超时回到文字输入。浮窗上的「键入」会切到主窗口。
5. 关闭主窗口会保留托盘图标。双击图标重新打开，右键可启动或停止会话、查看用量、编辑记忆及退出。点「退出」释放快捷键和设备。

本地命令还支持「点击 + 控件名称」。只有唯一匹配时才触发。转告支持 26 组助手别名，需先定位到对应助手的输入框，核对后只写草稿，发送由用户完成。不会向终端转写转告。

## 离线语音

Windows 本机语音仍为默认选项。选择模型不会自动下载，也不会开启麦克风或在线模型。下载仅访问固定版本的 Hugging Face 模型仓库及其文件分发服务。缓存目录为 `%LOCALAPPDATA%\VoiceDive\models\asr\<model-id>\`。已缓存时可离线使用。每次启动逐文件校验 SHA-256，缺失、损坏或运行库不可用时转用 Windows 语音，仍不可用则改为文字输入。设置页会显示原因。识别过程中若中断，会丢弃本条音频并转为键入。

可在「记忆.md」中加入一行 `- 停顿：0.8 秒` 调整断句，范围为 0.4 至 3.0 秒，默认 0.65 秒。详见 [M2.2 模型、测试与实测数据](docs/M2.2-ASR.md)。

## 只识别我的声音

1. 在「设置 → 声纹过滤」中下载 CAM++ 模型。缓存通过校验后，点「录入声纹」。进入向导不会开始收音。
2. 在安静环境点「开始录音 · 15 秒」，用平时说话的音量朗读提示或自由说话。按 Esc、切页、最小化或关闭窗口可取消。录入成功后自动开启过滤，快捷键收音仍须单独启用。
3. 默认匹配门槛为 0.55，范围为 0.30 至 0.80。数值越高越严格。开关和门槛即时保存。关闭过滤保留模板，点「删除声纹」会立即清除本机模板并关闭过滤，保留通用模型。

**声纹只用于减少旁人干扰，不能验证身份。** 未注册、关闭、模型缺失或推理异常时不拦截语音。已经明确判为不匹配的指令会在规划前丢弃。使用前请留意浮窗提示，在可信环境试用。详见 [声纹实现与验证](docs/M2.3-voiceprint.md)。

## 数据与确认

- 低级键盘钩子只暂存 Q 和空格。其余按键只用于判断是否在连续输入，不还原文本。指令采集使用内存中的 16 kHz 单声道 Float32 环形缓冲，最长 12 秒，停止时清空。声纹录入单独使用 15 秒内存缓冲，原始录音不落盘。只有 192 维模板使用当前 Windows 用户的 DPAPI 加密保存到 `%APPDATA%\VoiceDive\voiceprint.dat`。
- `%APPDATA%\VoiceDive` 下的 `记忆.md` 可手动编辑，`settings.json` 存偏好，`usage.json` 存按日汇总的用量。`openrouter.dpapi` 使用当前 Windows 用户的 DPAPI 加密。密钥框不会回填，留空保存沿用旧值。「测试连接」会向 OpenRouter 验证密钥。
- 开启在线模型后，本地未命中时可将指令文本、记忆条目、当前窗口标题、筛选后的控件标签及必要的窗口截图发给 OpenRouter。原始录音不上传。请勿在敏感界面使用或把机密写入记忆。系统代理和直连均可用作网络路径。费用只统计响应中包含的 usage，不能替代服务商账单。
- 模型动作、输入、打开网址和敏感动作均需在浮窗核对，20 秒无响应自动取消。密码框、敏感进程、不可验证的窗口或更高完整性目标一律停止。UIA 操作前重新校验窗口、焦点和控件。无法验证时不会尝试绕过限制。已发出的操作无法通过「停止」撤回。
- 单窗口截图仅在内存处理。截图前后都会校验目标，本机 `Windows.Media.Ocr` 只能提供文字线索，不会合成 UIA `RuntimeId`。蓝色光圈不抢焦点，可点击穿透。模型批量动作不会自动连跑。

## 开发与验证

在本目录用 PowerShell 执行以下命令。若使用便携 SDK，先把其目录放在本次终端的 PATH 首位，并把 DOTNET_ROOT 指向同一目录。

```powershell
dotnet restore VoiceDive.Windows.sln --locked-mode
dotnet build VoiceDive.Windows.sln -c Release --no-restore -warnaserror
dotnet test VoiceDive.Windows.sln -c Release --no-build
dotnet publish src\VoiceDive.App -c Release --no-restore --no-self-contained -p:DebugType=None -p:DebugSymbols=false -o artifacts\VoiceDive-M2.3-win-x64
```

`src/VoiceDive.Core` 包含口令、记忆、Gate、决策协议和 Brain。`src/VoiceDive.Platform.Windows` 包含 UIA、输入、应用索引、采集、语音和凭据。`src/VoiceDive.App` 负责 WPF 界面和会话控制。`tests/` 包含三个 xUnit 项目及独立 WPF 测试窗口。

全量测试需要已解锁的交互桌面，期间不要抢占测试窗口焦点。下载测试使用模拟 HTTP。缓存两套 Zipformer 与 CAM++ 并安装普通话桌面语音后，测试前设置 `$env:VOICEDIVE_TEST_ASR = '1'` 和 `$env:VOICEDIVE_TEST_VOICEPRINT = '1'`。未设置时，依赖这些模型的集成测试会跳过。全量测试结束后单独运行宿主联调，避免两个窗口争夺焦点。

```powershell
$env:VOICEDIVE_TEST_DESKTOP = '1'
try {
    dotnet test tests\VoiceDive.App.Tests -c Release --no-build --filter 'FullyQualifiedName~WindowTests'
} finally {
    Remove-Item Env:VOICEDIVE_TEST_DESKTOP
}
```

联调使用快捷键回调的同一入口，限制到测试窗口进程，禁用全局输入和外部启动。它检查真实按钮调用、拒绝删除、密码框拦截、浮窗不激活和截图排除标志。若设置 `VOICEDIVE_TEST_RENDER` 为本机目录，还会保存测试界面的渲染图。真实键盘、输入法、语音准确率和不同应用 UIA 兼容性需要另行试用。

## 依赖

版本见各工程的 `packages.lock.json`。运行时依赖包含 NAudio.Core / NAudio.Wasapi 2.2.1、System.Speech / System.Security.Cryptography.ProtectedData 8.0.0、[sherpa-onnx 2.0.4](https://www.nuget.org/packages/org.k2fsa.sherpa.onnx/2.0.4) 和 [TinyPinyin.Net 1.0.2](docs/Pinyin-license.md)。语音与声纹共用一份 ONNX Runtime。原项目许可见仓库根目录 LICENSE。本包仅供本地复审，未签名，不含模型权重。
