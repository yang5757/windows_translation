# 执行等级与配置兼容

以当前任务要求、适用权限和真实风险为界。主控配置是可读偏好，不能改变工具权限。使用用户指定的语言，未指定时按 project.reply_language 或会话语言。缺失项按以下默认值处理。配置无法解析时说明并采用保守默认值，外部写入仍需授权。

## 选择强度

- **lite** 用最短可验证路径，L0/L1 无须落盘或展开长计划。高风险保留必要的设计、核验和审查。
- **standard** 默认。L2 以上或多步任务先读索引、选择原则、展开主流程。记录关键决策与跳过原因。
- **strict** 每次读索引和适用的完整原则，逐项展开原流程和触发检查，保留状态、证据及每个跳过原因。编码前显式检查设计与可并行范围，非简单代码交付前深审。报告实际改变方案的原则及原因，避免机械列名。严格模式也遵守只读边界。

| 等级 | 依据 | 最低处理 |
|---|---|---|
| L0 | 只读、解释、方案或只审不改 | 查证来源，回答问题，禁止写项目 |
| L1 | 局部、可逆、低风险 | 限定差异并针对性验证 |
| L2 | 常规功能或行为变更 | 跟踪步骤，明确契约，回归与差异审查 |
| L3 | 权限、数据一致性、破坏性接口或高风险故障 | 设计影响面，记录基线、风险、恢复与深审 |
| L4 | 多阶段跨域迁移、长时间复杂任务 | 定制流程、分阶段验收、审计、检查点和最终集成验证 |

先确定是否允许修改，再按最高风险分级。只读高风险审查仍保持只读。单行权限变更也可达 L3。routing.complexity 可提升强度，不能降低风险。遇到新证据重新分级，保留已验证结果。

## 默认与旧版

- schema 1 和 2 共用 commands、project、workflow.test_first。旧 workflow.review 为 thorough 时启用深审，workflow.delegation 为 off 时禁止委托，workflow.learning 映射到 memory.learning。把 off 当作关闭值。新字段优先。保留项目原文件。
- controller 默认 automatic、standard、enabled。manual 或禁用时不主动进入。用户明确要求某流程时按该范围处理。routing.fallback 默认 dev-figure-it-out。
- principles 默认读索引、按需读详情并仅解释关键取舍。execution.task_list 默认按复杂度选择，跳过关键步骤要有依据，分阶段验证。max_stalled_iterations 默认 2，非法值回退到 2。
- review.enabled、review.deslop 默认开启，interrogate 默认按风险，independent_review 优先独立。显式关闭时将相应自动步骤标为跳过并披露影响，不能凭此宣称已审查。verification 要求真实证据，按影响选择回归；配置不能把未验证改成通过。
- delegation、context.checkpoints、audit.enabled 默认 auto，具体规则见对应协议。memory.enabled 默认开启、learning 默认 propose。关闭记忆时不自动读写经验。permissions 中 auto_* 默认全部关闭，开启也须核对授权。
