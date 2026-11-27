const { Document, Packer, Paragraph, TextRun, HeadingLevel, AlignmentType, LevelFormat, convertMillimetersToTwip } = require('docx');
const fs = require('fs');

const numbering = {
  config: [
    {
      reference: 'bullets',
      levels: [{ level: 0, format: LevelFormat.BULLET, text: '•', alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 420, hanging: 210 } } } }],
    },
    ...['s0','s1','s2','s3','s4'].map(ref => ({
      reference: ref,
      levels: [{ level: 0, format: LevelFormat.DECIMAL, text: '%1.', alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 420, hanging: 300 } } } }],
    })),
  ],
};

const P = (text, opts = {}) => new Paragraph({
  children: [new TextRun({ text, bold: !!opts.bold, size: opts.size || 21 })],
  spacing: { after: opts.after ?? 80 },
  ...(opts.numbering ? { numbering: opts.numbering } : {}),
  ...(opts.indent ? { indent: opts.indent } : {}),
});
const H = (text, level) => new Paragraph({ text, heading: level, spacing: { before: 200, after: 100 } });
const num = (ref) => (text) => P(text, { numbering: { reference: ref, level: 0 } });
const bullet = (text) => P(text, { numbering: { reference: 'bullets', level: 0 } });

const s0 = num('s0'), s1 = num('s1'), s2 = num('s2'), s3 = num('s3');

const doc = new Document({
  numbering,
  styles: { default: { document: { run: { font: '微软雅黑', size: 21 } } } },
  sections: [{
    properties: { page: { margin: { top: convertMillimetersToTwip(18), bottom: convertMillimetersToTwip(18), left: convertMillimetersToTwip(20), right: convertMillimetersToTwip(20) } } },
    children: [
      new Paragraph({ children: [new TextRun({ text: '主试速查 Run-Sheet(简版)', bold: true, size: 32 })], alignment: AlignmentType.CENTER, spacing: { after: 120 } }),
      P('完整版见项目根目录 STUDY_PROTOCOL.md。本页只列"当场必须做对"的事。', { after: 40 }),
      P('设计:77243 单模型 within 2×2,每人 4 段(S1 官方步 1-20 / S2 21-34 / S3 35-60 / S4 88-106),每段条件 = T(vr_treatment,有动画演示)或 B(vr_baseline,无动画),按分配序列执行。', { after: 160 }),

      H('0. 开场前(每场约 15 分钟准备)', HeadingLevel.HEADING_2),
      s0('开 server:双击 start_server(会自动弹出 /monitor 仪表盘页,全程开着)。'),
      s0('头显开机、戴上确认画面正常;ArUco 底板摆好、位置全场不动。'),
      s0('摆好本段预制底座 + 零件托盘;开两路录像(俯拍必须同时看见双手、托盘内、拼搭区)。'),
      s0('手边备好:参与者编号 P##、本人分配序列(如 TTBB)、问卷二维码(SurveyMars 英 / 问卷星 中)。'),

      H('1. 入场(约 15 分钟)', HeadingLevel.HEADING_2),
      s1('知情同意签署 → 之后一切只用匿名码 P##(对照表单独保管,不进任何日志/文件名)。'),
      s1('填 Form A(人口学 + 先验经验,末尾含 VRSQ 前测)。'),
      s1('逐字念指导语(勿改措辞):"第一优先是不要出错,第二优先是快;在 20 分钟内尽量把模型拼对、拼多。"'),
      s1('练习段:monitor 页点"练习"一键预设(= vr_practice,强制 Set B + 铃声演练),让参与者过一遍导航 / verify / 铃声含义。练习也录像。'),

      H('2. 每个拼搭段(×4,每段最多 20 分钟)', HeadingLevel.HEADING_2),
      P('对每一段重复以下步骤,顺序不能乱:', { bold: true }),
      s2('摆好该段底座+托盘,拍起始照片 P##_S<k>_start.jpg。'),
      s2('monitor 页开会话(或命令行):condition = 本段的 T/B,segment = S1..S4,task = hard,填分配序列。vr_* 会自动锁 kiosk 并强制对应 Set,不要手动在头显里切 Set/Model。'),
      s2('拍手同步标记(镜头内可见可听),在纸质 run-sheet 记下录像 timecode。'),
      s2('开 20 分钟计时,参与者开始拼。'),
      s2('盯 monitor 前沿时钟:头显响铃(约 1:30 / 2:15 / 2:45 卡同一步)后只做观察式接管——走过去看,按接管话术提示,不替被试拼;每次接管在 monitor 上留痕 + 纸面记时间和内容。'),
      s2('任何提示 / 故障 / 跟踪丢失 / 偏离协议:当场记纸面日志(时间 + 事件 + 主试名)。'),
      s2('到点或完成:多角度拍末态照片(每处错误单独特写)→ monitor 结束会话(reason = completed / timeout / aborted)→ 记录最后拼对到官方第几步。'),
      s2('段后问卷:Form B(TLX + SEQ + AI 题;AI 题有门控,被试没用过 verify 会自动跳过,别代答)。'),
      s2('休息 2-3 分钟,记休息起止,再进下一段。'),

      H('3. 收尾(约 15 分钟)', HeadingLevel.HEADING_2),
      s3('填 Form E(偏好 + 信任 + VRSQ 后测 + 结尾两题)。'),
      s3('半结构化访谈(录音需口头同意)。'),
      s3('停录像,确认视频文件落盘。'),
      s3('必做:adb pull 头显本地日志(这是客观数据的最终真源,server 上传常丢):Android/data/<pkg>/files/StudyLogs/study_*.jsonl → P##/unity_logs/。'),
      s3('server 端 server/study_logs/ 里本场 4 个会话目录归档到 P##/。'),

      H('4. 红线(违反即该段数据作废风险)', HeadingLevel.HEADING_2),
      bullet('指导语、接管话术逐字照念,不即兴解释功能。'),
      bullet('不替被试按任何按钮、不口头透露下一步拼法;答疑只重复系统里已有的信息。'),
      bullet('condition 参数只能用 vr_baseline / vr_treatment / vr_practice,段落与序列表一一对应,开错立即 abort 重开。'),
      bullet('每段必须有:起始照 + 拍手同步 + 末态照 + 会话起止;缺一项当场补记原因。'),
      bullet('头显没电 / server 断线:先纸面记时间,恢复后新开会话并注明,不要沿用旧会话。'),
    ],
  }],
});

Packer.toBuffer(doc).then(buf => { fs.writeFileSync('D:/Unity/Lego_Assembly_6.4/docs/RUNSHEET_主试简版.docx', buf); console.log('OK', buf.length); });
