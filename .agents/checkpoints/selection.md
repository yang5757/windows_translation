# selection · codex/selection-translation · ce1601f

- DONE 已核验 P2 本地提交并补充交接和复盘。基线无工作区更改。
- DONE 默认 Ctrl+Alt+G。使用 Windows UI Automation 读取外部应用选区，核对焦点和前台窗口，调用现有翻译服务与缓存，独立弹窗持有该次操作的取消入口。
- DONE 3 项选区测试加 1 项配置兼容测试先失败再通过。Debug 与 Release 分别运行 `dotnet build WindowsTranslation.sln -c <配置> --no-restore --nologo` 和 `dotnet test WindowsTranslation.sln -c <配置> --no-build --nologo`，各 0 警告 0 错误，47/47 通过。
- DONE 使用基础 WPF Application、临时设置文件、内存响应和外部受控窗口重测。覆盖默认键、录入 F22、冲突、关闭设置还原、清空、密码、空选区、缺密钥、停止、连续请求、缓存及剪贴板序号。未把诊断脚本加入软件。
- PARTIALLY_VERIFIED 未测真实云、浏览器与 Office 的选区兼容性、混合 DPI 及实际写入用户剪贴板。后续可用非敏感样例验证目标应用。
- [任务](../tasks/active.md) · [交接](../tasks/handoff.md) · [审计](../audit/selection.tsv)

## 划词朗读及音标

- DONE 新增独立划词设置页和朗读按钮。默认手动读译文，启用音标。语音服务沿用已有配置。词典嵌入 Core，出处及许可随产物输出。
- DONE 加入词典及配置测试，初测 2 项失败，完成后 5 项通过。按上方命令重建 Debug、Release，各 0 警告、0 错误，51/51 测试通过。
- DONE 使用临时设置、外部 WPF 文本框、缓存译文、真实播放控制器与模拟语音提供方和音频输出。验证手动、自动、停止、重播、播放结束、快速重选、关闭和不干扰其他段落播放。验证单词、英文译文、165 个词的滚动、关闭音标和语音失败提示。
- PARTIALLY_VERIFIED 未测试付费语音合成和真实扬声器输出。未改动用户设置。
- DONE 合并前使用 `-p:BaseOutputPath=bin/Delivery/` 隔离正在运行的应用，Debug 与 Release 再次构建通过，各 51/51 项测试成功。核心与应用分别提交为 `d741333` 和 `099b74b`。
