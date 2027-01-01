# AssetContinuum 原生 MCP 建模工具

本仓库的 Unity 工程在 `Assets/Editor/SceneReplayNativeTools.cs` 注册项目级工具，使用清单锁定的 Coplay Unity MCP 10.1.0。只安装 AssetContinuum 的 UPM 包不会自动安装这层集成。工具直接调用 Unity 编辑器内的 C# 实现，无须通过命令行生成 request.json。

## 按名称批量编辑

在 `scenereplay_agent` 的 `json` 参数中传入以下对象序列化后的字符串。先查询，再核对命中对象，最后预览。

```json
{"mode":"parts","where":{"exactName":"Coffee"},"captureSet":true}
```

对已保存且无未保存修改的场景，把返回的 `selectionSet` 原样放到下一次请求的 `expectedSet` 中。重开工程也可使用。创建持久集合要求场景已保存且干净，复核已有集合时不要求先保存其他改动。它核验选中根和命中对象的身份，不会检查网格内容和姿态。临时场景可用 `"captureSet":"live"`，返回的集合只在当前编辑器域有效。也可用下面的数量检查，但同名等量替换无法仅靠数量发现。

```json
{"mode":"parts","where":{"exactName":"Coffee"},"expectedCount":3,"edit":{"translate":[0,0.2,0]}}
```

`exactName` 区分大小写，`name` 做忽略大小写的子串搜索。遇到父子同名，先看查询结果的 `path` 和 `directChild`，再用 `where.exactId` 指定当前对象，重载后重新查询临时 ID。核对 `changes`、`affectedTransforms` 和局部坐标，确认后调用 `scenereplay_apply`。对 Prefab 查看 `prefabEffects`。Unity 可能将已有的脚本改动登记为覆盖。若 `undoMayRestartPlayback` 为真，撤销后控制器和姿态仍在，但播放时间可能从零开始。如果预览后匹配集合或受影响层级变化，重新查询并核对。单次编辑最多 64 项。批量变换和布局会检查已加载场景内正在生效的 Unity 约束。若目标由约束驱动或会带动其他对象，`shape.scene.constraint` 会报告约束及相关对象 ID。

Python SDK 可用 `snapshot = await sdk.part_snapshot({"exactName": "Coffee"})` 查询，检查 `snapshot["parts"]` 后调用 `preview = await sdk.preview_parts(snapshot, translate=[0, 0.2, 0])`。局部位移用 `translate`，统一世界位移则改用 `translate_world`（MCP JSON 为 `edit.translateWorld`），两者互斥。默认使用 live 集合，跨重启使用 `persistent=True`。核对影响范围后再调用 `await sdk.apply(preview)`。

## 调用流程

连接 Coplay 后重新获取工具列表。先调用 `scenereplay_status` 核对工程目录和选中对象，多开编辑器时必须确认目标实例。下面的名称均省略 `scenereplay_` 前缀。

| 工具 | 行为 |
| --- | --- |
| status、context | 读取工程、当前选择和紧凑上下文 |
| agent | 分析和编辑静态模型或已有蒙皮角色，另存角色 Prefab |
| bind | 将普通场景对象绑定到可编辑 ID |
| regions、fit_report | 分析单个静态网格，查看重建候选、误差和保留理由 |
| hybrid | 创建并选中混合副本，保留无法拟合的部件 |
| geometry | 传入 nodeId 查询几何，或传入 edits 预览修改 |
| infer | 从同级重复几何和面接触推断依赖，返回 graph、assembly 和证据，默认不安装 |
| plan | 只读解析 instruction，列出操作、混合副本和验收策略。执行时校验目标与可行性 |
| model | instruction 传入「把椅子加宽20%，保持腿部比例」或「tabletop deeper 10%」，成功后直接应用，支持一次撤销 |
| compare | json 传入 candidates 数组，每项为一组几何编辑。以四视图最低和平均轮廓重叠率择优，仅暂存预览 |
| graph、graph_read | 预览安装参数关系，或读取当前依赖图 |
| apply | 消费单次票据，写入对应预览 |
| topology、contacts | 检查边界和拓扑，识别三角面接触 |
| review | 直接返回四视图 PNG 的 Base64 数据和各视角像素覆盖量 |
| optimize | 传入 goals 连续参数目标，自动尝试、检查轮廓并在失败时减小步长 |
| score | 读取质量分数、隐藏部件和放置问题 |
| task | 自动应用多步任务并验收，失败回滚。MCP 不接受 PNG 路径 |

## 静态模型的分析、试改与验收（P18–P41）

先用 `python tools/scenereplay_doctor.py --require-mcp` 检查当前仓库的依赖、锁文件与桥接脚本。它不会启动 Unity。下文每个 JSON 对象单独序列化后传给 `scenereplay_agent` 的 `json` 字符串参数。请换成当前选择的 ID、尺寸和参考图。

**先预览，再提交。** 下列静态编辑请求返回 `ticket` 时，保持原选择，用 `scenereplay_apply` 传入 `{"ticket":"返回的票据"}`。票据单次有效。新预览可能清除旧票据，源对象或材质变动后应重新预览。应用后可用 Unity Undo 撤销。`character` 和 `agent/preview` 各有独立应用入口。

### Bob 刚性配方

沿用 `scenereplay_agent`，先查 `{"mode":"bob","action":"capabilities"}`。清空选择后用 `{"mode":"bob","action":"preview","recipe":"bench","review":true}` 预览。检查 changed 与 revision，再带 ticket 原样改为 apply。保存场景。重启后选中生成根节点用 inspect 查询上次参数，续改仍须重新预览。

选中已有长椅后，可先查询再指定修改量。

~~~json
{"mode":"bob","action":"discover","target":"structure"}
~~~

该标签对应两个控制。选择明确的标签后，以下请求会在当前值基础上增加 1 厘米。

~~~json
{"mode":"bob","action":"preview","target":"front support width","change":{"unit":"cm","amount":1}}
~~~

核对 changed 中只有 leftFront。取消用 cancel 加原 ticket，失败后重新预览。仅能更新已绑定刚性 Prefab 实例，不能直接写入源 Prefab。若已加载场景中的脚本字段直接引用旧 Mesh，先处理依赖再更新。信任目录、局部纯色对比、固定参考框与留出视角见 [Bob 操作指南](Bob.md)。

### 从未知 FBX 选到可编辑部件

1. 选中 Project 中的静态 FBX 或场景根对象，发送 `{"mode":"semantics","offset":0,"maxParts":32}`。按 `truncated` 翻页，或用 `focus` 缩小范围。结果按连通区域列出 `parts`，位置和尺寸均在根对象局部空间。检查 `candidates` 的角色、置信度和证据，以及 `ambiguous`、`skipped`。角色是推断结果，有歧义时用 ID 选取。
2. 对 `route=parametric` 的部件，可用 `{"mode":"reconstruct"}` 创建混合副本，再用 `scenereplay_geometry` 查询部件，例如 `{"nodeId":"m0.r0"}`。旋转轮廓、斜椭圆截面弯管及带内部端盖采样的截面笼可保留源三角形和 UV。改参时保持控制点与拓扑对应。用试改和回读确认可编辑范围，`candidateTriangles` 只统计候选。
3. 对 `route=original`，先读 `reason` 与 `rejections`。在原场景对象上使用返回的 `focus` 和 `region`。在混合副本上用 `residualId`（如 `m0.raw`）定位保留网格，重新扫描确认区域编号。Project 资产需先实例化才能做以下局部操作。

### 网格、笔刷和材质

以下四种模式适用于普通场景静态网格或混合副本保留的原始网格。选中层级内只有一个 MeshFilter 时可省略 `focus`。单网格上限为 60 万顶点、20 万三角面、256 个槽。蒙皮、含 BlendShape 或已绑定参数曲面的网格需改用相应的专用入口。

| 目的 | 单次请求 |
| --- | --- |
| 平移一个连通区域 | `{"mode":"mesh","focus":"unity:123","steps":[{"kind":"translate","region":"r0","value":[0,0.02,0]}]}` |
| 固定边界并沿表面鼓起 | `{"mode":"sculpt","brushes":[{"kind":"inflate","center":[0,0,0],"radius":0.15,"strength":0.1,"pinBoundary":true}]}` |
| 去重、修正绕序并尝试保留八成三角面 | `{"mode":"cleanup","repair":true,"ratio":0.8,"maxError":0.001}` |
| 修改槽 0 的颜色与 UV | `{"mode":"style","slot":0,"color":"#168B92","uv":{"channel":0,"rotation":90}}` |

- 已导入的静态网格未开启 Read/Write 时，`UnityScriptEdit` 用编辑器只读视图创建可读私有副本，逐流核对顶点和索引布局后才运行脚本。原 FBX 和导入器保持不变。成功写入的私有网格会增加内存占用。禁用读写的运行时临时网格、骨骼蒙皮、变形目标、布局不一致和不匹配的碰撞网格不走这条路径。
- `shape.mesh.canvas` 表示同一 Prefab 实例中的屏幕空间 Canvas 可能在撤销时被 Unity 重置。请在不包含该 UI 的独立模型实例中预览和验证，避免临时禁用 UI 或自动解包原件。此保护针对静态网格写入，不覆盖所有编辑命令。
- 在 `mode=mesh` 的 `steps[].region` 中可以直接传入 `scene-regions --guarded` 返回的完整 `guardedId`。跨重启时先保存场景并重新检查，保留已保存实例的编号，再次打开后重新获取当前 `focus`。例如要把单侧护栏加高 25%，底缘位于局部 Y=0.5 时可用 `{"kind":"scale","region":"<guardedId>","value":[1,1.25,1],"pivot":[0,0.5,0]}`。同一请求的各步都按输入网格检查。提交后重新检查再做下一次编辑。遇到 `shape.region.stale` 或 `shape.region.instance` 要重新核对，不能截掉签名重试。裸编号仅适合刚检查过的当前网格。
- `mesh` 和 `sculpt` 每次支持 1–16 步，坐标和距离按网格局部空间计算。`mesh` 的每步选区从 `region`、`vertices` 或 `box` 中任选一种，省略时作用于整个网格。`rotate` 使用欧拉角度数，`scale` 使用各轴倍率，可指定 `pivot`。正的 `radius` 让影响沿连通表面衰减。笔刷还可用 `grab` 配 `delta`、`flatten` 配 `normal` 或 `smooth`。
- 若 `shape.mesh.limit` 给出 `bind poses` 或 `blend shapes` 数量，静态编辑路径不接受该网格。即使把原网格挂在普通 MeshFilter 上也不会消除绑定。外部处理后先对比绑定姿态、权重、表情帧与实际动画，再考虑回写。
- 减面保护边界、接缝和锐边。核对 `changes` 中的 `afterTriangles`、`maxPlaneError` 和 `nonManifoldEdges`。目标比例可能无法达到，保留原顶点编号也可能不减少顶点内存。若 `shape.cleanup.unchanged` 说明所有引用的顶点均受保护，停止提高 `maxError`。C# 可检查异常 `Data["retryWithHigherError"] is false`。其他未改变结果不一定是保护锁导致。
- `style` 复制材质后修改。可追加 `"texture":{"fromSlot":1,"tiling":[2,2]}` 复用已有二维贴图。跨槽共享顶点时拒绝仅改一个槽的 UV，已烘焙光照贴图的 UV 也受保护。

### 自由形变和局部曲面重建

这些工具适用于场景中的静态网格及混合副本的保留部分。用 `scenereplay_agent` 传入单个请求，预览成功后使用 `scenereplay_apply`。所有位置和位移都在网格局部空间内。以下数字仅作示例，实际应先读取当前控制点。

| 用途 | 请求 |
| --- | --- |
| 读取 3 × 3 × 3 自由形变控制格 | `{"mode":"lattice","action":"inspect","grid":[3,3,3]}` |
| 抬高并侧移顶部中央控制点 | `{"mode":"lattice","action":"preview","grid":[3,3,3],"controls":[{"at":[0.5,1,0.5],"delta":[0.02,0.05,0]}],"maxDisplacement":0.06}` |
| 自主寻找可重建的曲面片 | `{"mode":"patch","action":"discover","region":"r0"}` |
| 手动选择切平面和采样范围 | `{"mode":"patch","action":"inspect","seed":[0,0,0],"normal":[0,0,1],"radius":0.4,"tolerance":0.002}` |
| 检查带端部特征的直段 | `{"mode":"span","action":"inspect","axis":"auto"}` |
| 固定已有直段的低端，再加长 20% | `{"mode":"span","action":"preview","axis":"x","interval":[0,8],"anchor":"low","factor":1.2}` |
| 独立的等截面中段，沿指定轴固定高端 | `{"mode":"span","action":"preview","axis":"z","full":true,"anchor":"high","factor":1.2}` |
| 拉长沿 Z 轴识别的直段 | `{"mode":"span","action":"preview","axis":"z","factor":1.1,"maxDisplacement":0.05}` |

- `lattice` 每轴支持 2–5 个节点，`at` 是归一化格点索引。可用 `box`、`region` 和 `feather` 限定局部范围。预览检查体积雅可比采样和所有三角面方向，仍需检查相距较远的表面是否相交。
- `patch` 从边相连的面中提取局部高度场，绕过材料边界和折角。先试二次 Bézier 曲面，必要时比较三次曲面。默认最大残差为该面片较长投影边的 2%。`discover` 测试最多 144 组种子和半径，优先选择满足误差且内部采样数较多的面片。局部曲面保留边界，无法表达同一投影下的多层结构。调整控制点保留原始细节，显式设置 `refit` 为 0 到 1 可在内部按比例消除拟合残差。
- `span` 需要至少两条分离的纵向边及已连接的端部结构。每个跨越直段的三角面都要有纵向边。倍率 0.5–2 作用于两个截面之间的长度，两侧零件分别刚性平移。原始网格中的零面积三角面仍会阻止直接编辑，混合重建时将其单独保留。读取 `span.measuredLength` 核对结果。

以下示例从已连接的 Python SDK 会话获取曲面控制点并生成预览。修改前检查 `patch.controls`、`maxError` 和 `pinned`。

```python
async def preview_patch(sdk, focus):
    result = await sdk.agent("patch", action="discover", focus=focus)
    if not result["available"]:
        return result
    args = dict(result["patch"]["recipe"], action="preview")
    args["controls"] = [{"at": [1, 1], "offset": 0.002}]
    return await sdk.agent("patch", **args)
```

在编辑器示例 `Rock_A_01.fbx` 的最高细节层上，`discover` 测试 144 组候选，其中 29 组满足默认阈值。选中的三次面片覆盖 69 个三角面、47 个采样点，固定其中 23 个边界点。最大残差 0.003601，局部阈值 0.003999。控制点修改、三角形索引回读和撤销通过。不同候选可能重叠，不代表整块岩石的可重建比例。

直段使用网格局部坐标。先用 inspect 读取候选，interval 必须来自当前网格的 low 和 high。左右固定由 anchor 指定，有多个候选时需要明确区间。使用 focus 指定网格，follow 指向需随活动端一起平移的接触子树。预览、提交时都核对所选根内可见静态网格的接触面，范围不含场景其他根和运动路径。独立中段的 full 模式仅适用于两端截面一致、没有中间层的直段，须显式给轴。使用 `scenereplay_apply` 应用票据。

### 多轮视觉纠错与留出视角

`visualLoop` 在每次实测后重新定位误差，可针对多个部件依次执行不同修正。只支持静态层级、已标定的目标掩膜及可用的变换或参数控制。传入 `reference` 的格式与 `vision` 相同。若提供 `holdout`，该视角完全退出搜索，在最终验收和应用时才参与评分。搜索仍需至少两个正交视角。对于可单独移动的静态部件，若至少两个训练投影没有相邻部件干扰、目标轮廓未贴近局部边界且面积比例推算的缩放系数一致，首轮搜索后会额外尝试等比缩放。该候选使用原有预算与验收条件，不读取留出视角。

已绑定模型还可传入 `checks`。例如 `[{"role":"furniture.back","axis":"y","length":0.45},{"role":"furniture.seat","preserve":true}]`。每轮在实际场景核对尺寸与保护区，保留达到几何条件的最佳连续步骤。独立视角只做验收，不用于选择步骤。通过后实改必须复现同一组测量值。失败或耗尽搜索预算时不发票据，查看 `residual` 里的最大视角误差、重合度缺口和未通过的约束数。

```python
async def preview_assembly(sdk, reference):
    return await sdk.preview_loop(reference, scope="parts", holdout="iso",
                                  maxRounds=3, maxTrials=3, passes=3, minIoU=0.95)
```

`maxRounds`、`maxTrials` 和 `passes` 各为 1–6，三者乘积不得超过 96。逐轮检查 `rounds`，并查看 `acceptedRounds`、`stop`、`budgetExhausted`。训练视角的 `metMinimum` 和独立视角的 `holdout.passed` 是两个条件。只有 `ready=true` 且有票据才可调用 `await sdk.apply(plan)`。留出视角不得退化，全部视角都须达到指定最低 IoU。

两件 `SamplesFloorSpotlight` 实例分别缩小和放大局部 X 轴后，经过两轮修正，最差视角 IoU 从 0.752991 升至 0.885280，最终达到 1。此例的参考图从扰动前的同一模型获取。独立的 MCP 测试另用两件方体，留出等轴视角验收。

预览使用 Unity Undo 临时应用修改，复测后恢复原选择内容，可能触发编辑器回调并影响已有的重做记录。批准时按已验证的顺序重放整组修改，任一步复测不一致会回滚。成功后一次 Undo 即可撤销整组。

### 多视图评估和自动纠错

细长部件的端面可能不足 8 个前景像素。默认捕获会拒绝。需要检查其他方向时可用 `{"mode":"vision","action":"capture","allowSparseViews":true}`，先查看 `skippedForegroundSamples` 中遗漏的视角与像素数。仍须至少两张有效正交视图。外部参考不会自动删图。薄轴上即使 IoU 为 1 也可能有尺寸偏差，请另行核对世界尺寸。

在目标外形上调用 `{"mode":"vision","action":"capture"}`，保留返回的整个 `reference`。切回待修模型，保持同一世界坐标标定。也可提供外部正交轮廓，`center` 是世界中心，`span` 是正方形视野的世界边长。至少给出 `front`、`top`、`right` 中的两张，另可加 `iso`。每张须为留有背景边距的 64–1024 像素正方形 PNG，传 Base64 字符串。可用 `foreground` 指定 `white`、`dark` 或 `alpha`。默认 `auto` 优先使用透明背景，否则按浅色前景处理。比较分辨率为 160 × 160。原生 MCP 的整条 JSON 字符串最多 500,000 个 UTF-16 代码单元。

以下示例中的 `reference` 均需替换为完整标定对象。用 `compare` 检查 `constraints`、各视角的 `missingPixels`、`extraPixels`、`minIoU` 和差异图 `review.diffBase64`。相同轮廓仍可能对应不同的内部几何或材质。

```json
{"mode":"vision","action":"compare","reference":{"center":[0,1,0],"span":4,"views":{"front":"正面PNG的Base64","right":"右侧PNG的Base64"}},"review":true}
```

已知部件时把 `action` 改成 `correct`，添加 `focus` 与 `strategy`（`geometry`、`transform` 或 `auto`）。指定几何参数可传 `"coordinates":["/parameters/topWidth"]`，最多四条标量路径。需要自动定位时使用下方请求。它按轮廓差异排序，逐项从原状态试改，再复测最佳方案。

```json
{"mode":"autoFit","action":"run","scope":"auto","maxTrials":5,"passes":4,"minIoU":0.85,"reference":{"center":[0,1,0],"span":4,"views":{"front":"正面PNG的Base64","right":"右侧PNG的Base64"}},"review":true}
```

`scope` 也可限定为 `parts` 或 `geometry`。分步执行时把 `run` 改为 `start`，若 `done=false`，发送 `{"mode":"autoFit","action":"step","job":"返回的任务ID"}`。可用 `finish` 提前评选或 `cancel` 取消。选择或场景变化后重新开始。查看 `attempts` 与 `before`、`after`，仅在 `ready=true` 且收到票据后提交。纠错要求综合得分改善、每个参考视图都不退化、无新增隐藏部件或裁切，提交复测失败会回滚。

### 重开场景后定位同一排物件

选中要维护的父节点。先读取 `{"mode":"scene","action":"inventory","kind":"static","name":"Pillar"}`。核对 `rows[].materialIds`，它按材质槽列出 Unity 持久标识。没有持久标识的槽不能用作跨重启依据。材质只用来筛选物件，布局移动整件物体。

```python
selection = await sdk.layout_snapshot(
    kind="static", name="Pillar", materialId=reviewed_material_id,
    centerBox=[[25, -8, 38.025], [49, 16, 39.475]], expectedCount=4,
)
obstacles = await sdk.obstacle_snapshot(kind="static", exactName="KeepClear", expectedCount=1)
plan = await sdk.preview_layout(selection, axis="x", gap=2.4, obstacles=obstacles, clearance=0.2)
```

- `materialId` 仅用于 static，任一槽命中就会选入。`centerBox` 支持 static 和 assembly，按世界轴对齐包围盒中心判断，两个角按最小值、最大值排列，包含边界。它筛选当前位置。另用 `maxDistance`、`avoidQuery` 和 `clearance` 保护移动范围与邻居。
- `expectedCount` 约束完整匹配数。数量一致仍可能换了对象，确认 `rows`、`changes` 和保护对象后才能 `await sdk.apply(plan)`。跨重启重新取快照。返回 `missingMesh` 时核对导入和网格生成状态，禁止按零尺寸继续排列。无网格就无法判定空间归属，先缩小层级或人工核对。
- 原生 JSON 传法是在 `inventory` 中加相同过滤条件，随后把条件与返回的 `revision` 一起放入 `layout.query` 和 `avoidQuery`。不要带上 `action`、`mode`、`offset` 和 `limit`。

### 场景、装配与预算

在已保存且无未保存修改的场景中，用 inventory 的静态网格 ID 请求 `{"mode":"scene","action":"bookmark","nodeId":"unity:123"}`。调用方保存返回的 bookmark 对象。下次选中同一场景根，把书签原样传给 `mode=scene, action=resolve, bookmark=…`。只有 resolved 为 true 才使用返回的当前 nodeId 重新预览。若对象删除、根不符、网格内容或相对位置变化，返回原因与最多八个候选。书签没有写入权限，也不能续用旧票据。

| 目的 | 单次请求 |
| --- | --- |
| 分页读取层级 | `{"mode":"scene","action":"inventory","kind":"static","limit":50}` |
| 排列时与指定对象至少相距 0.3 | `{"mode":"scene","action":"layout","ids":["unity:123","unity:456"],"axis":"x","gap":0.22,"avoidIds":["unity:789"],"clearance":0.3}` |
| 按首件底面和背面排成一行 | `{"mode":"scene","action":"layout","ids":["unity:123","unity:456"],"axis":"x","gap":0.1,"align":{"y":"min","z":"max"},"maxDistance":5}` |
| 把部件的插头对准插座 | `{"mode":"assemble","links":[{"moving":"unity:123","plug":"unity:124","socket":"unity:456","gap":0.01,"twist":30}],"maxDistance":5}` |
| 检查场景预算 | `{"mode":"budget","action":"audit","maxTriangles":100000,"maxDraws":80,"maxUniqueBytes":16777216}` |
| 预览共享相同静态网格 | `{"mode":"budget","action":"deduplicate"}` |

- `inventory` 最多遍历 5 万个 Transform，每页最多 200 行。下一页沿用相同筛选与 `revision`，把 `next` 填入 `offset`。查找空插座节点时移除 `kind` 筛选。实例 ID 只在当前会话有效。
- 布局要求 2–128 个互不嵌套的独立静态目标。固定首件，在世界 `axis` 正方向依序留出 `gap`。`align` 可选，另两轴分别可对齐首件世界包围盒的最小值 `min`、中心 `center` 或最大值 `max`。未指定的轴保持不变。`maxDistance` 限制每件的三维位移，预览中的 `offset` 仅为排列轴偏移，完整世界位置见 `to`。
- `gap:"auto"` 在至少三个物体间按世界包围盒自动等距排列。按目标轴从小到大给出 `ids`，首尾位置固定，只移动中间物体。`align` 只影响中间物体，仍以第一件为参考。空间不足、端点被移动或违反障碍物净距时拒绝操作。

- `inventory` 可组合 `role`、`name`、布尔 `active`、精确 `evidence` 与 `spatial: {referenceId:"unity:…",direction:"right",maxDistance:5,order:"nearest"}`。空间查询排除参照物，仅查启用且可见的静态网格，按世界包围盒最近距离排序，可选 `farthest`。方向要求整个盒子在相应一侧，left/right 对应 X，below/above 对应 Y，behind/front 对应 Z。续页带回原筛选与 `revision`。

- `layout` 可用 `query` 替代 `ids`，传入原 `inventory` 筛选条件（`kind:"static"` 或 `kind:"assembly"`）和返回的 `revision`，省略分页字段。按布局轴世界包围盒中心升序排列全部匹配项，保留首项，`gap:"auto"` 同时保留末项。只允许 2–128 个可见静态叶节点或整组对象，应用前重查，条件或成员变化须重新预览。

- `layout` 指定 `avoidIds` 或 `avoidQuery` 并给出数值 `gap` 后，可选 `skipObstacles:true` 将间距视为下限。沿轴正向越过指定障碍，报告 `extraGap`。向前跳障时为避免变换舍入引起的净距不足，可包含最多 0.05 毫米的余量。若跳障目标在远坐标仍因舍入不足，会再尝试向前取整至多 1 毫米，并重新核验净距和行程。固定间距不启用此策略。若世界坐标无法按提交容差表示预期间距或对齐，预览会返回 `shape.scene.precision`。请调整间距或在更接近原点的坐标系中操作。若旋转父节点远离目标，坐标换算中正负分量抵消的误差估计可能超过容差。此时会保守拒绝，包括个别可能成功的布局。可先在副本中将父级原点移近物体并保持子物体世界姿态，重新检查后再排列。首项固定，按 `maxDistance` 限制总位移。Python SDK 会核对变更项、固定端与障碍编号。建议传入 `obstacle_snapshot` 的返回值。直接传 `avoidQuery` 时 SDK 会额外读取一次障碍清单，版本不一致时拒绝继续。只检查目标位置包围盒，不验证移动路径或未列举障碍。不能与固定两端的 `gap:"auto"` 合用。

- `kind:"static"` 不把自行生成文字的 `TextMesh` 当成损坏网格。只有 `MeshRenderer` 却缺少几何的普通对象仍会报告 `missingMesh`，不完整的查询仍会阻止布局。组合件继续检查所有子渲染器。

- 静态行给出 `leaf`。对激活且启用的静态表面，`boundsMin` 和 `boundsMax` 给出世界包围盒。选区根、静态网格替换、子节点数、可测状态或包围盒变化会使对应筛选的旧 `revision` 失效。它不对整份网格内容做逐字节比较。

- `layout` 会检查目标场景和其他已加载场景中实际指向目标的 `LODGroup` 与蒙皮骨骼引用。拆开同一组的高低细节网格、遗漏组根或悬空引用会拒绝布局。遇到 `shape.scene.lod` 请改选包含整组的共同父节点。

- 加 `visibleFrom:[x,y,z]` 从世界坐标观察，只选择根内静态三角网格上抽样可见的对象。每个网格先试探最多 5 个面中心。若未命中且有效三角面不超过 128 个，再按局部包围盒向内 5% 的八角方向试探。更复杂的网格使用观察平面上最多 8 个投影极值面中心。仍要求三角面真实命中，返回命中点 `sightPoint` 和试探数 `sightTests`。其他静态网格按双面不透明处理，无需碰撞体。视线筛选默认只检查原位置，不保证屏幕可见。需要保持观察点视线时，在带 `visibleFrom` 的查询对应的 `layout` 顶层传 `keepVisible:true`。预览按预测世界位置重新投射并返回包括固定端在内的 `sightAfter`，提交后按实际位置复查，失败撤销。没有可见采样时返回 `shape.scene.occluded`，请调整轴向或对齐方式。该检查不保证路径可见，也不证明空间筛选条件继续成立。续页和布局复核包含未被名称筛选选中的遮挡物。超过 4096 网格、100 万顶点、50 万面或 800 万射线测试时缩小选区。

- `underId` 只查选中根内指定对象的后代，不含该对象本身。`exactName` 按大小写精确匹配，和模糊 `name` 二选一。指定房间后仍以整个选区为遮挡范围。

- `kind:"assembly"` 将 `underId` 指定节点（默认选区根）的每个直接子节点视为一件，按组根名称和角色匹配。返回组内 `members`、`surfaces`、合并世界包围盒和各层总面数。组内必须全部激活、有可测表面，无禁用渲染器、非静态渲染器、Animator、Animation 或 Rigidbody。每组至多 4096 个节点。空间筛选用整组边界，视线筛选只需一个表面有证据点。移动会带走所有子节点，检查组内成员后再应用。

- Python 先用 `snapshot = await sdk.layout_snapshot(kind="assembly", underId=room_id, exactName="Shelf")` 取得一次完整选择，核对 `snapshot["rows"]`。再用 `plan = await sdk.preview_layout(snapshot, axis="x", gap=0.3)` 预览。确认 `plan["changes"]` 后才调用 `await sdk.apply(plan)`。SDK 拒绝截断选择、重复或超出范围的目标、错误固定件数和失效票据。

- 静态网格可能属于物理或动画层级。`drivenBy` 标出本节点或最近父级上的 Rigidbody、ArticulationBody、Animator 或 Animation。布局在预览与应用时还会检查目标后代和选区外祖先，禁止连带搬动这些对象。

- 对整组对象使用 `spatial` 时，参照物必须是可测静态层级，包含参照物或属于参照层级的组会被排除。若还要求保留净距，将该物件列入 `avoidIds`。

- `assembly` 先按组名、范围、激活条件和语义筛选，再检查能否测量。不能测量的含网格候选通过 `skippedCount` 和 `skipped`（前 8 件的 ID、名称、原因）报告，此时无法判断这些组是否满足空间和视线条件。`layout.query` 和 SDK 快照会拒绝部分结果，需缩小范围或核对后显式传入 `ids`。

- 布局预览返回 `axis`、`fixedIds`、`obstacles`、直接写入的根数 `affectedTransforms` 和这些根包含的总节点数 `targetMembers`。逐项查看 `changes` 的名称、成员数、世界位置 `from/to`、实际安排的 `gap` 与预期 `boundsMin/boundsMax`。节点数包括零位移目标，应用时会核对落点与边界。

- 保护一类物件时，先用 `inventory` 获取障碍筛选条件及版本，传 `avoidQuery` 替代 `avoidIds`（1–128 个静态叶节点或整组）。Python 可用 `walls = await sdk.obstacle_snapshot(exactName="Wall")`，再传 `await sdk.preview_layout(snapshot, axis="x", gap=0.3, obstacles=walls, skipObstacles=True)`。预览后同名障碍增加、移走或被替换均需重新规划。仅保护选定的障碍集合。

- 可用 `avoidIds` 同时指定同一根下 1–128 个独立的只读静态障碍物。不能与目标重复或有父子关系。`clearance` 默认 0，允许贴边，拒绝穿透。预览和应用会检查每件与障碍物最终世界包围盒间的最短距离，包括首件。只覆盖点名的邻居和最终位置，未检查移动路径或逐三角形碰撞。
- 装配按先后顺序执行最多 64 个连接，`plug` 属于 `moving`，间距沿插座前向，扭角以度计。移动受 `maxDistance` 限制，仍需单独检查碰撞。
- 预算的 `draws` 是剔除、LOD、批处理和着色器多遍处理前的估算值。`uniqueBytes` 只统计范围内的独立顶点和索引缓冲。查看 `passed`、`failures` 和 `potentialBytes`。只有来源兼容、材质一致且缓冲逐字节相同的合格网格才会共享，应用后再审计一次。

在已绑定的静态模型上，可以用 [scene-annotate](LiveModelEditing.md) 给部件、插头和插座指定唯一角色。以下请求先预览，再通过 `scenereplay_apply` 提交。

```json
{"mode":"assemble","links":[{"moving":{"role":"drive.body"},"plug":{"role":"drive.plug"},"socket":{"role":"unit.mount"}}]}
```

显式角色均唯一时，响应中的 `recipe` 是完整的 assemble 请求。换到另一套标注好的装配体后，将它直接传入 agent 重新预览。它不含旧节点 ID，也不属于 batch 用的编辑配方。缺少或重名的角色会阻止预览。

跨装配复用时，先确认目标的插头和插座均以局部 +Z 为朝外方向，+Y 为上方。用目标装配重新评估 `maxDistance` 和 `gap`（世界单位），保留原配方，使用新预览返回的票据。遇到 `shape.socket.role` 时先核对目标角色的数量和归属，避免按同名节点的遍历顺序猜测。应用后核对插头位置与插座沿 +Z 偏移 `gap` 后的位置，以及两者朝向是否相反。

### 核对当前镜头

在 Edit Mode 中，用项目脚本传入同场景的相机和已有静态查询。这个 C# 方法不会渲染或修改场景。

```csharp
var request = Newtonsoft.Json.Linq.JObject.Parse(
    "{'action':'inventory','kind':'static','active':true}");
var page = SceneReplay.Unity.Editor.UnitySceneFleet.InspectFrame(root, request, camera);
```

每行的 `framing` 描述取样时的状态。`outsideFrustum` 表示世界包围盒在画外，`layerExcluded` 表示相机剔除了该层，`unavailable` 表示当前无法测量表面。`intersectsFrustum` 只说明包围盒与视锥相交，还要核对遮挡和实际画面。

拍摄前后都按目标 ID 检查相同对象。相机移动后应重新取样。镜头诊断不改变查询的数量、顺序或 `revision`，也不限制后续布局。若要保留布局时的视线，仍使用 `visibleFrom` 和 `keepVisible`。画外物件应换镜头验收，并独立检查坐标和撤销结果。

### 核对当前镜头

需要当前取景才能验收布局时，在 Unity 编辑器脚本中给现有的 `action: "layout"` 请求附加项目检查。下面的 `acceptShot` 由调用方提供，返回值应同时覆盖预期变化与受保护区域。

```csharp
var plan = UnitySceneFleet.PreviewCheckedLayout(root, layoutRequest, camera, acceptShot);
// Review the plan first. Apply only after approval, in the same editor session.
UnityEditPreview.Apply(root, (string)plan["ticket"]);
```

`acceptShot` 是可信、同步、只读的 `Func<bool>`。在布局预览前记录基准图和目标坐标。应用时，原有选区检查仍生效，镜头的视图矩阵、投影、视口、输出目标或剔除层变化会使票据失效。回调在放置后、同一个撤销组内运行，可读取结果并渲染对比，禁止修改场景或操作撤销栈。返回 `false` 或抛出异常都会回滚。通过后仍能用 Unity Undo 撤销。需要验收画外操作时另选可见机位或核对空间条件。普通 JSON 布局没有此回调。

**相机不动，角色或背景仍可能变化。** 如果以像素变化验收位移，使用带 `capture` 的重载。将项目已有的同机位读回函数传入，冻结时间、动画和曝光。下面的窗口从左上角开始，宽 160、高 230 像素。按实际取景指定窗口和最低变化像素数。

```csharp
var plan = UnitySceneFleet.PreviewCheckedLayout(root, layoutRequest, camera,
    capture: () => ReadShot(camera), region: new RectInt(0, 0, 160, 230),
    minChanged: 20, maxOutside: 0);
// Inspect plan["changes"] and plan["frameLimits"] before approval.
UnityEditPreview.Apply(root, (string)plan["ticket"]);
```

`ReadShot` 由项目实现。每次同步渲染当前画面并返回 Unity `GetPixels32()` 顺序的 `Color32[]`，从底行开始，宽高与 `camera.pixelWidth`、`camera.pixelHeight` 一致，每边最多 4096。可以复用读回缓冲。不要推进剧情、改动对象或返回上一次的缓存。可附加 `accept: acceptShot` 检查项目特有条件。

1. 预览时保存基准。应用前重拍全帧，任一像素的任一 RGB 通道与基准相差至少 8/255 时，报 `shape.scene.frameChanged`，消耗票据，不移动对象。应稳定场景并重新预览。
2. 布局后重拍。窗口内相对前两张图都达到阈值的像素才计入 `minChanged`。窗口外相对任一张图达到阈值就计入 `maxOutside`。忽略 Alpha。目标变化不足或越界时报告计数并回滚，读回失败同样中止提交。
3. 撤销或回滚后重新渲染再看结果。Unity 撤销恢复变换，渲染目标可能仍显示上次读回的画面。窗口比较不能识别像素属于哪个对象，仍须核对对象、位移和固定件。

### 接入其他 AI 客户端

仓库中的 [Python SDK](../../tools/scenereplay_sdk.py) 不依赖特定 MCP 客户端。传入异步调用函数 `call(tool_name, arguments)`，返回 MCP CallToolResult 或解析后的 JSON。下例在同一已连接的会话里运行，`reference` 可用 `await sdk.capture()` 预先从目标模型采集。

```python
from tools.assetcontinuum_sdk import AssetContinuum

async def fit(sdk, reference):
    plan = await sdk.start_fit(reference, scope="geometry", passes=4, minIoU=0.90)
    while not plan["done"]:
        plan = await sdk.advance(plan["job"])
    return plan
```

用 `sdk = AssetContinuum(client.call_tool)` 初始化客户端，调用 `plan = await fit(sdk, reference)`。检查 `plan["ready"]` 与各视图后，调用 `await sdk.apply(plan)`。分步搜索最多试 12 个候选、每个最多 8 轮。编辑器一次只保存一项搜索，切换对象、脚本重载或开启新搜索后应重新开始。请求超时后先读回场景，SDK 不自动重发写入。用 `async for row in sdk.inventory(kind="static")` 遍历静态部件时，版本变化会中止遍历。

### 可选的 Meshy 接入

`python tools/scenereplay_meshy.py --views front.png side.png` 使用 [Meshy 多图接口](https://docs.meshy.ai/en/api/v2/multi-image-to-3d)，默认只在本地检查 1–4 张 PNG 或 JPEG，正面放第一张，每张最多 20 MiB。确认有权上传并接受服务商计费后，设置环境变量 `MESHY_API_KEY`，显式追加 `--submit --out model.fbx` 才会提交新任务并下载结果。目标文件须不存在。已有任务用 `--task <任务ID> --out model.fbx` 续查，避免重复提交。

<a id="人物建模与蒙皮编辑"></a>

## Blender 局部改点回传

在编辑模式选中无额外覆盖、已连接的最外层 Prefab 实例。用 `scenereplay_agent` 或 `UnityModelAgent.Run(root,json)`。在同一编辑器会话中发送 `{"mode":"roundtrip","action":"export","renderer":0}`，索引采用 `GetComponentsInChildren<Renderer>(true)` 的顺序，包含停用对象。核对返回的 `path` 和 `mesh`。仅支持可读资产、每个节点单渲染器、三角网格，最多 10 万点、40 万面、256 槽。MCP 单次输入仍限 500000 字符，较大数据直接使用编辑器 C# API。

推荐在导出请求加 `"compact":true`。这会用小端 Float32 XYZ 三元组和每槽小端 Int32 三角索引分别编码成 Base64，适配器可直接接收，回传保持相同格式。索引和位移检查不变。由脚本转交载荷，避免让语言模型抄写顶点。超过字符上限时仍需直接用编辑器接口。

用返回的 `stamp`、`positions`、`submeshes` 组成 `mode=roundtrip, action=preview` 请求，并显式给出正的 `maxDisplacement`。坐标是 Unity 网格局部静止位置 XYZ，位移上限也使用该单位。位置按原顶点索引排列，三角形索引按原子网格顺序返回。回传前核对顶点身份，预览会复查来源、索引和位移，返回 `changed`、`affectedSlots` 和 `peakDisplacement`。

仓库的 [Blender 适配器](../../tools/blender_positions.py) 可在 Blender 的 Python 环境中使用。将仓库的 `tools` 加入 `sys.path`，将导出结果作为字典 `payload` 传入。示例假定已核对目标顶点和局部单位。

```python
from blender_positions import create, collect
obj = create(payload)
for index in approved_indices:
    obj.data.vertices[index].co.z += 0.01
obj.data.update()
preview_request = collect(obj, payload, 0.011)
```

保留原始 `payload`，只编辑网格，退回对象模式后调用 `collect`。适配器通过顶点 ID 恢复次序，按材质槽核对有向三角形，遇到改拓扑、丢 ID、变换对象、有修改器等情况会拒绝。它不启动外部程序，不传输原材质和骨骼，也不执行外部模型内的脚本。用 `blender --background --factory-startup --disable-autoexec --python-exit-code 1 --python tools/test_blender_positions.py` 复测。

确认范围后，在同一实例上发送 `{"mode":"roundtrip","action":"save","ticket":"预览返回的值"}`。新请求会替换或消费上一张回传票据。保存重新检查来源，从 Prefab 资产创建隔离副本，生成专属目录内的 `Mesh.asset` 和 `Variant.prefab`，返回 `mesh` 和 `prefab` 路径。变体沿用资产的根变换，不会带入场景摆放，不改当前实例，不覆盖原 FBX。保存前只预览，保存后若不采用，可在确认没有新引用后删除这次的目录。此操作创建资产，不进入场景 Undo。

保存时会比较待写和已写网格的顶点流、索引、子网格及包围盒，并对照原网格复查绑定矩阵、每点骨骼数量、全部权重和表情帧。Unity 的导入后处理器若在写入期间改动这些通道，将中止并清理本次新建目录。保存后的外部重导入和脚本写入仍需另行复核。

此路径只适合小幅改形。保留原始法线、切线、UV、权重和表情增量，不重新求解光照、碰撞网格或其他 LOD。它无法证明没有折面、穿插、错误选区或动作中的剔除。大幅度调整需在目标光照和实际动作下复查。

如果侧翻等大幅动作在画面边缘突然消失，先在临时实例保持同一动画时刻与相机，分别对照原件、变体和扩大 `localBounds` 后的参考画面。每次切换采样时刻重新创建实例，避免复用上次的计算结果。可对受影响的 `SkinnedMeshRenderer` 试开 `Update When Offscreen` 并复拍。仅在目标设备测过性能且确认需要时再保留该设置。回传不会替你打开它，实际项目还要检查 Animator 的剔除模式与 LOD。

## 减面与重新蒙皮实验

固定拓扑的 `roundtrip` 会拒绝减面后的数据。以下仅用于离线评估。先在隔离工程准备一份没有动画采样残留的原始 Prefab 实例，另建实例播放动画。避免在同一帧替换正在绘制的蒙皮网格。

1. 从 Unity 导出普通数组格式的静止网格数据，沿用上一节的 `positions`、`submeshes` 和 `stamp`。增加逐顶点 `uv` 数组和 `weights` 数组。每个 UV 是两个数，每个权重行按 `[骨号0, 权重0, …, 骨号3, 权重3]` 排列并补零。先检查 `Mesh.GetBonesPerVertex()`，排除超过四个影响、含形态键或需要多套 UV 的资产。不要从四权重视图推断原始影响数。适配器会拒绝额外字段（如 blendShapes、uv1），无法发现导出前已丢弃的通道。遇到此错误应保留原件，切勿删除字段绕过。
2. 在 Blender Python 中导入 [blender_reduce_skin](../../tools/blender_reduce_skin.py)，执行 `candidate = reduce_skin(payload, ratio=0.5)` 后调用 `surface_errors(payload, candidate)`。使用 Blender 内置的 Decimate 和 Data Transfer。按槽检查面中心到源表面的距离与 UV 偏移。反向检查返回原始引用顶点到同槽候选三角面的最大距离 `maxMissingDistance` 和原顶点 `sourceVertex`，优先检查该处的细小结构。接缝、重叠表面和重复贴图会影响指标，必须对照实拍。
3. 在 Unity 编辑器测试脚本中将结果数组组装为独立 Mesh，保留原 bindposes 和有序材质，设置每槽三角形，再重算法线与切线。保存到全新路径的关联变体。重载后调用 `UnityReducedSkin.VerifyBindings(sourcePrefab, savedVariant, sourceSkin)`，最后一项是源资产上的蒙皮组件。检查失败会抛出异常，调用者负责清理自己创建的候选。此接口只读，不负责导入或发布。若减面丢失表情，会报告缺失数量和首个名称，并列出源 Animator 中首个匹配该路径的缺失通道及控制器/片段。该提示不代表当前正在播放。即使同名通道齐全，也无法证明新拓扑上的顶点形变正确，仍拒绝带形态键的替换。优先保留脸部原网格，仅减面无形态键的身体部件。保存重载后还会比对层级激活、渲染层和阴影、Animator 启用与播放模式、根运动、蒙皮质量和离屏更新。未替换蒙皮的局部剔除包围盒也需保持。被替换网格可能需要新的包围盒，请另做动作全程剔除测试。对外部工具产生的候选，会检查源网格 UV0 至 UV7 各已有通道及其分量数。通道存在不能证明数值正确，仍需对照贴图。仓库的离线减面脚本仍仅接受单套 UV。

**本地双进程回归**　准备原角色与减面后的两个 FBX。以下示例要求同源绑定、唯一的 Body 和 Face 渲染器，通道名使用 Unity 导入后的完整名称。

```powershell
python -B tools/test_body_transfer.py "路径/Unity.exe" Original.fbx Candidate.fbx --body Body --face Face --channel Face_Blendshape.Fcl_ALL_Angry
```

脚本在临时项目中仅提取候选身体网格，沿用源角色的骨架、材质与脸部。它注入单条线性表情曲线，分别在保存和重启后检查关联变体与源角色的绑定、五个播放采样点。要求候选顶点减少。它不验证候选 FBX 自带的材质、控制器、外部贴图或完整动作。两个阶段均需出现 `BODY_PASS`。
4. 用原片段对照变形表面，并在固定相机和照明下对照外观。通过绑定检查仍可能出现权重漂移、法线差异或局部贴图错误。未覆盖重建骨架、四边形布线、布料和表情迁移。

## 编辑已有蒙皮角色

### 角色贴图局部编辑

先通过 character 的 analyze 查到准确路径、槽位和材质名。下例中的数值和名称只展示格式，实际请求要按当前角色替换。

~~~json
{"mode":"character","action":"texture","renderer":"Body","slot":1,"material":"Cloth","includeImage":true,"includeBindings":true}
~~~

检查主贴图属性、缩放偏移、同一角色下共用贴图的绑定及缩略图。返回的 digest 覆盖完整主贴图的基础层。Alpha 可能控制发光等效果，不能直接解释为可见性。贴图矩形的原点在**左下**，按原始分辨率填写 x、y、宽、高。缩略图最长边 256 像素。

~~~json
{
  "mode":"character","action":"preview","review":true,
  "edits":[{"kind":"tint","renderer":"Body","slot":1,"material":"Cloth","patch":{
    "digest":"<上一步的 digest>","rect":[480,640,64,64],"multiply":"#FFAA44",
    "near":"#E8E8E8","tolerance":48,"maxPixels":1500,
    "viewLimits":{"front":{"rect":[240,100,32,48],"minChanged":4},"back":{},"yaw90":{},"yaw270":{}}
  }}]
}
~~~

- 单次只处理一个 patch。按通道乘色，near 和 tolerance 可选，保留 Alpha。默认跳过零 Alpha，确认其为数据通道后才使用 includeZeroAlpha。超出 maxPixels、贴图已变化或选中槽不匹配将拒绝。其他槽和法线贴图保留原引用。未设置 linked 时只改主贴图。
- viewLimits 需要图形设备。机位窗口按 **512 × 512 单格左上** 计数，任一 RGB 通道相差至少 8/255 计为变化。空对象保护整个机位，未列出的机位只报告。minChanged 是窗口内最少变化量，maxOutside 是窗口外最大允许量，默认都为 0。先用目标机位整格查看差异，再在实际可见的正面和侧面分别收紧窗口。
- 读取 patchReview.metrics，review 为 true 时可查看 patchReview.imageBase64 的原图、候选和差异三行。超限预览不发 ticket。确认后用 character 的 apply 加 ticket，再对场景实例执行 save。仅保存内容复核通过的私有副本，需额外显存和存储。
- 支持每边最多 4096 像素、完整驻留的 sRGB 二维主贴图。不可读贴图需要 GPU。输出为 RGBA32，存在的 mipmap 会重新生成。重复 UV、远景采样、动画、动态光照和其他姿态需单独核对。[详细操作和复测方法](TextureEditing.md)

#### 按骨骼定位并联动材质

先用 `{"mode":"character","action":"locate","region":"feet"}` 检查候选。可选区域为 head、eyes、torso、arms、hands、legs、feet。手包含手指，脚包含脚趾，手臂和腿分别包含手和脚。只有三角面三个顶点的最大影响都来自该区域直接映射的骨骼，才算匹配。这个查询无法凭骨骼区分皮肤、袜子和鞋。

需要独立材质槽时可以加 `"minFraction":0.9`，筛出匹配三角面占比至少 90% 的槽。保留原始候选数 unfilteredCount。检查 status、候选和骨架风险。结果歧义或为空时先停止，不能取列表第一项直接提交。换角色后重新查找。

~~~json
{"mode":"character","action":"texture","renderer":"Body","slot":1,"material":"Cloth","region":"feet","linked":["_ShadeTex"],"includeImage":true}
~~~

从返回值提取主图 digest、region.maskDigest、region.rect 和 linked 中各属性的 digest。maskBase64 缩略图中白色可改，红色与受保护区域重叠，黑色排除。没有可用区域时不要写入。下例只展示传给 tint 的 patch 字段，尺寸、预算和摘要都要重新取值。

~~~json
{
  "region":"feet","maskDigest":"<区域摘要>","rect":[40,80,320,160],
  "digest":"<主贴图摘要>","maxPixels":20000,"multiply":"#6198EE",
  "linked":[{"property":"_ShadeTex","digest":"<阴影贴图摘要>"}],
  "viewLimits":{"front":{"rect":[0,358,512,154],"minChanged":8}}
}
~~~

- 主贴图与阴影或发光图联动时使用同一乘色。对于打包图要显式指定属性、通道和 0–2 的 factor，例如 `{"property":"_MetallicGlossMap","channel":"a","factor":0.65,"digest":"<摘要>"}`。先确认 Shader 实际读取的属性、通道和 UV。按存储字节换算，避免将其视为物理量。法线图不参与。
- 最多三张附图，要求相同 UV 变换和寻址方式。支持原尺寸或两轴均为主图的二分之一、四分之一。较小贴图的一个像素覆盖的主图像素必须全部发生变化。检查 skippedPartial。任一指定贴图过期、无有效变化或无法保证范围时整笔拒绝。区域定位只处理无缩放偏移的 UV0，支持有限的 Repeat 铺排。
- 保存后对原件调用 `character/compare` 并附上相同 viewLimits。原始预算见 passed，原件与自身重绘见 controlMetrics。仅预算通过且控制组在指定机位稳定时 verified 为真。限定窗口的预览与复核使用固定像素中心，普通展示仍用 4× MSAA，两种采样的计数分开比较。

### 角色材质、动作与版本比较

**动作和灯光复核**　`compare` 可指定 `pose.clip.path`、`pose.clip.name`、`pose.seconds` 及 `lighting`（studio、warm、cool）。按模型本地方向设置 `frontAxis`。使用 `viewLimits` 时可开 `requireLightResponse`，检查换灯后两版在每个验收区域是否都有可见响应。自定义着色器可能只响应游戏自己的环境参数，`passed` 仅表示变化预算通过。批准应看 `verified`，并按项目实际光照再复测。[完整示例与已摆姿势的角色](TextureEditing.md#compare-poses-and-lighting)。

**两版角色的材质对照**　选中基线，在 `scenereplay_agent` 传 `{"mode":"character","action":"compare","candidate":"Assets/Edited.prefab","view":"portrait","includeImage":true}`。默认 `turnaround` 为全身四面，`portrait` 为正面、45° 和两侧，需要基线头骨。默认只返回各视角平均 RGB 绝对差、通道差至少 8/255 的像素数及左上为原点的 `boundsXYWH`。开启图片后，PNG 三行依次为基线、候选和最大通道差放大四倍。需图形设备和相同姿势。忽略根平移、旋转，保留比例差异。渲染噪声不代表模型变化。

**Blender 往返核对**　同姿势选择基线，传 `{"mode":"character","action":"fidelity","candidate":"Assets/Edited.prefab"}`，或调用 `UnityCharacterFidelity.Compare(a,b)`。检查 `categoryCounts`、`changes` 和 `unverifiedCount`。明细各最多 64 条，`changed` 也可能有未核实项。按根相对路径核对层级、局部骨架与比例、绑定和权重、网格、表情、材质及纹理。忽略根位置与旋转，保留根缩放。重拓扑、重名歧义或无法读取的数据不得据此认定无损。静态对比不能证明动画和着色器行为一致。

### 两版角色的完整动作回归

仅在独立测试项目、唯一的空白场景中进入 Play Mode，以正常速度调用 `scenereplay_agent`。该操作会实例化两个可信 Prefab 并运行其脚本，临时占用播放帧时钟。它不会替你进入播放、打开场景或保存资产。示例路径和子网格序号应从自己的模型分析结果中读取。

```json
{
  "mode":"character","action":"regression","fps":30,"requireClear":true,
  "baseline":{"asset":"Assets/Before.prefab","target":"Eyes","slot":0,"blocker":"Fringe","blockerSlot":0},
  "candidate":{"asset":"Assets/After.prefab","target":"Face","slot":1,"blocker":"Hair","blockerSlot":0},
  "clips":[{"path":"Assets/Move.fbx","name":"Turn"}]
}
```

- 用 `{"mode":"character","action":"regression","run":"返回的标识"}` 查进度，加 `"cancel":true` 可取消。仅最新任务可查。等待 `state=complete`，检查 `passed`、`reports[].issues`、`issuesOmitted` 和 `contactFree`。失败、取消和中断都没有通过结论。
- 两边各一名启用的 Humanoid Animator。1–32 个 Humanoid 片段逐个创建副本、预热 15 帧、按指定帧率采至末帧。时间不连续、绑定丢失或未观察到关节旋转会中止。此模式关闭控制器、动画事件与 3D 刚体交互，不验证控制器状态转换、IK 或游戏脚本行为。
- 默认只拦截新增接触，`requireClear` 也拦截已有接触。遮挡是以头部 +Z 观察的两侧顶点比例，不含纹理透明度。默认单侧增加超过 0.05 即报告。非眼部接触可传 `coverage:false`。两侧均可选传 `tips`（各自遮挡子网格内 1–4096 个顶点索引），检查相对头部的逐帧位移，默认超过 0.05 世界单位就报告。阈值分别为 `maxCoverageIncrease` 和 `maxTipStep`。未传索引时 `tipsChecked=false`。
- C# 可用 `UnityCharacterPlayback.Start` 和 `Sampled` 回调采集同帧截图。已有自定义播放器时可直接调用 `UnityCharacterRegression.Sample`、`Compare`。

### 从校准轮廓提出局部修正

先在目标实例上调用 `{"mode":"vision","action":"capture"}`。选择待修角色根对象，将返回值的 `reference` 放入下列请求。两者须姿势和世界位置一致。也可按视觉参考协议提供校准后的外部正交轮廓。

```json
{"mode":"character","action":"repair","reference":{},"probe":{"kind":"neckLift","meters":0.02},"maxDisplacement":0.021,"review":true}
```

- 上例的空对象是待替换的参考数据。也可以把 `probe` 换成 `{"kind":"hairOffset","renderer":"相对路径","chain":"分支名","meters":0.008}`。用 `headBranches:true` 查可用绑定。全身分辨率不足时，在目标发型的独立蒙皮子对象上采集参考，修正请求另传 `focus` 等于该蒙皮相对角色根的路径。此时只允许移动该蒙皮的独立发束。
- `probe` 的半径为 0.0001–0.03 世界单位。也可改传 `candidates`，给出 1–8 组已有角色编辑，每组 1–4 项，支持颈部、发束、比例、服装和形态通道。两种方式互斥。可带原来的 `motionCheck`。每个备选都要通过位移、绑定及所请求的动作检查。
- 160×160 多视角轮廓的综合得分增益至少为 `minGain`（默认 0.001），且各视角不得退化。查看 `before`、`after`、`trials`、`edits`。仅 `ready=true` 时可用原角色的 `apply` 票据。提交前后复查，失败自动还原，成功后 Unity Undo 可整组撤销。未隔离的多层 LOD、额外顶点流或不可见表面会阻止不可靠的比较。轮廓不评价皮肤、眼神或发片透明度，仍需材质对照及动作复测。

### 跨来源子网格发现

用 `{"mode":"character","action":"surfaces"}` 枚举完整相对路径、子网格索引、材质和透明模式线索、骨骼权重区域、候选及其证据。`visible` 指启用状态，`selectable` 标识可用于蒙皮检查的唯一绑定，`selector` 可直接传给局部选择器。`contactRegions` 只覆盖有明确主导骨骼的同区三角形。候选有歧义时核对 `issues`，不能仅凭材质名称或带 Alpha 通道判断实际遮挡。

### 多材质头像对照

`{"mode":"character","action":"appearance","candidate":"Assets/Variant.prefab","baselineHair":[{"path":"Strands","submesh":0}],"candidateHair":[{"path":"Strands","submesh":0},{"path":"Strands","submesh":1}],"includeImage":true}`

先用 `surfaces` 确认实际路径。两侧同时指定 1–32 个不同槽，或同时省略。返回 `layers.affectedPixels`，按版本和视角给出相对隐藏这些槽后 RGB 最大通道差至少 8/255 的像素数。开启图片时 `imageBase64` 和 `layers.revealedImageBase64` 分别是原图和隐藏图的两版本对照。使用原材质实绘，透明裁剪和混合由当前图形管线决定。只有视觉变化可观测，不能据此断言碰撞。

### 全身动作回归（P325）

在仅有一个空场景的 Play Mode 中，用可信 Humanoid 资产调用 `shape`。例如 `{"mode":"character","action":"regression","wholeBody":true,"baseline":{"asset":"Assets/Before.prefab"},"candidate":{"asset":"Assets/After.prefab"},"clips":[{"path":"Assets/Motion.fbx","name":"Walk"}],"fps":30}`。用 `{"mode":"character","action":"regression","run":"返回的 ID"}` 轮询，可加 `cancel:true`。

按可见蒙皮渲染器路径、子网格和主骨区域配对，也检查单网格的不同区域。`newPairFrames` 计新增接触的区域对帧，`touchToCrossingPairFrames` 计触碰变成相交，任一出现即不通过。原有接触可用 `requireClear:true` 一并拦截。不可对齐、检查预算不足或漏帧不能视为成功。`issues` 是有限示例，`nearJoint` 用于核查关节附近的接触。仅检查离散帧的三角面，无法推断同一区域内部自交、完全包裹、透明像素是否可见或帧间穿透。局部遮挡和发梢阈值仍需指定表面对。

### 表情区域和遮挡分离（P326）

`character/appearance` 在 `layers.face` 返回正面双眼、双眉和嘴的局部差异。优先用中性姿态直接绑定的眼部顶点定位，其次才用眼骨。`eyeCalibration` 记录每侧资产的依据。缺少双眼时可分别传 `baselineEyes` 和 `candidateEyes` 指定小型眼部子网格。若该槽也含口部，可在选择器中添加 `"blinkPair":["通道一","通道二"]`，使用本模型中分属左右、互不重叠的两个形变通道，顺序不限。通道仅用于定位，不会设置权重。

`changedFraction` 是通道差至少 12/255 的采样比例。提供两边的发片选择时，局部差异来自隐藏所选发片后的画面，`hairSignalFraction` 单列发片造成的颜色变化。未指定时只比较合成图。`markHeight` 是暗色笔画高度趋势，笔画被裁切、对比度不足时返回 `unresolved`。眼眉与嘴窗基于眼距估计，光照也会影响结果，不直接判断神态好坏。

### 发型自然度复核（P327）

`character/appearance` 的 `layers.hair.views` 提供正面、45° 和两侧的发顶高度、宽度和分层宽度，单位为各角色正面眼距。指定成对发槽时信号来自原材质与剔除所选面的色差。未传发槽时 `headEnvelope` 仅代表头部外轮廓。高度和宽度截去两端各 1% 的信号，另列多段行比例 `splitRowFraction`、短段比例 `shortRunFraction` 和细小孤岛数 `tinyIslands`。

先核对 `available`、`signal`、`crossesLowerEdge`，再看各方向的 `heightTrend`、`widthTrend` 和 `delta`。排查过厚刘海时结合眼区信号和同机位原图。低于眼线 0.35 个眼距的长发、贴图纹理与审美偏好不能由这些数值推断。

### 发片位移和局部表情（P328）

检查 `layers.face.regions.<区域>.comparison`。`compositeOnly` 表示变化只在完整图达到阈值，`revealedOnly` 提示移除所选层后才明显，`bothPasses` 需要同时检查两图。`belowThreshold` 仅指未达 4 个采样点且占窗口至少 4% 的报告门槛。`compositeOnlyFraction`、`revealedOnlyFraction`、`bothFraction` 把两次渲染的变化分成互斥区域。

`gainedHairFraction` 与 `lostHairFraction` 描述受所选层影响的区域进出，净量很小仍可标记 `redistributed`。颜色、光照和底层表情同样会影响差值。只能确定变化在哪次渲染出现，不能仅凭这些字段断言发束发生了几何位移。

### 相邻骨区检查（P329）

`wholeBody:true` 默认检查同一子网格中的父子骨区域。`adjacentSelfPairs` 是 `nearSelfPairs` 的子集。共享边界或邻近区域的零穿透触碰不作报警，具有正分离距离的相交计入 `adjacentCrossingPairFrames`。按 `issues[].adjacentJoint` 和 `frame` 优先回查关节附近的折叠。

### 动作问题的三角定位（P330）

`issues` 中 `triangleSource` 指向 `baseline`（消失）或 `candidate`（新增、持续、升级）。用 `first.path`、`second.path` 和各自的 `slot` 取两张网格，`triangles[0]`、`triangles[1]` 分别是该子网格内从零计的三角序号。按 `Mesh.GetTriangles(slot)` 的第 `3 * 序号` 项起读取三个索引，配合相同帧的烘焙顶点复查。每类问题最多 8 条，单边每段最多保留 16384 条定位记录。超过上限用 `omittedTriangleWitnesses` 与 `triangleEvidenceUnavailable` 说明，接触计数与通过条件不受影响。

### 角色分析与编辑

在 Unity 编辑模式下，选中场景里的角色根对象，或在 Project 窗口选中已有模型或 Prefab。把以下请求作为 `scenereplay_agent` 的 `json` 字符串，或通过命令行 `scene-agent` 发送。

```json
{"mode":"character","action":"analyze"}
```

普通的 `{"mode":"analyze"}` 会自动识别带 `SkinnedMeshRenderer` 的角色。只有骨架时，使用上面的显式请求。人物模式已移除 `design` 和 `create`，不再从零生成人物、头发或衣服。

VRoid 导出的 `.vrm` 文件需先用外部导入器转换为 Unity 资源。AssetContinuum 按实际骨骼和形变通道操作，不能恢复 VRoid 原始滑杆。可选的 VRM 1.0 适配器使用 `com.vrmc.vrm` 版本范围 `[0.131.5,0.132.0)`，实测 0.131.5。普通 FBX 无此依赖。保存启动表情的 Prefab 需要保留兼容的运行时包和组件。

首次建议 `{"mode":"character","action":"analyze","compact":true}`。缩略结果保留骨骼角色 `rig.roles`、测量、风险，以及各蒙皮的路径、材质槽、通道名 `channels`、当前非零权重 `active` 和不同于 0 到 100 的范围 `ranges`。材质槽按顺序列出，缺失为 null，不代表可编辑的服装形变。预览也可传 `compact:true`，应用继承预览的格式。缩略模式仍执行全部安全检查，与 `includeBindings:true` 互斥。

当 `analysis.rig.risks` 包含 `multiple independent animators` 时，名称候选来自多个独立动画层级。分别选择各角色根节点重新分析，勿将它们合成一份骨架。

1. 先查看 `analysis.rig` 的 `bones`、`missing`、`ambiguous`、`risks` 和 `measurements`。优先使用有效 Humanoid Avatar，其次按常见骨名匹配。完整性 `complete` 按 Unity 必需骨骼判断。`valid` 表示已识别的骨骼没有歧义或结构冲突。局部骨架只能编辑已有的完整关节链。
2. 查看 `analysis.skin.skins` 中的绑定矩阵数量、每顶点权重统计、`issues` 和 `blendShapes`。默认会校验全部绑定。需要逐骨矩阵时用 `{"mode":"character","action":"analyze","includeBindings":true}`。按实际通道名称操作。单独修改 `blendShape` 时，如有多处同名通道，在编辑项中填 `renderer` 相对路径或唯一名称。导入模型的分析实例会销毁，不能跨请求复用其 Unity 实例 ID。
3. 用一条预览组合多项编辑。示例假设角色有完整的左右四肢骨骼链和唯一可设为 75 的 `Smile` 通道。请根据骨轴和单位调整角度与位移上限，删除模型不支持的编辑项。

```json
{
  "mode": "character",
  "action": "preview",
  "edits": [
    {"kind":"armLength","factor":1.06},
    {"kind":"legLength","factor":1.08},
    {"kind":"pose","bone":"LeftUpperArm","euler":[0,0,42],"mirror":true},
    {"kind":"blendShape","name":"Smile","weight":75}
  ],
  "maxDisplacement": 0.9,
  "review": true
}
```

4. 检查 `changes`、`after`、`review` 和 `verification`。`movedVertices` 和 `maxDisplacement` 使用当前姿势的烘焙网格，单位为世界空间 Unity 单位。纯骨架无法测量顶点，若指定了位移上限会拒绝。纯调色必须保持所有顶点不动，其他有网格的修改需要实际变形。出现非有限坐标、三角形塌陷或超限时撤销整组操作。预览不保留修改。
5. 用 `{"mode":"character","action":"apply","ticket":"返回的票据"}` 应用一次。更改骨骼、权重、表情或源资源后要重新预览。也可用 `edit` 直接提交一组编辑。场景对象原地修改，选中 FBX 或 Prefab 资源时创建场景实例，保留源文件。Unity Undo 可以一次撤销整组编辑。
6. 选中有效蒙皮角色的场景实例，已有 Prefab 实例需选最外层根对象。通过 `{"mode":"character","action":"save"}` 另存为新 Prefab 或变体。返回值中的 `prefab` 提供路径，资产保存在新建的 `Assets/SceneReplayCharacter*` 文件夹。场景 Undo 不会移除已保存的资产。保存 Prefab 变体时检查 `prefabEffects.source` 和 `overridesChanged`。Unity 可能把脚本临时改动登记为场景实例覆盖，`before`、`after` 是覆盖条目数量。工具不自动重置覆盖或保存场景。另存会复制工具创建的调色材质及独立臂长 Avatar。其他网格、材质、Avatar 和动画控制器需要预先保存为资产。Prefab 不保留 MaterialPropertyBlock，若角色或隐藏挂件仍有此类覆盖，保存会返回 `shape.character.propertyBlock` 和对象路径，原场景保持不变。先将需要的外观写入独立材质。若脚本、关节或约束指向角色根之外的场景对象，`shape.prefab.external` 会指出字段和目标。需保留该连接时选择包含双方的角色根，或在场景内单独维护引用。

**VRM 1.0 启动表情**

如果只选中了场景中的 Face、Body 或 Hair，蒙皮骨骼可能在选择范围之外。分析返回顶层 `rootHint` 时，核对角色名、`selectedPath` 和定位依据，再调用 `{"mode":"character","action":"selectRoot","rootId":"从 rootHint.id 获取的值"}`。这一步只改变 Unity 选择，随后须重新分析和预览。多选、预览场景、不同骨架混在一起或候选已变化时，请在层级中手动指定目标。不要把这个会话 ID 用在其他工程。

在角色根上查 `analysis.expressions.channels`。使用实际列出的可编辑键。预设和自定义表情各有自己的前缀。下例要求有 `preset:happy`。

```json
{"mode":"character","action":"preview","compact":true,"edits":[{"kind":"expression","weights":{"preset:happy":0.6}}]}
```

表情修改的 `changes` 中若出现 `controllerCurves`，表示父级 Animator 的控制器片段包含相同渲染器路径和表情名的权重曲线。核对 `controller`、`clip`、`path` 和 `enabled`，按实际状态和时间复测。曲线存在不保证当前播放；未列出也不能排除脚本或 Timeline 接管。直接调整 blendShape 或 wardrobe 后，若预览涉及的曲线在应用前被修改或新增，请重新预览。表情绑定检查覆盖所有片段，最多返回 64 条匹配，实际播放检查仍限 64 个片段。`controllerCurvesTruncated` 为真时结果不完整。

先检查预览中的实际通道、位移和目标，再用 character/apply 及 save。`weights` 只改列出的键，取值 0 到 1。显式传 0 可清除该项，空对象会被拒绝。后续请求如 `{"kind":"expression","weights":{"preset:blink":0.12}}` 会保留已有的笑容输入。检查 `changes[].actualWeights` 了解二值化或联动衰减后的有效权重。完全被压制或会误清其他手工权重时整组拒绝。单次操作仅允许一组表情，与原始形变和联动衣物分开提交。表情驱动的通道在播放时会重算。已被自动更新控制的通道即使从子节点操作也会拒绝原始形变写入，改用提示中的表情键。变体上的 `Vrm10ExpressionDefaults` 在 Start 写入一次，之后动画仍可接管。禁用自动更新、空绑定、重名路径、视线控制、材质颜色、UV 或节点变换均不支持按此方式预览。

要把平举的双臂自然放下，先看 `analysis.rig.directions`。这里的单位向量从当前骨骼指向下一关节，以角色根的旋转为坐标系。根据上臂实际左右方向选择 X 的正负。下例假定左臂朝负 X。

```json
{"mode":"character","action":"preview","compact":true,"edits":[
  {"kind":"aim","bone":"LeftUpperArm","direction":[-0.65,-1,0],"mirror":true},
  {"kind":"aim","bone":"LeftLowerArm","direction":[-0.51,-1,-0.13],"mirror":true}
]}
```

`aim` 设置方向，输入会归一化。支持上下臂和大小腿，先上段再下段，镜像翻转根坐标的 X。查看 `changes[].rotations[].afterDirection` 核实结果。沿链的关节和祖先需正值等比缩放。缺骨、零向量、正反向接近 180° 或同链混用 `pose` 时分开检查并调整。此操作保留骨长，不求解手脚接触、扭转和避碰。动画可以接管姿势。

带有完整手指映射和唯一初始旋转的 Humanoid 可先查 `analysis.rig.hands`。例如 `{"kind":"hand","bone":"LeftHand","curl":0.2,"mirror":true}` 会在副本上使用 Unity 的肌肉控制求解，再单独写入两手指节。0 恢复 Avatar 的手指初始旋转，0.2 和 0.45 可作为放松和半握的试调起点，1 为最大预设弯曲。参数按初始姿势计算，重复设置不会累加。镜像要求双手均可用，可同批用 `aim` 调手臂，单独用 `pose` 调手腕。请勿在同一批中再指定相同指节的角度。此操作不检查抓取接触。

服装调色先看 `analysis.skin.skins[]` 的 `path`、同序的 `materials` 和 `baseColors`。路径为空时传 `.`，槽号从 0 开始。按实际材质名逐字填写。以下数值仅示例。

```json
{"mode":"character","action":"preview","compact":true,"edits":[
  {"kind":"tint","renderer":"Body","slot":1,"material":"Cloth","color":"#A398E4"}
]}
```

预览查看 `changes[].previousColor`、`color` 和 `after`。修改私有副本的底色，保留透明度和贴图，原材质与其他槽保持不变。纯调色验证顶点不动。底色与贴图相乘，同槽的徽章、纽扣等也会受影响。若只想改变衣身，先确定它有独立槽。材质名不匹配、路径重名、槽与子网格数不符、属性块覆盖或 VRM 表情绑定时拒绝。应用后使用 `character/save` 持久化副本及变体，结果中有 `materialAsset`。未保存的临时材质不能保证跨会话保留。

场景实例的预览和失败回滚会保留编辑范围内已有的局部姿势、蒙皮材质和表情权重。若先前脚本改动了 Prefab 骨骼但未登记覆盖，应用后执行 Undo 时，Unity 可能将那些已有值登记为实例覆盖。直接操作独立的角色实例。若角色嵌在更大的 Prefab 内，请在独立实例中编辑，避免把外层其他对象纳入回滚。此保护不包括自定义脚本的任意字段。

一次最多 32 项。比例目标另有 `shoulderWidth`、`torsoLength`，系数为 0.5–2。腿长调整会补偿髋关节位置以保持脚踝位置。`pose` 是局部欧拉角增量，各轴范围为 ±180°，镜像按人物根节点的左右平面计算。`blendShape` 接受 0–100 范围内且不超过通道最大帧的权重。

若有 Animator 控制器，`analysis.animators` 会列出路径、启用情况、人形绑定、片段数量和前 64 个片段的名称、时长（秒）与类型。关闭的控制器启用后也可能重写姿势。`verification.animation=editorPoseOnly` 表示当前结果仅验证了编辑器姿势。不能据此断定运行时动作保留姿势、关节偏移或形变。工具不会为无骨骼网格自动绑骨，不保证服装在所有动作中都无穿插，也不生成动画片段。使用 `review:true` 时受几何四视图 20 万三角形预算限制。跨会话验收使用原生 Prefab，现有静态 GLB 导出不用于保存蒙皮人物。

检查 `analysis.animators[].layers`。其中 `count` 是控制器层数，`ikPass` 表示至少一层开启 IK Pass，数据来自覆盖控制器底层的 AnimatorController。无法读取时两项为 null。一个片段的 `retained:true` 只描述该片段。若需要避开多层混合与 IK Pass，在相应的 `motionCheck` 样本中设置 `"requireSingleLayer":true`。这会要求恰好一层且未开启 IK Pass。若无法确认则拒绝预览，应用时再次检查。即使通过，也没有模拟过渡、混合树、脚部 IK 或脚本。

要验证多层混合，在 `motionCheck` 中使用 `{"controller":true,"clip":"Carry","seconds":0.5,"requireRetained":true}`。从默认入口、默认参数开始，在独立骨架上按 60 Hz 推进 Animator，最长 30 秒。整段控制器扫描从入口逐次重播，每侧最多预算 300000 个更新步，超出请降低 fps。指定片段必须在该时刻参与播放。`scope=controllerDefaults` 的 `activeClips` 列出当前及过渡目标片段的层和权重。最多 64 个片段，拒绝 StateMachineBehaviour，关闭动画事件和根运动。无法复现外部脚本、玩家输入或运行时 IK 回调。未指定 `controller` 时沿用下述单片段规则。

检查衣袖与身体是否相交时，可在一个 `motionCheck` 样本内加 `"contacts":["Body","Sleeve"],"requireClear":true`。使用两个不同蒙皮渲染器相对角色根的路径，根为 `.`。`contacts.intersects` 表示采样时刻两表面有接触，包含共面和边缘接触。命中时返回首对三角形索引。默认仅报告，要求 `requireClear` 时接触会拒发票据或回滚。不会检测完全包裹、自交、两帧之间的穿越或布料物理。超预算时缩小检查范围。

要扫完整动作，可单独传 `motionCheck: {"clip":"Walk","fps":24,"requireRetained":true}`。扫描包含首尾，`fps` 为 1–120 的整数，最多 601 次采样、累计 150000 个变换姿势。不同时传 `seconds` 或 `review`。返回 `samples`、`failedSamples`、`firstFailure`，指定接触检查时另有 `contactSamples` 和首次接触时间。任一严格样本失败即拦截整笔应用。复查画面时将失败时间交给单帧请求。离散采样不能排除帧间穿越。

同一蒙皮也能对比两块区域，例如 `"contacts":[{"path":"Body","bones":["LeftHand","RightHand"]},{"path":"Body","bones":["Hips","Spine","Chest"]}]`。两组角色骨必须不重叠，只统计三个顶点的唯一主导骨都属于该组的面。混合边界面不参与检查。另一种方法是传两个不同的 `{"path":"Body","submesh":0}` 子网格选择器，索引从零开始。

`motionCheck.contacts` 按同一时间、同一对区域比较原始与编辑后的表面相交。`requireNoNewContact:true` 仅在新增相交时拦截该项，`requireClear:true` 则要求完全无相交。整段扫描返回 `originalContactSamples`、`contactSamples`、`newContactSamples` 和首次新增时间 `firstNewContactSeconds`（如有）。已有接触加深、区域内部接触位置变化、采样间瞬时穿插均可能漏检。

同一时刻已经相交时，可在 `motionCheck` 增加非负数 `maxContactGrowth`。每对相交三角形按分离轴计算达到临界接触所需的最小平移距离，再比较两个区域的峰值（角色根局部单位）。`contacts` 返回 `originalPeakSeparation`、`peakSeparation`、`separationGrowth`、`withinGrowthLimit`。整段返回 `peakContactGrowth`、`excessGrowthSamples` 和首次超限时间（如有）。需要遍历全部候选，超出检测预算会拒绝。此值不能代替实体穿透深度，可能漏掉低于峰值的局部恶化，阈值应按资产尺寸和动作实测设定。

有正增长时，整段结果另给 `peakContactGrowthSeconds` 和 `peakContactTriangles`。用同一编辑与同一采样模式，将 `fps` 换成 `seconds` 并传回该时间，即可复核最大增长对应的两个三角面。多个时刻并列时取最早的。首次超限不一定是峰值。

当编辑必须在某个已有动作中保留时，用选中角色自身的控制器片段做对照。核对 `analysis.animators[].clips` 中的唯一名称和时长，取片段内的时间（秒）。例子假设存在名为 `Stance` 的片段。

```json
{"mode":"character","action":"preview","compact":true,
 "edits":[{"kind":"armLength","factor":1.13}],
 "motionCheck":{"clip":"Stance","seconds":0.015,"requireRetained":true}}
```

`motionCheck.joints` 比较两个独立骨架在同一时刻的局部变换差值。查看 `path`、`bone`、`property` 和 `status`。辅助关节可能没有标准骨骼名。`editDelta` 表示静态修改幅度，`sampleDelta` 表示同一动画分别作用于修改前后骨架时的差异幅度。旋转单位为度，位置按父空间的 Unity 单位，缩放用局部向量差的长度。旋转容差 0.08°，位置和缩放容差 0.00001。

- `retained` 表示差值在容差内保留，`overwritten` 表示动画采样后差异消失，`altered` 表示效果发生改变。
- 指定 `requireRetained:true` 时，有变化未保留的预览将返回 `ready:false` 且不发票据，直接编辑也会回滚。默认仅报告结果。改动片段后重新预览。
- 仅支持一个启用的 Animator 和纯骨骼编辑。Generic 片段需要 Transform 轨道，片段引用的变换路径必须在角色上存在。路径缺失会报告冲突，不能把无匹配的动画当成通过。只采样指定片段与时刻，不执行用户脚本、动画事件或 IK，不模拟控制器过渡、混合层、物理和整个时序。顶层的 `review` 仍显示编辑器姿势。检查不会改写片段，也不会强制接管动画。

若 Humanoid 在动作中复原了臂长，可以明确选择“同时重定向臂长”。以下请求只改变该角色实例的两侧臂长，并要求在指定时刻保留修改。这里还要求手臂之外的受测关节移动不超过角色本地坐标的 0.0005 个 Unity 单位。

```json
{"mode":"character","action":"preview","compact":true,"retargetArms":true,
 "edits":[{"kind":"armLength","factor":1.13}],
 "motionCheck":{"clip":"Stance","seconds":0.015,"requireRetained":true,"maxOtherDisplacement":0.0005}}
```

- `retargetArms:true` 只接受一项 `armLength`。需要一个启用的 Humanoid、完整无歧义的原始静置骨架、左右手臂和手腕映射。包括上臂起点在内，手臂链的局部位置必须与当前 Avatar 的静置数据一致。已单独修改肩宽时会拒绝本次重定向，避免动作中沿用原肩宽。已有手势不会被烘进新 Avatar。
- Unity 重新计算人形动画时，头、髋和脚可能一起出现轻微位移。`motionCheck.maxOtherDisplacement` 返回同一时刻两套骨架在 Animator 根空间的最大位置差，范围为有角色映射且位于两侧上臂子树之外的关节。请求中指定上限后，超限会返回 `withinLimit:false`、拒发票据或回滚。没有检查辅助骨、旋转、服装碰撞或其他时刻。若未传 `motionCheck`，只核验编辑器状态和骨骼映射。
- 应用后会在实例上引用独立的临时 Avatar，原导入文件不变。需要复用时在同一编辑器会话内执行 `character/save`，用返回的 `prefab` 与 `avatarAsset` 加载持久变体。不要把单独保存场景当作保存 Avatar。另存时需要已落盘的动画控制器。撤销编辑不会删除主动另存的文件。

一个动作通过不代表其他动作也通过。可把 `motionCheck` 写成 1–8 项的数组，同一片段也能选多个时刻。返回同顺序的数组，每项的 `passed` 表示满足该项要求，`retained` 表示实际保留修改。任一项不满足要求，整笔预览不给票据，直接编辑会回滚。指定的任一片段发生变化都要重新预览。以下示例用两个片段，时间按秒填写。

```json
{"mode":"character","action":"preview","compact":true,"retargetArms":true,
 "edits":[{"kind":"armLength","factor":1.13}],
 "motionCheck":[
   {"clip":"Stance","seconds":0.015,"requireRetained":true,"maxOtherDisplacement":0.0005},
   {"clip":"Run_SideFlip","seconds":0.25,"requireRetained":true,"maxOtherDisplacement":0.0005}
 ]}
```

要看同帧衣袖、手腕和躯干，在一个动作样本内加 `"review":true`。解码该样本的 `review.imageBase64`，得到 1024 × 512 材质 PNG。左侧为编辑前，右侧为编辑后，共用同一取景范围。即使被严格检查拦截，也可以在预览响应里看到结果。每次请求最多一个样本出图。需要图形设备。只在副本上采样骨骼，沿用编辑器的材质和表情权重，无法显示运行时脚本、布料、物理或其他动画通道的效果。

```json
{"mode":"character","action":"preview","compact":true,"retargetArms":true,
 "edits":[{"kind":"armLength","factor":1.13}],
 "motionCheck":{"clip":"Run_SideFlip","seconds":0.884,"review":true,"requireRetained":true}}
```

核对脸和衣服时，可在 `character` 的分析、预览、编辑或保存请求里使用 `"review":"portrait"` 或 `"review":"full"`。预览会在回滚前拍摄，凭票应用会沿用预览请求。返回 `review.renderer=material` 和 `review.imageBase64`，将其解码成 512 × 512 PNG 即可查看。图片只存在于响应内。示例只读取当前角色的头像。

```json
{"mode":"character","action":"analyze","compact":true,"review":"portrait"}
```

需要检查手腕、发型、裙摆和衣装背面时，用 `"review":"turnaround"`。响应里的 2048 × 512 PNG 按角色正面、相机旋转 90°、背面、相机旋转 270° 排列，角色保持原位。四格共用同一取景尺度，若有空白视图则提示具体视图并拒绝该次操作。可改用单一全身图检查平面模型。

使用 [Python SDK](../../tools/scenereplay_sdk.py) 时，先分离图片，再把摘要放进模型的文字上下文。 `split_reviews` 只处理顶层和动作样本中的截图，返回含票据的摘要及以字段路径为键的 PNG 字节。它不会改写原响应、写文件或重试调用，也不会改变 Coplay 传输。原始响应仍含完整 Base64，请不要把原文再发给模型。

```python
proposal = await sdk.agent(
    "character", action="preview", compact=True, review="turnaround",
    edits=[{"kind": "armLength", "factor": 1.06}], retargetArms=True,
    motionCheck={"clip": "Stance", "seconds": 0.015, "requireRetained": True, "review": True},
)
summary, images = sdk.split_reviews(proposal)
# 将 images["review"] 和 images["motionCheck.review"] 作为图片分别查看。
# 样本数组的键示例为 images["motionCheck[1].review"]。
# 确认符合任务且有有效票据后，用 await sdk.apply(summary, mode="character") 提交。
```

如果首次打开新工程时 UniVRM 提示 `Parameter name: Shader`，先确认项目的渲染管线和 MToon 资源可用。此次隔离测试在依赖包导入完成后重新导入该 VRM 即恢复。没有自动更改来源文件或切换项目渲染设置。

真实材质视图通过独立预览相机拍摄当前蒙皮姿势，使用各槽原材质和固定灯光，不复制角色脚本。限制为 100 万顶点、256 个渲染器，需启用图形设备。头像还需要可识别的头骨。已在内置管线验证，场景灯光、后处理和自定义渲染管线效果可能不同。无图形设备时继续用 `"review":true`，几何四视图只适合核对形状和可见性，不代表贴图或逐槽颜色。

**MToon 试光、眼部与运动检查**

角色 tint 可以附加 rimStrength（0–1，乘以原轮廓光 RGB）、shadingShift（-1–1）与 toonStrength（0–1），对应 _RimColor、_ShadingShiftFactor、_ShadingToonyFactor。先读实际颜色，color 仍必填。若无相应属性，拒绝写入。用相同灯光和相机比较。

UnitySurfaceStyle.IrisCopy 接收可读的 sRGB 贴图、一到两个不重叠的虹膜 UV 矩形、色调、相对高光坐标与强度。返回新贴图，保留 alpha，调用方负责另存到独立材质。先检查是否已有高光层。固定绘制的高光不会跟随视线与灯光。

在每个动作姿势和弹簧更新后调用 UnityCharacterContacts.MeasureFrame(target, slot, blocker, blockerSlot, frame)。例如以头骨为参考，目标为虹膜槽、遮挡物为头发槽，+Z 朝观察者。negativeX 和 positiveX 各自返回目标索引去重后的样本数及被前方三角形覆盖的数量。不考虑透明度、背面剔除或未选物体。intersects 表示三角形相接或相交。大面积检测可以传 coverage: false。连续检查要覆盖动作首尾，切换片段前预热并单独检查切换过程。

使用可选 UniVRM 适配器时，在编辑模式的独立实例调用 Vrm10SpringEdit.Anchor(instance, head, selectedRoots)。指定已有弹簧链的首关节，参考点必须位于它们上方。保留未选链与碰撞体。先检查作用范围，过多锚定会削弱头发惯性。另存变体、重启重播验证后再接受。

**局部脸部轮廓与短发分层**

下面是编辑器 C# 接口。使用独立场景实例，先从原始绑定姿态确认朝向、眼高、下巴和脸部半宽，选择皮肤所在子网格索引。头骨局部 +Y 向上、+Z 向前，距离以头骨绑定空间单位计。以下为示例输入。

```csharp
var surface = UnityCharacterSkin.MeasureFaceSurface(face, head, eyeY: .054f, halfWidth: .068f);
var contour = UnityCharacterSkin.FaceContourCopy(face, head, surface.slot,
    eyeY: .054f, chinY: surface.chinY, halfWidth: .068f,
    cheekInset: .005f, jawInset: .0045f, chinDrop: .002f);
var locks = UnityCharacterSkin.LayeredHairCopy(hair, head, span,
    stagger: .06f * span, sweep: -.06f * span, depth: .024f * span);
```

MeasureFaceSurface 要求独立面部蒙皮，使用中央前方最低点估计下巴，再按两颊与下巴覆盖确认唯一子网格。眼高和脸部半宽仍需调用方提供。已有下巴标注时可用 ResolveFaceSlot。脸颊、下颌内收为正，下巴向下为正。眼口分槽时，共享索引和其他槽的顶点被排除。单槽模型只能依靠空间衰减，不保证口型。保留表情增量与原着色法线，切换表情检查嘴角、眼睑及下颌明暗。需要保护五官宽高比时将 headRatio 的 widthFactor 设为 1。

发束按三角形连接和头部下方重合点分组，使用发尖决定错层、偏转和深度。只适用于发片分离的竖直短发，连成整片、平顶、发髻或发饰应另行处理。两个返回值均为调用方拥有的新网格，按下文的副本流程处理。不得修改原 VRM。

发底偏色时，用角色 analyze 检查所有渲染器，尤其是身体上的发底材质。对具有 _ShadeColor 的材质，可在原有 tint 请求中额外指定 shadeColor（#RRGGBB）。不提供该字段时保留阴影原色。颜色受贴图、灯光及着色器影响，应单独复查两侧和后颈。

**露出颈部与修短侧鬓**

角色 preview 的 edits 可先添加 `{"kind":"neckLift","meters":0.03}`，再用 headRatio 与 widthFactor。需要 Neck 和 Head 骨骼。位移为根向上方向的世界单位，限 -0.02 至 0.05，且不得超过当前颈段的 75%。检查后颈肤色、领口与动作接管。

Unity 编辑器 C# 中，先确认目标是独立短发蒙皮，头骨绑定空间 Y 向上、Z 向前，未合并脸、配饰或长发。以下示例按绑定空间的头高 span 缩放，所有尺寸为骨骼局部单位。

```csharp
var copy = UnityCharacterSkin.ShortHairCopy(hair, head, span,
    sideTrim: .292f*span, sideFlare: .084f*span, crownVolume: .056f*span,
    napeLength: .14f*span, fringeShift: new Vector3(.032f,.024f,.012f)*span,
    fringeVariation: .016f*span, budget: .36f*span);
```

返回的副本由调用方管理。只在隔离实例试用，丢弃时 DestroyImmediate，另存时先用 AssetDatabase.CreateAsset 持久化到新路径，再记录 Undo 和 Prefab 覆盖。保留原法线，无自动碰撞消解。需要自定义区域时使用 OffsetCopy。两个接口都不接受带 BlendShape 的网格，不能用于直接瘦脸。

**按参考图微调已有头部与发束**

先用 `{"mode":"character","action":"analyze","compact":true,"headBranches":true}` 读取 `analysis.headBranches`。每项包含唯一蒙皮路径、头部直接子骨链名和相对头骨的 `fromHead`（根旋转坐标系，米）。独占权重也可能属于头饰，请核对渲染器和预览。示例中的路径与骨链名须替换为分析结果。

```json
{"mode":"character","action":"preview","edits":[
  {"kind":"hairOffset","renderer":"Style/Fringe","chain":"Lock","x":0,"y":0.009,"z":0.002},
  {"kind":"headRatio","landmarks":[[7,127,871],[8,127,871]],"widthFactor":1.03}
]}
```

每条链偏移长度上限 0.03 米。最后一项拟合头身比，提供 heads 或两至三组从图顶向下量的 [发顶,下巴,鞋底] 像素坐标。下巴不可见时跳过该图。widthFactor 为头骨统一缩放后再乘的局部 X 系数，范围 0.9–1.1。先移动发束再缩放头部会连带影响最终位移。

编辑器 C# 端可对同向正、侧、背全身截图逐一调用 CharacterSilhouette.CrownProfile，传 GetPixels32 及鞋底至发顶的裁剪框，横向留纯色空白。按相同视图顺序将三组宽度数组传给 CrownErrorDelta 和 ChooseCrown。默认不接受任一视角误差上升，返回 -1 时保留原状。上部轮廓包含头饰，不衡量刘海遮眼、表情或动态碰撞。候选拍摄和标点由调用方负责。

人物预览的 `edits` 还支持 `{"kind":"headRatio","heads":3.5}` 和 `{"kind":"wardrobe","name":"Width","weight":30}`。前者要求直立蒙皮角色有独立头骨，目标为 3–10 头身，须放在最后一步。头高包含发顶。若唯一的表情网格同时有双眼和头部实际蒙皮权重，则按该网格上头骨或下颌主导的下缘定位下巴（`changes[].chinSource=face`），避免长发发梢拉低下缘。无此证据时以整个头骨子树的包络估计（`envelope`），这时长发、帽饰等可能影响比例。多个候选会拒绝自动调整。后者同步 2–64 个已有同名 BlendShape，权重必须在各自的有效范围内，不会自动创建衣物形变通道。

## 直接从 FBX 开始

在 Project 窗口选中 FBX，或在场景中选中静态模型根对象。调用 `scenereplay_agent` 时，取下列一行作为 `json` 参数的字符串内容。命令行对应 `scene-agent`。

```json
{"mode":"analyze","review":true}
```

分析会临时重建、读取结果、撤销并恢复选择。已有参数模型直接读取。检查 `accepted`，重建的四视图最低轮廓 IoU 小于 0.93 时会拒绝结果。临时编辑使用 Unity Undo，可能清空已有的重做记录。启用 `review` 时，`review.imageBase64` 为四视图 PNG。

- `analysis.parts` 最多列出 128 个部件，`truncated` 标明是否截断。全量统计可用 `editableMeshTriangles / meshTriangles` 查看当前输出网格的参数化占比。
- 先查部件的 `id`、`role` 和 `type`。旋转体的 `firstPoint.x` 为首个轮廓点半径，`exampleCoordinate` 给出参数路径。保留的原始几何标为 `original`。
- `proposedLinks` 和 `linkExamples` 用于审阅建议。重复参数的推断会检查跨父节点的轴向、几何定义和角色。推断失败时查看 `inferenceUnavailable`。

只要混合副本时使用 `{"mode":"reconstruct"}`。若目标已明确，可直接在选中的原始 FBX 上调用以下操作，保留源文件。

```json
{"mode":"edit","instruction":"把椅子加宽15%，把靠背宽度设为椅面的90%，再把靠背加高15%","minSilhouetteIoU":0.5,"review":true}
```

`edit` 对每个可用的锚点和间距策略分别试算、撤销，检查质量与轮廓，再执行得分最高的合格方案。最低视图 IoU、平均 IoU、归一化质量分分别占 45%、45%、10%。装配位移超限时可尝试分步调整。检查 `attempts` 中的拒绝原因和 `selected`。仅当 `accepted` 与 `applied` 同为真时才把编辑视为完成。成功后用 `after.parts` 或 geometry 回读，可一次撤销。已有参数模型直接在场景上修改。命令行也可用 `scene-search` 单独调用方案搜索。

## 试改、回读与撤销

使用 `mode=preview` 或 `mode=apply` 时，可分别传入顶层布尔参数 `compact: true`。精简响应保留变化项、验收结果、失败诊断和请求的截图，省略全量 analysis 与 after。需要完整清单时使用默认响应。此选项不进入配方，不会续期票据。

对选中的合并椅子 FBX，先向 `scenereplay_agent` 发送一条完整预览。下面均为参数 `json` 的字符串内容。

```json
{"mode":"preview","instruction":"把椅子加宽15%，把靠背宽度设为椅面的90%，再把靠背加高15%","checks":[{"role":"furniture.seat","axis":"x","length":0.598},{"role":"furniture.back","axis":"x","length":0.5382}],"review":true}
```

`preview` 实际执行后撤回，保留四视图和 `changes` 摘要。摘要比较部件中心、包围盒和公开参数，最多 128 个部件，详细目标还应查看 `route`、`steps` 和 `validation`。确认结果后，向同一个 agent 传入 `{"mode":"apply","ticket":"上一步返回的 ticket"}`。仅最新预览有效，票据使用一次。切换目标、变更网格或材质、重导入源资产后要重新预览。应用时重算并重新验收。

每次可声明 1 至 16 个检查项。通过唯一 `role` 或 `nodeId` 指定目标。长度为世界轴包围盒尺寸，`tolerance` 默认 0.0001。形如 `{"nodeId":"m0.r2","preserve":true}` 的检查保护重建后该子树的变换、网格和材质。任一项失败则整次修改回滚。

成功修改可返回 `focus` 与 `context`。保留编辑结果的选区并发送 `{"mode":"edit","context":"上次返回的 context","instruction":"再把它加高5%"}`。英文可用 `make it taller 5%`。只记住当前编辑器内最近一次成功修改的目标，切换目标、部件被替换或姿态改变后应重新明确指定。不会记录聊天内容。

## 工业部件与故障诊断

对原生层级或 FBX 首次执行 `latheRadius` 时，自动重建若得到多个网格，即使只有一个可编辑旋转件，也会返回 `shape.goal.ambiguous`。请读取分析结果，确认该部件实际覆盖的区域，再提供 `goal.nodeId`。只有意图明确是按三角面数选择最大的可编辑候选时才使用 `select: "largest"`。

- 默认分析的 `diagnostics.counts` 按原因统计保留区域，`examples` 最多 32 个。每个例子返回证据、可用节点和下一步建议。多材质和带顶点色的轮廓模型须先验证顶点对应关系。
- `{"mode":"analyze","mechanical":true}` 专用于原始轮廓分析，临时保留网格。查看 `features` 中的贯穿圆孔、等距倒角和相切 90 度圆角，仅支持能验证双端面的封闭直挤出件。`assembly.constraints` 提供轴孔配合证据与试探行程。真实机械限位需要设计数据。
- `{"mode":"edit","goal":{"kind":"throughHole","factor":1.1}}` 将唯一孔半径放大 10%。也可指定 `fillet` 或 `chamfer`。这些目标保留源轮廓，用原三角形和 UV 编辑。因子范围为 0.5 至 1.5，不能等于 1。多目标默认拒绝。指定 `nodeId` 可缩小范围，`select:"largest"` 按测得尺寸取最大值。
- `{"mode":"edit","goal":{"kind":"firstRadius","factor":0.99,"select":"largest"}}` 从可编辑旋转体中按三角形数选择最大者，将第一个轮廓点的半径缩小 1%。首点必须为正，平局按节点 ID 排序。完成后 `route` 返回工具选择、匹配数和实际回读结果。
- `{"mode":"preview","goal":{"kind":"latheRadius","factor":0.86}}` 同时缩小旋转体所有轮廓半径，保持各截面高度。适用于含极点、端盖及密集源采样的已恢复轮廓。
- `{"mode":"preview","goal":{"kind":"tubeRadius","factor":0.9,"select":"largest"}}` 同比缩放实测弯管的二维控制截面，保持中心路径。仅匹配 `binding: "sweepSamples"`，任意扫掠轮廓不能假定有圆形截面。
- 分析结果中的 `binding` 区分逐点映射 `indexed`、旋转采样 `radialSamples` 和曲管采样 `sweepSamples`。`radius` 是局部控制轮廓的最大半径，`pathPoints` 是路径点数。两个整段调径目标均支持 `nodeId`，多候选时须指定节点或 `select:"largest"`，后者按三角形数选择。系统逐点回读，质量验收失败时在 `attempts` 返回退化项和视图分数并回滚。确认预览后用 `{"mode":"apply","ticket":"…"}` 应用。
- `repeats` 列出等距直线阵列和等角圆周阵列的驱动建议。检查 `graph.links` 后再通过 graph 和 apply 安装。命令行也提供 `scene-repeat-parts`、`scene-mechanical-assembly`、`scene-features` 和 `scene-feature`。task 的 `feature` 动作接收检查所得 `focus`、`id` 与网格局部单位绝对值 `value`。

## 批次与配方

预览或编辑成功时，`recipe` 仅保存版本、目标和验收要求。跨模型复用时优先用语义角色。显式 ID 只适合 ID 对应关系已确认的模型。在别的模型上用 `{"mode":"preview","recipe":{"version":1,"instruction":"把靠背加高10%"}}` 重新试算。

在 Unity 中多选 1 至 16 个互不包含的静态模型根对象，先做试运行。下例中的 `commit` 和 `atomic` 默认为 false。

```json
{"mode":"batch","recipe":{"version":1,"instruction":"把靠背加高10%"},"commit":false,"atomic":true}
```

`commit:true` 才写入。逐件检查 `items`，`passed` 表示通过验收的件数，`committed` 表示实际保留的件数。默认保留通过的模型，失败件独立回滚。`atomic:true` 在任何一件失败时撤销整批。成功写入后可用一次 Unity Undo 撤销整批。

## 组合建模

先给 plan 传入 instruction 查看步骤，再将同一指令交给 model。命令行对应 scene-intent 和 scene-model。一次最多六个操作，按顺序求值。

- 把椅子加宽20%，保持腿部比例，再把靠背加高10%
- make the chair 20% wider and then set the backrest height to 42cm
- 将墙体高度设为3米，然后把立柱加宽50毫米
- 把靠背宽度设为椅面的90%，再把靠背与椅面左对齐
- auto link then set #left.cup:/profile/1/x to 0.45
- #m0.r0 wider 5% 或 @building.wall taller 10%
- 已有参数节点可以用 set #a:topWidth to 0.9，自动传播已安装的参数图。

在生成模型中，使用「自动关联，然后将#a的topWidth设为0.94」或「auto link then set #a:topWidth to 0.94」可在一次事务中生成依赖并改参。先调用 plan 检查 graph 与 evidence。只引入指定驱动参数能到达的新规则，保留原有链接，跳过整数拓扑控制项。没有新规则时使用普通参数指令。自动关联限定为参数编辑，执行失败或撤销时一并恢复依赖图。

选择已绑定的原生静态模型时创建混合副本。# 后为生成模型节点 ID，@ 后为唯一角色。要求单个可见叶部件的尺寸轴与世界轴对齐。中文和英文使用限定句式，支持宽、高、深的相对百分比、长度增减和目标长度。长度单位为米、厘米或毫米，假设 1 Unity 单位等于 1 米。每次尺寸调整最多 50%。整椅加宽同步调整靠背，通过接触约束移动椅腿，整椅加高需要指定部件。

计划会先尝试固定目标部件。高度变化导致支撑问题时改用底部锚点，装配位移超限时可拆为两步。每轮都从原状态开始，最差视图轮廓 IoU 至少为 0.5，且不可新增质量问题。结果的 attempts 记录原因。无法达成时回滚整个请求，成功后一次撤销。

infer 的 constraints 列出世界包围盒接触方程，接触两侧的尺寸和中心参与求解。匹配的四棱台端面可生成带缩放系数的 graph 规则，支持轴向交换。graph 只接收参数规则。task 可用 stitch 步骤对齐原始开放边界和固定网格的对应边，参数为 anchor、moving、maxGap 和可选 smoothNormals。命令行 scene-stitch 只生成票据。scene-curvature 可按曲率变化检查表面。

对单网格 FBX 可在 bind 之后、hybrid 之前调用 infer。merged.parts 包含局部尺寸、角色与镜像 ID。merged.supportRules 根据唯一支撑面估计腿部位置，沿指定轴的相对中心偏移等于 scale × 面板尺寸 + offset。接触存在歧义时跳过。此处使用区域 ID，不能直接充当重建后的几何参数名。

infer 对显式数值参数提出同值关联，已有链接保留。审阅后把 graph 对象序列化给 graph 工具，再用 apply 安装。assembly 中的数字 align 表示沿某轴的中心偏移与两部件半尺寸差的比值，范围为 [-1,1]。命令行可用 scene-infer、scene-compare、scene-segments、scene-seam。seam 接收 anchor、moving 和可选 maxGap，以三角面接触验证小间隙平移。

## 原始网格和装配运动

task 还支持 `deform`、`patch-fit` 和 `joint` 步骤。对带孔的开放静态表面，可通过 `scene-field` 查看局部坐标系，用 `scene-deform` 预览弯曲、扭转或渐缩，用 `scene-patch-fit` 对局部连通区域拟合二次曲面。编辑沿用原有拓扑。`scene-joint` 在参考对象坐标系内预览限位转动或滑动。行程按 2 至 36 个位置采样检查碰撞，采样间仍可能漏检。

部分相邻环顶点数不同的开放旋转体需要混合副本保存原始三角形和表面数据。使用 `python tools/benchmark_fbx.py --editor <Unity.exe>` 测试本机样本，或重复传入 `--fbx <模型路径>` 测自有静态 FBX。按组汇总的 `coverage` 以源三角形数加权。`probeTriangles` 统计实际改参并撤销验证的源三角形，覆盖旋转体、挤出、扫掠、截面笼和四棱台。仅能通过变换调整的基础体不计入实改覆盖。

## 依赖传播示例

假设三个四棱台的源 ID 依次为 a、b、c。调用 graph 时把以下内容编码成一个 JSON 字符串，放在参数 `json` 里。geometry 和 task 采用相同的传参方式。

```json
{"links":[
  {"from":"b/topWidth","to":"c/topDepth","offset":0.1},
  {"from":"a/topWidth","to":"b/topWidth","scale":0.5}
]}
```

核对预览，调用 apply 并传入返回的 ticket 字符串。接着用 geometry 预览以下修改。

```json
{"edits":[{"nodeId":"a","parameters":{"topWidth":1.2}}]}
```

应得到三条修改。应用后，b 的 topWidth 为 0.6，c 的 topDepth 为 0.7。geometry 传入 `{"nodeId":"c"}` 即可回读。手动修改被驱动参数、重复驱动、生成循环或超出参数范围都会报错。安装空的 links 数组可解除关系。保存 Unity 场景来保留依赖，几何历史恢复和整模重新生成前需要先解除。

多源依赖可用 terms 代替 from 和 scale，例如 \`{"terms":{"a/topWidth":0.5,"b/topWidth":0.5},"to":"c/topDepth"}\`。一个目标只允许一个计算规则，最多可组合 16 个输入。

## 完整验收

测试环境使用 Unity 2022.3.62f3、随编辑器安装的 HDRP 和 Shader Graph 示例，以及仓库锁定的 Coplay Unity MCP 10.1.0。需要 Unity 编辑器许可和 Python 3.10 或更新版本。用 Coplay Server 的虚拟环境执行，也可以用 `--mcp-python` 指定其解释器。

```text
python tools/verify_modeling.py --editor <Unity.exe> --provider <MCPForUnity目录> --server <mcp-for-unity可执行文件> --mcp-python <Coplay环境的python>
```

命令依次运行仓库检查、Python 测试、真实 MCP、FBX 基准、全量 EditMode 和跨编辑器会话导出测试。默认清理临时工程。调试时可用 `--results <新目录>` 保留 MCP 隔离工程、截图和 EditMode 日志。验证范围包括静态模型、指定骨骼角色及编辑器内保存和重载。例子中的尺寸来自仓库测试椅子，换模型后应重新量取。

基准逐件检查四视图重建轮廓，最低 IoU 为 0.999。工业组的实改覆盖率门槛为 77%。`tools/verify_modeling.py` 为 19 件通过实改的样本另设最低覆盖率，并要求这些模型中的已拟合区域全部通过实改。用自己的静态资产验证时，可给 `tools/benchmark_fbx.py` 传入 `--fbx`、`--min-probe-coverage`、`--min-asset-probe NAME.fbx=0.6` 和 `--max-unverified-regions NAME.fbx=0`。最后一项限制已拟合但未验证的区域数，不能代替最低覆盖率。

### 本地静态 FBX 基准

Unity 2022.3.62f3 编辑器内置样本加两件仓库对照模型。每个区域分别预览、改参、回读和撤销，检查实际顶点位移、三角形方向与面积、索引、8 组 UV、颜色、材质槽及变换。撤销后还核对原网格、法线、切线和参数。实改件数表示至少有一个区域通过。覆盖率按通过区域的源三角形数加权。输出网格中实际移动的三角形另计为 `movedOutputTriangles`，不能用拟合次数或重建轮廓代替。

`--check-semantics` 对照 Project 中的原始 FBX 与独立实例的混合重建，核对每个区域的 ID、重建方式、目标节点及总面数。21 件资产共 205 个区域，125 个进入参数化重建，80 个保留原始几何。149 个区域给出有依据的角色或形状标签，56 个保持未知。没有人工标注的真值集，不能据此计算识别准确率。实改基准只计算有专门变形检验的 119 个区域。

| 分组 | 实改件数 | 当前通过区域的源三角形 | P12 | P13 | P33 | P41 |
| --- | --- | --- | --- | --- | --- | --- |
| 工业与建筑 | 6 / 6 | 27,084 / 35,044 | 27.36% | 61.04% | 72.10% | 77.29% |
| 展示硬件 | 8 / 8 | 1,352 / 1,552 | 19.33% | 87.11% | 87.11% | 87.11% |
| 材质球 | 3 / 3 | 20,960 / 57,990 | 0% | 36.14% | 36.14% | 36.14% |
| 石块和茶壶 | 1 / 2 | 7,968 / 24,216 | 0% | 18.83% | 32.90% | 32.90% |
| 仓库对照样本 | 1 / 2 | 308 / 764 | 40.31% | 40.31% | 40.31% | 40.31% |

21 件的重建四视图最低 IoU 均为 1.0，共验证 119 次局部改参与撤销（P33 为 116 次）。工业组单件覆盖率中位数从 76.32% 升至 82.93%。这些结果限于上述导入版本和静态几何。仓库椅子的尺寸编辑通过 MCP 独立验证，未纳入轮廓实改。石块保留原始网格。

| 工业样本 | 通过区域的源三角形 | 覆盖率 |
| --- | --- | --- |
| platform_Turntable | 2,312 / 2,616 | 88.38% |
| CeilingLamp_Lamp_01 | 8,640 / 8,640 | 100% |
| ConstructionLight_Low | 1,104 / 1,954 | 56.50% |
| ConstructionLight | 8,100 / 13,322 | 60.80% |
| SamplesSpotlightModel | 5,416 / 6,990 | 77.48% |
| m_PillarsBLD_pillarRND_01 | 1,512 / 1,522 | 99.34% |

新增的周期性凸纹识别要求对应扇区的顶点和三角面一致。保留各采样点相对外径的比例后，施工灯和聚光灯分别新增 892 和 924 个通过实改的源三角面。截面笼还保留原始顶点与控制点之间的微小差值，以免极薄三角面因舍入翻转。

茶壶可改参数的区域覆盖 7,968 / 9,120 个源三角面，其中倾斜椭圆截面把手新增 1,152 面。对这类非圆弯管，基准沿路径平行传输截面横轴，逐顶点验证实际偏移。

转台和聚光灯使用原始采样与端盖映射。施工灯的弯把手从环带恢复中心路径，在随路径旋转的截面内保留扁平端部。偏心支杆和带台阶的型材分别检验环间对应及截面笼，材质球可按有序双极点轮廓恢复。缺面、分支或对应不可靠的区域继续保留原始几何。调径不能更换控制点数量。实测弯管首段切线跨越参考轴切换阈值时会拒绝编辑，避免接缝突然旋转。

默认人物回归使用两根骨骼、两个三角面和一个 `Smile` 通道的最小蒙皮样本。新编辑器进程会重新打开原 Prefab 和变体，检查蒙皮、头部姿势、头身比和表情。追加 `--character-fbx <文件>` 可在 MCP 测试中验证外部 FBX 的四肢比例、镜像姿势和表情。外部夹具须采用米制 T 姿态，有完整的必需骨骼链（`analysis.rig.complete` 为 `true`）、唯一的 `Smile` 通道（0–100）和常规成人尺寸，以匹配预设操作和 0.9 的位移上限。包内不附带该 FBX 文件。

### 真实任务与独立脚本对照

从仓库根目录运行 `python tools/benchmark_fbx.py --editor <Unity.exe> --radius-tasks <清单路径>`。每行填写不带扩展名的 FBX 文件名和局部轴 x、y 或 z，反例用 reject 或 pair（将同一件资产实例化两次）。FBX 放在清单旁。临时工程只复制指定几何，脚本不会在源目录写入。可使用环境变量 `SR_SHOTS` 指定已有的空截图目录。

两组统一试改、撤销、复放和回读。控制台输出逐项 `RADIUS_RESULT` 和汇总 `RADIUS_SUMMARY`。未知范围、导入不支持或错误不能算作成功。若任一组出现误改或错误，进程返回非零状态。查看[固定清单、实测和适用边界](../../ROADMAP.md#task-evidence)。

### 独立工业资产回归

测试使用 [Kenney Factory Kit 3.0](https://kenney.nl/assets/factory-kit) 的全部 143 件静态 FBX。下载并解压后可执行下列命令。仓库不包含模型。目录参数只读取该层级，额外运行的仓库夹具单独统计。

```text
python tools/benchmark_fbx.py --editor <Unity.exe> --fbx-dir "<解压目录>/Models/FBX format" --expect-assets 143 --check-semantics --check-spans --min-iou 0.999 --min-probe-coverage 0.215
```

- 143 件均通过原始区域与重建去向核对，最差四视图 IoU 为 0.999677。薄板两侧投影都为空时改用相同视野的斜视图补测。单侧为空仍会判为不匹配。
- 79 件通过轮廓参数的实改与撤销。按源三角面加权为 6,716 / 31,113（21.59%）。零面积的 121 个三角面独立保留在分母内。
- `--check-spans` 另将识别到的直段拉长 35%，核对顶点、材质通道和撤销。40 件通过，共 48 次，和轮廓实改取并集后覆盖 93 件。两者分别计数，直段操作不计入轮廓参数覆盖率。
- 这批低多边形游戏资产已用于分析失败样本。数据可作回归基准，不能据此估算未见过的生产级 CAD 或扫描件的成功率。

## 单独验证 MCP

使用与仓库锁文件一致的 Coplay 源码。在 Server 目录运行 `uv sync --frozen --no-dev`，再用该虚拟环境的 Python 从 AssetContinuum 根目录执行以下命令。project 必须为新的临时目录，测试会保留日志。

```text
python tools/test_mcp.py --editor <Unity.exe> --provider <MCPForUnity目录> --server <mcp-for-unity可执行文件> --project <临时工程路径>
```

测试逐一调用 21 个原生工具，保存并重新打开场景后验证参数传播和目标优化，再绑定混合 FBX 台灯，检查重建选择、支架厚度修改与部件接触。临时工程中的 result.json 和 review.png 记录联动测试，lamp.json 和 lamp.png 记录台灯测试。椅子测试从选中 FBX 预览组合编辑，验收尺寸后应用票据，再用上次修改的部件做跟进编辑。多选椅子和台灯复用配方，台灯因缺少椅面被拒绝。测试先验证整批回滚，再允许部分成功，从场景实际回读椅面和靠背尺寸。对比源资产、原有场景根对象和当前选择，最后调用一次 Unity Undo 检查还原。

安装了 HDRP 吊灯与 Shader Graph 转台样本的编辑器可在上述命令末尾添加 `--equipment`。测试将吊灯最大开放旋转体的首点半径缩小 1%，并对转台执行整段半径缩小 14% 的预览与应用。通过 geometry 逐点回读转台半径和高度，检查预览无副作用、实际结果与预览一致。源资产仅复制到隔离工程，未随仓库分发。

### 合并网格的自然语言指令

`scene-plan` 的移动方向按 Unity 世界轴解释，1 米对应 1 个世界单位。比如 `move r1 up 5cm` 产生世界 Y 轴正向 0.05 的位移。返回的 `edit.translate` 已转换为网格局部向量，直接复用时不要再转换。底层顶点编辑仍用局部坐标。加宽、加高、加深按世界 X、Y、Z 轴映射。目标轴与网格斜交或存在干扰该轴的剪切时拒绝预览，请确认方向后改用显式局部缩放。

无法唯一定位时，原生 MCP 与菜单自动化错误结果中的 `data.regionSelection` 含 `target`、`matches`、`total` 和最多八个区域的世界中心、世界尺寸与三角形数。`shape.region.unresolved` 时列表仅按三角形数提供检查入口，不能当成语义命中。`shape.region.ambiguous` 时仅列出匹配项。重新读取 `scene-regions` 并确认区域后再生成预览，导入内容变化时不沿用旧编号。

Coplay MCP 调用 `scenereplay_regions` 无参数即可读取区域，指定 `instruction` 如 `move <guardedId> up 5cm` 则只做预览，确认后用 `scenereplay_apply` 提交票据。运行 `scene-regions --guarded` 可一次读取全部区域的 `worldCenter`、`worldSize` 和 `guardedId`。菜单请求使用 `"guarded": true`，C# 可调用 `UnityModelPlanner.InspectGuarded(root, focus)`。默认区域报告格式保持不变。需要跨会话引用时，使用预览或诊断候选返回的 `guardedId`，按 `move r1@<32位网格签名>@<32位实例签名> up 5cm` 的形式插入完整值。它绑定的是预览前的网格内容。保存了改变几何的编辑后须重新检查并取得新签名。裸 `r1` 仍按当前扫描解释，不提供历史保护。新编号还绑定具体 MeshFilter。已保存的实例使用 Unity 全局 ID，未保存的实例仅在当前会话有效，保存后需重新获取。旧版单签名仅验证网格，无法区分多个实例。多步任务先查看 `taskBinding`。`instantiate` 表示需先选择场景实例，`bind` 表示需对选中实例执行 `scenereplay_bind` 后再检查，`present` 只确认存在绑定组件，不保证全部子对象已绑定。单步区域预览无需写入绑定。在单次 `scenereplay_task` 里，若每一步均为带双签名编号的 `instruction`，可统一使用任务开始前同一次检查的编号。每步重新核对实例和区域的顶点、三角面归属。分区合并、拆分或签名不匹配会回滚整批。混合任务不享受此规则。遇到 `shape.region.instance` 或 `shape.region.stale` 不要删除签名后自动重试。
