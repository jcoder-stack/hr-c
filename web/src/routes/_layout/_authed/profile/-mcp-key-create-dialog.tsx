import { useLocalization } from "@jcoder-stack/abp-react/react";
import { z } from "zod";
import { usePostApiAttendanceMcpKeys } from "@/api/endpoints/mcp-key/mcp-key";
import type { JcStackAttendanceMcpKeysCreatedMcpKeyDto as CreatedMcpKey } from "@/api/models";
import { abpFormOptions } from "@/components/abp/crud/abp-form-options";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { useAppForm } from "@/components/form/form-hook";
import { SubmitButton } from "@/components/form/submit-button";
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { expiryInstant } from "./-mcp-keys";

export function McpKeyCreateDialog(props: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onCreated: (created: CreatedMcpKey) => void;
}) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const create = usePostApiAttendanceMcpKeys();
  const form = useAppForm(
    abpFormOptions({
      defaultValues: { name: "", expiresOn: "" },
      schema: z.object({ name: z.string().trim().min(1, L("Form:Required")), expiresOn: z.string() }),
      submit: async (values) => {
        const created = await create.mutateAsync({
          data: { name: values.name.trim(), expiresAt: expiryInstant(values.expiresOn, timeZone) },
        });
        form.reset();
        props.onCreated(created);
      },
    }),
  );
  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent>
        <form
          onSubmit={(event) => {
            event.preventDefault();
            void form.handleSubmit();
          }}
        >
          <DialogHeader>
            <DialogTitle>{L("App::McpKeyNew")}</DialogTitle>
          </DialogHeader>
          <div className="space-y-4 py-4">
            <form.AppForm>
              <form.FormErrors />
            </form.AppForm>
            <form.AppField name="name">
              {(field) => (
                <field.TextField
                  label={L("App::McpKeyName")}
                  placeholder={L("App::McpKeyNamePlaceholder")}
                  required
                />
              )}
            </form.AppField>
            <form.AppField name="expiresOn">
              {(field) => (
                <field.DateField label={L("App::McpKeyExpiresOn")} description={L("App::McpKeyExpiresHelp")} />
              )}
            </form.AppField>
          </div>
          <DialogFooter>
            <form.Subscribe selector={(state) => state.isSubmitting}>
              {(pending) => <SubmitButton pending={pending} />}
            </form.Subscribe>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
