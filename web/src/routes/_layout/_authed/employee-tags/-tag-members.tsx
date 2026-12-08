import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Building2, Plus, Trash2, UserRound } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import {
  getGetApiAttendanceEmployeeTagsIdMembersQueryKey,
  getGetApiAttendanceEmployeeTagsQueryKey,
  useDeleteApiAttendanceEmployeeTagsIdMembersMemberId,
  useGetApiAttendanceEmployeeTagsIdMembers,
  usePostApiAttendanceEmployeeTagsIdMembersDepartments,
  usePostApiAttendanceEmployeeTagsIdMembersEmployees,
} from "@/api/endpoints/employee-tag/employee-tag";
import type {
  JcStackAttendanceDirectoryEmployeeTagMemberDto,
  JcStackAttendanceDirectoryTaggedEmployeeDto,
} from "@/api/models";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { loadEmployeeOptions, useDepartmentTreeOptions } from "@/components/attendance/lookups";
import { Combobox } from "@/components/combobox/combobox";
import { MultiCombobox } from "@/components/combobox/multi-combobox";
import { DataTable } from "@/components/data-table/data-table";
import { DataTableToolbar } from "@/components/data-table/data-table-toolbar";
import { useDataTable } from "@/components/data-table/use-data-table";
import { useDataTableState } from "@/components/data-table/use-data-table-state";
import { FormCard } from "@/components/form/form-card";
import { Button } from "@/components/ui/button";
import { Label } from "@/components/ui/label";
import { Skeleton } from "@/components/ui/skeleton";
import { Switch } from "@/components/ui/switch";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";

/** 姓名按简体中文排，工号按数字排：默认 locale 下 CJK 按码位排，不是 HR 习惯的拼音序。 */
const collator = new Intl.Collator("zh-Hans", { numeric: true });

type PageState = {
  pagination: { pageIndex: number; pageSize: number };
  sorting: { id: string; desc: boolean }[];
  params: { filter: string };
};

/**
 * 客户端数据的筛选、排序、切片与总数。
 *
 * `useDataTable` 恒为 manualPagination（服务端分页是它的主场景），筛选与排序也一样不代劳：
 * 整份数组直接喂进去的话，页脚显示第 1 页却把几百行全渲染出来，排序箭头点了也毫无反应——
 * 一个点不动的控件比没有这个控件更糟。
 */
function usePage<T>(
  all: T[],
  state: PageState,
  fields: (row: T) => (string | null | undefined)[],
) {
  const { pageIndex, pageSize } = state.pagination;
  const filter = state.params.filter;
  const sort = state.sorting[0];
  return useMemo(() => {
    const keyword = filter.trim();
    let matched =
      keyword === ""
        ? all
        : all.filter((row) =>
            fields(row)
              .filter((text): text is string => Boolean(text))
              .some((text) => text.includes(keyword)),
          );
    if (sort) {
      const read = (row: T) => String((row as Record<string, unknown>)[sort.id] ?? "");
      matched = [...matched].sort(
        (a, b) => collator.compare(read(a), read(b)) * (sort.desc ? -1 : 1),
      );
    }
    const start = pageIndex * pageSize;
    return {
      rows: matched.slice(start, start + pageSize),
      total: matched.length,
      pageCount: Math.max(1, Math.ceil(matched.length / pageSize)),
    };
    // fields 是内联箭头，每渲染都是新引用；它只读 row，不进依赖
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [all, pageIndex, pageSize, filter, sort?.id, sort?.desc]);
}

type MemberRow = JcStackAttendanceDirectoryEmployeeTagMemberDto;
type CoveredRow = JcStackAttendanceDirectoryTaggedEmployeeDto;

const memberCol = createAbpColumns<MemberRow>();
const coveredCol = createAbpColumns<CoveredRow>();

/** 一行成员是「一名员工」还是「一个部门」，两种行的名字取自不同字段，列里统一成一列显示。 */
function MemberName(props: { row: MemberRow }) {
  const { row } = props;
  const isDepartment = Boolean(row.departmentId);
  return (
    <span className="flex min-w-0 items-center gap-2">
      {isDepartment ? (
        <Building2 aria-hidden width={14} height={14} className="shrink-0 text-muted-foreground" />
      ) : (
        <UserRound aria-hidden width={14} height={14} className="shrink-0 text-muted-foreground" />
      )}
      <span className="truncate">{isDepartment ? row.departmentName : row.employeeName}</span>
    </span>
  );
}

/** 列抬头已经是「其他标签」，单元格里不再重复「也在：」。 */
function CoveredIn(props: { row: CoveredRow }) {
  const also = (props.row.alsoInTags ?? []).join("、");
  return <span className="text-muted-foreground">{also === "" ? "—" : also}</span>;
}

/**
 * 标签成员维护。上面一张卡维护成员行（员工 / 部门，对应企微 userlist / partylist），
 * 下面一张卡是展开去重后实际覆盖的在职员工——那才是这个标签真正管着的人。
 *
 * 两处都用分页表格而不是滚动列表：覆盖上百人的标签（大小周考勤就有 211 人）铺成一个长列表
 * 既找不到人也读不完，而表格自带搜索、分页与每页行数。
 */
export function TagMembersTab(props: { tagId: string; editable: boolean }) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const departmentOptions = useDepartmentTreeOptions();
  const [kind, setKind] = useState<"employee" | "department">("employee");
  const [employeeIds, setEmployeeIds] = useState<string[]>([]);
  const [departmentId, setDepartmentId] = useState("");
  const [includeSub, setIncludeSub] = useState(true);

  const membersQuery = useGetApiAttendanceEmployeeTagsIdMembers(props.tagId);

  // 成员变了，标签列表上的「覆盖人数」「被规则引用」也跟着变，两个查询一起失效
  const invalidate = useCallback(() => {
    void queryClient.invalidateQueries({
      queryKey: getGetApiAttendanceEmployeeTagsIdMembersQueryKey(props.tagId),
    });
    void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceEmployeeTagsQueryKey() });
  }, [queryClient, props.tagId]);
  const onError = useBackendErrorToast();

  const addEmployees = usePostApiAttendanceEmployeeTagsIdMembersEmployees({
    mutation: {
      onSuccess: () => {
        setEmployeeIds([]);
        invalidate();
      },
      onError,
    },
  });
  const addDepartment = usePostApiAttendanceEmployeeTagsIdMembersDepartments({
    mutation: {
      onSuccess: () => {
        setDepartmentId("");
        invalidate();
      },
      onError,
    },
  });
  const removeMember = useDeleteApiAttendanceEmployeeTagsIdMembersMemberId({
    mutation: { onSuccess: invalidate, onError },
  });

  const rows = useMemo(() => membersQuery.data?.rows ?? [], [membersQuery.data]);
  const employees = useMemo(() => membersQuery.data?.employees ?? [], [membersQuery.data]);
  const busy = addEmployees.isPending || addDepartment.isPending || removeMember.isPending;

  // 依赖里放 mutate（跨渲染稳定），不放 mutation 对象本身——后者每渲染都是新的，等于没有 memo
  const removeMutate = removeMember.mutate;
  const editable = props.editable;
  const tagId = props.tagId;
  const memberColumns = useMemo(
    () => [
      memberCol.display({
        id: "name",
        header: columnHeader("App::TagMemberName"),
        cell: ({ row }) => <MemberName row={row.original} />,
        enableSorting: false,
      }),
      memberCol.display({
        id: "scope",
        header: columnHeader("App::TagMemberScope"),
        cell: ({ row }) =>
          row.original.departmentId
            ? [
                row.original.includeSubDepartments === true ? L("App::TagIncludeSub") : undefined,
                L("App::TagMemberCovered", row.original.coveredCount ?? 0),
              ]
                .filter(Boolean)
                .join(" · ")
            : row.original.employeeNo || "—",
        enableSorting: false,
      }),
      ...(editable
        ? [
            memberCol.display({
              id: "actions",
              header: () => null,
              meta: { align: "right" as const },
              cell: ({ row }) => (
                <Button
                  type="button"
                  size="sm"
                  variant="ghost"
                  onClick={() => row.original.id && removeMutate({ id: tagId, memberId: row.original.id })}
                  aria-label={L("App::TagRemoveMember")}
                >
                  <Trash2 aria-hidden width={14} height={14} />
                </Button>
              ),
            }),
          ]
        : []),
    ],
    [L, editable, tagId, removeMutate],
  );

  const coveredColumns = useMemo(
    () => [
      coveredCol.text("employeeName", "App::TagMemberName"),
      coveredCol.text("employeeNo", "App::EmployeeNo"),
      coveredCol.text("departmentName", "App::EmployeeDepartment"),
      coveredCol.display({
        id: "named",
        header: columnHeader("App::TagNamed"),
        cell: ({ row }) =>
          row.original.named === true ? (
            <StatusBadge status="info">{L("App::TagNamed")}</StatusBadge>
          ) : (
            <span className="text-muted-foreground">—</span>
          ),
        enableSorting: false,
      }),
      coveredCol.display({
        id: "alsoIn",
        header: columnHeader("App::TagAlsoInColumn"),
        cell: ({ row }) => <CoveredIn row={row.original} />,
        enableSorting: false,
      }),
    ],
    [L],
  );

  const memberState = useDataTableState({ defaultPageSize: 10 });
  const coveredState = useDataTableState({ defaultPageSize: 10 });

  // useDataTable 恒为 manualPagination（服务端分页是它的主场景），客户端数据要自己筛选、
  // 自己切片、自己报总数；直接把整份数组喂进去的话页脚会显示第 1 页却把几百行全渲染出来。
  const memberPage = usePage(rows, memberState, (row) => [
    row.employeeName,
    row.employeeNo,
    row.departmentName,
  ]);
  const coveredPage = usePage(employees, coveredState, (row) => [
    row.employeeName,
    row.employeeNo,
    row.departmentName,
    ...(row.alsoInTags ?? []),
  ]);

  const memberTable = useDataTable({
    columns: memberColumns,
    data: memberPage.rows,
    state: memberState,
    pageCount: memberPage.pageCount,
    rowCount: memberPage.total,
  });
  const coveredTable = useDataTable({
    columns: coveredColumns,
    data: coveredPage.rows,
    state: coveredState,
    pageCount: coveredPage.pageCount,
    rowCount: coveredPage.total,
    getRowId: (row) => row.employeeId ?? "",
  });

  if (membersQuery.isLoading) return <Skeleton className="h-64 w-full" />;

  const canAdd =
    kind === "employee" ? employeeIds.length > 0 && !busy : departmentId !== "" && !busy;
  const add = () =>
    kind === "employee"
      ? addEmployees.mutate({ id: tagId, data: { employeeIds } })
      : addDepartment.mutate({
          id: tagId,
          data: { departmentId, includeSubDepartments: includeSub },
        });

  return (
    <div className="space-y-4">
      {editable && (
        <FormCard title={L("App::TagAddMember")} description={L("App::TagAddMemberHint")}>
          <div className="flex items-center justify-end">
            <ToggleGroup
              type="single"
              size="sm"
              variant="outline"
              value={kind}
              onValueChange={(value) => value && setKind(value as typeof kind)}
            >
              <ToggleGroupItem value="employee">
                <UserRound aria-hidden width={14} height={14} />
                {L("App::TagKindEmployee")}
              </ToggleGroupItem>
              <ToggleGroupItem value="department">
                <Building2 aria-hidden width={14} height={14} />
                {L("App::TagKindDepartment")}
              </ToggleGroupItem>
            </ToggleGroup>
          </div>

          <div className="flex items-start gap-2">
            <div className="min-w-0 flex-1">
              {kind === "employee" ? (
                // 多选一次提交：逐个加的话，每加一人后端都要重新对账一遍并入队一次排班重排
                <MultiCombobox
                  values={employeeIds}
                  onChange={setEmployeeIds}
                  loadOptions={loadEmployeeOptions}
                />
              ) : (
                <Combobox
                  value={departmentId}
                  onChange={(value) => setDepartmentId(value ?? "")}
                  options={departmentOptions}
                />
              )}
            </div>
            <Button type="button" variant="outline" disabled={!canAdd} onClick={add}>
              <Plus aria-hidden width={14} height={14} />
              {kind === "employee" && employeeIds.length > 0
                ? L("App::TagAddCount", employeeIds.length)
                : L("App::TagAdd")}
            </Button>
          </div>

          {kind === "department" && (
            <Label className="flex items-center gap-2 font-normal text-muted-foreground">
              <Switch checked={includeSub} onCheckedChange={setIncludeSub} />
              {L("App::TagIncludeSub")}
            </Label>
          )}
        </FormCard>
      )}

      <FormCard title={L("App::TagMembers")} description={L("App::TagMembersHint")}>
        <DataTable table={memberTable} empty={L("App::TagMembersNone")}>
          <DataTableToolbar table={memberTable} searchPlaceholder={L("App::TagMemberFilterPlaceholder")} />
        </DataTable>
      </FormCard>

      <FormCard title={L("App::TagCoveredEmployees")} description={L("App::TagCoveredHint")}>
        <DataTable table={coveredTable} empty={L("App::TagMembersNone")}>
          <DataTableToolbar table={coveredTable} searchPlaceholder={L("App::TagFilterPlaceholder")} />
        </DataTable>
      </FormCard>
    </div>
  );
}
