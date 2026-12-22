# 项目背景

在首次实质开发时按需记录已确认的事实。已有文档用相对路径引用，命令统一维护在 `.agents/workflow.yaml`。

## 用户与关键业务场景
- Windows 10/11 桌面任意窗口与框选区域翻译软件，面向阅读长文（如 X/Twitter、PDF、网页）与普通桌面客户端界面的混合场景。
- 核心体验要求：
  1. 排版尽量保持原版观感：短文本/软件界面用「原位覆盖」，长文/多段用「拟真双语对照阅读层」（原文在上、译文在下、保留配图与深浅主题），支持智能自动选择与一键互切。
  2. 支持外译中（默认简体中文）与中译英（English）快速切换。
  3. 接入 DeepSeek API（OpenAI 兼容）做批量翻译；接入火山引擎豆包语音合成 3.0（`Doubao-Seed-TTS-3.0`，兼容旧版 2.0/1.0）做单段点读与整页连播。
  4. 随时可一键停止/暂停翻译、关闭自动跟随并隐藏覆盖层。

## 本地运行前提与测试数据来源
- 运行环境：Windows 10 (19041+) / Windows 11，已安装 .NET 9 SDK。
- 离线 OCR：NuGet `RapidOcrNet 1.0.2` 随构建部署 PP-OCRv5 det/cls 与 latin rec 模型至 `models/v5/`；中英双语识别模型（`ch_PP-OCRv5_rec_mobile.onnx` + `ppocrv5_dict.txt`）存放于 `%AppData%\WindowsTranslation\models\v5-ch`，可通过设置页一键从 ModelScope 下载（`.onnx` 文件不入 Git）。
- 测试套件：`tests/WindowsTranslation.Tests/` 使用合成 PNG、HTTP Stub 与真实本地 RapidOCR/WinRT 引擎，不依赖外部网络或真实 API Key。

## 必须保持的行为和兼容范围
- 不向目标外部进程注入代码或修改原窗口布局；所有翻译层均通过置顶透明/独立 WPF 窗口实现并启用 `WDA_EXCLUDEFROMCAPTURE` 避免递归自拍。
- 敏感凭据（DeepSeek Key、豆包 API Key / AccessKey）必须经 Windows DPAPI 加密存盘，严禁明文入库。
- 豆包 TTS 必须同时兼容 Seed TTS 3.0 新协议（`voice.cn-beijing.volces.com`）与旧版 2.0/1.0 协议（`openspeech.bytedance.com`）。
