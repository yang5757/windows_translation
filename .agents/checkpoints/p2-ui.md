# p2-ui · main · e2a65c8 加 ux-fixes 工作区

保留上一轮未提交的 16 项修复。验收为桌面悬浮条、设置和引导、搜索选窗、覆盖层及阅读器能完成连续操作，旧配置兼容且无需新增密钥。
- DONE 原则索引、接手、基线。单排约 1040 DIP，第二行折叠以留出桌面空间。
- DONE 悬浮条、引导、快捷键预设、选窗、原位和阅读器。协调器统一保存偏好，最近窗口与阅读位置仅保存在内存中。
- DONE 两个配置分别执行 `dotnet build WindowsTranslation.sln -c <配置> --no-restore --nologo` 和 `dotnet test WindowsTranslation.sln -c <配置> --no-build --nologo`。Debug 与 Release 各 0 警告、0 错误，44/44 项通过。
- DONE 隔离配置下操作 Release WPF 窗口。测试覆盖首次设置后框选、选窗搜索与 DWM 预览、长译文悬停、短选区切换、空闲收起、位置恢复、搜索和阅读进度，以及取消和跟随回归。导出验证了格式化，未通过系统另存为对话框写文件。
- PARTIALLY_VERIFIED 未使用真实翻译或语音服务，未在混合 DPI 多显示器上实测拖动。
- DONE 用户授权后在本地提交核心与测试 `0e17f10`、桌面应用 `b5124e2`。提交前重跑 Release 构建及 44 项测试，全部通过。未推送或发布。
关联 [任务](../tasks/active.md)、[交接](../tasks/handoff.md)、[审计](../audit/p2-ui.tsv)。
