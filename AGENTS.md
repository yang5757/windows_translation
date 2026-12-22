<!-- agent-workflow:begin -->
## 项目开发规范

开发、调查、评审或任务交接统一从 [poteto-mode](.agents/skills/poteto-mode/SKILL.md) 进入。先读 [项目配置](.agents/workflow.yaml)。默认自动进入，`controller.enabled: false` 或 `entry: manual` 时仅在用户点名时进入。收到明确的专项技能调用或子任务时保持指定范围，勿重新调度。

不支持原生技能的工具直接按相对路径读取 Markdown，链接相对于所在文件。项目命令、代码和 CI 是验证入口，先核实来源和副作用。保护已有改动，尊重用户当前要求和模块约定。只读任务不落盘。提交、推送、发布、对外通信及生产操作需要相应授权，配置不能授予权限。交付时说明实际结果、验证证据、未覆盖范围与阻塞。
<!-- agent-workflow:end -->
