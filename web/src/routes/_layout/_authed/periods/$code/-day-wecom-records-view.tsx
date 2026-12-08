import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { useGetApiAttendancePeriodsCodeEmployeesEmployeeIdWecomRecords } from "@/api/endpoints/period-summary/period-summary";
import { useGetApiAttendanceWecomSyncEmployeesEmployeeIdPeriodsCodeState } from "@/api/endpoints/we-com-employee-sync/we-com-employee-sync";
import type {
  JcStackAttendanceSettlementEmployeeWeComRecordsDto as EmployeeWeComRecordsDto,
  JcStackAttendanceSettlementWeComRawCellDto as RawCellDto,
  JcStackAttendanceSettlementWeComRawTableDto as RawTableDto,
} from "@/api/models";
import { JcStackAttendancePunchWeComLiveUnavailableReason as UnavailableReason } from "@/api/models/jcStackAttendancePunchWeComLiveUnavailableReason";
import { JcStackAttendancePunchWeComRecordsSource as RecordsSource } from "@/api/models/jcStackAttendancePunchWeComRecordsSource";
import { Instant } from "@/components/attendance/tenant-time-zone";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Skeleton } from "@/components/ui/skeleton";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { RowCountFooter } from "@/routes/_layout/_authed/periods/$code/-day-cells";
import { cellAppearance, headerGroups, imageLinks, leadCellAppearance } from "@/routes/_layout/_authed/periods/$code/-wecom-records";

// 这里是实时查询，不跟全局 5 分钟：与后端 1 分钟缓存对齐，再久 HR 看到的就不是「实时」了
const LIVE_STALE_TIME = 60_000;

const HEADER_CELL = "border-b border-border bg-muted px-3 py-3 text-left font-normal whitespace-nowrap";
// 列多到要横向滚动，第一列（日期）钉住，滚到最右边还知道看的是哪一天
const STICKY = "sticky left-0 z-10";

const APPEARANCE_CLASSES = {
  danger: "bg-status-error/10 text-status-error",
  muted: "bg-muted text-muted-foreground",
  makeup: "bg-status-info/15 text-status-info",
} as const;

function RawCell(props: { cell: RawCellDto | undefined }) {
  const L = useLocalization();
  const { value, link } = props.cell ?? {};
  const external = (href: string, text: string | null | undefined) => (
    <a key={href} href={href} target="_blank" rel="noreferrer noopener" className="underline underline-offset-4">
      {text}
    </a>
  );
  if (link) return external(link, value);
  const images = imageLinks(value);
  if (images.length === 0) return <>{value ?? ""}</>;
  return (
    <span className="flex gap-2">
      {images.map((href, index) => external(href, L("App::WeComRecordsImage", index + 1)))}
    </span>
  );
}

/** 列是文件带来的，假勤类型等每份导出都可能不同，所以不走按固定列定义的 DataTable；单元格一律原文显示，颜色照文件。 */
function RawTable(props: { table: RawTableDto | undefined }) {
  const columns = props.table?.columns ?? [];
  const rows = props.table?.rows ?? [];
  const groups = headerGroups(columns);
  return (
    <div className="space-y-2">
      <div className="max-h-[70vh] overflow-auto rounded-xl border border-border">
        <table className="w-max border-collapse text-sm">
          <thead className="sticky top-0 z-20">
            {groups.length > 0 ? (
              <tr>
                {groups.map((group, index) => (
                  <th
                    key={`${group.label}-${index}`}
                    colSpan={group.span}
                    className={`${HEADER_CELL} ${index === 0 ? STICKY : ""}`}
                  >
                    {group.label ?? ""}
                  </th>
                ))}
              </tr>
            ) : null}
            <tr>
              {columns.map((column, index) => (
                <th
                  key={`${column.group}-${column.name}-${index}`}
                  className={`${HEADER_CELL} ${index === 0 ? STICKY : ""}`}
                >
                  {column.name}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row, rowIndex) => (
              <tr key={`${row.date}-${rowIndex}`}>
                {columns.map((column, index) => {
                  const cell = row.cells?.[index];
                  const appearance = index === 0 ? leadCellAppearance(row.cells) : cellAppearance(cell);
                  return (
                    <td
                      key={`${column.group}-${column.name}-${index}`}
                      className={cn(
                        "border-b border-border p-0 whitespace-nowrap tabular-nums",
                        index === 0 && `${STICKY} bg-background`,
                      )}
                    >
                      {/* 底色是半透明的，画在内层：钉住的第一列要靠 td 的不透明底盖住滚到它下面的格子 */}
                      <div className={cn("flex min-h-13 items-center px-3", appearance && APPEARANCE_CLASSES[appearance])}>
                        <RawCell cell={cell} />
                      </div>
                    </td>
                  );
                })}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <RowCountFooter count={rows.length} />
    </div>
  );
}

/** 最近一次文件导入的时间来自同步状态接口，只有持 `Sync.Run` 的人取得到。 */
function LastFileImport(props: { code: string; employeeId: string }) {
  const L = useLocalization();
  const state = useGetApiAttendanceWecomSyncEmployeesEmployeeIdPeriodsCodeState(props.employeeId, props.code);
  if (!state.data) return null;
  return state.data.lastFileImportAtUtc ? (
    <>
      {L("App::WeComRecordsLastImport")}
      <Instant value={state.data.lastFileImportAtUtc} />
    </>
  ) : (
    L("App::WeComRecordsNoImport")
  );
}

function QueryingNote() {
  const L = useLocalization();
  return (
    <output className="flex items-center gap-2 text-sm text-muted-foreground">
      <Loader2 className="size-4 animate-spin" aria-hidden />
      {L("App::WeComRecordsQuerying")}
    </output>
  );
}

const FALLBACK_KEYS = {
  [UnavailableReason.NUMBER_1]: { full: "App::WeComRecordsFallbackNotConfigured", short: "App::WeComRecordsReasonNotConfigured" },
  [UnavailableReason.NUMBER_2]: { full: "App::WeComRecordsFallbackApiFailed", short: "App::WeComRecordsReasonApiFailed" },
  [UnavailableReason.NUMBER_3]: { full: "App::WeComRecordsFallbackNoData", short: "App::WeComRecordsReasonNoData" },
} as const;

/** 没拿到实时数据的原因；`withFile` 为 true 时句末带「下面是导入的文件」，否则只说原因。 */
function unavailableText(L: (key: string, ...args: string[]) => string, view: EmployeeWeComRecordsDto, withFile: boolean) {
  const keys = FALLBACK_KEYS[view.unavailableReason as keyof typeof FALLBACK_KEYS];
  if (!keys) return null;
  return L(withFile ? keys.full : keys.short, view.unavailableMessage ?? "");
}

function SourceNote(props: { code: string; employeeId: string; view: EmployeeWeComRecordsDto }) {
  const L = useLocalization();
  const { view } = props;
  if (view.source === RecordsSource.NUMBER_1) {
    return (
      <p className="text-sm text-muted-foreground">
        {L("App::WeComRecordsLiveSource")}
        {view.queriedAtUtc ? <Instant value={view.queriedAtUtc} /> : null}
      </p>
    );
  }
  return (
    <p className="text-sm text-muted-foreground">
      {unavailableText(L, view, true) ?? L("App::WeComRecordsFileSource")}{" "}
      <PermissionGuard policy={AttendancePermissions.Sync.Run}>
        <LastFileImport code={props.code} employeeId={props.employeeId} />
      </PermissionGuard>
    </p>
  );
}

/** 企微打卡导出的原文，HR 不用再去企微翻就能和系统结果对照。切到这个视图才取数：一个人一个月上百行、几十列。 */
export function DayWeComRecordsView(props: { code: string; employeeId: string }) {
  const L = useLocalization();
  const [sheet, setSheet] = useState<"summary" | "detail">("summary");
  const query = useGetApiAttendancePeriodsCodeEmployeesEmployeeIdWecomRecords(props.code, props.employeeId, {
    query: { staleTime: LIVE_STALE_TIME },
  });

  if (query.isError) return <FormErrorSummary errors={[L("Crud:OperationFailed")]} />;
  if (query.isPending) {
    return (
      <div className="space-y-3">
        <QueryingNote />
        <Skeleton className="h-64 rounded-xl" />
      </div>
    );
  }

  const view = query.data;
  if (!view.detail?.rows?.length && !view.summary?.rows?.length) {
    const reason = unavailableText(L, view, false);
    return (
      <div className="space-y-3">
        <p className="text-sm text-muted-foreground">
          {reason
            ? `${reason}${L("App::WeComRecordsNoFile")}`
            : L(view.weComAccount ? "App::WeComRecordsEmpty" : "App::WeComRecordsNoAccount")}
        </p>
      </div>
    );
  }
  return (
    <div className="space-y-3">
      <SourceNote code={props.code} employeeId={props.employeeId} view={view} />
      {query.isFetching ? <QueryingNote /> : null}
      <ToggleGroup
        type="single"
        variant="outline"
        size="sm"
        value={sheet}
        onValueChange={(value) => {
          if (value === "detail" || value === "summary") setSheet(value);
        }}
      >
        <ToggleGroupItem value="summary">{L("App::WeComRecordsSummary")}</ToggleGroupItem>
        <ToggleGroupItem value="detail">{L("App::WeComRecordsDetail")}</ToggleGroupItem>
      </ToggleGroup>
      <RawTable table={sheet === "summary" ? view.summary : view.detail} />
    </div>
  );
}
