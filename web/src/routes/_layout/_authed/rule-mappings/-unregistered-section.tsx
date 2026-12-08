import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import type { JcStackAttendancePolicyUnregisteredRuleNameDto as UnregisteredRuleDto } from "@/api/models";
import { toDateInput } from "@/components/attendance/time";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { AttendancePermissions } from "@/permissions";

/** 没有未登记的规则时整块不出现：空着的「待办」卡片只会让 HR 多看一眼然后发现没事。 */
export function UnregisteredSection(props: {
  items: UnregisteredRuleDto[];
  pending: boolean;
  onRegister: (item: UnregisteredRuleDto) => void;
  onIgnore: (item: UnregisteredRuleDto) => void;
}) {
  const L = useLocalization();
  if (props.items.length === 0) return null;

  return (
    <Card>
      <CardHeader>
        <CardTitle>{L("App::RuleMappingUnregisteredTitle")}</CardTitle>
        <CardDescription>{L("App::RuleMappingUnregisteredHint")}</CardDescription>
      </CardHeader>
      <CardContent>
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{L("App::RuleMappingName")}</TableHead>
              <TableHead className="text-right">{L("App::RuleMappingEmployeeCount")}</TableHead>
              <TableHead>{L("App::RuleMappingFirstDate")}</TableHead>
              <TableHead />
            </TableRow>
          </TableHeader>
          <TableBody>
            {props.items.map((item) => (
              <TableRow key={item.ruleName}>
                <TableCell>{item.ruleName}</TableCell>
                <TableCell className="text-right tabular-nums">{item.employeeCount ?? 0}</TableCell>
                <TableCell className="tabular-nums">{toDateInput(item.firstDate)}</TableCell>
                <TableCell className="text-right">
                  <PermissionGuard policy={AttendancePermissions.RuleMappings.Create}>
                    <div className="flex justify-end gap-2">
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        disabled={props.pending}
                        onClick={() => props.onRegister(item)}
                      >
                        {L("App::RuleMappingRegisterToGroup")}
                      </Button>
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        disabled={props.pending}
                        onClick={() => props.onIgnore(item)}
                      >
                        {L("App::RuleMappingRegisterAsIgnored")}
                      </Button>
                    </div>
                  </PermissionGuard>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </CardContent>
    </Card>
  );
}
