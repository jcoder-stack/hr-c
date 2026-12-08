import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { z } from "zod";
import {
  getGetApiFeatureManagementFeaturesQueryKey,
  useGetApiFeatureManagementFeatures,
  usePutApiFeatureManagementFeatures,
} from "@/api/endpoints/features/features";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { useAppForm } from "@/components/form/form-hook";
import { SubmitButton } from "@/components/form/submit-button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { FeatureManagementPermissions } from "@/permissions";
import { MAX_PER_USER_FEATURE, parseMaxPerUser } from "../profile/-mcp-keys";

/** 系统以宿主身份运行：宿主功能值 = providerName T、providerKey 空。 */
const HOST = { providerName: "T", providerKey: "" };

export function MaxPerUserCard() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const query = useGetApiFeatureManagementFeatures(HOST);
  const feature = query.data?.groups
    ?.flatMap((group) => group.features ?? [])
    .find((item) => item.name === MAX_PER_USER_FEATURE);
  const current = parseMaxPerUser(feature?.value);

  return (
    <Card className="max-w-xl">
      <CardHeader>
        <CardTitle>{L("App::McpKeysMaxPerUser")}</CardTitle>
        <CardDescription>{L("App::McpKeysMaxPerUserHelp")}</CardDescription>
      </CardHeader>
      <CardContent>
        {query.isPending ? (
          <Skeleton className="h-9 w-full" />
        ) : can(FeatureManagementPermissions.ManageHostFeatures) && current !== undefined ? (
          <MaxPerUserForm current={current} />
        ) : (
          <p className="text-2xl tabular-nums">{current ?? "—"}</p>
        )}
      </CardContent>
    </Card>
  );
}

function MaxPerUserForm(props: { current: number }) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const save = usePutApiFeatureManagementFeatures();
  const form = useAppForm(
    abpFormOptions({
      defaultValues: { value: props.current },
      schema: z.object({ value: z.number().int().min(0).max(100) }),
      submit: async (values) => {
        await save.mutateAsync({
          data: { features: [{ name: MAX_PER_USER_FEATURE, value: String(values.value) }] },
          params: HOST,
        });
      },
      onSuccess: async () => {
        toast.success(L("Crud:Saved"));
        await queryClient.invalidateQueries({
          queryKey: getGetApiFeatureManagementFeaturesQueryKey(HOST),
        });
      },
    }),
  );

  return (
    <form
      className="flex items-end gap-3"
      onSubmit={(event) => {
        event.preventDefault();
        void form.handleSubmit();
      }}
    >
      <form.AppForm>
        <form.FormErrors />
      </form.AppForm>
      <form.AppField name="value">
        {(field) => <field.NumberField label={L("App::McpKeysMaxPerUser")} required />}
      </form.AppField>
      <form.Subscribe selector={(state) => state.isSubmitting}>
        {(pending) => <SubmitButton pending={pending} />}
      </form.Subscribe>
    </form>
  );
}
