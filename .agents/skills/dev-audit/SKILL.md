---
name: dev-audit
description: 为跨阶段、复杂或无人值守任务维护可复核的决策日志，按任务追加、校验和汇总 TSV。适合用户需要回顾工程取舍及证据的情况。
---

# 决策记录

每个任务使用一个短标识，Controller 是唯一写入者。默认在 L3/L4、多阶段、无人值守或用户明确要求时启用。只读、禁止审计或无写入权限时仅输出必要的会话摘要。不要默认提交日志。

在目标项目根目录执行 [脚本](scripts/audit.py)。要求 Python 3.10+。先核实脚本来源。

```sh
python .agents/skills/dev-audit/scripts/audit.py init auth-change
python .agents/skills/dev-audit/scripts/audit.py append auth-change --phase baseline --decision "锁定旧接口" --reason "旧客户端仍在用" --evidence "tests/test_api.py" --result "旧版样例通过"
python .agents/skills/dev-audit/scripts/audit.py validate auth-change
python .agents/skills/dev-audit/scripts/audit.py summary auth-change
```

示例内容不可充当实际证据。路径为 `.agents/audit/<task-id>.tsv`。记录关键决定、阶段结果、实验撤回、阻塞及验证引用。只写简明工程依据，禁止记录隐私、凭据、聊天内容和内部推理。没有 Python 时按 [表头](references/decision-log-template.tsv) 手工维护 UTC 时间和六个非空字段，每次一行，制表符与换行转空格，公式前缀加单引号。格式检查不证明内容真实，交付前复核引用。
