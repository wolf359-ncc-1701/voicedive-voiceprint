<div align="center">

<a href="https://github.com/KinGao294/voicedive">
  <img src="docs/poster.en.png" alt="VoiceDive: say it, your Mac does it" width="100%" />
</a>

<h1>VoiceDive</h1>
<p><strong>The Open Take on SkyDive · Control Your Mac Hands-Free by Voice</strong></p>

<p>
  Let go of the mouse. Press <kbd>Q</kbd> + <kbd>Space</kbd> once (hold Q, tap Space), then just talk.<br />
  <strong>No ChatGPT subscription required</strong> — connect OpenRouter and run for ~$0.20 an hour non-stop. <strong>It talks back, remembers your words, and even handles WeChat without crashing.</strong>
</p>

<p>
  <a href="https://github.com/KinGao294/voicedive/releases/latest/download/VoiceDive.zip"><img src="https://img.shields.io/badge/⬇️%20Download-VoiceDive.zip%20(~2%20MB)-0071E3?style=for-the-badge" alt="Download VoiceDive.zip" /></a>
</p>

<p>
  <a href="https://github.com/KinGao294/voicedive/releases/latest"><img src="https://img.shields.io/github/v/release/KinGao294/voicedive?style=flat-square&color=10B981" alt="Latest Release" /></a>
  <a href="#up-and-running-in-3-minutes"><img src="https://img.shields.io/badge/macOS-26%2B%20Apple%20Silicon-0071E3?style=flat-square&logo=apple&logoColor=white" alt="macOS 26+ Apple Silicon" /></a>
  <a href="Package.swift"><img src="https://img.shields.io/badge/Swift-6.2%20%C2%B7%20Zero%20Deps-F05138?style=flat-square&logo=swift&logoColor=white" alt="Swift 6.2 Zero Dependencies" /></a>
  <a href="https://openrouter.ai"><img src="https://img.shields.io/badge/Powered%20by-OpenRouter-6366F1?style=flat-square" alt="Powered by OpenRouter" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0-0EA5E9?style=flat-square" alt="PolyForm Noncommercial 1.0" /></a>
  <a href="https://github.com/KinGao294/voicedive/stargazers"><img src="https://img.shields.io/github/stars/KinGao294/voicedive?style=flat-square&color=F59E0B&logo=github" alt="GitHub Stars" /></a>
</p>

<p>
  <a href="README.md">简体中文</a> &nbsp;|&nbsp; <strong>English</strong>
</p>

<p>
  <strong><a href="https://github.com/KinGao294/voicedive/releases/latest/download/VoiceDive.zip">Download</a></strong> ·
  <a href="#why-voicedive">vs. Official SkyDive</a> ·
  <a href="#four-core-features">Core Features</a> ·
  <a href="#real-cost-about-20-cents-an-hour">Cost Breakdown</a> ·
  <a href="#up-and-running-in-3-minutes">3-Minute Install</a> ·
  <a href="#personalization">Voice &amp; Memory</a> ·
  <a href="#architecture--privacy">Architecture &amp; Privacy</a> ·
  <a href="#faq">FAQ</a>
</p>

</div>

---

<div align="center">

<img src="docs/demo.gif" alt="Live demo: asking for a poem about the deep sea puts one into the document" width="820" />

<sub>Recorded on a real Mac: asking for a deep-sea poem writes it straight into the document (a few seconds of waiting were trimmed).</sub>

</div>

---

## Why VoiceDive

OpenAI's [SkyDive](https://openai.com/index/meet-skydive/) is genuinely brilliant — you talk to your computer and it opens apps, clicks buttons, and browses pages without you touching a mouse. The catch? **Most people can't use it.** It's gated behind ChatGPT Pro or Business Premium, and even if you pay, [OpenAI's own estimate](https://openai.com/index/meet-skydive/) puts a full week's Pro 100 allowance at roughly **5 hours** (~**43 minutes/day**, counting idle listening time). Having to ration every sentence ruins the magic of talking to your Mac.

**VoiceDive** removes the paywall and fills in what was missing. Written in native Swift with an optional open-source FluidAudio/CAM++ voiceprint filter, it runs on your own [OpenRouter](https://openrouter.ai) key with **no monthly subscription and no weekly cap**:

| Feature | VoiceDive (Open Edition) | Official OpenAI SkyDive |
| :--- | :--- | :--- |
| **Access & Cost** | **No ChatGPT plan needed** — pay-as-you-go via OpenRouter, **~$0.20 / hour non-stop** ² | Requires ChatGPT Pro or Business Premium ¹ (~5–25 hrs/week cap) |
| **WeChat Compatibility** | **Tested & stable**: opens WeChat, sends messages, and grabs red packets locally | Crashes on opening WeChat (tested by author) |
| **Spoken Feedback** | **Talks back out loud** + on-screen text; customizable persona (default *"As you wish"* / *「奴才遵旨」*) | On-screen text only, silent |
| **Visual Control Cue** | **Blue gradient glow ring** wraps the exact window being controlled | No clear active-window border cue |
| **Persistent Memory** | **Local Markdown memory doc** — teach a word or habit once (*"Ouka = Orca"*), kept forever | Not mentioned by OpenAI |
| **AI Agent Relay** | Built-in **zero-model relay to 26 AI agents** (Grok Bot, Codex, Claude, Cursor, etc.) | Not built for third-party agent delegation |
| **Transparency** | **Full source code**, live usage stats, swap models via `defaults`, inspect safety gates | Closed black box |
| **Overall Smarts** | ~70% of official (honest self-assessment — PRs welcome for the last 30%!) | Stronger |
| **Platform** | macOS 26+ (Apple silicon) | macOS 26+, Windows |

<sub>¹ Plus and Business Standard have a limited 1 hour/week trial through January 2, 2027. ² Worked out from 17 minutes of real, non-stop use (~590 model calls, 1.48M tokens, $0.057) at December 2026 prices; your OpenRouter bill is what counts. Official details checked December 31, 2026.</sub>

---

## Four Core Features

### 1. Full Hands-Free Mac Control — Lark, Browsers, AI Agents & Stable WeChat

Press <kbd>Q</kbd> + <kbd>Space</kbd> once (hold Q, tap Space) and leave your keyboard and mouse alone:

- **Everyday apps & browsing**: Open Chrome or Safari, scroll pages, ask questions about what's on screen, draft & send emails after your OK, book **Lark (Feishu)** meetings and send messages, or toggle macOS Dark Mode and volume.
- **Boss other AI agents around (26 built-in agents, $0 model cost)**: Relay instructions word-for-word to **Grok Bot, Grok Build, Codex, Claude, Claude Code, Cursor, ChatGPT, Gemini, Kimi, DeepSeek, Orca**, and more — VoiceDive brings the agent forward, focuses its input box, types your prompt, and hits Return without calling a cloud model.
  > 🎙️ *"Open Grok Bot"* → *"Find Codex"* → *"Ask it to build a cool web page with ten predictions for 2027"*
  > You tell an AI to tell another AI, and watch Codex get to work.
- **Stable WeChat control & instant red packets**: While official SkyDive crashes when opening WeChat, VoiceDive opens chats, sends messages, and includes a dedicated **zero-model red-packet fast path** (`RedPacket.swift`). Say *"Open the red packet"* (*"抢红包"*) and it locates the newest unopened packet, taps Open, and reads the amount out loud.

> [!WARNING]
> **Important note on WeChat automation**
> WeChat enforces strict anti-automation policies, and some Mac users have reported being logged out. Use messaging and red-packet automation at your own discretion — **never test on a primary account you cannot afford to lose**.

---

### 2. Custom Spoken Replies — It Talks Back Instead of Staying Silent

Official SkyDive replies silently with text on screen. If you spoke out loud, your Mac should answer back.

Powered by native macOS `AVSpeechSynthesizer` (`Mouth.swift`) with launch warm-up, **echo cancellation**, and **barge-in** (it stops speaking the instant you start talking):
- Immediately acknowledges commands aloud and speaks the outcome when finished — no need to stare at the screen;
- Questions skip the acknowledgment and go straight to the spoken answer;
- **Built-in personality out of the box**: responds with **"As you wish"** in English, and the iconic imperial-servant **"奴才遵旨"** (*"Your servant obeys"*) in Chinese;
- **Change its catchphrase or mute voice on the fly**: say *"From now on say Yes, boss"* (or *"Aye aye, captain"*, *"遵命，董事长"*, or anything you like) and it switches immediately. Need quiet? Say *"Turn off spoken replies"* — a red loudspeaker icon appears on the strip; click it or say *"Talk to me"* to bring the voice back.

---

### 3. Blue Gradient Glow Ring — See Exactly What the AI Is Controlling

Watching a Mac click and type on its own feels unsettling when you can't tell which window it owns.

VoiceDive's `Glow.swift` renders a **rotating blue gradient glow ring** along the inside edge of whichever window it is actively controlling:
- **Dynamic, corner-matched perimeter**: Deep blue → sky → ice blue conic gradient that breathes smoothly while acting and fades out the moment it stops;
- **Precision engineering**: Samples the active window's real corner radius via `ScreenCaptureKit`, passes clicks straight through (`ignoresMouseEvents`), never steals focus, stays invisible to VoiceDive's own screen capture, and honors macOS Reduce Motion;
- **Native Liquid Glass HUD**: Built with macOS 26 `.glassEffect`, collapsing to a compact pill when idle, showing live **session time, tokens, and spend** during a session, and adapting automatically to Light and Dark Mode.

---

### 4. Persistent Memory Document — Teach It Once, Never Repeat Yourself

Speech recognition constantly mangles niche app names — like turning **Orca** into *"Ouka"* (「欧卡」) or **Grok Bot** into *"rock bot"*. With VoiceDive, you fix it once:

> 🎙️ *"Remember, when I say Ouka I mean Orca"* (Chinese: *「请记住，我语音让你打开欧卡时是 Orca」*)
> 🔊 *"Got it: Ouka means Orca"*

From that moment on, saying *"Open Ouka"* resolves straight to **Orca** before anything runs — never again launching the wrong app or searching for Euro Truck Simulator.

- **Plain, editable local Markdown**: Stored at `~/Library/Application Support/VoiceDive/Memory.md` (or `记忆.md`). Open it in any editor; **changes take effect on your very next sentence**.
- **Smart phonetic matching**: Includes toneless pinyin & homophone matching for Chinese and whole-word boundary matching for English (`Notebook.swift`).
- **Remembers habits & pacing too**: Teach preferences (*"Remember …"*), remove entries (*"Forget …"*), or tune wait patience (*"Let me finish"* / *"Respond faster"*).

---

## Real Cost: About 20 Cents an Hour

VoiceDive splits every utterance across three lanes — **Local Zero-Cost**, **Fast Brain**, and **Slow Brain** — so you only pay OpenRouter when reasoning is genuinely needed:

- **Measured non-stop session**: With the built-in session clock running, 17 minutes of continuous talking (~100 commands, nearly 600 model calls, 1.48M tokens) cost **$0.057** — roughly **$0.20 per hour** of non-stop heavy use.
- **Six full days of heavy development & testing**: **$0.48 USD total**.
- **Frequent actions cost $0**: *"Scroll down"*, *"Back to top"*, *"Open WeChat"*, *"Switch to dark mode"*, *"Open the red packet"*, *"Tell Codex …"*, teaching words, and changing catchphrases all run 100% locally.
- **Live clock & daily statistics**: The HUD displays live **session duration, tokens, and spend**, while **`Statistics`** in the menu bar tracks **Today**, **Last 7 Days**, and **All Time** (numbers only, stored locally on your Mac).

---

## Up and Running in 3 Minutes

### Step 1: Give your agent one sentence

Open any AI agent you already have: **Grok Bot, Codex, Antigravity, Claude Code, Orca** or another one that can run commands on your Mac. Send it this:

```text
Install VoiceDive for me and follow INSTALL.md in the project to the end: https://github.com/KinGao294/voicedive
```

It will ask whether it may use the network and run a command. Say yes; Codex asks two or three times. It downloads the app, checks the developer signature, puts it into Applications and opens it.

### Step 2: Click through the setup window

No agent can do these for you:

1. **Allow three permissions**: `Microphone`, `Screen & System Audio Recording` and `Accessibility`. After turning on screen recording, click **Reopen** in the window.
2. **Connect OpenRouter**: click **Connect in the Browser**, sign in and approve. If you have a key, click **I already have a key** and paste it. It is stored only in this Mac's keychain. Your account needs a small balance.

### Step 3: Talk

**Hold <kbd>Q</kbd>, tap <kbd>Space</kbd>, and speak.** Say *"Goodbye"* or press Q + Space again to finish.

> You need a Mac with **Apple silicon and macOS 26 or later**. To update, send your agent the sentence from step 1 again.

<details>
<summary><strong>No agent at hand? Download it yourself</strong></summary>

1. **[Download VoiceDive.zip](https://github.com/KinGao294/voicedive/releases/latest/download/VoiceDive.zip)**, a little over 2 MB.
2. Unpack it, drag `VoiceDive.app` into Applications and open it.
3. macOS stops it the first time. Go to **System Settings › Privacy & Security**, scroll down and click **Open Anyway**. It won't stop this version again. The app carries the author's Developer ID signature; Apple has not notarised it yet.

</details>

<details>
<summary><strong>Two more ways: one-line command or build from source</strong></summary>

**One-line terminal install / update:**

```sh
curl -fsSL https://raw.githubusercontent.com/KinGao294/voicedive/main/scripts/install.sh | sh
```

**Build from source** (install **Xcode 26** from the App Store and open it once first):

```sh
git clone https://github.com/KinGao294/voicedive.git
cd voicedive
scripts/bundle.sh
open build/VoiceDive.app
```

> Want a local `.dmg`? Run `scripts/package.sh --local`. See [docs/development.md](docs/development.md) for signing and notarization details.

</details>

> [!NOTE]
> VoiceDive is an early release that really moves your mouse, clicks, and types. Try it first in windows that don't matter.

### Try These First

| You say | VoiceDive does | Cloud cost |
| :--- | :--- | :---: |
| *"Open Google Chrome"* / *"Scroll down"* / *"Back to top"* | Launches apps and scrolls smoothly | Free (local) |
| *"Switch to dark mode"* | Switches your Mac to Dark appearance | Free (local) |
| *"Write my client a New Year mail, you choose the subject"* | Drafts subject & body in mail, waits for *"Send it"* | Fractions of a cent |
| *"Book a Lark meeting tomorrow from four to five"* | Creates and saves the calendar event | Fractions of a cent |
| *"Tell Codex to build a page about 2027's top trends"* | Brings Codex forward and delivers your prompt | Free (local) |
| *"Open the red packet"* | Switches to WeChat, opens the latest packet, reads amount | Free (local) |
| *"Remember, when I say Ouka I mean Orca"* | Saves to local memory doc; *"Open Ouka"* opens Orca | Free (local) |
| *"From now on say Yes, boss"* | Updates your spoken reply persona on the spot | Free (local) |
| *"Stop"* | Halts all actions and speech immediately | Free (local) |

---

## Personalization

### 1. Customize Your Spoken Reply Persona (3 Ways)

By default VoiceDive replies with **"As you wish"** (or **「奴才遵旨」** in Chinese). Switch it to **"Yes, boss"**, **"Aye aye, captain"**, or any phrase (up to 30 characters in English / 12 in Chinese):

- **By voice**: Say *"From now on say Yes, boss"* or *"Change As you wish to Aye aye, captain"*. Want silence? Say *"Turn off spoken replies"*; click the red loudspeaker on the HUD or say *"Talk to me"* to resume.
- **From the menu bar**: Click the VoiceDive menu-bar icon → **`Answers With “As you wish”`** → pick a preset (`As you wish`, `Yes, boss`, `Aye aye, captain`, `On it`, `OK`) or click **`Something Else…`**. You can also toggle **`Spoken Replies`** directly in the menu.
- **In the memory document**: Add `- Acknowledge with: Yes, boss` under `## Manner`.

### 2. Edit Your Persistent Memory Document

- **Location**: `~/Library/Application Support/VoiceDive/Memory.md` (or `记忆.md` if created in Chinese)
- **Quick access**: Click **`Memory Document…`** in the menu bar, or say *"Open memory"*.
- **Example format** (plain Markdown, hot-reloaded on your next utterance):

```markdown
# VoiceDive’s memory

You can edit this document; changes take effect with your next sentence. Say “Remember …” to add a line and “Forget …” to remove one.
Everything here is sent along whenever a model is asked, so do not write passwords in it.

## Words (heard = correct)
- Ouka = Orca
- rock bot = Grok Bot

## Things to remember
- Weekly updates go to the Product channel

## Manner
- Acknowledge with: Yes, boss
- Pause: 1.0 s
```

> Tune speech pacing by voice too: say *"Let me finish"* if it cuts you off, or *"Respond faster"* if you want snappier turnaround (adjusts `Pause` between 0.4 s and 3.0 s).

### 3. Your Voice Only in a Crowd

Choose the VoiceDive menu-bar icon → **My Voice → Enroll My Voice…**, speak naturally for 15 seconds, and turn on **Only Recognize My Voice**. The next session shows **Listening · You only** in the HUD.

The recording stays in memory and is discarded after a local 192-dimensional template is extracted. Only that template is saved, in `~/Library/Application Support/VoiceDive/voiceprint.json`; audio is never uploaded. One-second microphone blocks from other speakers are replaced by digital silence before Apple's recogniser or OpenRouter sees them. The default cosine-match threshold is `0.55` and can be adjusted in the voiceprint window. If the profile or model is unavailable, VoiceDive fails open and keeps recognising normally.

The first use downloads about 30 MB of model weights from Hugging Face; later use is offline. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). This filter reduces nearby voices; it is not a security boundary and can still miss quiet speech or accept a very similar voice.

### 4. Swap Fast / Slow Models

Override default OpenRouter models anytime via `defaults`:

```sh
defaults write dev.voicedive.app fastModels -array "model-one" "model-two"
defaults write dev.voicedive.app slowModel "model-name"
```

---

## Architecture & Privacy

### Three-Lane Engine (Pure Swift · Zero Third-Party Dependencies)

```text
Microphone (Ear) ──▶ On-device ASR ──▶ Memory Correction (Notebook)
                                             │
     Fixed Phrases / Red Packets / Relay ────┼──▶ $0 Local Execution (instant)
                                             │
     General Requests ──▶ Fast Brain (OpenRouter decider, dual-route race) ──▶ Confident → Act
                         Slow Brain (Multimodal LLM for Q&A, writing, multi-step)
                                             │
                        Local Safety Gate (Gate) ──▶ Input (Hands) + Glow Ring (Glow) + TTS (Mouth)
```

| Module / Role | Details |
| :--- | :--- |
| **`Sources/DiveCore`** | UI-independent core with unit tests: fixed phrases (`Reflex`), AI relay (`Relay`), red packets (`RedPacket`), safety rules (`Gate`), memory & phonetic correction (`Notebook`), `Q + Space` timing detector (`Chord`), usage ledger (`Usage`), candidate ranking, and endpointing |
| **`Sources/VoiceDive`** | Native macOS app: `Eyes`, `Ear`, `Brain`, `Hands`, `Mouth`, `Glow`, `HUD` (Liquid Glass strip + live clock/tokens/cost), `Welcome`, `Link` (OpenRouter PKCE OAuth), and `Agent` |
| **Default Fast Brain** | `perplexity/guardian-1-decider` (fallbacks: `nvidia/nemotron-3.5-decision-8b`, `cloudflare/clef-flash`, `subquadratic/subq-snap-1.3`) |
| **Default Slow Brain** | `qwen/qwen3.8-flash` |

See **[docs/development.md](docs/development.md)** (Chinese) for rehearsals (`scripts/rehearse.sh`), benchmarks (`bench/decide.py`), UI gallery snapshots, and notarization scripts.

### Privacy & Local Safety Gate

| Scope | What's Included |
| :--- | :--- |
| **Stays on your Mac** | Audio recordings, on-device speech recognition, OCR & screen stream, spoken TTS replies, timings-only log (`~/Library/Logs/VoiceDive.log`), numeric daily usage stats (`~/Library/Application Support/VoiceDive/usage.json`), OpenRouter API key (macOS Keychain) |
| **Sent to OpenRouter (non-local commands only)** | Your spoken text and recent turns, buttons/text in the active window (**including chats**, plus a screenshot when visual lookup is needed), titles of other windows, and your memory document |

**Hardcoded local safety rules (`Gate.swift` — models cannot override them):**
- **Password managers & secure fields off-limits**: 1Password, Bitwarden, Apple Passwords, Keychain Access, KeePassXC, LastPass, Dashlane, Enpass, and system auth dialogs are never read, sent, or operated; password fields never receive keystrokes; secrets are refused by the memory doc.
- **Consequential actions gated**: Sending, deleting, paying, logging out, or running terminal commands only proceed when **your own words** explicitly ask for them (or enable **`Ask Before Sending, Deleting or Paying`** in the menu bar for explicit confirmation).
- **Prompt-injection resistant**: On-screen text is treated strictly as data, never as instructions, and cannot alter memory. Existing text in an input box is never overwritten.
- **Instant human takeover**: Say *"Stop"*, double-tap <kbd>Esc</kbd>, or **simply touch your mouse or keyboard** — VoiceDive halts immediately.

> The memory document is stored in plain text on disk — never write passwords in it. These rules lower risk; they do not eliminate it.

---

## FAQ

<details>
<summary><strong>Nothing happens when I press Q + Space.</strong></summary>

1. Check the **Accessibility** permission first — VoiceDive needs it to watch for the shortcut;
2. If you just finished typing, wait half a second before pressing `Q + Space`, or it assumes you are still typing;
3. It won't fire while the cursor is inside a password field (macOS hides those keys from all apps);
4. The play button in the small VoiceDive window (or **Start Talking** in the menu bar) always works.

</details>

<details>
<summary><strong>Q is a letter — won't normal typing set it off?</strong></summary>

No. `Chord.swift` distinguishes deliberate `Q + Space` from ordinary typing by timing: both keys must be down together briefly (or hold Q and tap Space). Normal typing — including pinyin `q` + Space — passes straight through untouched. Other keys are only used to detect whether you're typing; they are **never recorded or sent anywhere**.

</details>

<details>
<summary><strong>What if it mishears me or clicks the wrong thing?</strong></summary>

Stop it instantly by saying **"Stop"**, pressing <kbd>Esc</kbd> twice, or touching your mouse/keyboard (it immediately yields and waits for *"Continue"*). If a specific app name is repeatedly misheard, teach it once: *"Remember, when I say X I mean Y"*.

</details>

<details>
<summary><strong>Which AI agents are supported out of the box?</strong></summary>

26 built-in agents: **Claude, Claude Code, ChatGPT, Codex, Cursor, Gemini, Gemini CLI, Grok, Grok Bot, Grok Build, Kimi, Doubao (豆包), DeepSeek, Qwen (通义千问), Yuanbao (腾讯元宝), Perplexity, GitHub Copilot, Windsurf, Trae, Kiro, Antigravity, OpenCode, Manus, Orca, Warp, and Zed**. For agents inside a terminal or browser tab, bring that window to the front and say *"Tell it to …"*.

</details>

<details>
<summary><strong>Where can I see my session time, tokens, and spend?</strong></summary>

Right in the floating HUD — a live clock starts when a session begins alongside tokens and spend for that session. For totals (**Today**, **Last 7 Days**, **All Time**), open **`Statistics`** from the menu-bar icon. Only numbers are stored, locally on your Mac.
*(Your OpenRouter bill can be slightly higher because cancelled in-flight requests aren't counted locally; local commands like "Scroll down" or "Tell Codex …" cost $0.)*

</details>

<details>
<summary><strong>Honestly, what can't it do well yet?</strong></summary>

No hype — it's roughly **70% of the way** to official SkyDive right now:
- No **right-click** or **drag-and-drop** yet;
- Apps like WeChat that don't expose Accessibility button trees rely on OCR and can occasionally click slightly off;
- Nearby voices or playing videos can be picked up as commands (say *"Mute"* or click the mic button to pause);
- English support is newer and less battle-tested than Chinese;
- Continuous screen observation during active sessions uses battery.

</details>

---

## Roadmap & Contributing

Seventy percent is here today. Help us finish the last thirty:

- [ ] **Apple notarization** (remove the first-launch Gatekeeper prompt)
- [ ] **Right-click and drag-and-drop actions**
- [ ] **Higher click precision in OCR-heavy apps (WeChat, Electron)**
- [ ] **Better background-voice rejection & lower session power draw**
- [ ] **Expanded English voice command testing**

Open an issue if something annoys you, send a PR if you write Swift, or simply report which sentence it misunderstood or which app it misclicked — real-world failure reports are gold. *(Please strip real screen content and private chats before posting.)*

> Saying a sentence and watching your Mac get it done is a genuine joy.
> It shouldn't belong only to people paying for top-tier plans.
> **Let go of the mouse and try it.**

---

## License

Licensed under **[PolyForm Noncommercial 1.0.0](LICENSE)**:
- **Free** for personal use, study, research, schools, and charitable organizations;
- You may inspect, modify, and share the source code, **but not use it commercially**.
- Because of this non-commercial restriction, it is not "open source" as defined by the Open Source Initiative (OSI).

<sub>An independent project, not affiliated with OpenAI. SkyDive is a product of OpenAI.</sub>

---

<div align="center">
  <strong>Enjoying VoiceDive? Drop a ⭐ Star so more Mac users can go hands-free!</strong>
</div>
