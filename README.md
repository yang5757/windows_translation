# Windows 实时窗口翻译（WindowsTranslation）

一款面向 Windows 10/11 的本地桌面翻译工具（.NET 9 + WPF）：支持翻译**任意桌面窗口或框选区域**，兼顾**原位覆盖**与**拟真双语对照阅读层**（保留原文配图、深浅主题与标题/加粗层级，原文在上、译文紧随其下），支持 **外语 → 中文** 与 **中文 → 英文** 一键切换，内置 **DeepSeek API** 翻译与 **豆包语音合成 3.0（Doubao-Seed-TTS-3.0）** 流式朗读。

---

## 核心特性

- **任意窗口 & 框选区域捕获**：基于 Win32 `PrintWindow(PW_RENDERFULLCONTENT)` 与桌面 `BitBlt` 双路径兜底，适配多显示器 Per-Monitor V2 DPI、DWM 扩展边框与 DRM 纯黑帧提示。
- **双模式呈现 + 智能切换**：
  - **拟真双语对照阅读层**：采样原页底色（深色/浅色），还原标题/加粗层级与裁剪配图，采用「原文在上、译文在下」流式排版（可一键切换上下/左右对照与文内搜索）。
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

启动后点击屏幕顶部悬浮条的 **「设置」**（或右键右下角系统托盘 **「译」** 图标 → **设置...**）：

1. **翻译（DeepSeek）**
   - 填写 DeepSeek `API Key`（默认地址 `https://api.deepseek.com`，模型 `deepseek-chat`，也可接入任意 OpenAI 兼容网关）。
   - 点击 **「测试连接」** 确认成功。
2. **语音朗读（豆包 TTS 3.0）**
   - 若你在火山引擎豆包语音控制台开通的是 **语音合成 3.0（Doubao-Seed-TTS-3.0）**：
     - 鉴权模式选 **`API Key (x-api-key)`**，填入控制台 API Key；
     - 音色下拉选任一 **3.0 音色**（如 `Vivi 3.0` / `云舟 3.0`），Endpoint 会自动切换为 `https://voice.cn-beijing.volces.com/api/v3/text-to-speech/{voice_id}/streaming`，模型自动设为 `doubao-seed-tts-3.0`（**3.0 接口不需要 Resource ID**）；
   - 若使用旧版 2.0/1.0，选择对应 2.0/1.0 音色即可自动切回 `openspeech.bytedance.com` 并填写对应 `Resource ID`。
   - 点击 **「测试豆包 TTS 连接」** 验证首包音频返回。
3. **OCR 与排版**
   - 首次在新机器使用建议在「OCR 与排版」页点击 **「下载中英双语模型」**（自动从 ModelScope 拉取 Apache-2.0 的 PP-OCRv5 中英双语识别模型至 `%AppData%\WindowsTranslation\models\v5-ch`）。
4. 点击 **「保存并生效」**。

---

## 常用操作与默认快捷键

| 功能 | 默认快捷键 | 说明 |
|---|---|---|
| 翻译当前窗口 | `Ctrl+Shift+T` | 翻译当前活动窗口；也可点悬浮条「整窗翻译」右侧 `▾` 指定任意窗口 |
| 框选区域翻译 | `Ctrl+Shift+R` | 拖拽框选屏幕任意区域，`Esc` 或右键取消 |
| 切换原位 / 双语 | `Ctrl+Shift+B` | 原位覆盖层与双语对照阅读层一键互切 |
| 显示 / 隐藏覆盖层 | `Ctrl+Shift+H` | 快速显隐（翻译进行中按下将立即停止翻译） |
| 停止语音朗读 | `Ctrl+Shift+S` | 立即停止当前朗读 |
| 停止 / 暂停翻译 | 悬浮条 `⏹ 停止` | 取消进行中的 OCR/API、关闭自动跟随、停止朗读并隐藏覆盖层 |
| 中英互译切换 | 悬浮条 `→ 中文 / → 英文` | 一键切换外译中、中译英或译成日文 |

---

## 安全与隐私说明
- 仓库 `.gitignore` 已排除所有 `settings.json`、`.env`、`.key`、`*.onnx` 模型与构建产物。
- 运行时敏感凭据使用当前 Windows 用户作用域的 DPAPI（`ProtectedData`）加密持久化，切勿手动将本机配置提交到 Git。
