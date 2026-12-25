# input-translation · 快捷输入翻译窗口

- DONE 基线 `2cd41eb`，代码已提交为 `5741b2a`（分支 `codex/performance-optimization`）。目标为支持全局快捷键唤起输入框，用户输入文字后获取翻译、支持译文/原文朗读，并支持按 `Esc` 关闭输入框且取消对应翻译与朗读。
- DONE 新增 `HotkeySettings.TranslateInput`（默认 `Ctrl+Alt+I`，兼容旧配置文件自动回退）与 `HotkeyAction.TranslateInput`；设置中心「覆盖与快捷键」支持自定义、预设、冲突校验与清空停用；悬浮条与托盘菜单同步提供入口。
- DONE 新增 [InputTranslationWindow.xaml](../../src/WindowsTranslation.App/Windows/InputTranslationWindow.xaml) 与 [InputTranslationWindow.xaml.cs](../../src/WindowsTranslation.App/Windows/InputTranslationWindow.xaml.cs)：打开即聚焦输入框，已打开时再按快捷键聚焦并全选；`Enter` 翻译、`Shift+Enter` 换行，顶部支持即时切换目标语言；复用 `TranslationPipeline.TranslateSelectionAsync`（含缓存与并发去重），支持美式音标、复制译文、错误内联提示与「朗读译文 / 朗读原文 / 停止朗读」。
- DONE 支持窗口内与全局 `VK_ESCAPE` 关闭（下拉框展开时先收起下拉框），由 `AppCoordinator` 与覆盖层、划词、框选、设置窗协调让位；关闭窗口时取消未完成翻译、释放 `VK_ESCAPE` 并仅停止本窗 `input-*` 朗读。

## 验证与未覆盖范围

- Debug 与 Release 均执行 `dotnet build WindowsTranslation.sln -c <配置> --nologo` 与 `dotnet test WindowsTranslation.sln -c <配置> --no-build --nologo`：0 警告 0 错误，各 **72/72 通过**（含 `ProvidersTests.Settings_PreserveDesktopPreferencesAndReadOlderFiles` 覆盖 `TranslateInput` 默认回读、持久化与清空）。
- 独立 .NET 9 WPF Release 进程实测 `INPUT_TRANSLATION_VERIFY_OK`：验证 `GlobalHotkeyService` 注册 `Ctrl+Alt+I`、空输入拦截、翻译与美式音标显示、译文/原文朗读触发与按钮状态更新、全局 `Esc` 关闭并立即释放 `VK_ESCAPE`。
- 未验证范围：真实 DeepSeek API Key 在线翻译与豆包 TTS 3.0 实机听感待在运行态验证。详见 [任务](../tasks/active.md) 与 [交接](../tasks/handoff.md)。
