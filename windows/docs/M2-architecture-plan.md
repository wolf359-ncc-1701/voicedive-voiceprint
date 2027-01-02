# VoiceDive Windows M2 架构与分阶段实施规划

- **制定日期**：2027-01-02
- **基线分支 / 提交**：`windows/native-port` @ `2d2baeb`（M1 已独立复审通过：Release 0 警告 0 错误，286/286 测试通过）
- **规划目标**：在保持 M1 安全边界与零破坏前提下，补齐 `IWindowVision`（WGC 截图 + 本地 OCR + 渐变蓝光圈）、`sherpa-onnx` 流式中文语音识别与 ONNX Runtime CAM++ v2 本地声纹过滤，并收尾 M1 复审发现的 3 项小改进。

---

## 0. 总体原则与安全红线

1. **三段小步交付（M2.1 → M2.2 → M2.3）**：每个子阶段独立编译、全量测试、独立提交并交 `勤奋认真的基米desuwa` 本地复审，复审通过前不推送 GitHub，避免大跨度改动或额度中断留下半成品。
2. **模块边界不变**：`VoiceDive.Core` 保持纯 `net8.0`（零 WPF/WinRT/COM/ONNX 依赖）；平台能力通过 `IWindowVision`、`ISpeechRecognizer`、`IVoiceprintVerifier` 接口注入。
3. **安全与隐私红线不变**：
   - 继续运行在 `asInvoker` + `uiAccess="false"`，绝不尝试绕过 UIPI、UAC、Windows Hello 或密码框。
   - 所有模型权重缓存于 `%LOCALAPPDATA%\VoiceDive\models\`（校验 SHA-256，绝不入 Git）；声纹模板使用 DPAPI（`CurrentUser`）加密存 `%APPDATA%\VoiceDive\voiceprint.dat`，录音与截图仅驻内存、用完即清理，不落盘、不进日志。
   - OCR 识别结果仅作为信息辅助，绝不合成 UIA `RuntimeId`，不能绕过 `Gate` 或实时焦点重检。
   - 声纹未注册、开关关闭、模型缺失或推理异常时一律 **fail-open**，且明确仅用于减少旁人干扰，不作为安全鉴权边界。

---

## 1. M2.1：M1 复审收尾 + `IWindowVision` 真实实现（WGC 截图 + OCR + 渐变蓝光圈）

### 1.1 M1 复审小缺陷修复
- `windows/src/VoiceDive.Platform.Windows/KeyVault.cs`：`Clear()` 改为 `if (File.Exists(file)) File.Delete(file);`，避免首次启动数据目录尚未创建时点击「清除密钥」抛出 `DirectoryNotFoundException`；补对应单元测试。
- `windows/src/VoiceDive.Core/Gate.cs`：清理 `Check(...)` 中未使用的 `userSaidIt` 参数（维持当前保守的强制核对策略，或按测试契约保持接口整洁）。

### 1.2 单窗口截图（WGC）与本地 OCR（`WindowsVision : IWindowVision`）
- `VoiceDive.Platform.Windows` 与 `VoiceDive.App` 目标框架升级至 `net8.0-windows10.0.19041.0` 以调用 WinRT 捕获与 OCR API（`VoiceDive.Core` 仍保持 `net8.0`）。
- **单窗口捕获**：通过 `IGraphicsCaptureItemInterop.CreateForWindow(hwnd)` 捕获已通过 `WindowSecurity.Inspect` 的目标窗口，复用单个 Direct3D11 设备与帧池（避免逐帧重建重型资源）。
  - 捕获前后双次核验：`OnUserDesktop()`、`WindowSecurity.Inspect(hwnd) == front`、`!FocusSecure`、`!Gate.IsHidden(...)`。
  - 视觉截图（仅当用户开启在线模型且显式看屏/视觉兜底时按需编码）：长边上限 `2560px`、JPEG 质量 `0.7`（对齐 macOS `14a76f8`），纯内存字节数组，不写磁盘。
- **本地 OCR**：接入 `Windows.Media.Ocr.OcrEngine`（优先 `zh-Hans-CN`，回退英文/系统语言），在 `ReadLabelsAsync` 中将识别行转换为窗口相对坐标的 `ScreenItem(Kind: "文字", Source: ItemSource.Text, RuntimeId: null)`，过滤敏感文本且单次上限 60 条。
- **慢脑多模态衔接**：在 `Brain.StreamAsync` 预留可选 `ReadOnlyMemory<byte>? jpegImage` 参数，仅在用户开启在线模型且 `WindowVision` 安全校验通过后发送。

### 1.3 窗口渐变蓝光圈（`GlowOverlay : IDisposable`）
- 参照 `Sources/VoiceDive/Glow.swift` 的视觉语言与交互语义：
  - 内边缘柔和渐变光圈（深蓝 `#1A2B72` → 主蓝 `#3566F0` → 天蓝 `#A7C4FF` → 冰蓝 `#D9ECFF`），支持呼吸/旋转动效，并尊重系统减弱动效设置（`SystemParameters.ClientAreaAnimation`）。
  - 窗口属性：无边框透明置顶，`WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`，完全点击穿透、绝不抢焦点、截图隐身。
  - 位置追踪：读取 `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)` 贴合真实可见边界（避开阴影偏移），正确适配 `PerMonitorV2` 多屏 DPI；会话结束、取消、最小化或目标切换时立即淡出并销毁。

### 1.4 M2.1 验收标准
- `dotnet build -c Release -warnaserror` 0 警告 0 错误，全量 xUnit 测试通过。
- 新增单测：`KeyVault.Clear()` 空目录不抛错；OCR 结果脱敏、无 `RuntimeId` 与受保护窗口拒绝捕获；`GlowOverlay` 样式标志（`WS_EX_TRANSPARENT` / `WS_EX_NOACTIVATE` / `WDA_EXCLUDEFROMCAPTURE`）回读校验；`DesktopFixture` 联调验证。

---

## 2. M2.2：`sherpa-onnx` 本机流式中文语音识别（`SherpaRecognizer : ISpeechRecognizer`）

### 2.1 架构与模型管理
- 接入 `org.k2fsa.sherpa.onnx`（Windows x64，核实 Apache-2.0/MIT 许可）实现 `SherpaRecognizer : ISpeechRecognizer`，直接消费 `Microphone` 输出的 `16 kHz` 单声道 `Float32` 音频流，零重采样、零磁盘录音。
- 模型目录：`%LOCALAPPDATA%\VoiceDive\models\asr\<model-id>\`，配置内置模型清单与 SHA-256 校验；提供设置页触发的按需下载与状态展示，绝不把权重提交入库。
- **降级策略**：模型未下载、校验失败或原生库不可用时，优雅降级至 `WindowsRecognizer` 或文字输入，并在设置页明示原因。

### 2.2 选型基准与断句对齐
- 至少对比 2 款离线流式中文/中英模型（如 Streaming Zipformer zh-en 与 Streaming Paraformer zh），记录：
  - 安静环境字错率（CER）、末字稳定延迟、连续说话断句稳定性、峰值内存占用。
- 端点检测支持 `Notebook.Pause`（0.4–3.0 秒）；输出带精确 `AudioClock` 起止时间戳的 `Utterance(Text, Start, End, FromMicrophone: true)`，供 M2.3 声纹直接切片。

### 2.3 M2.2 验收标准
- 模型缺失/损坏自动降级单测；离线合成/样例 WAV 识别与时间戳切片测试；输出评测记录 `windows/artifacts/review/M2.2-asr-bench.md`。

---

## 3. M2.3：ONNX Runtime CAM++ v2 本地声纹过滤（`CamPlusVoiceprint : IVoiceprintVerifier`）+ 许可收尾

### 3.1 算法严格对齐 `Sources/VoiceDive/Voiceprint.swift`（`14a76f8`）
- **模型与推理**：`Microsoft.ML.OnnxRuntime` 加载 CAM++ v2（输出 192 维 L2 归一化特征向量），权重缓存于 `%LOCALAPPDATA%\VoiceDive\models\voiceprint\`（SHA-256 校验，不入 Git）。
- **零增延迟并行链路**：录音回调并行写入 12 秒 `AudioRing`，ASR 不阻塞等待声纹；整句提交后按 `[Start, End]` 从 `AudioRing` 切片验证，验证不通过的他人语句直接丢弃、不送模型。
- **自适应 VAD 与短句保底**：
  - 20 ms（320 采样）帧 RMS 能量、第 10 百分位估计本底噪声，自适应门限 `min(peak * 0.5, max(minGate, peak * 0.055, noise * 2.3))`（注册 `minGate=0.00045`、实时 `minGate=0.0008`，前后 3 帧 hangover 扩张）。
  - 短口令保护：有效语音 `>= 0.16s` 但不足 CAM++ 最小帧长（`~0.36s`）时，以语段中心取 `0.42s` 上下文窗补帧，避免「停」「好」「下滑」被误拒。
- **连续性宽限**：最近 6 秒内已匹配过本人时小幅放宽实时门槛；默认实时门槛 `0.55`，支持设置页热调整。
- **注册、存储与隐私**：
  - WPF 15 秒声纹注册向导，录音仅驻内存并在提取完成后立即 `Array.Clear`，绝不落盘。
  - 192 维模板经 DPAPI 加密存 `%APPDATA%\VoiceDive\voiceprint.dat`，提供一键删除与「只识别我的声音」开关（小窗状态提示）。
  - 未注册、关闭、模型缺失或推理异常时一律 **fail-open**。

### 3.2 分发许可收尾
- 核实 `TinyPinyin.Net 1.0.2` 上游开源许可；若无法确认宽松兼容许可，在 M2.3 替换为明确 MIT/Apache-2.0 许可的轻量 CJK 拼音映射表，确保现有 `NotebookTests`（35 项）100% 保持通过。

### 3.3 M2.3 验收标准
- 覆盖 VAD、短句补帧、L2 余弦相似度、6 秒连续性、fail-open、DPAPI 声纹模板读写与一键删除全套单测；全解决方案 Release 编译 0 警告 0 错误、全量测试通过。
