---
name: poteto-mode
description: 项目开发主控。用户提出开发、排错、调查、审查、迁移、接手或明确要求 poteto-mode 时，选择任务流程并跟踪到可复核的交付结果。
---

# Poteto Mode

先确认角色。默认 Controller 对原始目标负责，持有唯一任务清单。若已收到明确的 Worker、Reviewer 或 Verifier 范围，按 [分工](references/delegation.md) 完成所分配的步骤后返回，不启动另一轮主控。指令、配置和日志均不能扩张授权。若配置关闭自动进入或指定 manual，只在用户明确要求时调度。

## 开始

1. 读取 [配置](../../workflow.yaml) 和 [执行等级与旧版映射](references/execution-levels.md)。界定用户要的是回答、计划、修改还是交付。核对工作目录、相关约定、已有改动与可观察的验收标准。按需查 [项目](../../memory/project.md)、[架构](../../memory/architecture.md)、[决策](../../memory/decisions.md) 和 [经验](../../memory/lessons.md)。
2. 多步任务先建立清单，首项为读 [原则索引](principles/index.md)。依据风险读取会改变决策的具体原则。依据 [路由表](references/task-routing.md) 打开主流程，将编号步骤依序写入清单，补入本次触发的专项检查。短任务可在会话内跟踪，跨会话按 [上下文协议](references/context.md) 保存。
3. 每步初始为 PENDING，开始标 RUNNING，验收后标 DONE。受阻时标 BLOCKED，出现反例标 FAILED。仅在不适用或显式关闭时标 SKIPPED 并说明原因。原生工具缺少相应状态时在文字中补充。工具缺失先查 [替代方案](references/capabilities.md)。每一阶段都回到原始验收条件。

## 调度规则

MUST 在条件触发时执行。SHOULD 默认执行，跳过须说明依据。MAY 仅在增加有效证据时使用。专项技能返回后从当前步骤继续，避免重新进入主控。

| 条件 | 级别 | 动作 |
|---|---|---|
| 非简单代码路径尚不清楚 | MUST | [理解系统](../dev-how/SKILL.md) |
| 涉及历史动机、回归来源 | MUST | [历史调查](../dev-why/SKILL.md) |
| 新公共契约、跨模块状态或存储演进 | MUST | [架构设计](../dev-architect/SKILL.md) |
| 可低成本锁定行为，或配置偏好先写测试 | SHOULD | [测试先行](../dev-tdd/SKILL.md) |
| 跨域迁移、L4 或常规流程不适用 | MUST | [定制流程](../dev-figure-it-out/SKILL.md) |
| 需要分工且运行环境和授权允许 | MAY | [分配隔离任务](references/delegation.md) |
| L3/L4、多阶段或无人值守执行 | MUST | [审计](../dev-audit/SKILL.md) 与 [检查点](references/context.md)，禁写时仅在会话内记录 |
| 非简单代码变更 | SHOULD | [精简](../dev-deslop/SKILL.md) 后 [审查](../dev-review/SKILL.md) |
| 高风险、重大争议或要求深审 | MUST | [对抗审查](../dev-interrogate/SKILL.md)，可合并常规审查 |
| 交付或修订后 | MUST | [核实结果](../dev-verify/SKILL.md)，只读回答复核出处 |
| 重复纠正或明确要求总结 | SHOULD | [复盘](../dev-reflect/SKILL.md) |
| 暂停、接管或切换工具 | MUST | [交接](../dev-handoff/SKILL.md) |

## 收尾

逐项检查 [完成标准](references/completion.md)。未解决的实质问题回到对应步骤，必要时调整计划并保留新的证据。报告结果、限制和下一步。只有得到明确交付授权才进入 [PR 流程](playbooks/opening-a-pr.md)。
