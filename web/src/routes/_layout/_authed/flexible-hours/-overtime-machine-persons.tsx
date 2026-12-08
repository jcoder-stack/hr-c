import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2, UserRound } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  useGetApiAttendanceOvertimeMachinePersons,
  useGetApiAttendanceOvertimeMachinePersonsUnassigned,
  usePutApiAttendanceOvertimeMachinePersonsPersonId,
} from "@/api/endpoints/overtime-machine/overtime-machine";
import type { JcStackAttendanceOvertimeMachineOvertimeMachinePersonDto as PersonDto } from "@/api/models";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { loadEmployeeOptions, useEmployeeLookupUnavailable } from "@/components/attendance/lookups";
import { formatPeriod } from "@/components/attendance/time";
import { Combobox } from "@/components/combobox/combobox";
import type { TableColumnDef } from "@/components/data-table/table-core";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { Label } from "@/components/ui/label";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import { refreshOvertimeMachine } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { LoadFailed } from "@/routes/_layout/_authed/periods/$code/frontline/-load-failed";
import { useLocalTable } from "@/routes/_layout/_authed/periods/$code/frontline/-reconcile-parts";

const col = createAbpColumns<PersonDto>();

/** 名单整份返回、在本地分页，没有服务端排序可接。 */
const machineColumns: TableColumnDef<PersonDto>[] = [
  col.text("machineNo", "App::OvertimeMachine:MachineNo", { enableSorting: false }),
  col.text("machineName", "App::OvertimeMachine:MachineName", { enableSorting: false }),
  col.display({
    id: "cardCount",
    header: columnHeader("App::OvertimeMachine:CardCount"),
    meta: { align: "right" },
    cell: ({ row }) => row.original.cardCount ?? 0,
  }),
  col.display({
    id: "dates",
    header: columnHeader("App::OvertimeMachine:CardDates"),
    cell: ({ row }) => (
      <span className="whitespace-nowrap tabular-nums">
        {formatPeriod(row.original.firstDate, row.original.lastDate, "—")}
      </span>
    ),
  }),
];

const assignedColumns: TableColumnDef<PersonDto>[] = [
  ...machineColumns,
  col.display({
    id: "employee",
    header: columnHeader("App::SummaryEmployee"),
    cell: ({ row }) => (
      <span>
        {row.original.employeeName || "—"}
        {row.original.weComAccount ? (
          <span className="text-muted-foreground">（{row.original.weComAccount}）</span>
        ) : null}
      </span>
    ),
  }),
];

const matchPerson = (person: PersonDto, keyword: string) =>
  [person.machineNo, person.machineName, person.employeeName, person.weComAccount].some((text) =>
    text?.toLowerCase().includes(keyword.toLowerCase()),
  );

const NONE: PersonDto[] = [];

export function OvertimeMachinePersons() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const canAssign = can(AttendancePermissions.Imports.Create);
  const unassigned = useGetApiAttendanceOvertimeMachinePersonsUnassigned();
  const persons = useGetApiAttendanceOvertimeMachinePersons();
  const [assigning, setAssigning] = useState<PersonDto | null>(null);
  const [clearing, setClearing] = useState<PersonDto | null>(null);
  const assigned = useMemo(
    () => (persons.data?.items ?? NONE).filter((person) => person.employeeId),
    [persons.data],
  );

  return (
    <div className="space-y-6">
      <section className="space-y-3">
        <h2 className="text-lg font-normal">{L("App::OvertimeMachine:Unassigned")}</h2>
        {unassigned.isError ? (
          <LoadFailed
            text={L("App::OvertimeMachine:PersonsLoadFailed")}
            busy={unassigned.isFetching}
            onRetry={() => void unassigned.refetch()}
          />
        ) : unassigned.isPending ? (
          <Skeleton className="h-32 w-full" />
        ) : (
          <UnassignedTable rows={unassigned.data.items ?? NONE} canAssign={canAssign} onAssign={setAssigning} />
        )}
      </section>
      <section className="space-y-3">
        <h2 className="text-lg font-normal">{L("App::OvertimeMachine:Assigned")}</h2>
        {persons.isError ? (
          <LoadFailed
            text={L("App::OvertimeMachine:PersonsLoadFailed")}
            busy={persons.isFetching}
            onRetry={() => void persons.refetch()}
          />
        ) : persons.isPending ? (
          <Skeleton className="h-32 w-full" />
        ) : (
          <AssignedTable rows={assigned} canAssign={canAssign} onAssign={setAssigning} onClear={setClearing} />
        )}
      </section>
      {assigning ? <AssignDialog key={assigning.id} person={assigning} onClose={() => setAssigning(null)} /> : null}
      {clearing ? <ClearDialog person={clearing} onClose={() => setClearing(null)} /> : null}
    </div>
  );
}

function UnassignedTable(props: { rows: PersonDto[]; canAssign: boolean; onAssign: (person: PersonDto) => void }) {
  const L = useLocalization();
  const { canAssign, onAssign } = props;
  const columns = useMemo<TableColumnDef<PersonDto>[]>(
    () =>
      canAssign
        ? [
            ...machineColumns,
            col.display({
              id: "assign",
              header: columnHeader("Table:Actions"),
              cell: ({ row }) => (
                <Button type="button" size="sm" variant="outline" className="h-7" onClick={() => onAssign(row.original)}>
                  <UserRound width={14} height={14} />
                  {L("App::OvertimeMachine:Assign")}
                </Button>
              ),
            }),
          ]
        : machineColumns,
    [canAssign, onAssign, L],
  );
  const t = useLocalTable(props.rows, columns, false, undefined, matchPerson);
  return <t.Table empty={L("App::OvertimeMachine:UnassignedEmpty")} />;
}

function AssignedTable(props: {
  rows: PersonDto[];
  canAssign: boolean;
  onAssign: (person: PersonDto) => void;
  onClear: (person: PersonDto) => void;
}) {
  const L = useLocalization();
  const { onAssign, onClear } = props;
  const menu = useCallback(
    (person: PersonDto) => (
      <>
        <DropdownMenuItem onSelect={() => onAssign(person)}>{L("App::OvertimeMachine:ChangeEmployee")}</DropdownMenuItem>
        <DropdownMenuItem onSelect={() => onClear(person)}>{L("App::OvertimeMachine:ClearEmployee")}</DropdownMenuItem>
      </>
    ),
    [L, onAssign, onClear],
  );
  const t = useLocalTable(props.rows, assignedColumns, false, props.canAssign ? menu : undefined, matchPerson);
  return <t.Table empty={L("App::OvertimeMachine:AssignedEmpty")} />;
}

function useAssign(onDone: () => void) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { mutateAsync, isPending } = usePutApiAttendanceOvertimeMachinePersonsPersonId();
  const assign = async (personId: string | undefined, employeeId: string | null) => {
    if (!personId) return;
    try {
      await mutateAsync({ personId, data: { employeeId } });
      toast.success(L("Crud:Saved"));
      await refreshOvertimeMachine(queryClient);
      onDone();
    } catch (error) {
      showError(error);
    }
  };
  return { assign, pending: isPending };
}

const personText = (person: PersonDto) => [person.machineNo, person.machineName].filter(Boolean).join(" · ");

function AssignDialog(props: { person: PersonDto; onClose: () => void }) {
  const L = useLocalization();
  const { person } = props;
  const [employeeId, setEmployeeId] = useState("");
  const lookupUnavailable = useEmployeeLookupUnavailable();
  const { assign, pending } = useAssign(props.onClose);
  return (
    <Dialog open onOpenChange={(open) => (open || pending ? undefined : props.onClose())}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L("App::OvertimeMachine:AssignTitle", personText(person))}</DialogTitle>
          <DialogDescription>{L("App::OvertimeMachine:AssignHint")}</DialogDescription>
        </DialogHeader>
        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            if (employeeId) void assign(person.id, employeeId);
          }}
        >
          {lookupUnavailable ? (
            <p className="text-sm text-muted-foreground">{L("App::OvertimeMachine:EmployeeLookupUnavailable")}</p>
          ) : null}
          <div className="space-y-2">
            <Label htmlFor="overtime-machine-employee">{L("App::SummaryEmployee")}</Label>
            <Combobox
              id="overtime-machine-employee"
              value={employeeId === "" ? undefined : employeeId}
              onChange={(value) => setEmployeeId(value ?? "")}
              loadOptions={loadEmployeeOptions}
              disabled={pending}
            />
          </div>
          <DialogFooter>
            <Button type="button" variant="ghost" disabled={pending} onClick={props.onClose}>
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={pending || employeeId === ""}>
              {pending ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
              {L("App::OvertimeMachine:AssignConfirm")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

function ClearDialog(props: { person: PersonDto; onClose: () => void }) {
  const L = useLocalization();
  const { assign, pending } = useAssign(props.onClose);
  return (
    <AlertDialog open onOpenChange={(open) => (open || pending ? undefined : props.onClose())}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{L("App::OvertimeMachine:ClearTitle", personText(props.person))}</AlertDialogTitle>
          <AlertDialogDescription>{L("App::OvertimeMachine:ClearHint")}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel disabled={pending}>{L("Form:Cancel")}</AlertDialogCancel>
          <AlertDialogAction
            disabled={pending}
            onClick={(event) => {
              // 默认点击会先关掉对话框，改由请求成功后关
              event.preventDefault();
              void assign(props.person.id, null);
            }}
          >
            {L("App::OvertimeMachine:ClearEmployee")}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}
