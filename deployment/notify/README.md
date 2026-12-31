# APAP NEXT 刷闪遇闪推送

只在刷闪确认特殊奇波并保存发现记录后产生 `farm.special_found`。巡航、常驻扫描、奇波蛋、疑似图标、历史记录重读和手动标记都不会触发。刷闪遇闪处理需选绕过或暂停。这个开关与本机提示音及第三方通知相互独立。请勿把 QQ 中转地址填入第三方通知的通用 Webhook，两者的消息格式不同。

## 给玩家

1. 在「设置 → 通知 → 刷闪群提醒」开启 QQ 群提醒。
2. 获取绑定码，将整条 `apap 绑定 XXXXXXXX` 发到界面提示的群。绑定码五分钟内有效，只能认领一次。请只使用自己软件生成的码。
3. 回软件核对昵称、遮罩 QQ 号和群号，再点「确认是我」。如果不一致，取消绑定并重新获取。
4. 在本群发送 `apap 状态`、`apap 关闭`、`apap 开启`、`apap 解绑` 或 `apap 帮助`。状态指群端接收状态，软件本机开关需单独开启。同一机器人、群和成员对应一台设备，更换设备前请先解绑。

确认绑定后，群成员能看到机器人 @ 你的提醒，包括地图、遇闪策略和合并次数。绑定时会将群号、机器人账号、发言者 QQ 号和昵称发给中转。昵称及账号仅用于核对和投递，解绑会删除该设备的绑定与待发队列。已经发到群里的内容无法通过解绑撤回。不需要创意工坊账号。

设备凭据、Webhook 地址和签名密钥使用当前 Windows 用户的 DPAPI 加密，存放在数据目录的 `farm-notifications.dpapi`。诊断导出和完整数据导出都不附带此文件。切换到另一台电脑或另一个 Windows 用户后请重新绑定。

## 自建与其他接收端

新增 Webhook 请使用「设置 → 通知 → 第三方通知」。通用 Webhook 支持图片和巡航报告，详见[使用说明](../../docs/使用与验收.md#通知)。下列刷闪专用协议只用于 QQ 中转及已保存的旧版 Webhook。

- 旧版刷闪专用 Webhook 直接由桌面端向你的 HTTPS 地址发 POST。接收端自行决定通知方式，无需部署中转或 ChatLuna。地址不允许带登录信息或 URL 片段，客户端禁用重定向。界面只回显主机名，保存会替换旧密钥。移除后此入口隐藏，同时关闭群提醒，不会自动切换到已绑定的 QQ。
- 自建中转可以复用绑定流程。未绑定时，在 QQ 群提醒中展开「自建中转」，填写 HTTPS 域名，例如 `https://notify.example.org`。协议前缀固定为 `/api/notify/v1/`。切换域名前先解绑，避免向新服务传送旧站设备凭据。

两种方式使用相同的 UTF-8 JSON 正文。上报仅含以下字段，不含账号、游戏 UID、截图、路线名、坐标、群号或自由文本。

```json
{
  "version": 1,
  "event": "farm.special_found",
  "eventId": "b5aa7f30-ec01-4391-9ee6-6309fd18ad47",
  "time": "2026-12-29T01:02:03+00:00",
  "data": { "map": "felis", "action": "skip", "evidence": "minimap" }
}
```

`action` 为 `skip` 或 `pause`，`evidence` 为 `minimap` 或 `screen`。地图 ID 目前有 `felis`、`sprout-valley`。时间含时区。选择 Webhook 并填写密钥时，客户端用该密钥的 UTF-8 字节，通过 HMAC-SHA256 对**原始 HTTP 正文字节**签名。请求头为 `X-APAP-Signature: sha256=<小写十六进制摘要>`。接收端应使用常量时间比较，检查时间窗口和事件 ID，并在接收成功后返回 2xx。

桌面端仅保留最近 24 条内存任务，退出时停止发送。网络故障、超时、429 和 5xx 会在后台有限次重试，同一事件重用 ID。服务端将事件去重，五分钟过期，一名成员每 30 秒最多领取一条提醒，同群至少间隔五秒，间隔内合并未领取的提醒。离线重连可补领仍有效的消息。群内关闭接收会清空待发队列，本机关闭停止新的上报。上报成功仅表示接收端已接受请求。极端情况下，发送后、回执前插件重启仍可能重复提醒。

## 部署中转

在独立目录放置本目录中的 Dockerfile、.dockerignore、compose.yaml、relay.py。生成独立的适配端密钥，保存在受限文件中。以下命令用于一套全新的部署。

```sh
install -d -m 700 -o 65532 -g 65532 data
umask 077
python3 -c 'import secrets;print(secrets.token_urlsafe(48))' > adapter.key
chown 65532:65532 adapter.key
printf 'APAP_GROUPS=123456789\n' > .env
docker compose up -d --build --wait
```

`APAP_GROUPS` 填允许的真实群号，多个群以英文逗号分隔。容器以 UID 65532 运行，无公开端口。SQLite 文件在 `data/`，请仅允许相应服务账户读写。备份须按个人信息保护。不要将密钥、数据库或机器人配置打入镜像、安装包或 Git。

对外 HTTPS 网关可使用 [工坊网关](../route-hub/notify_gateway.py)，在工坊服务的 Compose 配置里将 `apap-notify` 作为外部网络加入该服务，同时保留原网络。也可使用独立的 HTTPS 反向代理，将该前缀送至内网 `apap-notify:8080`。只允许表中路径，POST 限制 4096 字节，保留 Authorization、Content-Type、Content-Length。由可信代理覆盖 X-Notify-Client，禁止透传客户端伪造的地址，避免记录密钥和正文。代理应提供限流、请求超时和适合程序客户端的访问策略。验证 GET 健康检查返回 JSON 200、无授权访问机器人接口返回 401、普通网站及其他 API 保持原有访问策略。若看到 HTML 验证页，先排查该域名的安全事件。

## 接入 ChatLuna v2

APAP 默认通知入口为 `https://notify.88480721.xyz:8443/api/notify/v1/`。桌面端和 ChatLuna 访问同一个中转。旧工坊网关仍使用原数据库，已有设备无需重新绑定。工坊页面与通知入口分别维护。

独立网关的部署、续证和回滚见 [edge/README.md](edge/README.md)。

将 `chatluna/index.mjs`、`chatluna/commands.mjs` 放到宿主的 `data/extensions/apap-notify/v1/`，通过安全通道将适配端密钥放到宿主工作目录下的 `data/.apap-notify/adapter.key`，仅运行账号可读。依赖宿主已有的 Satori、ChatLuna Schema 和 OneBot。将下面条目加入 `chatluna.yml` 的 `extensions.config` 列表，按实际工作目录、群号和域名修改。

```yaml
- id: apap-notify
  name: /app/data/extensions/apap-notify/v1/index.mjs
  label: APAP NEXT 刷闪提醒
  config:
    groups: ["123456789"]
    endpoint: https://notify.example.org/api/notify/v1/
```

插件从家里云主动发起 HTTPS 请求，无需向公网开放 OneBot、ChatLuna、数据库或家庭网络端口。群指令由前置中间件直接处理，使用真实发言者和所在群，忽略私信和未授权群。收发均不调用大模型。适配端只能传递通知，客户端没有远程控制游戏的命令入口。正常启动日志含 `APAP notify relay connected`。停用时移除该扩展并撤销其密钥。轮换时同步更新两端受限文件，重新创建中转容器并重新加载插件。

## 协议与验收

除健康检查外均为 JSON POST。设备令牌和适配端密钥通过 `Authorization: Bearer <token>` 传递，二者不能互换。适配端代表可信机器人，只向自己管理的同一组受信实例提供该密钥。其他开发者可独立部署，或选 Webhook。其他 QQ 适配可以使用 `commands.mjs` 的默认 `/apap` 前缀，ChatLuna 显式传入 `apap`。

| 路径 | 授权 | 行为 |
| --- | --- | --- |
| GET health | 无 | 返回服务健康状态 |
| start | 无 | 空对象，返回一次性 code、过期时间和设备 token |
| status | 设备 | 返回 waiting、claimed 或 bound，认领后携带核对信息和 challenge |
| confirm | 设备 | 提交用户核对过的 challenge，确认绑定 |
| unbind | 设备 | 取消待确认绑定或解除现有绑定 |
| event | 设备 | 固定事件，返回 queued、muted 或 duplicate |
| bot/command | 适配端 | op、bot、group、user，bind 另带 code 和 nick。支持 status、enable、disable、unbind |
| bot/take | 适配端 | 空对象，返回 empty 或 delivery。必须再次核对群和机器人账号，只用平台原生 @ 和固定文案 |
| bot/ack | 适配端 | 收到发送成功结果后提交 id 和 lease。45 秒无回执可重新领取，旧回执不能删除新租约 |

在本目录执行 `python3 -B -m unittest -v test_relay` 和 `node --test chatluna/commands.test.mjs`。测试使用临时数据库及回环地址，不连接真实 QQ。上线前另行验证客户端所在网络可访问 HTTPS，使用获准的群和成员完成真实收发测试。
