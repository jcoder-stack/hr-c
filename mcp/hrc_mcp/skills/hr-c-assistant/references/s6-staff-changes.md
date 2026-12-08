# S6 Staff changes

HR say: "这个月新来的人都分好组了吗" · "离职的处理干净没有" · "有哪些企微账号还没绑上"

Ask first: which month.

Steps:
1. `hrc_list_staff_changes` with the `period` — who joined and who left in that period, each with a handling status: joined people show 未分组 / 未绑账号, leavers show 离职后仍有打卡. Unhandled ones come first.
2. Fix by status:
   - 未分组: `hrc_preview_change` with `assignment_batch`.
   - 未绑账号: `hrc_list_unbound_accounts` to see the pending accounts, then `account_bind`.
   - 离职后仍有打卡: `hrc_describe_config` with `what=employee` and the `period` to check the leaving date, then `termination` if it needs correcting.
3. For problems outside these two lists (not in the roster, leaver without a date), use `hrc_list_setup_issues`.
   `hrc_list_staff_changes` only lists registered joiners and leavers. If HR suspect someone left without being registered ("离职了还没登记", "是不是不在了", "好久没打卡"), switch to S10 ([s10-anomaly-diagnosis.md](s10-anomaly-diagnosis.md)): `hrc_get_anomaly_landscape` with `sections: ["silent"]` ranks everyone by last punch date.
4. Every fix goes `hrc_preview_change` → HR's yes → `hrc_apply_change`.

For what chat cannot change, relay the tool's wording about where to go.
Present: the tool's conclusion first, then one list per problem type (joined, left). If the tool says the status could not be fetched, say so and do not guess.
