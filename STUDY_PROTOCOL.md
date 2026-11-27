# 实验流程手册 (Session Protocol)

Lego AR 拼搭 user study 的可执行 run-sheet。配合已实现的数字日志系统(`server/study_cli.py` + Unity `StudyLog`)。
设计背景见 memory `experiment_design_rq1_rq2`;日志系统见 `study_logging_plan`。

> **术语**:错误编码用 **GATM**(General Assembly Task Model,Funk 2015 / Blattgerste 2017),分
> `Error_locate`(拿错件)/ `Error_locate_pos`(放错位)+ 自定义 wrong-orientation 子类 + Tang 2003
> cumulative-vs-independent。

三组条件:`paper`(纸质说明书)/ `vr_baseline`(纯文本,无动画)/ `vr_treatment`(文本+视觉飞入)。
`study_cli` 的 condition 参数**必须**用这三个 id;`vr_*` 会触发 kiosk 锁定 + 自动 baseline/treatment 强制。

---

## 0. 四个"人工仪器"归属一览(本次新增)

| 仪器 | 什么时候 | 三组都要? | 数据用途 |
|---|---|---|---|
| **人口学 + 先验经验问卷** | 知情同意后、第一次拼搭前(一次) | ✅ | LMM 协变量;组间基线平衡 |
| **SSQ(晕动症)前测** | 任何 VR 曝光前 | ✅(paper 组也测,保可比) | 变化分 = 后测−前测 |
| **全程录像** | 整个 session,每次 build 开始打同步标记 | ✅ **paper 组的唯一 DV 来源** | 进度/错误 ground truth、自我纠正、cumulative 错误 |
| **SSQ 后测** | 最后一次拼搭结束后 | ✅ | 变化分 |
| **事后 GATM 错误编码** | session 后,双人独立看录像+末态照片 | ✅ | 错误 DV |
| **事后 VLM verify 判决标注** | session 后,看 `verify/<eid>_crop.jpg`+录像 | 仅 VR 两组(paper 无 verify) | verify 准确率;误导参与者的效度威胁 |

> 关键原则:**录像是主仪器,不是备份**。paper 组没有任何数字日志,进度和错误只能从录像/照片提取;
> VR 两组因为有 auto-advance,"每步拼装时间"也只有录像是有效的(导航时间戳量的是"看指令",不是"拼装")。

---

## 1. 器材准备(每个工位)

**录像机位(所有三组统一,含 paper)**
- 主机位:**俯拍**,画面必须同时看到 ①参与者双手 ②零件盒/托盘内部 ③拼搭区
  (Blattgerste 用头顶偏左的 360;GATM 的 `t_pick` / wrong-bin 编码依赖看得见盒内)。
- 副机位(可选):参与者正面半身,记录求助、表情、think-aloud。
- **物理零件盒布局固定并拍照**留档(布局差异会污染 locate time);每工位每组一致。

**VR 组额外**:Quest 3 + 手柄(电量记录)、ArUco baseplate、server PC。
**paper 组**:打印的说明书(**版本号留档**),与 app 步骤的映射表(easy 19 步 / hard 79 步 / 146 nav-stop ↔ 纸质页,冻结存档)。

**同步**:每次 build 开始时 RA 做一个**可见+可听的同步标记**(拍手/场记板),并在 run-sheet 上把该标记的
**录像 timecode** 对齐到日志里 `session/start` 或该 build 首个 `nav/position` 的服务器时间戳。
(Unity 端已有 `/health` 时钟握手记录 offset;录像↔日志靠这个 clap 对齐。)

---

## 2. Session Run-Sheet(单场 ~2h20)

> 参与者匿名码 `P##` 贯穿所有:问卷、录像文件名、`study_cli start` 的 participant 参数。
> 同意书↔匿名码的对照表**单独加密保管**,不进任何日志。

### A. 入场与基线(~20 min) — 录像已开始
1. 知情同意书签署。**开启两路录像**(先开录再开始任何任务)。
2. **人口学 + 先验经验问卷**(纸质/平板):年龄、性别、乐高经验、VR/AR 经验、游戏时长、视力矫正、利手。
   → 存 `P##_demographics`。
3. **SSQ 前测**(在戴头显之前)。→ 存 `P##_ssq_pre`。paper 组同样做。
4. 标准化指导语(**所有组逐字一致**,写进 procedure):
   > "第一优先是不要出错,第二优先是快;在 20 分钟内尽量把模型拼对、拼多。"
   (注:文献标准是"no errors first, then fast";与"尽量多拼"的固定时长设计有张力,措辞已定死,勿改。)
5. 训练/熟悉阶段(VR 组:导航/verify/面板演示一遍;paper 组:翻页规则)。训练也录像,run-sheet 标注。

### B. 拼搭 blocks(4 × 最多 20 min,按分配序列)
对**每一个** build 重复:
1. RA 摆好该 segment 的预制底座 + 砖料托盘;拍**起始态照片** `P##_b<k>_start.jpg`。
2. server 开一次会话(condition = 本 block 的分配条件):
   ```
   python server/study_cli.py start P## <condition> --segment <easy|S1|S2|S3> --sequence <seq-id> --task <easy|hard>
   ```
   `vr_*` 会自动锁 kiosk + 强制 baseline/treatment;`paper` 不锁(参与者本就不用 app)。
   > paper 组仍**开会话**:虽然没有 app 事件,`session/start` 会记录 condition/序列/provenance,并让录像有一个对齐锚点。
3. **同步标记**(拍手/场记板)→ 在 run-sheet 记录录像 timecode。
4. 启动 20 分钟计时(server 端 `session/timer_expiry` 会自动记一条,但**不自动结束**——以 RA 计时为准)。
5. 参与者拼搭。RA **实时错误/干预日志**(纸或平板):任何提示、硬件故障、跟踪丢失恢复、协议偏离,
   记时间戳 + 内容 + 实验员 id。→ 这些进 `P##_b<k>_r_notes`(事后与自动日志合并)。
6. 到点或提前完成:
   - 拍**末态照片**(多角度)`P##_b<k>_end_*.jpg`;若有错误,单独特写每处错误。
   - `python server/study_cli.py end --reason <completed|timeout|aborted>`(reason 决定 censoring 标志)。
   - 记录:是否完成 / 提前完成的精确时刻 / 超时时**最后拼对到第几步**。
7. **问卷 battery**(每个 build 后):NASA-TLX + SUS-UEQ + confidence。→ 存 `P##_b<k>_tlx` 等。
8. block 间**休息**,run-sheet 记休息起止(疲劳/carryover 检查)。

### C. 收尾(~15 min)
1. **SSQ 后测**(最后一次 VR 拼搭之后)。→ `P##_ssq_post`。paper 组同样做。
2. 最终**二选一偏好** forced-choice + 半结构化**访谈**(录音,需同意)。
3. **停止录像**;确认两路视频文件落盘。
4. **adb pull** Unity 本地日志兜底:`Android/data/<pkg>/files/StudyLogs/` → `P##/unity_logs/`。
5. server 会话目录 `server/study_logs/<stamp>_P##_<sid8>/` 归档到 `P##/`。

---

## 3. 三组差异速查

| 步骤 | paper | vr_baseline | vr_treatment |
|---|---|---|---|
| 头显/手柄 | 无 | 有 | 有 |
| app 数字日志 | 无(仅 session 锚点) | 有 | 有 |
| kiosk 锁定 | 不适用 | ✅ 自动 baseline ON | ✅ 自动 treatment(baseline OFF) |
| verify 可用 | 无 | 按条件定义(见下) | 按条件定义(见下) |
| 录像 | ✅ **唯一 DV** | ✅ | ✅ |
| SSQ 前/后、人口学 | ✅ | ✅ | ✅ |

> **verify/chat 特性对等**:必须在 condition 定义里写死"baseline 组是否允许 verify/chat"。若允许,它是不受控的
> mediator,其使用频次 + per-call ground-truth 必须记(已自动记);若禁用,禁用本身写进 condition 定义。
> 建议冻结前用 config 明确并记进 `session/start` 的 provenance。

> **条件描述口径(方法章 + 问卷 + 图注统一,2026-07-16 定)**:`vr_treatment` 与 `vr_baseline` **都在头显里、
> 都有文字步骤说明 + 静态 3D 画面(模型 / 零件预览托盘 / 高亮)**;两组**唯一差异 = 动画演示(fly-in,逐块零件
> 飞入到位)的有无**(treatment 有 / baseline 无)。**禁止把 baseline 写成"纯文字 / text-only"**——它有大量 3D
> 视觉,只是没动画;那样写会低估 baseline 信息量、夸大操纵强度。统一措辞用"有动画演示 vs 无动画"。据此改了
> Form E 偏好题 E1(SurveyMars=Segments with/without animation;问卷星=有动画演示的段落/没有动画的段落/无偏好)。
> 见 memory `baseline_condition_behaviors`。

---

## 4. 事后编码 SOP(session 之后,离线)

### 4.1 GATM 错误编码 + 进度评分(所有三组)
输入:录像(俯拍) + 末态照片 + 起始态照片 + 步骤映射表。
- **进度 DV** = 录像核验过的**拼对步数**(不是 app 里"advance 过"的步数;两者要能区分)。带 censoring 标志。
- **错误分类**(每处一个):
  - `Error_locate`:手明确伸进错误的零件盒 / 拿错件。
  - `Error_locate_pos`:件放到错误位置并松手。
  - `wrong_orientation`(自定义子类):stud 位置对但 footprint 转了 —— 本系统已知弱点,单列。
  - 每处再标 `cumulative`(由前一步错误导致)vs `independent`(Tang 2003)。
  - `self_corrected`:拼错后自己改对(**只有录像能抓**,末态照片抓不到)。
- **计数规则**:按步归一化(per-step);低基率时另报 error rate per placement。
- **双人独立编码 → 分歧看录像达成共识**(Funk 的领域惯例;报 Cohen's kappa 属超出惯例,可选)。
- 输出每个 build 一行:`P##, block, condition, task, segment, steps_correct, censored, n_locate, n_locate_pos, n_orientation, n_cumulative, n_selfcorrected`。

### 4.2 VLM verify 判决 ground-truth 标注(仅 VR 两组)
输入:server 会话目录里每次 verify 的 `verify/<eid>_crop.jpg`(VLM 实际看到的图) + `verify/call` 事件
(含 raw reply、parsed verdict、confidence、step)+ 同时刻录像。
- 对每条 `verify/call`,人工判断该步**真实**是否拼对,与 VLM 的 `is_complete` 判决对比,标:
  `true_positive / false_positive(误说对)/ true_negative / false_negative(误说错)`。
- 汇总每 condition 的 verify **准确率 / 误收率(false-accept)/ 误拒率(false-reject)**。
- 意义:verify 已知准确率差(历史 0–33%),错误判决会误导参与者 → 既是效度威胁,也是可报告指标。
- 输出:`P##, eid, step, vlm_is_complete, human_truth, category`。

### 4.3 AI 主观题缺失数据处理(verify 自愿导致 —— 冻结规则)
背景:**verify(AI 核验)是自愿动作**——参与者想核对才 aim→拍→verify,不是推进段落的必经步骤。
因此 VR 组的每段 AI 主观题 **B5 / B6**(问卷 Form B 里的两道 AI-verify 题),以及 end-of-study 的
**Jian 12 项信任量表(Form E)**,可能出现"给没体验过的东西打分"。处理规则(收数前冻结,写进预注册):

- **客观日志是最终真源,不靠自我报告。** 用 §4.2 同一份 server 会话目录里的 `verify/call` 事件计数:
  - 某段 `verify/call` 次数 **= 0** → 该段 **B5/B6 一律判缺失**(无论问卷里填了什么、无论填的是分数还是 N/A)。
  - 全场 `verify/call` 次数 **极少**(阈值收数前定死,建议 < 该段/全程一次有意义调用)→ 该参与者
    **Jian 复合分按缺失处理(listwise 排除)**,**不当作低信任计入**。
  - 输出并入编码表:每 build 一行加 `n_verify_calls`(=该段 verify 次数),供门控 B5/B6;
    Jian 门控用全场 `sum(n_verify_calls)`。
- **问卷侧只做 UX 兜底,不做判定。** Form B 首题(AI 段前)加了**门控题**("在刚完成的这一段中,您是否至少
  使用过一次 AI 核验?" 是/否),选"否(本段未使用)"经 **skip logic 直接跳到问卷末尾**(跳过 B5/B6);B5/B6 设为
  **非必答**(用过但某一项无法判断可留空)。门控题的"否"分支即"未使用"出口,故 B5/B6 量表本身不再单列 N/A 选项。
  这只是避免逼被试乱答;**是否缺失仍以客观日志为准**,不以问卷门控自报为准。
  (两平台均已上线:SurveyMars Form B=TKihQU0of、问卷星表B=373159871;门控题+B5/B6非必答+"否→结束"skip logic。)
- **N/A ≠ 低分。** 缺失(未使用 / 无法判断)与真实低分严格区分,分析时不混入。
- **MNAR + exploratory。** 不用 verify 的人是系统性偏的(更自信 / 首次觉得没用),B5/B6/Jian 是
  **"使用者条件样本"**,描述结果时须注明。B5/B6/Jian 本就是 **exploratory(CI-only)**,少量缺失
  不影响 RQ1/RQ2 的 confirmatory 结论(主操纵是 Set A 常开的视觉引导,不是自愿 verify)。设计背景见
  memory `experiment_design_rq1_rq2`。
- paper 组无 verify → Form C 已删 B5/B6、不发 Form E,不受此规则约束。

---

## 5. 数据归档与命名

每个参与者一个目录:
```
P##/
  consent_link.enc          # 匿名码↔身份,单独加密,勿进 repo
  P##_demographics.*
  P##_ssq_pre.*  P##_ssq_post.*
  P##_b1_tlx.* P##_b1_sus.* P##_b1_conf.*  (…b2 b3 b4)
  P##_preference.*  P##_interview.(audio|notes)
  P##_r_notes.*             # RA 实时错误/干预日志
  video/  cam_overhead.mp4  cam_face.mp4  sync_timecodes.csv
  photos/ P##_b*_start.jpg  P##_b*_end_*.jpg
  study_logs/               # server 会话目录(每 block 一个)
  unity_logs/               # adb pull 的本地 JSONL 兜底
  coding/  gatm_errors.csv  verify_groundtruth.csv   # 事后填
```

## 6. 冻结前检查清单(pilot 后)
- [ ] 2 个完整 pilot 走通全链路(adb-pull → server JSONL → 合并成 LMM 每行)
- [ ] 指导语措辞定死、三组一致
- [ ] 步骤映射表(paper↔app↔server)冻结
- [ ] verify/chat 特性对等在 condition 里写死
- [ ] B5/B6/Jian 缺失规则冻结(§4.3):verify 次数门控、N/A≠低分、Jian listwise 阈值定死;Form B 门控题+skip logic 上线
- [ ] 录像机位能看清手+盒内;起始零件布局固定并拍照
- [ ] 冻结 APK hash / server SHA / prompt / 日志 schema_version
- [ ] 双人编码手册 + 一份共同预编码校准
