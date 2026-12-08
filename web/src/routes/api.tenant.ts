import { handleSetTenant } from "@jcoder-stack/abp-react/proxy";
import { createFileRoute } from "@tanstack/react-router";
import { cookieSecure } from "@/auth/auth.config";
import { withoutSecureCookies } from "./-switch/insecure-cookies";

export const Route = createFileRoute("/api/tenant")({
  server: {
    handlers: {
      GET: ({ request }) => {
        const response = handleSetTenant(request);
        return cookieSecure ? response : withoutSecureCookies(response);
      },
    },
  },
});
