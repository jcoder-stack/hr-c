import { PermissionGuard, useLocalization, usePermission } from "@jcoder-stack/abp-react/react";
import { Link } from "@tanstack/react-router";
import { ChevronDown, Download } from "lucide-react";
import { useGetApiAttendanceImportsFormats } from "@/api/endpoints/import/import";
import type {
  JcStackAttendanceImportImportBatchDto,
  JcStackAttendanceImportImportFormatsDto,
} from "@/api/models";
import { exportUrl } from "@/components/attendance/download";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import {
  IMPORT_GUIDES,
  IMPORT_SOURCE_KEYS,
  type ImportGuide,
  type ImportNextStep,
  importGuide,
  importNextStep,
} from "@/routes/_layout/_authed/imports/-import-guide";
import { AttendancePermissions } from "@/permissions";
import { IMPORT_KIND_KEYS } from "@/routes/_layout/_authed/imports/-imports";

/** 认文件的依据与企微自动同步时间来自后端，列名不在前端另抄一份；没取到时只少显示这两项。 */
function useImportFormats() {
  return useGetApiAttendanceImportsFormats({ query: { staleTime: 5 * 60 * 1000 } }).data;
}

function GuideBody(props: { guide: ImportGuide; formats: JcStackAttendanceImportImportFormatsDto | undefined }) {
  const L = useLocalization();
  const { guide, formats } = props;
  const format = formats?.formats?.find((f) => Number(f.kind) === guide.kind);
  const syncTimes = formats?.weComAutoSyncTimes ?? [];
  const expectations = guide.listsColumns ? (format?.expectations ?? []) : [];
  return (
    <div className="space-y-1.5 text-sm text-muted-foreground">
      {guide.autoSynced && syncTimes.length > 0 ? (
        <p className="text-foreground">{L("App::ImportAutoSynced", syncTimes.join("、"))}</p>
      ) : null}
      <p>{L(guide.whereKey)}</p>
      {guide.hintKey ? <p>{L(guide.hintKey)}</p> : null}
      {expectations.map((text) => (
        <p key={text}>{L("App::ImportExpectation", text)}</p>
      ))}
      {format?.hasTemplate ? (
        // 与周期导出同一写法：`<a href>` 不带 download，文件名交给后端的 content-disposition
        <Button asChild variant="outline" size="sm">
          <a href={exportUrl("import-template", String(guide.kind))}>
            <Download width={14} height={14} />
            {L("App::ImportTemplateDownload")}
          </a>
        </Button>
      ) : null}
    </div>
  );
}

/** 逐个导入选了种类之后显示的说明。 */
export function ImportKindGuide(props: { kind: string | number | undefined }) {
  const formats = useImportFormats();
  const guide = importGuide(props.kind);
  if (!guide) return null;
  return <GuideBody guide={guide} formats={formats} />;
}

/** 批量导入拖放区下面的「能导哪些文件」，默认收起。 */
export function ImportGuideList() {
  const L = useLocalization();
  const formats = useImportFormats();
  return (
    <Collapsible className="rounded-lg border border-border">
      <CollapsibleTrigger asChild>
        <button
          type="button"
          className="group flex w-full items-center justify-between px-3 py-2 text-sm"
        >
          <span>{L("App::ImportGuide:Title")}</span>
          <ChevronDown width={16} height={16} className="transition-transform group-data-[state=open]:rotate-180" />
        </button>
      </CollapsibleTrigger>
      <CollapsibleContent>
        <ul className="max-h-80 space-y-3 overflow-y-auto border-t border-border px-3 py-3">
          {IMPORT_GUIDES.map((guide) => (
            <li key={guide.kind} className="space-y-1.5">
              <div className="flex items-center gap-2 text-sm">
                <span>{L(IMPORT_KIND_KEYS[guide.kind] ?? "")}</span>
                <Badge variant="outline">{L(IMPORT_SOURCE_KEYS[guide.source])}</Badge>
              </div>
              <GuideBody guide={guide} formats={formats} />
            </li>
          ))}
        </ul>
      </CollapsibleContent>
    </Collapsible>
  );
}

const NEXT_STEP_KEYS: Record<ImportNextStep["action"], string> = {
  recalculate: "App::ImportNextStep:Recalculate",
  summarize: "App::ImportNextStep:Summarize",
  autoRecalculated: "App::ImportNextStep:AutoRecalculated",
  recalculateByOthers: "App::ImportNextStep:RecalculateByOthers",
};

/** 导入报告页：这批数据落在哪几期、还要做什么才进考勤结果或月报。 */
export function ImportNextStepCard(props: { batch: JcStackAttendanceImportImportBatchDto }) {
  const L = useLocalization();
  const canRecalculate = usePermission([AttendancePermissions.Calculation.Recalculate]);
  const step = importNextStep(props.batch, canRecalculate);
  if (!step) return null;
  return (
    <div className="space-y-2 rounded-xl border border-border p-4 text-sm">
      {step.openCodes.length > 0 ? (
        <>
          <p>{L(NEXT_STEP_KEYS[step.action], step.openCodes.join("、"))}</p>
          <PermissionGuard policy={AttendancePermissions.Periods.Default}>
            <div className="flex flex-wrap gap-2">
              {step.openCodes.map((code) => (
                <Button key={code} asChild variant="outline" size="sm">
                  <Link to="/periods/$code" params={{ code }}>
                    {L("App::ImportNextStep:OpenWorkbench", code)}
                  </Link>
                </Button>
              ))}
            </div>
          </PermissionGuard>
        </>
      ) : null}
      {step.closedCodes.length > 0 ? (
        <p className="text-muted-foreground">{L("App::ImportNextStep:Closed", step.closedCodes.join("、"))}</p>
      ) : null}
    </div>
  );
}
