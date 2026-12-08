# 被 hr.conf 里三条 Codex 别名 location 引用：转发 /auth 的 AS 元数据，带标记头让宿主把 issuer 改成 MCP 地址、scope 列表限定为获准的
proxy_pass http://hrc-api:8080;
# location 里一有 proxy_set_header 就不再继承 server 级的，Host 与协议要重写一遍，否则元数据里的端点是容器内网地址
proxy_set_header Host              $http_host;
proxy_set_header X-Forwarded-Proto $scheme;
proxy_set_header X-HRC-AS-Alias    mcp;
