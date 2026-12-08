import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useCallback } from "react";
import { toast } from "sonner";
import { abpErrorMessage } from "@/components/abp/crud/abp-form-errors";

/** 不走表单校验器的动作（行菜单的启停、工作台的确认框、导入上传）没有字段级错误通道，后端的拒绝理由
 *  只能在这里转成 toast；静默吞掉会让 HR 以为动作已经生效，或不知道为什么做不成。
 *  返回的函数跨渲染稳定，可以直接放进 memo 依赖。 */
export function useBackendErrorToast() {
  const L = useLocalization();
  return useCallback(
    (error: unknown) => {
      toast.error(abpErrorMessage(error) ?? L("Crud:OperationFailed"));
    },
    [L],
  );
}
