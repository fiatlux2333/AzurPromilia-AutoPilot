# NEXT 创意工坊

新页面使用 /next/ 和 /api/next/。应用基于现有 v92 服务镜像，沿用原有账号 Cookie、用户 ID、管理员和诊断包接口。旧首页继续由 v92 提供。新线路、文件夹、互动和插件包保存在数据卷 next-hub 子目录。

## 线路分类与筛选

单条和文件夹共用线路用途。巡航对应 `patrol`，刷闪对应 `farm_shiny` 和 `farm_mixed`。同类文件夹显示用途和总条数，混合文件夹分别显示每种用途的条数。地图旁的数字是整个资源的节点总数。分类直接取自已有线路，作者无需重新上传。

「只看文件夹」可以和用途、地图、推荐一起使用。指定用途和地图时，文件夹内至少要有一条线路同时符合这两个条件。筛选不会改变文件夹内的条数或下载内容。

## 构建与隔离验证

先按集成版要求安装 web 的锁定依赖。在仓库根目录运行以下命令。

```powershell
node deployment/route-hub/build.cjs
Set-Location deployment/route-hub
tar -cf candidate.tar Dockerfile next_main.py next_hub.py next_validation.py community_pack.py community_hub.py notify_gateway.py site/hub.js site/hub.css site/index.html
```

将归档解到独立构建目录。在服务器上复用已发布的 site/felis.webp 和 site/sprout-valley.webp，或用 Pillow 将旧服务的 basemaps/felis.jpg、basemaps/sprout_valley.jpg 缩至最长边 2048，按质量 82 转为对应 WebP。构建上下文只包含上述文件。基础镜像需要包含 v92 的 app 和 static，固定在已验证的 v92 标签。不要把生产环境变量、用户数据或本机线路放进上下文。

```sh
docker build -t apap-route-hub:next-candidate .
docker run -d --name apap-next-check -p 127.0.0.1:18091:8080 --tmpfs /data:rw,size=256m \
  -e DATA_DIR=/data -e SESSION_SECRET="$(openssl rand -hex 32)" apap-route-hub:next-candidate
```

将本机 IPv6 回环端口 19091 转发到服务器 127.0.0.1 的 18091。确认目标为上述全新、使用 tmpfs 的一次性测试容器后，使用带 requests 的 Python 运行 smoke.py。脚本会注册临时账号和写入测试资源，禁止连接生产服务或生产数据卷。验证社区插件时，创建测试容器时另加 `-e APAP_COMMUNITY_PREVIEW=1` 并留空 `APAP_PLUGIN_AUTHORS`，用来验证普通账号没有投稿权限。完成后删除测试容器。

## 发布与回滚

1. 保存原 Compose 文件和运行镜像标签，在受限备份目录中用 SQLite backup API 为 hub.db 和已存在的 next-hub/resources.db 创建一致性快照，保存已有 ZIP。检查快照 quick_check。
2. 将通过验证的同一镜像标记为独立版本。将构建目录保留在 next-releases 下。检查 apap-route-hub 的 build、image 和 pull_policy，保留原端口、网络和挂载。仅在需要变更社区插件开放范围时调整下文的预览配置，其他环境变量保持原样。运行 docker compose config -q。
3. 执行 docker compose up -d --no-build --no-deps apap-route-hub。检查原首页、/api/config、/next/、脚本、样式、两张底图、/api/next/health 和 /api/next/resources。未登录请求 /api/next/resources?manage=true 应返回 403。另行在正常浏览器及桌面客户端验证公网访问。
4. 如需回滚，恢复上一步备份的 Compose 文件，确认原镜像标签仍指向备份记录中的镜像，再次仅重建 apap-route-hub 服务。保留 next-hub 数据。正常版本回退无需覆盖用户数据库。

## 客户端边界

独立 WebView 只接收指定页面发出的 ready、choose 和 import 消息。用户先在客户端选择本机线路，再确认公开发布。下载线路会在本地重新校验并保存为副本。插件页支持管理员发布 NEXT 声明式 ZIP，用户下载后在「创意工坊 → 已安装」中手动导入。

## 社区插件受邀预览

该模块默认关闭，关闭时不挂载新接口，也不初始化社区表。启用 `APAP_COMMUNITY_PREVIEW=1` 后，插件目录公开可读。未设置 `APAP_PLUGIN_AUTHORS` 时只有管理员可以投稿和审核。需要邀请作者时，填写用逗号分隔的现有数字用户 ID，逗号两侧不加空格。受邀作者可以投稿，审核仍限管理员。配置改变后需重建工坊服务。

1. 先运行 `py -3.13 deployment/route-hub/check_community.py`。使用[独立作者工具](../../docs/workshop-plugin/README.md)生成非示例标识、真实最低版本的包。按上文构建页面和隔离容器。
2. 登录后在工坊的「插件」中打开「插件投稿」或「插件审核」。提交走独立的 `POST /api/next/plugins/submit`，沿用已有账号和请求头要求。首个有效投稿绑定作者。相同内容重复提交返回已有状态，每名作者最多同时待审十版。单个 ZIP 最大 512 KiB。
3. 在审核页比对摘要、来源、声明、权限和已有上架内容。管理员通过、拒绝、撤回或封禁指定摘要。拒绝、撤回和封禁须填写原因。所有动作保留账号与时间。拒绝后使用新版本重新投稿。
4. `GET /api/next/plugins/catalog` 返回每个包最高的已批准版本和封禁列表。仅已批准版本可通过 `download/{sha256}` 下载。撤回会回落到其余已批准版本，封禁额外通知刷新目录的客户端停用。网页没有向桌面派发游戏命令的权限。
5. `resources.db` 的 community_authors、community_versions、community_reviews 三张独立表按原备份流程保存。预览包随版本一同保存在数据库内，旧表和旧文件不变。关闭预览可撤掉新接口，请先考虑已安装用户获取封禁清单的需要。
