# HR.C

HR.C 是一套面向企业 HR 的考勤核算系统：排班、打卡、请假/外出/出差/补卡、日核算、周期结算与月报导出，外加一个给 AI 助手用的 MCP server，让 HR 用自然语言查考勤、解释判定、处理申诉、做月结检查。

数据来源以企业微信为主，支持两种方式：导入企微后台导出的 Excel，或调用企微接口同步。

## 功能概览

- **组织与人员**：部门树、员工、标签；可按花名册维护在职名单（多段任职、入离职日期）；企微账号绑定
- **考勤规则**：班次（固定、弹性、自由打卡、跨零点夜班、多段班、班内休息）；考勤组（按周固定、大小周、循环、轮换），规则按生效日期分版本保存；按部门或标签自动分配；请假/外出/出差的起步时长与取整规则；补卡时限；节假日日历，可自动拉取法定节假日
- **数据接入**：导入企微打卡、请假、外出、出差、补卡、花名册、标签文件，导入后可回滚；企微接口自动同步；加班打卡机文件导入
- **核算**：逐日核算迟到、早退、缺卡、旷工、工时与加班，规则或数据有变动时自动重算；可以人工纠正、批量补卡、批量豁免
- **结算**：按周期汇总考勤、出月报、提供多种 HR 版式报表与部门签字表；封账前列出异常与配置问题
- **对账**：上传企微月报和系统结果逐项对比，并用知识库说明两边口径不同的地方
- **MCP**：约 28 个 `hrc_*` 工具。支持 OAuth 登录，也支持个人 MCP 密钥；写操作必须先预览；在 Claude 桌面版等支持 MCP Apps 的客户端里能显示交互式月历和导入卡片

## 技术栈

| 部分 | 技术 |
| --- | --- |
| 后端 | .NET 10、ABP 10.6（DDD 分层）、EF Core 10 + PostgreSQL、OpenIddict、Mapperly、MiniExcel |
| 前端 | TanStack Start（React，BFF 形态）、shadcn/ui、[`@jcoder-stack/abp-react`](https://www.npmjs.com/package/@jcoder-stack/abp-react) |
| MCP | Python 3.12、官方 `mcp` SDK（Streamable HTTP）、uv |
| 部署 | Docker Compose + nginx 网关 |

## 目录结构

```
hr-c/
├── JcStack.Attendance/        # 考勤模块（可插拔 ABP 模块，业务都在这里）
│   ├── src/                   # Domain.Shared → Domain → Application(.Contracts) → EntityFrameworkCore → HttpApi → Installer
│   └── test/                  # Domain.Tests（业务规则）/ Application.Tests / EntityFrameworkCore.Tests
├── src/                       # 宿主：HttpApi.Host（API + OpenIddict + Swagger）、DbMigrator（迁移与种子）
├── test/                      # 宿主测试
├── web/                       # 前端
├── mcp/                       # MCP server
│   ├── hrc_mcp/
│   └── knowledge/             # MCP 运行时读取的知识库（见下文）
└── etc/deploy/                # Dockerfile、docker-compose、nginx、部署脚本
```

## 本地开发

前置：.NET 10 SDK、Docker（跑 PostgreSQL 16）、[Bun](https://bun.sh)（前端）、[uv](https://docs.astral.sh/uv/)（MCP）、ABP CLI（`dotnet tool install -g Volo.Abp.Studio.Cli`）。

### 后端

开发库用 Docker 跑一个 PostgreSQL 16，容器名叫 `hrc-postgres`：

```bash
docker run -d --name hrc-postgres -p 5432:5432 \
  -e POSTGRES_PASSWORD="$(openssl rand -base64 24)" postgres:16-alpine
```

DbMigrator 和 Host 都从**当前工作目录**读取 `appsettings.json`，所以要先进入项目目录再运行。连接串不用改文件，也不要把密码写进文件，在 shell 里从容器读出来，再用环境变量传入：

```bash
PW=$(docker inspect hrc-postgres --format '{{range .Config.Env}}{{println .}}{{end}}' | sed -n 's/^POSTGRES_PASSWORD=//p')
export ConnectionStrings__Default="Host=localhost;Port=5432;Database=AttendanceHost;User ID=postgres;Password=$PW;"

cd src/JcStack.AttendanceHost.HttpApi.Host && abp install-libs && cd -
cd src/JcStack.AttendanceHost.DbMigrator && dotnet run && cd -    # 建库、迁移、写种子数据
cd src/JcStack.AttendanceHost.HttpApi.Host && dotnet run          # https://localhost:44352/swagger
```

默认管理员账号是 `admin` / `1q2w3E*`（ABP 默认值）。上线前务必修改。

构建与测试：

```bash
dotnet build JcStack.AttendanceHost.slnx
dotnet test JcStack.Attendance/JcStack.Attendance.slnx
```

模块测试使用 SQLite 内存库，不需要 PostgreSQL。

新增迁移：

```bash
dotnet ef migrations add <Name> -p src/JcStack.AttendanceHost.EntityFrameworkCore -s src/JcStack.AttendanceHost.DbMigrator
```

### 前端

```bash
cd web
cp .env.example .env      # 填 AUTH_SESSION_SECRET；后端用自签证书时按注释设置 AUTH_EXTRA_CA_FILE
bun install
bun run dev               # http://localhost:3000
bun run typecheck && bun run test
```

后端接口有变动时，运行 `npx jc-abp gen` 重新生成 `src/api` 下的客户端代码。

### MCP

```bash
cd mcp
uv sync --extra dev
uv run pytest -q
uv run hrc-mcp            # 需要下表的环境变量
```

| 环境变量 | 必填 | 说明 |
| --- | --- | --- |
| `HRC_API_BASE` | 是 | 后端 API 根地址 |
| `HRC_ISSUER` | 是 | 授权服务器 issuer，即宿主的 OpenIddict 地址 |
| `HRC_JWKS_URL` | 是 | JWKS 地址 |
| `HRC_RESOURCE_URL` | 是 | 本 MCP server 的对外地址 |
| `HRC_AUDIENCE` | 否 | 访问令牌的 `aud`，默认 `AttendanceHost` |
| `HRC_VALIDATE_TOKEN_RESOURCE` | 否 | 是否要求 `aud` 里包含 `HRC_RESOURCE_URL`，默认 `false` |
| `HRC_TOKEN_URL` / `HRC_MCP_CLIENT_SECRET` | 否 | 开启个人 MCP 密钥模式时填写；密钥要和宿主的 `MCP_CLIENT_SECRET` 一致 |
| `HRC_KNOWLEDGE_DIR` / `HRC_UI_GUIDE_DIR` | 否 | 知识库与操作手册目录，本地开发指向 `mcp/knowledge` 和 `mcp/knowledge/ui-guide` |
| `HRC_JWKS_INSECURE` / `HRC_API_INSECURE` | 否 | 跳过 TLS 校验，仅限开发环境使用自签证书时打开 |

完整字段见 `mcp/hrc_mcp/settings.py`。发布前可以运行 `python3 mcp/tools/check-contract.py`，对照宿主的 Swagger 检查 MCP 依赖的接口是否都还在。

## 用 Docker 跑一整套

`etc/deploy/local.sh` 会用当前代码构建 api / migrator / web / mcp 四个镜像，并在本机起一套带 HTTPS 和 MCP 的完整环境：

```bash
etc/deploy/local.sh init      # 生成配置、口令、签名证书与 HTTPS 证书，放在 ~/.hrc/hrc-local
etc/deploy/local.sh build
etc/deploy/local.sh deploy    # 备份 → 迁移 → 替换容器 → 等待健康检查通过
```

容器名带 compose 项目名前缀：服务器上默认是 `hrc-postgres`、`hrc-api`、`hrc-web`、`hrc-mcp`、`hrc-nginx`，本机这套是 `hrc-local-*`。

部署到服务器：

1. 用 `etc/deploy/release.sh <tag>`（设置 `REGISTRY`）构建镜像并推送到你的镜像仓库
2. 在服务器的部署目录运行 `bootstrap.sh`，生成 `.env`、`secrets.env` 和签名证书（需要设置 `REGISTRY`、`TAG`、`PUBLIC_URL`）
3. 运行 `./deploy.sh <tag>`

`gen-tls.sh` 用来生成私有根证书和网关证书。MCP 客户端要求 HTTPS，所以接入 MCP 前要先开启 HTTPS。各项配置的说明见 `etc/deploy/.env.example` 和 `secrets.env.example`。

## 业务参数默认关闭

判罚阶梯、补卡时限、请假起步、入职日豁免这类业务参数，代码里**一律不设默认值**：

- 没有配置，就等于没有这条规则
- 限制、判罚、扣减类的开关默认全部关闭

所有规则都在界面上由业务方配置（考勤组、班次、请假规则、考勤设置），配了什么一眼能看到。技术参数（分页上限、重试次数、缓冲大小等）不受此限。

## 企微对账知识库

MCP 解释"系统和企微为什么对不上"时，会读取 `mcp/knowledge/` 下的文件：

- `external/wecom-differences.yaml`：和企微的已知口径差异。仓库里只有几条用虚构账号写的**示例**，部署方要按自己对账查出的差异替换。格式见文件头部说明。
- `internal/anomaly-causes.yaml`：异常的常见成因，写的是排查方向，不含结论。
- `ui-guide/*.md`：操作手册，`hrc_how_to` 用它回答"在哪里点、怎么操作"。运行 `python3 mcp/tools/check-ui-guide.py` 可以检查手册里提到的界面文字和前端是否一致。

这些文件会在构建 MCP 镜像时打包进去，修改后要重新构建镜像才会生效。

## 数据与隐私

企微导出的 Excel 含员工姓名和账号，不要提交到仓库（`.gitignore` 已经排除了根目录下的 `samples/`）。测试用的 fixtures 全部是合成数据。

## 许可证

[MIT](LICENSE)
