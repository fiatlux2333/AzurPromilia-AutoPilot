# V2 原生任务快捷入口

在 `plugin.json` 顶层添加 `plans`。玩家预览并逐项确认后，宿主把选中的一项加入当前工作流方案。**加入不会立即运行，也不会连带加入其他项。** 启动方案后由原生任务执行一轮。

## 离线试用

在仓库根目录运行以下命令。只需 Python 和本地作者工具。使用解压的 V2 SDK 时，工具路径换成 `community_pack.py`，样例路径去掉 `docs/`。

```sh
python deployment/route-hub/community_pack.py api plans
python deployment/route-hub/community_pack.py call docs/workshop-plugin/material-run estimate
python deployment/route-hub/community_pack.py pack docs/workshop-plugin/material-run --out material-run.zip
python deployment/route-hub/community_pack.py pack docs/workshop-plugin/home-assistant --out home-assistant.zip
```

- [material-run](material-run/plugin.json) 按手填库存估算轮数。默认目标 120、已有 27、每轮预计 8，结果为 12 轮。巡航入口只加一轮。日常奖励和邮件附件可分别加入。估算不读背包，也不保证线路收益。
- [home-assistant](home-assistant/plugin.json) 提供本地核对清单、磨坊和孵蛋两个独立入口。磨坊生产金麦面粉，不回访。孵蛋允许回访，每孵一颗消耗一张星结卡。保存清单不会授权任务。

## 最小声明

可让 AI 读取本地 `api plans` 输出，按“仅提供领取邮件附件的快捷入口，不创建动作或面板”生成以下完整 `plugin.json`。沿用原有 `manifest.json`，用 `check 包目录 --json` 复核后再打包。

```json
{
  "schemaVersion": 2,
  "capabilities": ["workflow.add", "task.mail"],
  "plans": [{"id": "mail", "label": "领取邮件附件", "op": "task.mail"}]
}
```

`plans` 可单独使用，也可与 `actions`、[面板](dashboard.md)等 `view` 组合。数组含 1–8 项。每项只写 `id`、`label`、`op` 及下表所列字段。包内各项 ID 唯一，匹配 `^[a-z][a-z0-9_]{0,31}$`。标签为 1–80 字的非空白文本，禁止控制字符和双向控制符。

| op | 额外必填字段 |
|---|---|
| `task.patrol` | `mapId` 取 `sprout-valley` 或 `felis`，`routeId` 必须是对应地图的内置普通线路，格式为 `^builtin-[a-f0-9]{12}$` |
| `task.daily`、`task.mail` | 无 |
| `task.home` | `module` 取 `mill` 或 `hatch`，`revisit` 为布尔值。仅磨坊另需整数 `recipe`（0–6）和 `quantity`（1–99） |

权限取 `workflow.add`、所有任务的 `op` 和其他功能所需权限的并集。任一项 `revisit` 为 `true` 时还需 `home.revisit`。回访时间由家园模块决定，不能指定间隔或消费种子。离线校验会检查 ID 唯一性和权限，实际线路由宿主复核。

## 家园配方与消耗

磨坊每项计划只选一个配方。按简体中文客户端的产物名称查 `recipe`，不要按画面位置编号。

| `recipe` | 产物 |
|---|---|
| 0 | 盐 |
| 1 | 金麦面粉 |
| 2 | 新月薯泥 |
| 3 | 狼椒粉 |
| 4 | 红茄酱 |
| 5 | 玉米粉 |
| 6 | 派派粉 |

`quantity` 是每个空槽的目标份数。磨坊有四个槽，若四槽全空且原料充足，`quantity: 2` 一轮可安排 8 份。社区计划固定优先使用低品质原料，仍可能消耗高品质原料。SDK 不提供各配方每份所需的原料种类与数量，请按游戏生产页核对，不能从份数推算实际库存消耗。

孵蛋每颗消耗一张星结卡，一轮可能孵多颗。磨坊和孵蛋开启回访后，后续排产或孵蛋会继续消耗原料或星结卡。计划没有累计消耗上限。

## 授权边界

手动动作仍用 `sources: ["manual"]`。动作和面板不能直接启动计划或绑定任务参数。任务字段只读，重复执行用工作流组循环，条件、结果和失败处理沿用工作流。运行结果查工作流日志，`task.result` 不读取这些任务。

授权只在本地有效，绑定服务端、来源、包 ID、版本、摘要和具体任务，巡航还绑定线路内容。不能通过工作流导入导出分享授权。停用、切版、封禁或删除会撤销相应授权和待回访任务，重新启用后需再次确认。
