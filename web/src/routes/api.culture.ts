import { handleSetCulture } from "@jcoder-stack/abp-react/proxy";
import { createFileRoute } from "@tanstack/react-router";
import { cookieSecure } from "@/auth/auth.config";
import { withoutSecureCookies } from "./-switch/insecure-cookies";

export const Route = createFileRoute("/api/culture")({
  server: {
    handlers: {
      GET: ({ request }) => {
        const response = handleSetCulture(request);
        return cookieSecure ? response : withoutSecureCookies(response);
      },
    },
  },
});
