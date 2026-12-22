# ux-fixes · main · e2a65c8

目标为上次实测的 16 项缺陷，基线工作区干净。按原操作和对照输入验收，保留原有配置格式。未调用真实云服务。

- DONE 原则索引、交接与复现。深色九行样本 879px 拆为 66 片段，880px 完整；快速取消 3/3 禁用翻译按钮。
- DONE Core 与 Capture 新增九个失败样例后修复，定向 Debug 测试 14/14。原尺寸重试仅在放大图碎片化时运行。
- DONE App 状态与主题、设置验证。由活动任务持有进度和清理权，切换语言后明确提供重译，避免隐式发起新请求。
- DONE Debug、Release 分别使用 `dotnet build WindowsTranslation.sln -c <配置> --no-restore` 和 `dotnet test WindowsTranslation.sln -c <配置> --no-build`，均零警告、零错误、41/41 通过。连续操作证据见交接。
- 未覆盖真实云接口和混合 DPI 显示器。后续可在授权环境下验证真实译文及朗读。

关联 [任务](../tasks/active.md)、[交接](../tasks/handoff.md)、[审计](../audit/ux-fixes.tsv)。
