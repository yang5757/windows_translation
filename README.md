# Windows 实时窗口翻译（WindowsTranslation）

一款面向 Windows 10/11 的本地桌面翻译工具（.NET 9 + WPF）：支持翻译**任意桌面窗口或框选区域**，兼顾**原位覆盖**与**拟真双语对照阅读层**（保留原文配图、深浅主题与标题/加粗层级，原文在上、译文紧随其下），支持 **外语 → 中文** 与 **中文 → 英文** 一键切换，内置 **DeepSeek API** 翻译与 **豆包语音合成 3.0（Doubao-Seed-TTS-3.0）** 流式朗读。

---

## 核心特性

- **快捷键划词翻译** 在其他应用选中文字后按 `Ctrl+Alt+G`，在鼠标附近查看原文、译文并按需复制。支持自定义全局快捷键。
- **任意窗口 & 框选区域捕获**：基于 Win32 `PrintWindow(PW_RENDERFULLCONTENT)` 与桌面 `BitBlt` 双路径兜底，适配多显示器 Per-Monitor V2 DPI、DWM 扩展边框与 DRM 纯黑帧提示。
- **双模式呈现 + 智能切换**：
  - **双语阅读器** 支持上下对照、左右对照和仅译文三种排版，保留标题层级和配图。可跟随原页颜色，或手动选择深浅主题。
  - **原位译文覆盖层**：在原文本区域按原底色无缝覆盖译文，自动跳过已是目标语种或无需翻译的界面徽章/数字，完整保留原图标与配图，支持鼠标点击穿透。
  - **智能自动选择**：长文/多段自动进入双语对照层，短文本/软件界面自动采用原位覆层，随时可一键互切。
- **中英双语离线 OCR + 自适应分段**：
  - 支持 **RapidOCR ONNX（PP-OCRv5）** 离线识别与 **Windows WinRT OCR** 自动兜底；支持在设置页一键下载 `ch_PP-OCRv5_rec_mobile.onnx` 中英双语识别模型（~16 MB，存储于 `%AppData%`，不入 Git）。
  - 自适应检测分辨率（最高 `2400px`）+ 小区域 `2×` 超分放大，避免 2K/4K 屏幕或小框选漏字。
  - 基于栏内行距分布的自适应段落合并，支持宽松行距与中文首行缩进，减少整段被拆散。
- **DeepSeek API 翻译 & 多语种快切**：
  - 兼容 OpenAI Chat Completions 接口（默认 `https://api.deepseek.com` + `deepseek-chat`），支持批量并发、重试、自定义 Prompt 与本地持久化 LRU 缓存。
  - 悬浮条内置 **`→ 中文` / `→ 英文` / `→ 日文`** 快捷下拉，一键切换外译中与中译英。
- **豆包语音合成 3.0（Doubao-Seed-TTS-3.0）流式朗读**：
  - 原生支持 **Seed TTS 3.0 HTTP 流式接口**（`https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming`，仅需 `X-Api-Key`，无需 `Resource ID`），内置 Vivi 3.0 / 云舟 3.0 / 小何 3.0 等多语种音色。
  - 同时兼容旧版 2.0/1.0 接口（`openspeech.bytedance.com/api/v3/tts/unidirectional` + `X-Api-Resource-Id`）。
  - 支持单段悬停点读、从指定段连播、整页连播与 NAudio 实时播控（播放/暂停/停止/上下段、仅译文/仅原文/双语）。
- **随时暂停与安全存储**：
  - 悬浮条常驻 **`⏹ 停止`** 按钮与托盘停止项，一键中断 OCR/API、关闭自动跟随、停止朗读并隐藏覆盖层。
  - 所有 API 密钥均通过 **Windows DPAPI** 加密保存于 `%AppData%\WindowsTranslation\settings.json`，不以明文存储、不入版本库。

---

## 项目结构

```text
WindowsTranslation.sln
├── src/
│   ├── WindowsTranslation.Core/        # 核心领域模型、服务契约与翻译管线（含同语种跳过、批量并发与缓存）
│   ├── WindowsTranslation.Capture/     # Win32 截屏、RapidOCR (ONNX) / WinRT OCR、Skia 版面与配图分析
│   ├── WindowsTranslation.Providers/   # DeepSeek 翻译、豆包 TTS 3.0/2.0 流式合成、NAudio 播控、DPAPI 配置与缓存
│   └── WindowsTranslation.App/         # WPF 悬浮条、原位覆盖层、双语阅读层、框选窗、设置中心、热键与托盘
└── tests/
    └── WindowsTranslation.Tests/       # xUnit 单元与集成测试（Core / Providers / Capture / Layout）
```

---

## 快速开始

### 环境要求
- Windows 10 (19041+) 或 Windows 11
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)（验证环境：`9.0.101`）

### 构建、测试与运行
```powershell
# 运行全部自动化测试
dotnet test WindowsTranslation.sln -c Debug

# 编译 Release 版本
dotnet build WindowsTranslation.sln -c Release

# 直接运行桌面端
dotnet run --project src/WindowsTranslation.App/WindowsTranslation.App.csproj
```

编译完成后也可以直接双击运行：
`src\WindowsTranslation.App\bin\Release\net9.0-windows10.0.19041.0\WindowsTranslation.App.exe`

---

## 配置指南

首次启动且尚无配置时会打开设置。在「翻译服务」中填写密钥，测试连接，确认文字识别状态和目标语言后，点「保存并框选」即可试译。语音朗读可以稍后配置。已配置的用户可以从悬浮条或托盘重新打开设置。

1. **翻译（DeepSeek）**
   - 填写 DeepSeek `API Key`（默认地址 `https://api.deepseek.com`，模型 `deepseek-chat`，也可接入任意 OpenAI 兼容网关）。
   - 点击 **「测试连接」** 确认成功。
2. **语音朗读（豆包 TTS 3.0）**
   - 若你在火山引擎豆包语音控制台开通的是 **语音合成 3.0（Doubao-Seed-TTS-3.0）**：
     - 鉴权模式选 **`API Key (x-api-key)`**，填入控制台 API Key；
     - 音色下拉选任一 **3.0 音色**（如 `Vivi 3.0` / `云舟 3.0`），Endpoint 会自动切换为 `https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming`，模型自动设为 `doubao-seed-tts-3.0`（**3.0 接口不需要 Resource ID**）；
   - 若使用旧版 2.0/1.0，选择对应 2.0/1.0 音色即可自动切回 `openspeech.bytedance.com` 并填写对应 `Resource ID`。
   - 点击 **「测试豆包 TTS 连接」** 验证首包音频返回。
3. **文字识别**
   - 需要中英双语模型时，在「文字识别」页点击 **「下载中英双语模型」**（自动从 ModelScope 拉取 Apache-2.0 的 PP-OCRv5 中英双语识别模型至 `%AppData%\WindowsTranslation\models\v5-ch`）。
4. 点击 **「保存并生效」**。

---

## 常用操作与默认快捷键

- **划词翻译** 在其他应用中选中一段连续文字，按 `Ctrl+Alt+G`。翻译使用悬浮条上的目标语言。再次选字按键会替换前一次结果，关闭小窗可取消当前请求。小窗获得焦点后也可按 `Esc` 关闭。
- **划词朗读** 打开「设置 → 划词翻译」，选择手动或翻译成功后自动朗读，指定读原文、译文或双语。默认手动朗读译文。弹窗可以停止或重播。关闭小窗或重新划词时会停止上一次划词的朗读。密钥、音色和语速沿用「语音朗读」页的配置。开启自动朗读后，即使翻译命中缓存，也会把指定内容发送给豆包语音服务，可能产生费用。
- **显示英语音标** 在「设置 → 划词翻译」中勾选或取消「显示英语音标（美式 IPA）」，保存后生效。默认开启。目标为英语时标注译文，否则标注原文中的英语词。音标来自本地 [ipa-dict 美式英语词典](https://github.com/open-dict-data/ipa-dict/tree/972cd67dd5f96bc5660e28070cde26e3928abcd7)，不参与朗读或复制。未收录的词会跳过，多音词列出词典读法。详见 [词典来源及许可](src/WindowsTranslation.Core/Resources/Pronunciation-NOTICES.txt)。
- **修改划词快捷键** 打开「设置 → 覆盖与快捷键」，点击「划词翻译」输入框并按下新组合键，点「保存并生效」。按退格键清空后保存可停用。设置窗口打开时应用会暂停注册全局快捷键，取消设置会恢复原组合。如果提示快捷键被占用，请换用其他组合。
- **悬浮条** 拖动「译」调整位置，点「•••」展开跟随、穿透、朗读控制和收至托盘。在「设置 → 悬浮条」可调整不透明度、边缘吸附、空闲 6 秒收起，以及是否把朗读和显隐按钮固定到第一行。
- **选窗** 点「整窗翻译」右侧箭头，输入窗口标题或进程名。用上下键查看预览，回车确认。收藏应用会保存在本机，最近使用的窗口只在本次运行内记录。
- **原位** 关闭穿透后，将鼠标移到长译文上展开内容，右键可复制原文、复制译文、朗读或仅重译本段。覆盖层获得焦点时按住空格查看原文，松开恢复。单段重译会调用翻译服务。
- **阅读** 用「Aa 排版」调整字号、行距、正文宽度和主题。按 `Ctrl+F` 搜索，按 `F3` 或 `Shift+F3` 跳到下一处或上一处，按 `Esc` 清空搜索。手动滚动鼠标滚轮会暂停自动滚动。本次运行内再次打开同一窗口的相同画面可恢复阅读位置。
- **导出** 将全文保存为 TXT 或 Markdown。选择「仅译文」后导出可省去对应原文。导出不包含图片，也不受当前搜索词限制。
- **快捷键** 在「设置 → 覆盖与快捷键」选择预设或逐项修改，保存后生效。已有配置会保留。

| 功能 | 默认快捷键 | 说明 |
|---|---|---|
| 翻译当前窗口 | `Ctrl+Shift+T` | 翻译当前活动窗口；也可点悬浮条「整窗翻译」右侧 `▾` 指定任意窗口 |
| 框选区域翻译 | `Ctrl+Shift+R` | 拖拽框选屏幕任意区域，`Esc` 或右键取消 |
| 划词翻译 | `Ctrl+Alt+G` | 直接翻译当前选中的文字，独立于整窗翻译和阅读器 |
| 切换原位 / 双语 | `Ctrl+Shift+B` | 原位覆盖层与双语对照阅读层一键互切 |
| 显示 / 隐藏覆盖层 | `Ctrl+Shift+H` | 快速显隐（翻译进行中按下将立即停止翻译） |
| 停止语音朗读 | `Ctrl+Shift+S` | 立即停止当前朗读 |
| 停止 / 暂停翻译 | 悬浮条 `⏹ 停止` | 取消进行中的 OCR/API、关闭自动跟随、停止朗读并隐藏覆盖层 |
| 中英互译切换 | 悬浮条 `→ 中文 / → 英文` | 一键切换外译中、中译英或译成日文 |
| 强制重译 | 悬浮条状态行右侧 | 重新识别上次截图，使用当前目标语言，忽略缓存和同语种判断，仍跳过纯数字和符号 |

切换目标语言后，现有译文保持原样。点击「强制重译」可更新上次截图的译文，画面已变化时请重新整窗翻译或框选。强制重译会把识别出的文字发给配置的翻译服务，可能产生额外费用。

「跟随」仅适用于整窗翻译。隐藏覆盖层会暂停自动重译，显示后恢复。点击「停止」会关闭跟随，重新开启时会尝试恢复上一次的目标窗口。「待跟随」表示需要先整窗翻译。

如果显示「未检测到文字」，请重新框选或检查 OCR 设置。如果显示「部分翻译失败」，可以先阅读成功的段落，检查服务配置后再重译。跳过的内容不计入缓存命中数。

---

## 安全与隐私说明
- 划词翻译只在按快捷键后通过 Windows UI Automation 读取前台应用提供的选区。识别为密码框时停止读取。取词不会读取或改写剪贴板，点击「复制译文」才会写入。图片、受限窗口或不提供选区的应用请使用框选翻译。
- 所选文字沿用翻译缓存。未命中时会发送到已配置的翻译服务，可能产生费用。请勿选取敏感内容。单次选区长度受翻译服务的单批字符数设置限制，默认 1800 个字符，超长时请分段选择。
- 仓库 `.gitignore` 已排除所有 `settings.json`、`.env`、`.key`、`*.onnx` 模型与构建产物。
- 运行时敏感凭据使用当前 Windows 用户作用域的 DPAPI（`ProtectedData`）加密持久化，切勿手动将本机配置提交到 Git。
