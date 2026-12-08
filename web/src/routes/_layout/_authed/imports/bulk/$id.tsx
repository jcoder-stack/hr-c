import { useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute } from "@tanstack/react-router";
import { useCallback } from "react";
import { useGetApiAttendanceBulkImportsId } from "@/api/endpoints/bulk-import/bulk-import";
import { requirePermission } from "@/auth";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import {
  BULK_STATUS,
  type BulkTask,
  discardedShowsExecution,
  RECOGNITION_KEYS,
  shouldPollTask,
} from "@/routes/_layout/_authed/imports/-bulk-imports";
import { ExecutionView } from "@/routes/_layout/_authed/imports/bulk/-execution";
import { DiscardTask } from "@/routes/_layout/_authed/imports/bulk/-bulk-task";
import { PreviewView } from "@/routes/_layout/_authed/imports/bulk/-preview";

export const Route = createFileRoute("/_layout/_authed/imports/bulk/$id")({
  beforeLoad: requirePermission(AttendancePermissions.Imports.Default),
  component: BulkImportPage,
});

function FileList(props: { task: BulkTask }) {
  const L = useLocalization();
  const files = props.task.files ?? [];
  return (
    <ul className="divide-y divide-border rounded-xl border bg-card text-sm">
      {files.map((file) => (
        <li key={file.id} className="flex items-center justify-between gap-3 px-4 py-2">
          <span className="min-w-0 truncate">{file.fileName}</span>
          {file.recognition !== undefined && RECOGNITION_KEYS[file.recognition] ? (
            <span className="shrink-0 text-muted-foreground">
              {L(RECOGNITION_KEYS[file.recognition])}
            </span>
          ) : null}
        </li>
      ))}
    </ul>
  );
}

function PreviewingView(props: { task: BulkTask }) {
  const L = useLocalization();
  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">{L("App::BulkImport:Previewing")}</p>
      <FileList task={props.task} />
      <div>
        <DiscardTask id={props.task.id ?? ""} />
      </div>
    </div>
  );
}

function DiscardedView(props: { task: BulkTask }) {
  const L = useLocalization();
  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">{L("App::BulkImport:Discarded")}</p>
      <FileList task={props.task} />
    </div>
  );
}

function BulkImportPage() {
  const L = useLocalization();
  const { id } = Route.useParams();
  const query = useGetApiAttendanceBulkImportsId(id, {
    query: {
      // 首次就报错时 data 仍是 undefined，不单独判会被当成「还没拿到」而一直重试；
      // 已有数据后某一次轮询失败（网络抖动）不该就此停刷，按任务状态照常轮询
      refetchInterval: (q) =>
        q.state.status === "error" && q.state.data === undefined
          ? false
          : shouldPollTask(q.state.data)
            ? 3000
            : false,
    },
  });
  const { refetch } = query;
  const refresh = useCallback(() => {
    void refetch();
  }, [refetch]);
  const task = query.data;

  let body;
  if (!task) {
    body = query.isError ? (
      <FormErrorSummary errors={[L("Crud:OperationFailed")]} />
    ) : (
      <Skeleton className="h-40 rounded-xl" />
    );
  } else {
    switch (task.status) {
      case BULK_STATUS.Previewing:
        body = <PreviewingView task={task} />;
        break;
      case BULK_STATUS.AwaitingConfirmation:
        body = <PreviewView task={task} />;
        break;
      case BULK_STATUS.Discarded:
        // 导入之后放弃自动核算：数据已经落了，要看执行视图，不能写成「未导入任何数据」
        body = discardedShowsExecution(task) ? (
          <div className="space-y-4">
            <Alert>
              <AlertDescription>{L("App::BulkImport:DiscardedAfterImport")}</AlertDescription>
            </Alert>
            <ExecutionView task={task} onRefresh={refresh} />
          </div>
        ) : (
          <DiscardedView task={task} />
        );
        break;
      default:
        body = <ExecutionView task={task} onRefresh={refresh} />;
    }
  }

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::BulkImport")}</h1>
      {body}
    </section>
  );
}
