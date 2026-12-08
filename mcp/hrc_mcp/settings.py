from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    """全部来自环境变量 HRC_*；没有业务参数，只有地址与技术参数。"""

    model_config = SettingsConfigDict(env_prefix="HRC_")

    api_base: str
    issuer: str
    jwks_url: str
    resource_url: str
    audience: str = "AttendanceHost"
    # 令牌 aud 里有没有 MCP 资源地址取决于授权服务器的行为，按实测结果配置（README「环境变量」）
    validate_token_resource: bool = False
    # 只给开发环境的自签名证书用，生产不得打开
    jwks_insecure: bool = False
    api_insecure: bool = False
    port: int = 8000
    permission_cache_seconds: int = 60
    # MCP 密钥到主站换 access token（扩展授权 urn:hrc:mcp-key）；client_secret 为空即不开密钥模式，hrc_ 令牌一律拒绝
    token_url: str = ""
    mcp_client_id: str = "HrcMcp"
    mcp_client_secret: str = ""
    # 换到的令牌按密钥缓存的秒数；密钥被撤销最多晚这么久生效
    key_cache_seconds: int = 60
    # 上传链接的最长有效秒数；实际还会截到 HR 访问令牌过期前 1 分钟
    upload_link_seconds: int = 1800
    # 镜像里由 Dockerfile 放好；本地开发指向同样布局的目录：根上放两个解析器，external/wecom-differences.yaml、internal/anomaly-causes.yaml
    knowledge_dir: str = "/app/knowledge"
    # 镜像里由 Dockerfile 从 mcp/knowledge/ui-guide/ COPY 进来；本地开发指向那个目录
    ui_guide_dir: str = "/app/knowledge/ui-guide"
