# 任务路由

按预期交付物选择主流程。只要求分析、计划或审查时不要开始修复。暂停与接手优先，恢复后再选剩余流程。复杂任务只保留一份清单，将下级步骤纳入其中。

| 需求信号 | 主流程 |
|---|---|
| 怎么工作、为何选择、判断可行性 | [只读调查](../playbooks/investigation.md) |
| 修复具体错误或回归 | [Bug 修复](../playbooks/bug-fix.md) |
| 目标是改善已测性能 | [性能优化](../playbooks/perf-issue.md) |
| 现场卡顿、泄漏、空闲 CPU 异常，要求诊断 | [运行时取证](../playbooks/runtime-forensics.md) |
| 已有 profile、trace、快照，要求解释 | [采样文件分析](../playbooks/trace-forensics.md) |
| 创建项目或改变行为 | [功能开发](../playbooks/feature.md) |
| 保持已有行为的结构变动 | [重构](../playbooks/refactoring.md) |
| 用低成本实验做决定 | [原型](../playbooks/prototype.md) |
| 与指定截图或实现逐像素对齐 | [视觉一致性](../playbooks/visual-parity.md) |
| 编写或更新技能 | [技能维护](../playbooks/authoring-a-skill.md) |
| 比较工作流或提示词效果 | [行为评估](../playbooks/eval.md) |
| 明确要求持续执行到条件满足 | [自主执行](../playbooks/autonomous-run.md)，每轮按工作类型选子流程 |
| 接管上次工作 | [恢复](../playbooks/session-pickup.md) |
| 请求中止或即将丢失上下文 | [暂停](../playbooks/pause-safely.md) |
| 只要求制定跨阶段方案 | [多阶段计划](../playbooks/multi-phase-plan.md) |
| 要求 PR、分支交付或草稿 | [交付](../playbooks/opening-a-pr.md) |

只审不改直接使用 [审查](../../dev-review/SKILL.md)，复杂审查使用 [深审](../../dev-interrogate/SKILL.md)。只验证声明调用 [验证](../../dev-verify/SKILL.md)。要求实际执行的跨域工程或无合适流程时进入 [定制流程](../../dev-figure-it-out/SKILL.md)。
