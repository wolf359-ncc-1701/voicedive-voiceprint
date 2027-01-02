# VoiceDive for Windows · M1

Windows x64 桌面预览版。需要 .NET 8 Desktop Runtime，开发需要 .NET 8 SDK。在普通用户桌面运行，不要以管理员身份启动。此目录与仓库根目录的 macOS 工程独立。

## 第一次使用

1. 在发布目录运行 `VoiceDive.App.exe`。默认选中「仅演练」，麦克风、语音播报和在线模型均默认关闭。
2. 试试「新建标签页」「往下翻一页」「切换到深色模式」。点示例填入文字，再按 Enter。演练只在本地给出预览，不执行桌面动作或修改记忆，仍会记入汇总用量。
3. 要操作窗口，取消「仅演练」，切到目标窗口，稍停后按住 **Q + 空格** 约 0.2 秒。输入指令后按 Enter。目标有效期两分钟，每次只执行一个动作。再次按快捷键可停止当前会话。主窗口内也可按 Esc。
4. 「设置」可选用 Windows 本机语音识别。打开后，每次会话只接收一句，20 秒超时或引擎不可用时回到文字输入。**尚无声纹过滤**，请在安静、可信的环境试用。无激活浮窗上的「键入」会切到可聚焦的主窗口，避免浮窗抢走目标焦点。
5. 关闭主窗口会保留托盘图标。双击图标重新打开，右键可启动或停止会话、查看用量、编辑记忆及退出。点「退出」释放快捷键和设备。

本地命令还支持「点击 + 控件名称」。只有唯一匹配时才触发。转告支持 26 组助手别名，需先定位到对应助手的输入框，核对后只写草稿，发送由用户完成。不会向终端转写转告。

## 数据与确认

- 低级键盘钩子只暂存 Q 和空格。其余按键只用于判断是否在连续输入，不还原文本。麦克风帧进入内存中的 16 kHz 单声道 Float32 环形缓冲，最长 12 秒，停止时清空。
- `%APPDATA%\VoiceDive` 下的 `记忆.md` 可手动编辑，`settings.json` 存偏好，`usage.json` 存按日汇总的用量。`openrouter.dpapi` 使用当前 Windows 用户的 DPAPI 加密。密钥框不会回填，留空保存沿用旧值。「测试连接」会向 OpenRouter 验证密钥。
- 开启在线模型后，本地未命中时可将指令、记忆条目、当前窗口标题及筛选后的控件标签发给 OpenRouter。请勿在敏感界面使用或把机密写入记忆。系统代理和直连均可用作网络路径。费用只统计响应中包含的 usage，不能替代服务商账单。
- 模型动作、输入、打开网址和敏感动作均需在浮窗核对，20 秒无响应自动取消。密码框、敏感进程、不可验证的窗口或更高完整性目标一律停止。UIA 操作前重新校验窗口、焦点和控件。无法验证时不会尝试绕过限制。已发出的操作无法通过「停止」撤回。
- M2.1 已接入单窗口内存截图（长边 ≤ 2560、JPEG 0.7，前后双次安全校验）、本机 `Windows.Media.Ocr` 兜底（绝不合成 UIA `RuntimeId`）与点击穿透的渐变蓝光圈（`WS_EX_TRANSPARENT` + `WS_EX_NOACTIVATE` + `WDA_EXCLUDEFROMCAPTURE`）。`sherpa-onnx` 与 `CAM++` 声纹仍在 M2.2/M2.3 接入。模型批量动作不会自动连跑。

## 开发与验证

在本目录用 PowerShell 执行以下命令。若使用便携 SDK，先把其目录放在本次终端的 PATH 首位，并把 DOTNET_ROOT 指向同一目录。

```powershell
dotnet restore VoiceDive.Windows.sln --locked-mode
dotnet build VoiceDive.Windows.sln -c Release --no-restore -warnaserror
dotnet test VoiceDive.Windows.sln -c Release --no-build
dotnet publish src\VoiceDive.App -c Release --no-restore --no-self-contained -p:DebugType=None -p:DebugSymbols=false -o artifacts\VoiceDive-M1-win-x64
```

`src/VoiceDive.Core` 包含口令、记忆、Gate、决策协议和 Brain。`src/VoiceDive.Platform.Windows` 包含 UIA、输入、应用索引、采集、语音和凭据。`src/VoiceDive.App` 负责 WPF 界面和会话控制。`tests/` 包含三个 xUnit 项目及独立 WPF 测试窗口。

全量测试需要已解锁的交互桌面，期间不要抢占测试窗口焦点。模型测试只用模拟 HTTP，Windows Speech 测试只输入合成静音。另可在全量测试结束后单独运行宿主联调，避免两个窗口争夺焦点。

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

版本见各工程的 `packages.lock.json`。运行时依赖包含 NAudio.Core / NAudio.Wasapi 2.2.1、System.Speech / System.Security.Cryptography.ProtectedData 8.0.0 和 TinyPinyin.Net 1.0.2。原项目许可见仓库根目录 LICENSE。本包仅供本地复审，未签名。TinyPinyin.Net 1.0.2 的本地 NuGet 元数据未声明许可，外部分发前应核实。
