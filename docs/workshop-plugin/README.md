# APAP NEXT 社区插件技术预览

本地集成版在「插件管理」下方提供独立入口。内置任务和旧工坊资源包照旧使用。当前只支持简体中文客户端。预览功能须手动启动，未注册工作流、命令行任务、定时回访或后台脚本。

作者和 Agent 从[接口调用说明](AGENT.md)开始。在仓库根目录运行 `py -3.13 deployment/route-hub/community_pack.py sdk --out apap-plugin-sdk.zip` 可导出独立开发包，含命令行、Python 接口、能力索引、Schema 和十一套样例。解压后可直接查接口、试算、校验和打包，无需编译宿主或安装前端依赖。检测单张截图和查询内置线路需要兼容的本机客户端。生成 HTML 预览仍需源码仓库。

## 先试一份样例

每个示例目录都能单独打包。导入 ZIP 后核对来源、权限、版本和摘要，再点「授权并启用」和「打开」。安装时不会运行任何动作。多版本可以同时保留，启用同一来源和标识的另一版本即可回退。切换时会提示原版本及新增权限。移除安装包会保留关注、草稿和参数方案。

| 目录 | 用户能做什么 | 数据与限制 |
|---|---|---|
| [material-plan](material-plan/plugin.json) | 按材料缺口估算轮数和时间，或按轮数反查能否达标。可复制方案并分别保存 | 只需保存独立数据的权限，支持不启动游戏直接计算。只使用手动填入的数量，不读背包 |
| [codex-list](codex-list/plugin.json) | 查看图鉴补缺清单，组合筛选，点卡片关注，保存更改 | 需授权读取本地图鉴和保存独立数据。空进度会提示先扫描，不写入内置图鉴 |
| [home-drafts](home-drafts/plugin.json) | 给多栋建筑各排四槽，复制草稿后分别编辑，保存重开 | 示例配方由作者提供。最多八份草稿，不连接家园、不下订单 |
| [world-ready](world-ready/plugin.json) | 在已选择游戏窗口或已连接的云游戏中检查大世界，查看结果或停止 | 只读取画面，不聚焦、不发键鼠、不关闭弹窗。仅有新鲜、无遮挡、有小地图的大世界画面才匹配。超时意味着没确认，不能据此断言游戏掉线 |
| [scene-guide](scene-guide/plugin.json) | 检查当前页面，或等待手动返回大世界 | 按页面分支，连续两帧确认，每个节点最多尝试两次。结果附节点、次数和页面，超时的记录没有页面值 |
| [world-signals](world-signals/plugin.json) | 检查战斗迹象，或等待步行技能栏出现且未见战斗迹象 | 前者区分符合、不符合和未确认。后者等待连续三帧同时满足所有条件 |
| [map-check](map-check/plugin.json) | 查看当前位置和与示例起点的距离 | 只读小地图定位，需安装对应底图。定位未确认时不判断范围 |
| [patrol-request](patrol-request/plugin.json) | 靠近起点时请求巡航，或直接核对线路 | 另行授权请求权限，每次启动前须核对当前线路并确认 |
| [goto-check](goto-check/plugin.json) | 指定地面坐标并查询导航结果 | 两个入口填写相同坐标与半径，结果有效 15 分钟 |
| [patrol-followup](patrol-followup/plugin.json) | 导航完成后复核当前距离，再请求巡航，最后查询巡航结果 | 三个手动入口，导航与巡航分别确认。定位失败或超出范围时不请求巡航 |
| [reward-check](reward-check/plugin.json) | 分别请求领取日常奖励、邮件附件，查询结果和耗时 | 两项权限独立。每次确认一个类别，运行一轮。确认无可领项和未确认分开显示 |

## 作者快速开始

在仓库根目录运行。新建、检查、文字预览及打包仅需 Python 3.10 或更高版本。图形预览另外需要已经按项目要求安装的 web 依赖、Node 和本地随库素材。工具不会覆盖已有输出。

```powershell
$tool = "deployment/route-hub/community_pack.py"
$source = "$env:TEMP/my-material"
py -3.13 $tool init $source --template material-plan --id studio.material --title "我的材料计划" --author "示例作者"
py -3.13 $tool check $source
py -3.13 $tool preview $source --out "$env:TEMP/apap-material.html"
py -3.13 $tool pack $source --out "$env:TEMP/apap-material.zip"
py -3.13 $tool check "$env:TEMP/apap-material.zip"
```

`init` 使用上表任一模板的目录名，默认使用 `material-plan`。目标目录须尚未创建。改 `manifest.json` 的说明和版本，在 `plugin.json` 里调整默认值、界面与规则。输出 ZIP 和 HTML 应放在源目录外。

离线 HTML 使用客户端同一套组件，图鉴模板会嵌入本地图鉴目录，不读取个人存档。可直接试算纯计算入口，含画面观察的入口不开放离线运行。关闭或刷新会重置试填内容。仅供本机预览，不能作为插件上传。省略 `--out` 可打印声明。源目录按文件实际字节重新计算摘要，目录检查反映打包后的内容，原文不修改。检查已有 ZIP 时严格比对实际摘要。

**给 Agent 的任务示例**

> 请复制 docs/workshop-plugin/codex-list 到独立目录，修改作品标识、标题、作者、说明和版本。优先展示缺少技能较多的奇波，只保留未拥有、未达标、已关注三种筛选。按 README 和两个 schema 校验，生成离线预览及 ZIP，复查 ZIP。禁止扩展权限、写脚本、改宿主或访问用户游戏档案。

想做第二版时，可直接修改 `filters` 的顺序、可选项和 `sort`，提升版本号后重新打包测试。来源相同且标识相同的图鉴插件可沿用关注列表。仅改包即可更新这几类配置。自定义布局、配方执行、扫描、战斗和任意跨插件调用均未开放。

## v1 输入与输出

结构参考 [manifest.schema.json](manifest.schema.json) 和 [plugin.schema.json](plugin.schema.json)。两端校验器另外检查重复键、权限、范围、摘要及图的可达性。样例只使用已有字段，未声明字段会被拒绝。

- ZIP 根目录只能有 UTF-8 的 `manifest.json`、`plugin.json` 两个文件。压缩包至多 512 KiB，每项解压后至多 256 KiB。禁止附带其他目录、图像、脚本或可执行内容。图片只能由宿主从内置目录取用。
- 清单为 `plugin`、`azur-promilia`、`zh-CN`，地图为空串。标识用 2 至 4 段小写名字，如 `studio.checklist`。版本与最低宿主均为三段数字。作品版本、协议版本和个人状态格式独立。示例前缀 `example.` 或最低版本 `0.0.0` 只供本地验证。公开投稿前按首个实际支持版本填写最低宿主，用 `check 包名.zip --public` 再检查。工坊登录账号决定归属，清单作者仅供展示。
- 可提供单独的面板、单独的动作，或同时提供 `view` 和 `actions`。组合时显示独立页签，两边分别保存。面板数据不会隐式传给动作。图鉴视图需要 `codex.read` 和 `state.write`，可按默认图鉴顺序、名字或技能缺口排序。草稿视图只需 `state.write`，支持 1 至 16 个分组、每组 1 至 4 槽、1 至 32 个候选项。预览阶段采用这两种固定的面板结构。
- 权限按整包取并集。纯计算使用空数组 `[]`，启用参数方案或面板需要 `state.write`，图鉴另需 `codex.read`。任何路径含 `scene.wait`、`scene.select` 或 `scene.match` 都需要 `scene.read`。少报或多报都拒绝。只有执行到观察节点才初始化画面读取。
- 顶层 `entry`、`nodes`、`parameters` 和 `outputs` 是单个入口 main 的简写，不能与面板或多入口混写。把四项移到 `actions.<动作名>` 下，追加 `label` 和 `sources: ["manual"]` 后，最多可提供八个独立入口。可选的 `outputLabels` 给每个输出指定界面名称，键须和输出完全相同。
- 在含 `actions` 的包顶层写 `"presets": true`，用户可为每个入口分别配置最多八套参数。复制、删除和恢复默认都只改当前编辑内容，点「保存全部方案」才会写入。运行不会自动保存。切换版本后方案分开，回退到原包仍可继续。
- 每个入口最多 32 个参数、16 个输出、128 个节点。参数为带默认值的布尔或有界 32 位整数。输出类型为 boolean 或 integer。完成节点必须给出完全匹配的值，禁止覆盖 completed、status、error、duration、count 和 total。
- `scene.wait` 等待一页后走 onMatch。`scene.select` 在同一画面判断 2 至 4 个候选页，按 routes 中的页面标识跳转。支持 `ap.world`、`ap.menu`、`ap.map` 和 `ap.region`。每次等待 1000 至 10000 毫秒，支持整数常量或有界整数参数。`stableFrames` 和 `attempts` 范围均为 1 至 3，默认 1。切页、遮挡、切换捕获源或重试时重新计帧。全部尝试超时走 onTimeout。最坏路径含重试累计等待至多 30 秒，禁止环、未引用节点和失效跳转。反例见 [scene-cases.json](scene-cases.json)。
- `finish` 返回 success 或 partial 及作者定义的值。桌面端另返回 observations，按尝试顺序记录 node、attempt 和 page，超时为 null。停止、暂停、急停、退出和切换至普通任务会取消观察，无断点恢复。
- 错误码以 `community.` 开头。archive 表示归档结构和大小错误，digest 表示摘要不一致，schema 表示字段或类型不合法，permission 表示权限不匹配，graph 表示图无效，range 表示参数越界。离线工具同时打印出错位置。[cases.json](cases.json) 和 [action-cases.json](action-cases.json) 分别保存观察与计算样例的反例。

### 定位和巡航

节点写法与 Python 调用见 [Agent 指南](AGENT.md#定位和请求巡航)。`nav.locate` 单独申请 `nav.read`。宿主在请求的地图和版本上使用现有小地图识别、连续定位和距离换算。没有小地图、定位有歧义或切换采集源时不沿用旧结果。不自动打开地图、点击、寻路或切换选中的底图。单次定位固定确认两帧，与其他节点共享 30 秒的最长路径等待预算。首次载入底图和识别资源另耗时。

`task.patrol` 单独申请同名权限，限普通巡航一轮。宿主从当前线路库解析具体线路，检查地图、用途和可执行性。入口结束后显示实际名称、航点数、起点方式和飞行类型。玩家按「确认并启动一轮巡航」才会操作游戏。启动后沿用普通巡航的重试设置。

`nav.goto` 单独申请同名权限。请先进入目标地图，核对实际坐标和场景米半径后再启动。内置巡航负责定位、地面移动、到达判断和脱困。单点不带传送、飞行和交互，不启用巡航扫描，不保存为个人线路。任务记录和轨迹仍按巡航的留存设置保存。

以上两种请求均需在 60 秒内确认一次，启动前复核启用状态、封禁记录、包摘要、底图和线路内容。停止、暂停、取消、重新运行或更换授权会使旧请求失效。启动后在巡航页面查看进度、暂停或停止。

`task.result` 需要 `task.read`。结果按同一来源、包、版本、摘要、入口和节点保存在宿主内存，限最近一次实际启动。只在任务结束后手动查询，不读取其他插件或普通巡航历史。最多保留一小时的查询有效期，停用、切版或重开后失效。详见[按结果分支](AGENT.md#指定目标和按结果分支)。反例见 [定位](nav-cases.json)、[巡航](patrol-cases.json) 和 [单点导航与结果](task-cases.json)。

### 领奖与跨节点取值

`task.daily` 和 `task.mail` 分别调用内置日常奖励和邮件附件任务。两者各用同名权限，确认后仅运行所选类别一轮。请求在 60 秒后失效。只接受一次性确认，不接受用户包传入任务选项。领取后无法撤回。结果面板会显示确认领取或确认无可领项，未确认时两项均为否。

`branch.condition` 和 `finish.values` 可以读取同入口每条路径都已执行的观察或结果查询节点。数值比较、缺值处理和字段清单见[跨节点取值与领奖](AGENT.md#跨节点取值与领奖)。校验样本见 [reference-cases.json](reference-cases.json)。

### 大世界条件和截图检测

`scene.match` 使用与页面等待相同的权限、超时、重试和路径预算。在无遮挡、有小地图的大世界画面上，`where` 中的所有条件在同一帧求值。只填写关心的信号，至少一项。可用项和语义见 `py -3.13 deployment/route-hub/community_pack.py api scene.match`。

| 信号 | 为 true 时的画面证据 |
|---|---|
| `combat` | 战斗迹象或首领血条 |
| `bossBar` | 首领血条 |
| `skillHud` | 步行技能栏，已排除骑乘和飞行按键 |
| `mounted` | 骑乘或飞行 |
| `flying` | 飞行提示 |
| `interact` | 交互提示词或拾取行图标，不返回文字和坐标 |

连续满足条件走 `onMatch`。指定 `onMismatch` 后，连续不满足条件会立即走该分支，否则继续等。两种结果都要求达到 `stableFrames`。转场、遮挡、非大世界画面和小地图缺失不计为不符，且中断连续计数。达到次数上限仍未确认走 `onTimeout`。每次观察的 `observations` 项另含 `matched`，依次用 `true`、`false` 和 `null` 表示符合、不符合和超时。反例见 [signal-cases.json](signal-cases.json)。

例如 `"where": {"flying": true, "combat": false}` 表示已见飞行提示且未识别到战斗迹象。仅凭缺少某个信号无法确认击杀、脱战、技能可用或物品已拾取。模板的 `battle` 入口先读取 `values.confirmed`，只有为真时 `values.combat` 才有意义。

作者在本地用 `py -3.13 deployment/route-hub/community_pack.py probe .\game.png --host "D:\APAP-NEXT"` 检查真实游戏客户区截图。目录应含本次构建的 `APAP-NEXT.exe` 及配套协议。命令通过独立进程使用自带简体中文模型，返回 `page` 和 `signals`，未确认大世界时两项为 `null`。调用不会启动工作台、附加游戏或读写玩家配置。图片由作者在命令行指定，插件没有文件访问能力。单图不能验证连续帧，使用其他 OCR 引擎或视觉资源时识别结果可能有差异。

### 编写计算和条件分支

`branch` 根据布尔值选择下一节点。条件可引用布尔参数或使用整数比较。下面的片段在库存足够时走 `done`，缺货时走 `bonus`。两个目标都必须在当前入口的 `nodes` 内定义。

```json
{
  "op": "branch",
  "condition": {"fn": "gte", "left": {"param": "owned"}, "right": {"param": "goal"}},
  "onTrue": "done",
  "onFalse": "bonus"
}
```

`finish.values` 支持布尔值、整数、参数引用和计算。每个函数都有两个整数操作数。支持 `add`、`sub`、`mul`、`min`、`max`、`ceilDiv` 和 `gte`。前六种返回整数，最后一种表示左值大于等于右值。函数最多嵌套四层，不能填脚本或字符串公式。校验时按参数完整取值区间检查每个中间结果，忽略分支约束和参数间关联。可能溢出 32 位有符号整数或向上取整除法的除数可能小于 1 时会直接拒绝，请收紧参数范围。

完整样例见 [material-plan/plugin.json](material-plan/plugin.json)。目标 120、已有 27，每轮 8 份耗时 3 分钟时，普通掉落需要 12 轮共 36 分钟。复制当前方案，勾选双倍掉落，再次计算应得到 6 轮共 18 分钟。[calculations.json](calculations.json) 是桌面运行器和离线预览共用的输入与预期结果，每组依次为入口名、覆盖默认值的参数、期望的输出。

## 宿主边界与数据

工具 ID 为 `community`，协议与状态格式均为 1。宿主在调用前复核安装来源、启用状态、内容、权限与封禁记录。内置插件注册表保持独立。旧资源索引、自定义订阅地址和旧版五类导入器不会接触新类型。首次使用没有网络请求，点击刷新目录或下载工坊版本时才访问固定的工坊地址。

- 每份资料下的 `community-v1/` 保存独立索引和按 ZIP 摘要保存的安装文件。启用记录精确到来源和内容。相同标识、相同版本、不同内容在同一来源下拒绝覆盖。工坊版本同时复核 ZIP、清单与成员摘要。本地导入不会继承工坊授权。
- `tools/community/<包标识>/community-<local 或 hub>/state/` 下有 version.json。watch.json 保存图鉴 ID 集合，草稿按包摘要隔离，保存选项索引数组，0 为空槽。`<包摘要>.presets.json` 保存各入口的参数列表，与面板分开校验修订。首次编辑初始化标记，保存使用原文修订检查和原子替换。版本不兼容或存档损坏时保留原文件。移除后如要彻底清理，可在退出软件并完成备份后删除对应作品的 state 目录。不会自动清理个人数据。
- 修改与检查通过宿主操作日志记录工具、动作、结果、耗时和已确认的包标识及版本。不记录图像、OCR 全文、关注内容、参数或计算结果明细。只读观察串行占用操作入口，使用主动取消和超时，不申请输入通道。不会生成内置任务的工作流记录。
- 服务端部署及受邀投稿见 [工坊说明](../../deployment/route-hub/README.md)。撤回只影响后续下载。封禁在用户下次成功刷新后生效，已知封禁在本地保留。无实时远程停用承诺。

## 验收范围

运行 `py -3.13 deployment/route-hub/check_community.py`、`./tools/check-rules.ps1`、`./tools/build.ps1 -CheckOnly`。前后端共用正例和拒绝样本。离线预览可核对关注筛选、复制草稿、方案隔离和计算结果。发布前还须用隔离账号实测网页投稿、审核、客户端下载、升级回退和封禁，以及真实画面的成功、遮挡、超时、取消和切换任务。最后单独验收全套图鉴和家园功能，再决定内置插件迁移顺序。
