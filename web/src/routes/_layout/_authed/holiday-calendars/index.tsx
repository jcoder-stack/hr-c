import type { Localize } from "@jcoder-stack/abp-react/react";
import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { type QueryClient, useQueryClient } from "@tanstack/react-query";
import { createFileRoute, useNavigate } from "@tanstack/react-router";
import { CalendarDays, Star } from "lucide-react";
import { useCallback, useState } from "react";
import { toast } from "sonner";
import { z } from "zod";
import {
  getApiAttendanceHolidayCalendars,
  getGetApiAttendanceHolidayCalendarsQueryKey,
  postApiAttendanceHolidayCalendars,
  postApiAttendanceHolidayCalendarsIdSetDefault,
  useDeleteApiAttendanceHolidayCalendarsId,
  useGetApiAttendanceHolidayCalendars,
  usePostApiAttendanceHolidayCalendars,
  usePostApiAttendanceHolidayCalendarsIdSetDefault,
  usePutApiAttendanceHolidayCalendarsId,
} from "@/api/endpoints/holiday-calendar/holiday-calendar";
import type {
  JcStackAttendancePolicyCreateUpdateHolidayCalendarDto,
  JcStackAttendancePolicyHolidayCalendarDto,
} from "@/api/models";
import {
  postApiAttendanceHolidayCalendarsBody,
  postApiAttendanceHolidayCalendarsBodyCodeMax,
  postApiAttendanceHolidayCalendarsBodyNameMax,
  postApiAttendanceHolidayCalendarsBodyYearMax,
  postApiAttendanceHolidayCalendarsBodyYearMin,
} from "@/api/schemas/holiday-calendar/holiday-calendar";
import { requirePermission } from "@/auth";
import { createCrudService } from "@/components/abp/crud/crud-service";
import { useAbpSheet } from "@/components/abp/sheet/use-abp-sheet";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { AttendancePermissions } from "@/permissions";
import { statutoryNotAdoptedKey } from "@/routes/_layout/_authed/holiday-calendars/-calendar";
import {
  invalidateNextYearStatus,
  NextYearCalendarNotice,
} from "@/routes/_layout/_authed/holiday-calendars/-next-year-notice";
import {
  DEFAULT_CALENDAR_CODE,
  NewYearCalendarDialog,
  type NewYearCalendarFormValues,
} from "@/routes/_layout/_authed/holiday-calendars/-new-year-dialog";

function IsActiveCell(props: { active: boolean | undefined }) {
  const L = useLocalization();
  return (
    <StatusBadge status={props.active ? "success" : "neutral"}>
      {L(props.active ? "App::Active" : "App::Inactive")}
    </StatusBadge>
  );
}

/** 条目数，为 0 且是默认日历时标出来。
 *
 *  判据是「默认且为空」而不是「为空」：连续运转日历本来就一条节假日都没有，那是它的本意。
 *  而一本空的默认日历会把那一年的春节国庆排成普通工作日，排出来的结果和配置正确时一模一样。 */
function EntryCountCell(props: {
  count: number;
  isDefault: boolean | undefined;
  year: number | undefined;
  statutoryNotAdopted: boolean | undefined;
}) {
  const L = useLocalization();
  const alarming = props.isDefault === true && props.count === 0;
  return (
    <span className="inline-flex items-baseline gap-2">
      <span className="tabular-nums">{props.count}</span>
      {props.statutoryNotAdopted === true ? (
        // 比「空」徽章具体，出现时顶替它；徽章只放短标签，整句说明放进悬浮提示
        <Tooltip>
          <TooltipTrigger asChild>
            <span>
              <StatusBadge status="warning">{L("App::HolidayCalendar:StatutoryNotAdoptedShort")}</StatusBadge>
            </span>
          </TooltipTrigger>
          <TooltipContent>
            {L(statutoryNotAdoptedKey(props.count), String(props.year ?? ""))}
          </TooltipContent>
        </Tooltip>
      ) : alarming ? (
        <StatusBadge status="warning">{L("App::CalendarEmptyDefault")}</StatusBadge>
      ) : null}
    </span>
  );
}

/** 只在是默认时给徽章：留白比一枚「非默认」徽章更快让人扫到那一行。 */
function IsDefaultCell(props: { isDefault: boolean | undefined }) {
  const L = useLocalization();
  if (!props.isDefault) return null;
  return <StatusBadge status="success">{L("App::HolidayCalendar:IsDefault")}</StatusBadge>;
}

const col = createAbpColumns<JcStackAttendancePolicyHolidayCalendarDto>();
const columns = [
  col.text("code", "App::CalendarCode"),
  col.display({
    id: "year",
    header: columnHeader("App::CalendarYear"),
    cell: ({ row }) => row.original.year,
    meta: { align: "right", className: "tabular-nums" },
  }),
  col.text("name", "App::CalendarName"),
  col.display({
    id: "entryCount",
    header: columnHeader("App::CalendarEntryCount"),
    // 列表接口带回完整的 entries（Entries 是 EF 的拥有集合，随主体一起加载），直接数即可
    cell: ({ row }) => (
      <EntryCountCell
        count={row.original.entries?.length ?? 0}
        isDefault={row.original.isDefault}
        year={row.original.year}
        statutoryNotAdopted={row.original.statutoryNotAdopted}
      />
    ),
    meta: { align: "right" },
    enableSorting: false,
  }),
  col.display({
    id: "isDefault",
    header: columnHeader("App::HolidayCalendar:IsDefault"),
    cell: ({ row }) => <IsDefaultCell isDefault={row.original.isDefault} />,
    enableSorting: false,
  }),
  col.display({
    id: "isActive",
    header: columnHeader("App::IsActive"),
    cell: ({ row }) => <IsActiveCell active={row.original.isActive} />,
    enableSorting: false,
  }),
];

export const Route = createFileRoute("/_layout/_authed/holiday-calendars/")({
  beforeLoad: requirePermission(AttendancePermissions.HolidayCalendars.Default),
  component: HolidayCalendarsPage,
});

interface CrudMutationCallbacks {
  onSuccess?: () => void;
  onError?: (error: unknown) => void;
}

/** 表格与抽屉只按列表 key 失效；建、删、启停都可能改变下一年日历是否就绪，顺带刷新那条提示。 */
function withNextYearStatusRefresh(
  callbacks: CrudMutationCallbacks | undefined,
  queryClient: QueryClient,
): CrudMutationCallbacks {
  return {
    onError: callbacks?.onError,
    onSuccess: () => {
      callbacks?.onSuccess?.();
      void invalidateNextYearStatus(queryClient);
    },
  };
}

function useCreateHolidayCalendar(options?: { mutation?: CrudMutationCallbacks }) {
  const queryClient = useQueryClient();
  return usePostApiAttendanceHolidayCalendars({
    mutation: withNextYearStatusRefresh(options?.mutation, queryClient),
  });
}

function useUpdateHolidayCalendar(options?: { mutation?: CrudMutationCallbacks }) {
  const queryClient = useQueryClient();
  return usePutApiAttendanceHolidayCalendarsId({
    mutation: withNextYearStatusRefresh(options?.mutation, queryClient),
  });
}

function useDeleteHolidayCalendar(options?: { mutation?: CrudMutationCallbacks }) {
  const queryClient = useQueryClient();
  return useDeleteApiAttendanceHolidayCalendarsId({
    mutation: withNextYearStatusRefresh(options?.mutation, queryClient),
  });
}

const holidayCalendarService = createCrudService({
  useList: useGetApiAttendanceHolidayCalendars,
  useCreate: useCreateHolidayCalendar,
  useUpdate: useUpdateHolidayCalendar,
  useDelete: useDeleteHolidayCalendar,
  listKey: getGetApiAttendanceHolidayCalendarsQueryKey,
  policy: AttendancePermissions.HolidayCalendars.Default,
  supportsFilter: true,
});

interface HolidayCalendarFormValues {
  code: string;
  year: number;
  name: string;
  isActive: boolean;
}

function toValues(record: JcStackAttendancePolicyHolidayCalendarDto): HolidayCalendarFormValues {
  return {
    code: record.code ?? "",
    year: record.year ?? Number.NaN,
    name: record.name ?? "",
    isActive: record.isActive ?? true,
  };
}

function toInput(
  value: HolidayCalendarFormValues,
): JcStackAttendancePolicyCreateUpdateHolidayCalendarDto {
  return {
    code: value.code,
    year: value.year,
    name: value.name,
    isActive: value.isActive,
  };
}

/** `year` 是 `[Range(2000, 2100)]` 的非空 int，留空会以 0 提交必被后端拒绝，
 *  故收紧成必填 `z.number()`，不套 `optionalNumberValue()`——生成的 body schema 把它标成
 *  `.optional()` 只因 C# 侧没有 `[Required]`，并不代表业务上真的可空。 */
function createHolidayCalendarSchema(L: Localize) {
  return postApiAttendanceHolidayCalendarsBody.extend({
    code: z
      .string()
      .trim()
      .min(1, L("App::CalendarCodeRequired"))
      .max(postApiAttendanceHolidayCalendarsBodyCodeMax),
    year: z
      .number(L("App::CalendarYearRequired"))
      .min(postApiAttendanceHolidayCalendarsBodyYearMin)
      .max(postApiAttendanceHolidayCalendarsBodyYearMax),
    name: z
      .string()
      .trim()
      .min(1, L("App::CalendarNameRequired"))
      .max(postApiAttendanceHolidayCalendarsBodyNameMax),
    isActive: z.boolean(),
  });
}

function HolidayCalendarsPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const canUpdate = can(AttendancePermissions.HolidayCalendars.Update);
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const timeZone = useTenantTimeZone();
  const currentYear = Number(todayIso(timeZone).slice(0, 4));
  const [newYearOpen, setNewYearOpen] = useState(false);

  // 新建默认年份取「现有最大年份 + 1」：HR 维护日历的场景几乎只有「排下一年」。
  const latestYear = useGetApiAttendanceHolidayCalendars({
    Sorting: "year desc",
    MaxResultCount: 1,
  });
  const defaultYear =
    (latestYear.data?.items?.[0]?.year ?? currentYear - 1) + 1;

  const showBackendError = useBackendErrorToast();
  // 设默认会把同年其它日历的默认位清掉，列表整页都可能变，故成功后整体失效重取
  const setDefault = usePostApiAttendanceHolidayCalendarsIdSetDefault({
    mutation: {
      onSuccess: () => {
        void queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceHolidayCalendarsQueryKey(),
        });
        void invalidateNextYearStatus(queryClient);
      },
      // 已停用的日历后端会拒绝（HolidayCalendarInactive），把消息透出，否则 HR 点了没反应
      onError: showBackendError,
    },
  });

  const sheet = useAbpSheet(holidayCalendarService, {
    emptyValues: { code: "", year: currentYear, name: "", isActive: true },
    toValues,
    toCreate: toInput,
    toUpdate: toInput,
    schema: () => createHolidayCalendarSchema(L),
    // 新建态给宾语；编辑/查看态以日历名称领衔。同一 code 每年各一条记录，所以副标题必须带年份，
    // 只给 code 分不出在看哪一年。
    title: (mode, record) =>
      mode === "create" ? L("App::HolidayCalendarCreateTitle") : (record?.name ?? ""),
    subtitle: (mode, record) =>
      mode === "create" ? undefined : [record?.code, record?.year].filter(Boolean).join(" · "),
  });

  // 条目走独立的 PUT {id}/entries 端点、按整张日历替换，不塞进日历的编辑抽屉；单独一个编辑页，
  // 从行内「···」菜单进。引用必须稳定：它进 AbpTable 的 columns memo 依赖，内联箭头会让
  // 列模型每渲染重建，开发期的 churn 告警又会被 dev server 回送给客户端，形成告警回路。
  const setDefaultMutate = setDefault.mutate;
  const rowMenu = useCallback(
    (record: JcStackAttendancePolicyHolidayCalendarDto) => {
      if (!canUpdate) return undefined;
      const id = record.id;
      return (
        <>
          {id !== undefined && (
            <DropdownMenuItem
              key="entries"
              onClick={() => void navigate({ to: "/holiday-calendars/$id", params: { id } })}
            >
              <CalendarDays />
              {L("App::HolidayCalendar:Maintain")}
            </DropdownMenuItem>
          )}
          {!record.isDefault && record.isActive && id !== undefined && (
            <DropdownMenuItem
              key="set-default"
              onClick={() =>
                setDefaultMutate(
                  { id },
                  {
                    onSuccess: () =>
                      toast.success(
                        L("App::HolidayCalendar:SetDefaultDone", String(record.year ?? "")),
                      ),
                  },
                )
              }
            >
              <Star />
              {L("App::HolidayCalendar:SetDefault")}
            </DropdownMenuItem>
          )}
        </>
      );
    },
    [canUpdate, L, navigate, setDefaultMutate],
  );

  const createYearCalendar = useCallback(
    async (value: NewYearCalendarFormValues) => {
      const code = value.code.trim() || DEFAULT_CALENDAR_CODE;
      const isDefaultCode = code === DEFAULT_CALENDAR_CODE;
      const name =
        value.name.trim() ||
        (isDefaultCode
          ? L("App::HolidayCalendar:DefaultName", String(value.year))
          : `${code} ${value.year}`);
      const created = await postApiAttendanceHolidayCalendars({
        code,
        year: value.year,
        name,
        isActive: true,
      });

      // 只有 DEFAULT 才可能成为默认日历；该年份已经有别的默认日历时也不抢——抢了会把 HR 之前的选择悄悄改掉。
      if (isDefaultCode && created.id !== undefined) {
        const sameYear = await getApiAttendanceHolidayCalendars({
          Year: value.year,
          MaxResultCount: 100,
        });
        const hasDefault = (sameYear.items ?? []).some((item) => item.isDefault === true);
        if (!hasDefault) {
          await postApiAttendanceHolidayCalendarsIdSetDefault(created.id);
        }
      }

      await queryClient.invalidateQueries({
        queryKey: getGetApiAttendanceHolidayCalendarsQueryKey(),
      });
      void invalidateNextYearStatus(queryClient);
      setNewYearOpen(false);
      if (created.id !== undefined) {
        await navigate({ to: "/holiday-calendars/$id", params: { id: created.id } });
      }
    },
    [L, navigate, queryClient],
  );

  // 工具条的「新增」按钮由 AbpTableView 按 onOpen 渲染，没有单独的 onClick 插槽；
  // 在 onOpen 里截下 create 是唯一不新增第二个 primary 按钮的接法。
  const sheetOpen = sheet.open;
  const onOpen = useCallback(
    (mode: "create" | "edit" | "view", record?: JcStackAttendancePolicyHolidayCalendarDto) => {
      if (mode === "create") {
        setNewYearOpen(true);
        return;
      }
      sheetOpen(mode, record);
    },
    [sheetOpen],
  );

  const t = useAbpTable(holidayCalendarService, {
    columns,
    onOpen,
    row: { menu: rowMenu },
  });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::HolidayCalendars")}</h1>

      <NextYearCalendarNotice />

      <t.Table />

      <NewYearCalendarDialog
        // 年份查询还在途时先不认这个 key：落定后的重取会换掉 key、把 HR 已经改过的输入重置掉
        key={latestYear.isSuccess ? defaultYear : "pending"}
        open={newYearOpen}
        onOpenChange={setNewYearOpen}
        defaultYear={defaultYear}
        submit={createYearCalendar}
      />

      <sheet.Sheet>
        <sheet.form.AppForm>
          <sheet.form.FormErrors />
        </sheet.form.AppForm>

        <sheet.form.AppField name="code">
          {(field) => (
            <field.TextField label={L("App::CalendarCode")} required disabled={sheet.readOnly} />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="year">
          {(field) => (
            <field.NumberField label={L("App::CalendarYear")} required disabled={sheet.readOnly} />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="name">
          {(field) => (
            <field.TextField label={L("App::CalendarName")} required disabled={sheet.readOnly} />
          )}
        </sheet.form.AppField>

        <sheet.form.AppField name="isActive">
          {(field) => <field.SwitchField label={L("App::IsActive")} disabled={sheet.readOnly} />}
        </sheet.form.AppField>
      </sheet.Sheet>
    </section>
  );
}
