# VoiceDive Windows 迁移方案

对应源码：`voiceprint` 分支，提交 `14a76f8`（2027-01-02 复核）

目标：保留 VoiceDive 的语音交互、记忆纠错、OpenRouter 快慢脑、本地声纹、安全门禁和桌面操控能力，用 Windows 原生接口重新实现宿主与平台层。

结论：可行，但属于原生重写，不是把 Swift 工程直接编译到 Windows。可复用的是产品逻辑、规则、协议、提示词和数据格式；macOS 宿主、UI、权限、音频、读屏与输入层都需要替换。

版本说明：本方案最初整理于 `d002610`；本次已对照 `14a76f8` 的并行声纹环形缓冲、整句验证、单路预热、安全门禁增强和界面更新。旧版本提交已经包含在 `14a76f8` 的历史中。

## 1. 目标与边界

第一阶段面向 Windows 11 x64，先覆盖传统 Win32 应用、Chrome/Edge 和常见 Electron 应用。

不默认支持以下场景：

- UAC 安全桌面、Windows Hello、凭据输入框。
- 需要绕过 UIPI、DRM 或系统保护才能操作的窗口。
- 无 UI Automation 信息的游戏或纯自绘界面；这部分只做 OCR/视觉兜底。
- 开机自启后后台常驻执行无人确认的高风险操作。

## 2. 推荐技术栈

| 层 | 推荐技术 | 说明 |
|---|---|---|
| 语言与运行时 | C# + .NET LTS | 适合 Win32、COM、WinRT 互操作，测试和交付成本低 |
| 主程序与托盘 | WPF | 托盘、透明分层窗口、全局钩子和 Win32 互操作更直接 |
| 核心逻辑 | 独立 `VoiceDive.Core` 类库 | 不依赖 UI，便于单元测试和后续复用 |
| Win32 互操作 | CsWin32 或集中 P/Invoke 封装 | 避免把 P/Invoke 散落在业务代码中 |
| 音频采集 | WASAPI，可用 NAudio 封装 | 16 kHz 单声道处理，保留原始设备采样率再重采样 |
| 本机语音识别 | sherpa-onnx 流式中文模型并做选型评测 | 备选 Windows Speech；以中文准确率、首字延迟和资源占用为准 |
| 声纹 | ONNX Runtime 运行 CAM++ v2 | 保持 16 kHz、分块和自适应能量门限 |
| 屏幕捕获 | Windows.Graphics.Capture | 按窗口或显示器捕获，不默认全屏录制 |
| OCR | Windows.Media.Ocr 或 PaddleOCR | 作为 UI Automation 的补充，不取代结构树 |
| 桌面操控 | UI Automation 优先，SendInput 兜底 | Pattern 操作比坐标点击稳定 |
| 语音合成 | Windows.Media.SpeechSynthesis 或 SAPI | 预热语音引擎，支持立即停播 |
| 密钥存储 | Windows Credential Manager 或 DPAPI | OpenRouter 密钥不写配置和日志 |
| 测试 | xUnit + 受控桌面测试程序 | 覆盖 Gate、纠错、任务状态机和 UI 集成 |

不建议用 Swift on Windows 强行复刻主程序。Swift 在 Windows 上可以编译纯逻辑，但 UI、语音、捕获、UIA、COM 和全局输入都仍需额外桥接，最终复杂度高于直接用 C# 重写。

## 3. 模块映射

### 3.1 可直接迁移的纯逻辑

以下内容保持行为和数据格式，翻译或重写为 `VoiceDive.Core`：

- `Reflex`：固定口令、系统动作和无模型快捷通道。
- `Notebook`：常用词、拼音模糊纠错、记忆文档解析与写回。
- `Gate`：密码区、高风险动作、用户明确授权和确认规则。
- `Relay`：把一句原话转交给另一个 AI Agent。
- `Usage`：token、费用、每日统计。
- `Decision`：候选动作、置信度、排序和去重。
- `Chord`：Q + Space 判定状态机。

建议同时建立一套跨语言 JSON 样例，确保 macOS 与 Windows 对同一输入产生相同结构化决策。

### 3.2 快脑与慢脑

保留 OpenRouter 直连逻辑、SSE 流式解析、快慢模型路由、Token 与费用统计。

Windows 端需要重写 HTTP 客户端和并发取消，但请求格式、系统提示词和返回协议可以原样沿用。敏感信息只从 Credential Manager 读取，不进入日志。

`14a76f8` 之后，快脑第一次选路会同时探测系统代理与直连，选定可用线路后默认复用；只有冷启动、线路降级、失败或过慢时才回退到另一线路或下一模型。Windows 原型应先移植这种“预热后优先单路”的行为，不必默认每次请求都双发。

### 3.3 音频与语音识别

替代 macOS 的 `AVAudioEngine + SpeechAnalyzer`：

1. 通过 WASAPI 采集默认输入设备的 PCM。
2. 统一转为 16 kHz、单声道、Float32。
3. 做回声消除或至少做合理的降噪与端点检测。
4. 送入本地流式语音识别器。
5. 将识别结果交给 `Notebook` 纠错，再进入固定口令或模型路由。

选型时至少比较两种中文流式模型。验收指标包括：

- 安静环境中文字错误率。
- 正常语速下最后稳定字出现延迟。
- 持续说话时的断句稳定性。
- 8 GB 内存机器的峰值占用。
- 是否有可分发许可证，模型文件能否离线缓存。

### 3.4 声纹

保持当前 `14a76f8` 方案：

- CAM++ v2，192 维 embedding，经 FluidAudio 0.18.8 在本机推理。
- 16 kHz 单声道；采集线程把音频并行写入默认 12 秒的 Float32 环形缓冲，识别链路不等声纹推理。
- 每句提交后按该句时间范围取音频做整句相似度验证；短命令会保留上下文并补足模型最小帧数，刚匹配过的本人可使用短暂连续性与短句回退。
- 20 ms 能量帧、按峰值和本底噪声自适应门限；实时门限不是固定常数，最近 6 秒匹配成功还会小幅放宽。
- 15 秒注册，注册采集与实时识别共用匹配的语音处理链，注册门槛低于实时匹配门槛；配置和开关可热更新。
- 未注册、声纹关闭、模型失败或推理异常时 fail-open，避免整机语音功能不可用；其他声音被过滤时不会把语句交给模型。

Windows 实现使用 ONNX Runtime 加载 CAM++，用 WASAPI 采集并复刻环形缓冲、整句验证和自适应门限。模板保存在 `%APPDATA%\VoiceDive\voiceprint.dat`，可用 DPAPI 加密。

若模型版本、预处理和归一化完全一致，可尝试导入 macOS 的 `voiceprint.json` 做兼容验证；正式发布仍建议重新录入，避免采样链路差异导致误拒。

### 3.5 读屏与理解窗口

macOS 的 `ScreenCaptureKit + AXUIElement` 替换为两层：

1. **结构层**：UI Automation 读取前台窗口、控件树、名称、类型、边界、焦点、值和可用 Pattern。
2. **视觉层**：Windows.Graphics.Capture 截图，必要时做 OCR 或多模态理解。

默认先用 UIA；只有控件缺失、坐标目标无名称或用户明确询问画面时，才采集截图。截图和 OCR 结果只在本地处理，发送到模型前遵守现有隐私规则。

macOS 端在 `14a76f8` 中复用 `CIContext`、关闭中间缓存，并把用于模型的截图长边限制在 2560 像素后以 JPEG 质量 0.7 编码。Windows 端同样应复用 Direct3D/Direct2D 设备、限制截图尺寸并避免逐帧创建重型资源，否则慢脑读取和编码会成为新的延迟热点。

重点处理 Chrome 的 `IAccessible2`/UIA 桥接、Electron 的无障碍树、微信等自绘控件，以及高 DPI、多显示器坐标转换。

### 3.6 桌面操控

优先级从高到低：

1. UI Automation 的 `InvokePattern`、`ValuePattern`、`SelectionItemPattern`、`ScrollPattern`、`TogglePattern`。
2. 聚焦控件后使用 `SendInput`。
3. 截图坐标点击，仅作为视觉兜底。

文本输入使用 `KEYEVENTF_UNICODE`，避免中文输入法拦截。发送前重新确认前台进程、窗口和焦点控件没有变化。

读取到元素不等于批准操作。每次真正执行副作用前，仍要通过 `Gate`：

- 密码框 `IsPassword=true` 时禁止读取和输入。
- UAC、Windows Hello、凭据窗口、锁屏禁止操作。
- 发送、删除、付款、发布、提交等高风险动作必须来自用户原话。
- 移植 `Gate.asked` 的否定与只读意图过滤：“不要发”“先别删”“已发送”“发了什么”等不能当成新的授权；取消先前意图后只接受后续明确命令。
- 对可能提交或发送的按键单独确认：macOS 当前特别保护 `⌘↩`、`⌘⇧D`，以及输入后、终端和聊天窗口中的回车；Windows 对应检查 `Ctrl+Enter`、`Alt+S` 和聊天/终端中的回车，同时保留删除、退出、关闭等高影响快捷键的保护。
- 目标进程完整性级别高于自身时返回“需要手动操作”，不尝试绕过 UIPI。
- 操作前重新定位控件，不能只依赖截图坐标或旧元素 ID。

### 3.7 全局 Q + Space

`RegisterHotKey` 不支持“无修饰键 Q，然后 Space”这种组合。建议使用低级键盘钩子：

- 只观察 Q、Space 和当前组合状态。
- 不记录、持久化或上传其他按键。
- Q 不单独拦截，避免影响正常打字。
- Space 仅在已按住的 Q 后、且符合时效窗口时处理。
- 钩子回调不做网络和磁盘 IO。

全局钩子和 SendInput 可能触发杀毒软件启发式检测，需要签名安装包并提交误报审查。

### 3.8 HUD、托盘与窗口光圈

- 托盘使用 WPF `NotifyIcon` 和原生菜单。
- HUD 使用透明、置顶、无激活的分层窗口。
- 光圈使用每显示器 overlay 窗口，设置 `WS_EX_TRANSPARENT` 和 `WS_EX_NOACTIVATE`，不抢焦点。
- 使用 DWM 窗口边界和圆角信息贴合目标窗口。
- 需要截屏隐身时调用 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`。
- 显示器变化、DPI 变化、窗口移动时重算覆盖区域。

### 3.9 应用索引与启动

替代 `AppIndex`：

- 扫描开始菜单 `.lnk` 和卸载注册表项。
- 读取 `App Paths`。
- 通过 `shell:AppsFolder` 和 AppUserModelID 索引 Microsoft Store/UWP 应用。
- 用规范化稳定 ID 作为主键，显示名、本地化名、历史别名作为辅助索引。
- 启动使用 ShellExecute 或激活已运行实例，不依赖 exe 文件名猜测。

### 3.10 记忆与数据目录

记忆文档继续用 Markdown，兼容现有格式：

```text
%APPDATA%\VoiceDive\记忆.md
```

usage 使用 JSON，配置使用版本化 JSON。记忆文档不存密码、API Key、银行卡号。现有 macOS 记忆文件可直接复制。

### 3.11 密钥与设置

- OpenRouter Key 存 Windows Credential Manager；或者用 DPAPI 加密后存用户目录。
- 不用明文 `.env` 或配置文件保存生产密钥。
- 设置页提供替换、清除、测试连接，不显示完整 Key。

### 3.12 自动更新与安装

使用签名 MSIX 或签名安装程序，Binaries 放 `Program Files`，用户数据放 `%APPDATA%`。

Windows 不会像 macOS TCC 那样把权限按 ad-hoc 二进制哈希绑定，更新后不会重复出现“旧版本占用权限”的问题。仍需保留版本号、回滚包和更新签名校验。

## 4. 推荐项目结构

```text
VoiceDive.Windows.sln
src/
  VoiceDive.Core/                纯逻辑、模型、协议、规则
  VoiceDive.Platform.Windows/    WASAPI、UIA、Capture、SendInput、Credential
  VoiceDive.App/                 WPF 宿主、托盘、HUD、设置页
tests/
  VoiceDive.Core.Tests/
  VoiceDive.Platform.Windows.Tests/
  VoiceDive.DesktopFixture/      可控测试窗口与被控应用
```

`Core` 不引用 WPF、COM 或 WinRT。平台层只通过接口向 Core 提供音频块、窗口快照、动作结果和权限状态。

## 5. 安全设计

Windows 没有与 macOS TCC 完全对应的应用权限模型，但安全边界没有消失：

- 默认普通完整性运行，不启用 `uiAccess=true`。
- 不向管理员窗口静默发送输入。
- 不读取、不操作密码框和凭据窗口。
- 屏幕内容、网页内容和聊天内容永远是不可信数据，不能改变 Gate 规则。
- 模型只能提出动作，不能扩大权限、跳过确认或修改记忆中的安全规则。
- 所有日志只写匿名动作、耗时、状态和 token，不写屏幕正文、录音和密钥。
- 声纹模板属于生物特征数据，只存本机，提供一键删除。

## 6. 分阶段计划

### 阶段 0：技术验证，2 到 3 天

- 低级键盘钩子识别 Q + Space。
- WASAPI 麦克风采集与 16 kHz 转换。
- OpenRouter 快脑流式调用。
- 最简单 WPF HUD 和 TTS。

通过条件：一次快捷键能稳定触发，停手后不残留按键或音频占用。

### 阶段 1：核心 MVP，1 到 2 周

- 移植 `Reflex`、`Notebook`、`Gate`、`Usage`。
- 本地流式语音识别。
- 记忆纠错和固定口令。
- 快慢脑路由。
- 应用索引与启动。

通过条件：常用口令不调用云端；30 条固定测试语句决策与 macOS 版一致。

### 阶段 2：桌面操控，2 到 4 周

- UIA 前台窗口与控件树读取。
- Invoke/Value/Scroll/Toggle 操作。
- SendInput 文本输入与键盘动作。
- Windows.Graphics.Capture 和 OCR 兜底。
- 高风险动作 Gate 和操作前重新定位。

通过条件：Chrome、记事本、资源管理器完成既定任务；密码框和高完整性窗口零误操作。

### 阶段 3：声纹，1 到 2 周

- ONNX Runtime 接入 CAM++。
- 15 秒注册与自适应门限。
- 并行 16 kHz 环形缓冲、整句验证、短句回退与连续性 hangover。
- 模板保存、删除与失败放行。

通过条件：本人正常语速识别率达标；近音他人测试集误收率不高于 macOS 版；模型不可用时不影响正常使用。

### 阶段 4：可日常使用，3 到 6 周

- HUD、托盘、光圈、多显示器和高 DPI。
- 暂停/恢复、取消、任务状态与独立验收。
- 签名安装包、自动更新、崩溃恢复。
- 杀毒软件误报处理。
- 长任务与多应用流程测试。

总体估算：有经验的一名桌面工程师，原型约 2 到 3 天，核心 MVP 约 2 周，达到中文环境可日常使用约 2 到 3 个月。

## 7. 验收清单

- Q + Space 触发不干扰正常中文输入。
- 拔插/切换麦克风后能恢复采集。
- 本地 ASR 断网可用，云端只负责需要理解或生成的请求。
- 声纹关闭、模型失败或未注册时 fail-open。
- 密码框、UAC、Windows Hello 和提权窗口绝不操作。
- 发送、删除、付款必须得到用户原话授权。
- 焦点漂移后不把文字打进错误窗口。
- 目标窗口关闭、移动或最小化后动作安全失败。
- 所有高风险动作有明确结果和可理解的播报。
- 日志不包含录音、屏幕正文、聊天内容和 API Key。
- 更新安装不需要重新处理旧权限身份。

## 8. 主要风险

| 风险 | 应对 |
|---|---|
| UIA 在 Electron/自绘应用中信息缺失 | OCR/视觉兜底，并记录各应用成功率 |
| 全局键盘钩子被杀毒软件误报 | 只做最小监听、签名、代码签名和误报申报 |
| 本地中文 ASR 延迟或内存偏高 | 做两套模型基准，按机器配置分级 |
| SendInput 受 UIPI 限制 | 对提权窗口 fail-closed，不做注入绕过 |
| 多显示器和 DPI 坐标错位 | 统一使用物理像素，建立坐标转换测试 |
| 长任务误报完成 | 保留每类任务的确定性验收器和状态机 |
| 生物特征合规 | 本地保存、明确告知、可删除、不上传 |

## 9. 最终建议

采用 C#/.NET + WPF 做 Windows 原生版本，把纯逻辑拆入独立 Core，平台接口全部通过适配层接入。先完成“语音进入模型并安全操作单个普通窗口”的闭环，再扩到 OCR、声纹和复杂任务。

不要先搬 SwiftUI 界面，也不要一开始接全量桌面自动化。Windows 版的成败取决于三件事：中文流式识别延迟、UI Automation 覆盖率，以及 Gate 对高风险窗口和动作的硬约束。
