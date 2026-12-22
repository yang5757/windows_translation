# 工程原则索引

按触发条件读取对应文件。多条原则冲突时先守住授权、数据与行为约束，再选择最小可验证方案。

- 准备扩大改动范围时，读 [选择最小实现](laziness-protocol.md)。
- 新增行为或状态时，读 [先确定数据与所有权](foundational-thinking.md)。
- 同一需求反复迫使代码打补丁时，读 [从需求重新审视结构](redesign-from-first-principles.md)。
- 出现新包装或重复分支时，读 [先检查可删除项](subtract-before-you-add.md)。
- 调用链过长或状态隐蔽时，读 [降低阅读成本](minimize-reader-load.md)。
- 迁移、批量修改或多阶段交付时，读 [按最终结果推进](outcome-oriented-execution.md)。
- 产品操作路径或反馈发生变化时，读 [用真实体验验收](experience-first.md)。
- 新交互或难以回退的设计时，读 [比较关键备选方案](exhaust-the-design-space.md)。
- 多处同构改动或重复验收时，读 [把重复操作变成工具](build-the-lever.md)。
- 外部数据进入内部模块时，读 [在边界处理不可信输入](boundary-discipline.md)。
- 定义状态、标识符或接口时，读 [用类型表达有效状态](type-system-discipline.md)。
- 命令、回调或作业可能重复执行时，读 [重试与幂等](make-operations-idempotent.md)。
- 内部 API 改名、换签名或迁移时，读 [迁移调用方后清除旧入口](migrate-callers-then-delete-legacy-apis.md)。
- 多个任务或执行者可能同时修改资源时，读 [先隔离共享写入](separate-before-serializing-shared-state.md)。
- 准备宣称完成时，读 [用实际产物验证](prove-it-works.md)。
- 出现缺陷或偶发失败时，读 [定位真实根因](fix-root-causes.md)。
- 批量变动或多阶段交付时，读 [分成可验证单元](sequence-verifiable-units.md)。
- 长日志、大文件或跨会话任务时，读 [管理有限上下文](guard-the-context-window.md)。
- 遇到实现分歧或环境未知时，读 [减少不必要的等待](never-block-on-the-human.md)。
- 相同纠正再次出现时，读 [把重复经验固化到工程中](encode-lessons-in-structure.md)。
