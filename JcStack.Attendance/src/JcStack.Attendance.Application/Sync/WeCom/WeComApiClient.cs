using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Sync;

/// <summary>
/// 企微开放接口客户端。不记录请求与响应体，错误信息只带接口名、errcode 与截断后的 errmsg，
/// 不带 URL（URL 里有 access_token）。通讯录只取 userid 与姓名；审批读单号、状态、时间、三类考勤控件，
/// 以及文本 / 单选控件、审批流水与评论（用于事由与审批记录）；发消息只回错误码与是否无效账号，消息内容不进异常与日志。
/// </summary>
// 类名与接口名不对应（WeComApiClient / IWeComClient），ABP 按命名约定不会自动暴露接口，需显式声明
[ExposeServices(typeof(IWeComClient), typeof(WeComApiClient))]
public class WeComApiClient : IWeComClient, ISingletonDependency
{
    public const string HttpClientName = "WeCom";

    private const int ErrMsgMaxLength = 60;
    private const int MaxUsers = 100;
    private const int MaxPunchDays = 30;
    private const int MaxDayRuleDays = 30;
    private const int MaxApprovalDays = 31;
    private const int ApprovalPageSize = 100;
    private const int TokenSafetySeconds = 300;
    private const int MemberDeletedCode = 301023;

    /// <summary>账号不在通讯录里；单人实时查询时按没有数据处理。</summary>
    private const int AccountNotFoundCode = 60111;
    private const int AllRecipientsInvalidCode = 81013;
    private const string CardButtonText = "查看详情";
    /// <summary>3 = 全部类型（上下班、外出等）。</summary>
    private const int OpenCheckinDataType = 3;

    /// <summary>打卡明细每分钟 600 次的限额。</summary>
    internal TimeSpan CheckinSpacing { get; set; } = TimeSpan.FromMilliseconds(100);

    /// <summary>日报每分钟 100 次的限额，间隔按此换算；规则快照与日报共用这一档。</summary>
    internal TimeSpan DayReportSpacing { get; set; } = TimeSpan.FromMilliseconds(600);

    internal TimeSpan ApprovalDetailSpacing { get; set; } = TimeSpan.FromMilliseconds(50);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ConcurrentDictionary<string, CachedToken> _tokens = new();
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private readonly Pacer _checkinPacer = new();
    private readonly Pacer _dayReportPacer = new();
    private readonly Pacer _detailPacer = new();

    public WeComApiClient(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public async Task<IReadOnlyList<WeComMember>> GetMembersAsync(WeComConnection connection, CancellationToken cancellationToken = default)
    {
        const string api = "user/simplelist";
        using var doc = await CallAsync(connection, api, HttpMethod.Get, "&department_id=1&fetch_child=1", null, cancellationToken);
        EnsureOk(api, doc.RootElement);

        var members = new List<WeComMember>();
        foreach (var item in Items(doc.RootElement, "userlist"))
        {
            var userId = Str(item, "userid");
            if (userId != null)
            {
                members.Add(new WeComMember(userId, Str(item, "name") ?? ""));
            }
        }

        return members;
    }

    public async Task<IReadOnlyList<WeComPunch>> GetPunchesAsync(
        WeComConnection connection, IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        const string api = "checkin/getcheckindata";
        ValidateWindow(userIds, fromUtc, toUtc, MaxPunchDays);
        if (userIds.Count == 0)
        {
            return [];
        }

        await _checkinPacer.WaitAsync(CheckinSpacing, cancellationToken);
        using var doc = await CallAsync(connection, api, HttpMethod.Post, null, CheckinBody(userIds, fromUtc, toUtc), cancellationToken);
        var root = doc.RootElement;

        // 单独查已删除成员返回 301023；和别人一起查时他被悄悄略过，整批都报时逐人重查
        if (ErrCode(root) == MemberDeletedCode)
        {
            return await OneByOneAsync(userIds, id => GetPunchesAsync(connection, id, fromUtc, toUtc, cancellationToken));
        }

        EnsureOk(api, root);

        var punches = new List<WeComPunch>();
        foreach (var item in Items(root, "checkindata"))
        {
            var userId = Str(item, "userid");
            var checkin = Long(item, "checkin_time");
            if (userId == null || checkin is null or <= 0)
            {
                continue;
            }

            var scheduled = Long(item, "sch_checkin_time");
            punches.Add(new WeComPunch(
                userId,
                Long(item, "groupid") ?? 0,
                Str(item, "groupname") ?? "",
                Str(item, "checkin_type") ?? "",
                Str(item, "exception_type") ?? "",
                FromUnix(checkin.Value),
                scheduled is > 0 ? FromUnix(scheduled.Value) : null));
        }

        return punches;
    }

    public async Task<IReadOnlyList<string>> FindGoneAccountsAsync(
        WeComConnection connection, IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        const string api = "checkin/getcheckindata";
        ValidateRange(fromUtc, toUtc, MaxPunchDays);

        var gone = new List<string>();
        foreach (var userId in userIds)
        {
            await _checkinPacer.WaitAsync(CheckinSpacing, cancellationToken);
            using var doc = await CallAsync(connection, api, HttpMethod.Post, null, CheckinBody([userId], fromUtc, toUtc), cancellationToken);
            if (ErrCode(doc.RootElement) == MemberDeletedCode)
            {
                gone.Add(userId);
                continue;
            }

            EnsureOk(api, doc.RootElement, userId);
        }

        return gone;
    }

    public async Task<IReadOnlyList<WeComDayRule>> GetDayRulesAsync(
        WeComConnection connection, IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        const string api = "checkin/getcheckin_daydata";
        ValidateWindow(userIds, fromUtc, toUtc, MaxDayRuleDays);
        if (userIds.Count == 0)
        {
            return [];
        }

        await _dayReportPacer.WaitAsync(DayReportSpacing, cancellationToken);
        using var doc = await CallAsync(connection, api, HttpMethod.Post, null, CheckinBody(userIds, fromUtc, toUtc), cancellationToken);
        if (ErrCode(doc.RootElement) == MemberDeletedCode)
        {
            return await OneByOneAsync(userIds, id => GetDayRulesAsync(connection, id, fromUtc, toUtc, cancellationToken));
        }

        EnsureOk(api, doc.RootElement);

        var rules = new List<WeComDayRule>();
        foreach (var item in Items(doc.RootElement, "datas"))
        {
            if (!item.TryGetProperty("base_info", out var info) || info.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var userId = Str(info, "acctid");
            var date = Long(info, "date");
            if (userId == null || date is null)
            {
                continue;
            }

            var ruleInfo = info.TryGetProperty("rule_info", out var rule) ? rule : default;
            var segments = Items(ruleInfo, "checkintime")
                .Select(s => new WeComShiftSegment((int)(Long(s, "work_sec") ?? 0), (int)(Long(s, "off_work_sec") ?? 0)))
                .ToList();
            rules.Add(new WeComDayRule(userId, FromUnix(date.Value), Str(ruleInfo, "groupname") ?? "", segments, Long(ruleInfo, "groupid") is > 0 and var groupId ? groupId : null));
        }

        return rules;
    }

    private static async Task<IReadOnlyList<T>> OneByOneAsync<T>(IReadOnlyList<string> userIds, Func<IReadOnlyList<string>, Task<IReadOnlyList<T>>> query)
    {
        var results = new List<T>();
        if (userIds.Count == 1) return results;
        foreach (var userId in userIds)
        {
            results.AddRange(await query([userId]));
        }

        return results;
    }

    public async Task<IReadOnlyList<WeComDayReport>> GetDayReportsAsync(
        WeComConnection connection, string userId, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        const string api = "checkin/getcheckin_daydata";
        ValidateWindow([userId], fromUtc, toUtc, MaxDayRuleDays);

        await _dayReportPacer.WaitAsync(DayReportSpacing, cancellationToken);
        using var doc = await CallAsync(connection, api, HttpMethod.Post, null, CheckinBody([userId], fromUtc, toUtc), cancellationToken);
        if (ErrCode(doc.RootElement) is MemberDeletedCode or AccountNotFoundCode)
        {
            return [];
        }

        EnsureOk(api, doc.RootElement);

        var reports = new List<WeComDayReport>();
        foreach (var item in Items(doc.RootElement, "datas"))
        {
            var info = Obj(item, "base_info");
            var date = Long(info, "date");
            if (date is null)
            {
                continue;
            }

            var rule = Obj(info, "rule_info");
            var summary = Obj(item, "summary_info");
            reports.Add(new WeComDayReport(
                FromUnix(date.Value),
                Str(rule, "groupname") ?? "",
                Str(rule, "schedulename") ?? "",
                (int)(Long(info, "day_type") ?? 0),
                Items(rule, "checkintime")
                    .Select(s => new WeComShiftSegment((int)(Long(s, "work_sec") ?? 0), (int)(Long(s, "off_work_sec") ?? 0)))
                    .ToList(),
                (int)(Long(summary, "checkin_count") ?? 0),
                (int)(Long(summary, "regular_work_sec") ?? 0),
                (int)(Long(summary, "standard_work_sec") ?? 0),
                SecondsOfDay(summary, "earliest_time"),
                // 接口字段名原样拼写为 lastest_time
                SecondsOfDay(summary, "lastest_time"),
                Items(item, "exception_infos")
                    .Select(e => new WeComDayReportException((int)(Long(e, "exception") ?? 0), (int)(Long(e, "count") ?? 0), (int)(Long(e, "duration") ?? 0)))
                    .ToList(),
                (int)(Long(Obj(item, "ot_info"), "ot_duration") ?? 0),
                Items(item, "sp_items")
                    .Select(p => new WeComDayReportSpItem((int)(Long(p, "type") ?? 0), Str(p, "name") ?? "", (int)(Long(p, "count") ?? 0), (int)(Long(p, "duration") ?? 0), Long(p, "time_type") == 1))
                    .ToList()));
        }

        return reports;
    }

    public async Task<IReadOnlyList<WeComPunchDetail>> GetPunchDetailsAsync(
        WeComConnection connection, string userId, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default)
    {
        const string api = "checkin/getcheckindata";
        ValidateWindow([userId], fromUtc, toUtc, MaxPunchDays);

        await _checkinPacer.WaitAsync(CheckinSpacing, cancellationToken);
        using var doc = await CallAsync(connection, api, HttpMethod.Post, null, CheckinBody([userId], fromUtc, toUtc), cancellationToken);
        if (ErrCode(doc.RootElement) is MemberDeletedCode or AccountNotFoundCode)
        {
            return [];
        }

        EnsureOk(api, doc.RootElement);

        var details = new List<WeComPunchDetail>();
        foreach (var item in Items(doc.RootElement, "checkindata"))
        {
            var checkin = Long(item, "checkin_time");
            if (checkin is null or <= 0)
            {
                continue;
            }

            var scheduled = Long(item, "sch_checkin_time");
            details.Add(new WeComPunchDetail(
                Str(item, "groupname") ?? "",
                Str(item, "checkin_type") ?? "",
                Str(item, "exception_type") ?? "",
                FromUnix(checkin.Value),
                scheduled is > 0 ? FromUnix(scheduled.Value) : null,
                Str(item, "location_title") ?? "",
                Str(item, "location_detail") ?? "",
                Str(item, "wifiname") ?? "",
                Str(item, "deviceid") ?? "",
                Str(item, "notes") ?? ""));
        }

        return details;
    }

    public async Task<IReadOnlyList<string>> ListApprovalNumbersAsync(
        WeComConnection connection, DateTime fromUtc, DateTime toUtc, int recordType, string? creatorUserId,
        CancellationToken cancellationToken = default)
    {
        const string api = "oa/getapprovalinfo";
        ValidateRange(fromUtc, toUtc, MaxApprovalDays);

        var filters = new List<Dictionary<string, string>>
        {
            new() { ["key"] = "record_type", ["value"] = recordType.ToString(CultureInfo.InvariantCulture) }
        };
        if (!string.IsNullOrWhiteSpace(creatorUserId))
        {
            filters.Add(new() { ["key"] = "creator", ["value"] = creatorUserId });
        }

        var numbers = new List<string>();
        var cursor = "";
        while (true)
        {
            var body = new Dictionary<string, object?>
            {
                ["starttime"] = ToUnix(fromUtc),
                ["endtime"] = ToUnix(toUtc),
                ["new_cursor"] = cursor,
                ["size"] = ApprovalPageSize,
                ["filters"] = filters
            };
            using var doc = await CallAsync(connection, api, HttpMethod.Post, null, body, cancellationToken);
            EnsureOk(api, doc.RootElement);

            if (doc.RootElement.TryGetProperty("sp_no_list", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                numbers.AddRange(list.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText())
                    .Where(n => !string.IsNullOrWhiteSpace(n))!);
            }

            var next = Str(doc.RootElement, "new_next_cursor");
            // 游标不前进时停止，避免接口异常导致死循环
            if (next == null || next == cursor)
            {
                return numbers;
            }

            cursor = next;
        }
    }

    public async Task<WeComApprovalLookup> GetApprovalAsync(WeComConnection connection, string spNo, CancellationToken cancellationToken = default)
    {
        const string api = "oa/getapprovaldetail";
        await _detailPacer.WaitAsync(ApprovalDetailSpacing, cancellationToken);
        using var doc = await CallAsync(connection, api, HttpMethod.Post, null, new Dictionary<string, object?> { ["sp_no"] = spNo }, cancellationToken);
        var root = doc.RootElement;

        var errcode = ErrCode(root);
        if (errcode != 0)
        {
            return new WeComApprovalLookup(null, errcode, Truncate(Str(root, "errmsg")));
        }

        if (!root.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object)
        {
            throw Fail(api, "invalid response");
        }

        return new WeComApprovalLookup(ParseApproval(info, spNo), 0, null);
    }

    public async Task<int> ProbeAsync(WeComConnection connection, CancellationToken cancellationToken = default)
    {
        var members = await GetMembersAsync(connection, cancellationToken);
        if (members.Count > 0)
        {
            var now = DateTime.UtcNow;
            await GetPunchesAsync(connection, [members[0].UserId], now.AddDays(-1), now, cancellationToken);
        }

        return members.Count;
    }

    public async Task<WeComSendResult> SendMessageAsync(WeComConnection connection, WeComOutgoingMessage message, CancellationToken cancellationToken = default)
    {
        const string api = "message/send";
        var body = new Dictionary<string, object?>
        {
            ["touser"] = message.ToUser,
            ["agentid"] = message.AgentId,
            // 不开 id 转译、不开企微端去重：重复推送由我们自己的推送记录与锁防住
            ["safe"] = 0,
            ["enable_id_trans"] = 0,
            ["enable_duplicate_check"] = 0
        };
        if (message.IsTextCard)
        {
            body["msgtype"] = "textcard";
            body["textcard"] = new Dictionary<string, string>
            {
                ["title"] = message.CardTitle!,
                ["description"] = message.CardDescription!,
                ["url"] = message.CardUrl!,
                ["btntxt"] = CardButtonText
            };
        }
        else
        {
            body["msgtype"] = "text";
            body["text"] = new Dictionary<string, string> { ["content"] = message.Text ?? "" };
        }

        using var doc = await CallAsync(connection, api, HttpMethod.Post, null, body, cancellationToken);
        var root = doc.RootElement;
        var errcode = ErrCode(root);
        // 企微把 invaliduser 里的账号统一转成小写，比较时不分大小写
        var invalid = errcode == AllRecipientsInvalidCode
            || (Str(root, "invaliduser") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(message.ToUser, StringComparer.OrdinalIgnoreCase);
        return new WeComSendResult(errcode, errcode == 0 ? null : Truncate(Str(root, "errmsg")), invalid);
    }

    private static WeComApproval ParseApproval(JsonElement info, string spNo)
    {
        WeComVacation? vacation = null;
        WeComAttendanceControl? attendance = null;
        WeComPunchCorrection? correction = null;
        var controls = new List<WeComApprovalControl>();

        if (info.TryGetProperty("apply_data", out var applyData))
        {
            foreach (var content in Items(applyData, "contents"))
            {
                if (!content.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var control = Str(content, "control");
                switch (control)
                {
                    case "Text" or "Textarea" or "Selector":
                        var id = Str(content, "id");
                        if (id != null)
                        {
                            controls.Add(new WeComApprovalControl(id, control, ChineseText(Items(content, "title")),
                                control == "Selector" ? SelectorText(value) : Str(value, "text")));
                        }

                        break;
                    case "Vacation":
                        vacation ??= ParseVacation(value);
                        break;
                    case "Attendance":
                        attendance ??= ParseAttendance(value);
                        break;
                    case "PunchCorrection":
                        correction ??= ParseCorrection(value);
                        break;
                }
            }
        }

        var applicant = info.TryGetProperty("applyer", out var applyer) ? Str(applyer, "userid") : null;
        return new WeComApproval(
            Str(info, "sp_no") ?? spNo,
            (int)(Long(info, "sp_status") ?? 0),
            applicant ?? "",
            FromUnix(Long(info, "apply_time") ?? 0),
            CompletedAt(info),
            vacation,
            attendance,
            correction,
            new WeComApprovalExtras(controls, Actions(info), Notifyees(info), Comments(info)));
    }

    /// <summary>优先取简体中文文本，没有则取第一项。</summary>
    private static string? ChineseText(IEnumerable<JsonElement> texts)
    {
        var all = texts.ToList();
        return Str(all.FirstOrDefault(t => Str(t, "lang") == "zh_CN"), "text") ?? Str(all.FirstOrDefault(), "text");
    }

    private static string? SelectorText(JsonElement value)
    {
        if (!value.TryGetProperty("selector", out var selector))
        {
            return null;
        }

        var names = Items(selector, "options").Select(option => ChineseText(Items(option, "value"))).OfType<string>().ToList();
        return names.Count == 0 ? null : string.Join("、", names);
    }

    private static List<WeComApprovalAction> Actions(JsonElement info)
    {
        var actions = new List<WeComApprovalAction>();
        foreach (var record in Items(info, "sp_record"))
        {
            foreach (var detail in Items(record, "details"))
            {
                var time = Long(detail, "sptime");
                if (time is > 0)
                {
                    var userId = detail.TryGetProperty("approver", out var approver) ? Str(approver, "userid") : null;
                    actions.Add(new WeComApprovalAction(userId ?? "", (int)(Long(detail, "sp_status") ?? 0), Str(detail, "speech"), FromUnix(time.Value)));
                }
            }
        }

        return actions;
    }

    private static List<string> Notifyees(JsonElement info)
        => Items(info, "notifyer").Select(n => Str(n, "userid")).OfType<string>().ToList();

    private static List<WeComApprovalComment> Comments(JsonElement info)
        => Items(info, "comments").Select(comment => new WeComApprovalComment(
            comment.TryGetProperty("commentUserInfo", out var user) ? Str(user, "userid") ?? "" : "",
            FromUnix(Long(comment, "commenttime") ?? 0),
            Str(comment, "commentcontent"),
            Items(comment, "media_id").Count())).ToList();

    private static DateTime? CompletedAt(JsonElement info)
    {
        long latest = 0;
        foreach (var record in Items(info, "sp_record"))
        {
            foreach (var detail in Items(record, "details"))
            {
                var time = Long(detail, "sptime");
                if (time > latest)
                {
                    latest = time.Value;
                }
            }
        }

        return latest > 0 ? FromUnix(latest) : null;
    }

    private static WeComVacation? ParseVacation(JsonElement value)
    {
        if (!value.TryGetProperty("vacation", out var vacation) || vacation.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var typeName = FirstOptionText(vacation);
        var range = ParseRange(vacation, "attendance");
        return typeName == null || range == null ? null : new WeComVacation(typeName, range);
    }

    private static string? FirstOptionText(JsonElement vacation)
    {
        if (!vacation.TryGetProperty("selector", out var selector))
        {
            return null;
        }

        var option = Items(selector, "options").FirstOrDefault();
        var text = Items(option, "value").FirstOrDefault();
        return Str(text, "text");
    }

    private static WeComAttendanceControl? ParseAttendance(JsonElement value)
    {
        if (!value.TryGetProperty("attendance", out var attendance) || attendance.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var type = Long(attendance, "type");
        var range = ParseRange(attendance, null);
        return type == null || range == null ? null : new WeComAttendanceControl((int)type.Value, range);
    }

    private static WeComPunchCorrection? ParseCorrection(JsonElement value)
    {
        if (!value.TryGetProperty("punch_correction", out var correction) || correction.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var time = Long(correction, "time");
        var day = Long(correction, "daymonthyear");
        return time == null ? null : new WeComPunchCorrection(Str(correction, "state"), FromUnix(time.Value), day > 0 ? FromUnix(day.Value) : null);
    }

    /// <summary>date_range 在 <paramref name="owner"/> 下面，或（vacation）嵌在 owner 的子对象里。</summary>
    private static WeComDateRange? ParseRange(JsonElement owner, string? nested)
    {
        var holder = owner;
        if (nested != null && !(owner.TryGetProperty(nested, out holder) && holder.ValueKind == JsonValueKind.Object))
        {
            return null;
        }

        if (!holder.TryGetProperty("date_range", out var range) || range.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var begin = Long(range, "new_begin");
        var end = Long(range, "new_end");
        if (begin == null || end == null)
        {
            return null;
        }

        return new WeComDateRange(Str(range, "type") ?? "", FromUnix(begin.Value), FromUnix(end.Value), Long(range, "new_duration") ?? 0);
    }

    private static Dictionary<string, object?> CheckinBody(IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc) => new()
    {
        ["opencheckindatatype"] = OpenCheckinDataType,
        ["starttime"] = ToUnix(fromUtc),
        ["endtime"] = ToUnix(toUtc),
        ["useridlist"] = userIds
    };

    private static void ValidateWindow(IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc, int maxDays)
    {
        if (userIds.Count > MaxUsers)
        {
            throw new ArgumentException($"At most {MaxUsers} users per call.", nameof(userIds));
        }

        ValidateRange(fromUtc, toUtc, maxDays);
    }

    private static void ValidateRange(DateTime fromUtc, DateTime toUtc, int maxDays)
    {
        if (toUtc < fromUtc || toUtc - fromUtc > TimeSpan.FromDays(maxDays))
        {
            throw new ArgumentException($"The range must be within {maxDays} days.", nameof(toUtc));
        }
    }

    /// <summary>取 token 后调用；token 失效（40014 / 42001）时清缓存重取并重发一次。</summary>
    private async Task<JsonDocument> CallAsync(
        WeComConnection connection, string api, HttpMethod method, string? extraQuery, object? body,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await GetTokenAsync(connection, forceRefresh: attempt > 0, cancellationToken);
            var url = $"{api}?access_token={Uri.EscapeDataString(token)}{extraQuery}";
            var doc = await SendAsync(api, method, url, body, cancellationToken);
            if (attempt == 0 && ErrCode(doc.RootElement) is 40014 or 42001)
            {
                doc.Dispose();
                continue;
            }

            return doc;
        }
    }

    private async Task<string> GetTokenAsync(WeComConnection connection, bool forceRefresh, CancellationToken cancellationToken)
    {
        var key = connection.CorpId + "\0" + connection.AppSecret;
        if (!forceRefresh && _tokens.TryGetValue(key, out var cached) && cached.IsValid)
        {
            return cached.Value;
        }

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && _tokens.TryGetValue(key, out cached) && cached.IsValid)
            {
                return cached.Value;
            }

            var url = $"gettoken?corpid={Uri.EscapeDataString(connection.CorpId)}&corpsecret={Uri.EscapeDataString(connection.AppSecret)}";
            using var doc = await SendAsync("gettoken", HttpMethod.Get, url, null, cancellationToken);
            EnsureOk("gettoken", doc.RootElement);

            var token = Str(doc.RootElement, "access_token") ?? throw Fail("gettoken", "invalid response");
            var lifetime = Long(doc.RootElement, "expires_in") ?? 0;
            _tokens[key] = new CachedToken(token, Stopwatch.GetTimestamp() + (long)(Math.Max(0, lifetime - TokenSafetySeconds) * (double)Stopwatch.Frequency));
            return token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    /// <summary>网络、HTTP 状态与 JSON 解析失败统一转成不带响应体与 URL 的业务异常。</summary>
    private async Task<JsonDocument> SendAsync(string api, HttpMethod method, string url, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body != null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw Fail(api, $"HTTP {(int)response.StatusCode}");
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw Fail(api, "invalid response");
        }
        catch (HttpRequestException)
        {
            throw Fail(api, "network error");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Fail(api, "timeout");
        }
    }

    private static void EnsureOk(string api, JsonElement root, string? account = null)
    {
        var errcode = ErrCode(root);
        if (errcode != 0)
        {
            var code = errcode.ToString(CultureInfo.InvariantCulture);
            throw Fail(api, account == null ? code : $"{code} ({account})", Str(root, "errmsg"));
        }
    }

    private static int ErrCode(JsonElement root) => (int)(Long(root, "errcode") ?? 0);

    private static BusinessException Fail(string api, string errcode, string? errmsg = null)
    {
        var detail = $"{api} {errcode} {Truncate(errmsg)}".TrimEnd();
        return new BusinessException(AttendanceErrorCodes.WeComRequestFailed).WithData("Detail", detail);
    }

    private static string? Truncate(string? errmsg) =>
        errmsg is { Length: > ErrMsgMaxLength } ? errmsg[..ErrMsgMaxLength] : errmsg;

    private static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray()
            : [];

    private static JsonElement Obj(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : default;

    /// <summary>当天没有打卡时企微给 0，视为没有值。</summary>
    private static int? SecondsOfDay(JsonElement element, string name) =>
        Long(element, name) is > 0 and var seconds ? (int)seconds : null;

    private static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    private static long ToUnix(DateTime utc)
    {
        var instant = utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return new DateTimeOffset(instant).ToUnixTimeSeconds();
    }

    /// <summary>字符串、数字都按文本读取；空白视为没有值。</summary>
    private static string? Str(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static long? Long(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private sealed record CachedToken(string Value, long ExpiresAtTimestamp)
    {
        public bool IsValid => Stopwatch.GetTimestamp() < ExpiresAtTimestamp;
    }

    /// <summary>把请求排成间隔不少于 spacing 的时间槽，多个调用方并发时也不超限。</summary>
    private sealed class Pacer
    {
        private readonly object _gate = new();
        private long _next;

        public async Task WaitAsync(TimeSpan spacing, CancellationToken cancellationToken)
        {
            long wait;
            lock (_gate)
            {
                var now = Stopwatch.GetTimestamp();
                var slot = Math.Max(now, _next);
                _next = slot + (long)(spacing.TotalSeconds * Stopwatch.Frequency);
                wait = slot - now;
            }

            if (wait > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency), cancellationToken);
            }
        }
    }
}
