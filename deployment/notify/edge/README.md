# 通知入口

这套配置供 Linux ARM64 上的 APAP 默认服务使用。需要 Docker Compose、OpenSSL、curl、cron 和已在 `apap-notify` 内网中运行的同名中转服务。自建服务应替换配置和脚本里的域名，核对架构和镜像摘要，使用独立数据库和适配端凭据。

1. 在源站的虚拟云网络中创建公共网络负载均衡器（NLB）。按下表配置两个 TCP 监听程序和独立后端集。两个后端集都关闭「保留源 IP」，健康检查使用 TCP 和对应的后端端口。公网安全组只挂到 NLB 上，允许 TCP 80 和 8443。实例的通知安全组仅允许 NLB 专用 IPv4 的 /32 访问 TCP 18080 和 18443。检查子网安全列表，确保没有更宽的规则放行这两个端口。保留其他业务的规则。

   | NLB 公网端口 | 实例内网端口 | PROXY 协议 v2 | 用途 |
   | --- | --- | --- | --- |
   | 80 | 18080 | 关闭 | ACME HTTP-01 文件 |
   | 8443 | 18443 | 开启 | 通知 HTTPS，在 Nginx 终止 TLS |

2. 将本目录放在中转旁的独立目录中，限制为 root 可写。在 `.env` 中分两行写入 `NOTIFY_BIND_IP=<实例内网 IPv4>` 和 `NOTIFY_NLB_IP=<NLB 专用 IPv4>`。运行 `sh renew.sh --http-only`，在 `runtime/web/.well-known/acme-challenge/` 放置临时验证文件，确认通过 NLB 可读后移除。新部署的域名用「仅 DNS」模式，A 记录指向 NLB 公网 IPv4。迁移已有证书时，可先用 `curl --resolve` 指向 NLB 测试，再替换原 A 记录，等待旧 TTL 过期后关闭旧入口。
3. 阅读并同意 Let's Encrypt 服务条款后，以 root 运行 `sh renew.sh`。脚本以无邮箱方式注册，申请或复用证书，测试并平滑重载 Nginx。仅挂载当前站点证书到网关。保护 `runtime/`，不要提交、发布或单独复制私钥。
4. 用 root 的 cron 每天两次执行 `/usr/bin/flock -n /run/apap-notify-cert.lock /bin/sh /完整路径/renew.sh`。可用 `docker compose run -T --rm --no-deps certbot renew --dry-run --no-random-sleep-on-renew` 演练续期。检查证书有效期及定时任务日志。
5. 从桌面和适配端所在网络验证 `GET /api/notify/v1/health` 返回 JSON 200，未授权的 `POST /api/notify/v1/bot/take` 返回 401，明文 API 返回 404。用临时设备申请、查询、撤销绑定码。真实群消息须由获准的群成员验收。

网关按原始 TCP 对端地址限制 NLB 来源，仅从受信的 PROXY 协议头恢复 HTTPS 客户端地址，覆盖发往中转的来源字段。网关限制并发、每 IP 请求频率及 4096 字节正文。设备令牌、群授权、绑定码频控、消息去重和队列仍由中转校验。网关不记录访问日志。

更换 NLB 时需同步更新源站安全组和 `NOTIFY_NLB_IP`，运行 `sh renew.sh` 并复测。停用时先安排客户端和适配端迁移，确认新入口可用后撤销旧 DNS 记录，等缓存过期再释放公网 IP。停用本目录的续期任务，执行 `docker compose down`，移除专用负载均衡器和专用入站规则。保留中转容器、绑定库和原有网络。
