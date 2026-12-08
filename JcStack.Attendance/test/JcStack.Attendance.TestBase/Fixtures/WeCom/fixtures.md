# WeCom fixtures 场景表（按企微导出版式合成，不含真实数据）

| 文件 | 行 | 场景 |
|---|---|---|
| punch.xlsx | 打卡详情 第 1 数据行 | u001 正常上班 |
| punch.xlsx | 打卡详情 第 2 数据行 | u001 正常下班（4 次卡第 2 槽） |
| punch.xlsx | 打卡详情 第 3 数据行 | u001 第 3 槽 |
| punch.xlsx | 打卡详情 第 4 数据行 | u001 第 4 槽 |
| punch.xlsx | 打卡详情 第 5 数据行 | 缺卡：不生成打卡 |
| punch.xlsx | 打卡详情 第 8 数据行 | 企微已合并补卡，与 makeup 001 同分钟 |
| punch.xlsx | 打卡详情 第 9 数据行 | 全天请假：四行都不生成打卡 |
| punch.xlsx | 打卡详情 第 13 数据行 | 弹性组 |
| punch.xlsx | 打卡详情 第 15 数据行 | 外出打卡 → PunchKind.Outing |
| punch.xlsx | 打卡详情 第 16 数据行 | 同人同分钟重复 → 合并为一条 |
| punch.xlsx | 打卡详情 第 18 数据行 | 缺卡 |
| punch.xlsx | 打卡详情 第 19 数据行 | 夜班 |
| punch.xlsx | 打卡详情 第 20 数据行 | 次日 → 日期加一天 |
| leave.xlsx | 第 1 数据行 | 小时粒度 → Created |
| leave.xlsx | 第 2 数据行 | 半天粒度 → Created |
| leave.xlsx | 第 3 数据行 | 库中不存在 → Skipped |
| leave.xlsx | 第 4 数据行 | 未知账号 u004 → 建档 + Created |
| leave.xlsx | 第 5 数据行 | 类型无映射 → Failed |
| leave.xlsx | 第 6 数据行 | 已驳回 → Skipped |
| leave.xlsx | 第 7 数据行 | 起止格式混用 → Failed |
| leave.xlsx | 第 8 数据行 | 同批重复编号 → Failed |
| leave-round2.xlsx | 第 1 数据行 | 已导入 → Revoked |
| leave-round2.xlsx | 第 2 数据行 | 结束日改动 → Updated |
| leave-round2.xlsx | 第 3 数据行 | 不变 → Updated |
| leave-round3.xlsx | 第 1 数据行 | 撤销后再次通过 → Updated（Approved） |
| outing.xlsx | 第 1 数据行 | Created |
| outing.xlsx | 第 2 数据行 | 已撤销且不存在 → Skipped |
| outing.xlsx | 第 3 数据行 | 结束早于开始 → Failed |
| business-trip.xlsx | 第 1 数据行 | Created |
| business-trip.xlsx | 第 2 数据行 | HH:mm 格式 → Failed |
| business-trip.xlsx | 第 3 数据行 | 已驳回 → Skipped |
| makeup.xlsx | 第 1 数据行 | 打卡文件已有 18:00 → Created，不生成打卡 |
| makeup.xlsx | 第 2 数据行 | Created + Makeup 打卡 |
| makeup.xlsx | 第 3 数据行 | 班次前缀无法识别 → Failed |
| makeup.xlsx | 第 4 数据行 | 已撤销且不存在 → Skipped |
| makeup-round2.xlsx | 第 1 数据行 | Revoked，连带删除其 Makeup 打卡 |
| makeup-round2.xlsx | 第 2 数据行 | 不变 → Updated |
| makeup-round3.xlsx | 第 1 数据行 | 撤销后再次通过 → 重新生成 Makeup 打卡 |
| roster.xlsx | 第 1 数据行 | u001 四段路径 |
| roster.xlsx | 第 2 数据行 | 两部门 → 全部保留 |
| roster.xlsx | 第 3 数据行 | 入职日期为空 |
| roster.xlsx | 第 4 数据行 | 三部门、无职务 |
| roster.xlsx | 第 5 数据行 | 入职日期无法解析 → Failed |
| roster.xlsx | 第 6 数据行 | 帐号为空 → Failed |
| termination.xlsx | 第 1 数据行 | u002 最新一次离职 |
| termination.xlsx | 第 2 数据行 | u002 较早一次离职 → 被最新一条取代 |
| termination.xlsx | 第 3 数据行 | 早于入职日期 → 已返聘 |
| termination.xlsx | 第 4 数据行 | 未建档 → Skipped |
| termination.xlsx | 第 5 数据行 | 离职日期无法解析 → Failed |
| tag.xlsx | 第 1 数据行 | u001 单标签 |
| tag.xlsx | 第 2 数据行 | 一格两个标签（全角分号）→ 拆成两条 |
| tag.xlsx | 第 3 数据行 | 同一人的第二个标签另起一行 |
| tag.xlsx | 第 4 数据行 | 部门成员 → 暂不支持 |
| tag.xlsx | 第 5 数据行 | ID 为空 → Failed |
| tag.xlsx | 第 6 数据行 | 标签为空 → Failed |
| tag.xlsx | 第 7 数据行 | 类型无法识别 → Failed |
| hr-roster.xlsx | 第 1 数据行 | 三级部门齐全、在职 |
| hr-roster.xlsx | 第 2 数据行 | 工厂空、二级止、8 月离职 |
| hr-roster.xlsx | 第 3 数据行 | 档案号与上一行重复、姓名不同 → 两人 |
| hr-roster.xlsx | 第 4 数据行 | 职务 / 职级 / 考勤组为 #N/A → 空 |
| hr-roster.xlsx | 第 5 数据行 | 姓名为空 → Failed |
| hr-roster.xlsx | 第 6 数据行 | 入职日期为空 → Failed |
| hr-roster.xlsx | 第 7 数据行 | 离职早于入职 → Failed |
| hr-roster.xlsx | 第 8 数据行 | 档案编号为空 → 照常导入，按姓名识别 |
