import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Download, Sparkles } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { SKILL_DOWNLOAD_PATH } from "./-mcp-keys";

const STEPS = [
  "App::AssistantSkillStepAsk",
  "App::AssistantSkillStep1",
  "App::AssistantSkillStepClaude",
  "App::AssistantSkillStep2",
] as const;

/** 技能包公开下载，卡片不设权限守卫。 */
export function AssistantSkillCard() {
  const L = useLocalization();

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <Sparkles width={16} height={16} />
          {L("App::AssistantSkill")}
        </CardTitle>
        <CardDescription>{L("App::AssistantSkillIntro")}</CardDescription>
      </CardHeader>
      <CardContent className="space-y-4">
        <Button asChild variant="outline">
          <a href={SKILL_DOWNLOAD_PATH} download>
            <Download width={14} height={14} />
            {L("App::AssistantSkillDownload")}
          </a>
        </Button>
        <div className="space-y-2">
          <h3 className="text-sm font-medium">{L("App::AssistantSkillInstallTitle")}</h3>
          <ol className="list-decimal space-y-1 pl-5 text-sm text-muted-foreground">
            {STEPS.map((step) => (
              <li key={step}>{L(step)}</li>
            ))}
          </ol>
        </div>
      </CardContent>
    </Card>
  );
}
