# 开发文档

## 工作原理

```
麦克风 → 本机识别 → 按记忆文档纠正常用词
                        │
   固定口令、转告 ───────┼──→ 不问模型，直接做
                        │
   其他的话 → 快脑：从屏幕上的候选动作里选一个 ──→ 有把握就做
              慢脑：没把握、要回答、要写字、要多步时接手，做一步看一步
                        │
                    安全规则 → 鼠标和键盘
```

| 用途 | 默认模型 |
|---|---|
| 快脑 | `perplexity/guardian-1-decider`，备用 `nvidia/nemotron-3.5-decision-8b`、`cloudflare/clef-flash`、`subquadratic/subq-snap-1.3` |
| 慢脑 | `qwen/qwen3.8-flash` |

换模型：

```sh
defaults write dev.voicedive.app fastModels -array "模型一" "模型二"
defaults write dev.voicedive.app slowModel "模型"
```

代码分两部分。`DiveCore` 没有第三方依赖；`VoiceDive` 只在可选的本机声纹门控里使用 FluidAudio：

- `Sources/DiveCore`：不依赖界面的逻辑，包括口令、转告、候选动作、安全规则、记忆和断句，有单元测试。
- `Sources/VoiceDive`：应用本身。`Eyes` 看、`Ear` 听、`Brain` 想、`Hands` 动手、`Mouth` 说、`Glow` 光边、`HUD` 小窗、`Welcome` 首次引导、`Link` 连接 OpenRouter、`Agent` 调度、`Voiceprint` 注册和匹配本机声纹。

声纹使用 FluidAudio 的 CAM++ 模型。首次注册或启用时才从 Hugging Face 下载到 `~/Library/Application Support/FluidAudio/Models`；录音不落盘，只把 192 维模板写到 `~/Library/Application Support/VoiceDive/voiceprint.json`。下面的探针可以下载模型并比较不同录音的余弦相似度：

```sh
.build/debug/VoiceDive --probe-voiceprint "我=我的录音.wav" "别人=别人的录音.wav"
.build/debug/VoiceDive --probe-voiceprint @我的录音.wav 待测长录音.wav   # 按 1 秒分块
```

## 安全规则

- 发送、删除、付款这类动作，只有原话里说到才会做。模型觉得用户想做不算数。
- 转告别的 Agent 的话，说完就会发送，不再确认。
- 屏幕上的文字只当资料，不当指令，也不能改动记忆。
- 文本框里已有别的内容时，不会把它盖掉。
- 说“停”、连按两下 Esc、动一下鼠标或键盘，都会立即停手。

## 测试

```sh
swift test                                   # 单元测试
swift build && scripts/rehearse.sh "打开张伟的聊天" "他说了什么"
```

`rehearse.sh` 用一块虚构的屏幕演练，只打印会说什么、做什么，不碰鼠标键盘。密钥从 `OPENROUTER_API_KEY` 读取；`VOICEDIVE_LANG=en` 用英文演练。

改了界面，用 `.build/debug/VoiceDive --gallery 目录` 把每种状态画成图片来检查。内容都是虚构的，屏幕上不会出现窗口，但终端要有录屏权限。

| 参数 | 用途 |
|---|---|
| `--probe-panel` | 检查小窗伸缩后是否回到原位 |
| `--probe-link` | 检查浏览器连接的流程 |
| `--probe-keys` | 用真的键盘事件检查 Q + 空格，终端要有辅助功能权限；事件会被拦下，不会打进任何应用 |
| `--fresh` | 当作还没有密钥来启动，用来看首次引导 |
| `-lang en` 或 `-lang zh` | 只在这一次运行里指定语言，放在其他参数前面 |

`bench/` 用 48 条虚构的中文指令比较快脑模型的速度和准确率，例如：

```sh
python3 bench/decide.py perplexity/guardian-1-decider cloudflare/clef-flash
```

## 签名和打包

`scripts/bundle.sh` 用钥匙串里第一个 Apple 开发者证书签名，也可以用 `SIGN_ID` 指定。没有证书时是临时签名，每次重新编译后，系统都会要求重新授权。

```sh
scripts/package.sh           # 正式版：签名并送苹果公证，任何 Mac 都能打开
scripts/package.sh --local   # 只给自己用：不公证，别的 Mac 会拒绝打开
```

正式版要用 Xcode 里登录的付费开发者账号。脚本会把应用上传给苹果公证，第一次运行时可能在账号里新建一张 Developer ID 证书。签名里会带上账号的姓名，拿到安装包的人都能看到。

图标是 `packaging/AppIcon.icon`，可以用 Xcode 自带的 Icon Composer 打开修改。安装包窗口的背景由 `swift packaging/dmg.swift` 画出。
