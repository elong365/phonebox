# phonebox PR 流水线状态报告

**执行时间**：2026-12-08 22:20 - 2026-12-09 04:10（GMT+8）
**执行模式**：定时自动化 + Git协作工程团（4 名团员实际派发）
**本次是否改动远端**：**否**。仅 `git fetch --all --prune` 与本地备份动作。

---

## 📋 流水线状态

```
阶段 1 [PR #1396]: ⏳ 等待中（技术上已就绪，纯等维护者点 Merge）
阶段 2 [PR #1397]: ❌ 异常（自身 CI 红 + 文档检查失败 + 1 thread 未 resolve）
阶段 3 [备份清理]: ⏳ 等待中（备份已就绪，可安全执行，但被阶段1阻塞）
阶段 4 [独立分支]: ⏳ 处理中（5 个分支中 3 个已落地为死分支，2 个需手工 rebase）
阶段 5 [WorkBuddy]: ⏳ 处理中（8 个分支中 6 个已落地，2 个被取代）
阶段 6 [其他分支]: ⏳ 未启动
```

**本次执行操作**：仅 fetch + 建立本地备份（7 个保护 tag + 54MB bundle）。**未执行任何 rebase / push / 删除**，原因见下。

---

## 一、为什么本次没有推进任何阶段

阶段 1 未完成，按规则阶段 2~6 全部跳过。但更重要的是，**本次诊断发现任务书本身有 4 处会导致数据损坏的缺陷**，必须先报告：

### 缺陷 1：`origin/main` 不是 rebase 目标 ⚠️ 最高危

| 引用 | 指向 | SHA | 相对 upstream/main |
|---|---|---|---|
| `origin` | elong365 **fork** | — | — |
| `origin/main` | fork 的 main | 87b557a5 | **落后 107 个提交** |
| `upstream/main` | ersinkoc 真实上游 | 395b0ed9 | 基准 |

阶段 2/4/5 全部写着 `git rebase origin/main`。**执行它等于把分支拖回 107 个提交之前的基座**，会丢掉 #1293 transcript 底座等大量依赖。正确目标只能是 `upstream/main`。

### 缺陷 2：`merge-base --is-ancestor` 在本仓库会误判

阶段 1/2 的检查方法对该仓库**全部返回 1（未合并）**，即使功能早已落地。原因是上游用 squash 与 umbrella PR 收口，提交 SHA 必然不同。

**实证**：`fix/stocks-name-truncation` 判为"未合并"，但 PR #674 实际已于 11-27 合并（上游 309efae8）。

### 缺陷 3：阶段 5 的 `feat/workbuddy-step-list` 已经落地了

任务书说"保留、后续 rebase 后提 PR"。实测该功能**已于上游 4c7b0a2c（#1144）落地**，`Config.cs` 含 `progressDetail` 键、`tools/ui-tests/workbuddy-steps.spec.js` 存在。再提 PR 会是重复提交。

### 缺陷 4：阶段 4 的 5 个分支 rebase 必然冲突

用 `git merge-tree --write-tree` 实测，**5 个分支全部冲突**：

| 分支 | 冲突文件 |
|---|---|
| fix/conservative-safe-fixes | `SystemMonitor.cs` |
| claude/loving-wozniak-o3rqdw | `i18n.js` |
| feat/workbuddy-step-list | `WorkBuddyTasksTests.cs`、`Config.cs` 等 |

"对每个分支执行 `git rebase`"会在第一个分支就中断，留下半完成的 rebase 状态，**比不 rebase 更糟**。

---

## 二、阶段 1：PR #1396 详细状态

**结论：技术上完全就绪，纯等维护者点按钮。**

| 检查项 | 结果 |
|---|---|
| CI | **9/9 全部 success**（4 平台 Agent 构建 + UI 测试 + Android APK + 产物契约 + Release metadata） |
| mergeable_state | `clean` |
| 冲突预演 | `merge-tree 395b0ed9 35d6b777` → **无冲突** |
| 人工评审 | **0 条**（仅 CodeRabbit 1 条 minor） |
| 已 resolve 的 thread | 1 条（`Since` 用 written 的建议，作者已在 35d6b777 修好，CodeRabbit 回 "✅ Confirmed as addressed"） |
| base 距上游 | **12 个提交**（非 100+） |
| 改动规模 | 3 文件 +188/−22 |

### ⚠️ 但发现一个真实缺陷（本次最有价值的发现）

`SessionMonitor.cs:492`：
```csharp
var status = turnEnded ? "completed" : "busy";        // 无失败分支
Outcome: turnEnded ? "completed" : null,              // :505
```

`TurnEndedAt()` 把 `{"role":"assistant","status":"incomplete"}`（provider 报错死掉的轮次）认作"轮次结束"，于是**报错被报成成功** → 手机端放成功提示音 + 显示 "Completed"。

其自带测试 `AnIncompleteAssistantMessageIsAlsoAFinish` 甚至断言 `Status=completed`。

**#1397 已修**（`:553`）：
```csharp
var status = turnEnded ? (finish!.Value.Ok ? "completed" : "failed") : "busy";
```

作者在 #1397 的 thread 里已回复 "Agreed, and fixed"。

### 处理建议（评审员里夫的判断）

**不要在 #1396 里推新提交**。该 PR 目前处于"9/9 绿 + clean + thread 已 resolve"的最脆弱就绪窗口，推新提交会作废这个状态（CI 全量重跑 12 个矩阵 job、CodeRabbit 重审、已 resolve 的 thread 可能被重新拉起）。

**也不建议单独摘 3 行小 PR**：`(long At, bool Ok)?` 这个带 `Ok` 的元组是 #1397 才引入的，#1396 只有 `long? endedAt`（不区分成败）。要摘出来需级联改 `TurnEndedAt` 返回类型、`TurnShape` 判定、缓存元组和 3 处调用点，约 15-20 行跨 4 处。

**推荐做法：在 #1396 加一条 PR comment 显式披露**：
> 已知：incomplete 终局（provider 报错）当前报 completed，失败提示音不响；修复在 #1397，预计紧随合并。

披露过的已知缺陷是工程取舍，没披露的才是把仓库当试验场。此动作不改代码、不触发 CI、不碰 thread。

---

## 三、阶段 2：PR #1397 详细状态

**结论：拒绝 / 等待作者动作。现在绝不能执行 rebase。**

### 5 个阻塞项（全部实测）

| # | 阻塞项 | 证据 |
|---|---|---|
| 1 | `Agent (osx-arm64)` CI **红** | job 147124172564，Unit tests 退出码 1 |
| 2 | mergeable_state | `blocked` |
| 3 | 硬依赖 #1396 | 见下 |
| 4 | CodeRabbit `Description check` 失败 | PR 正文未按仓库模板 |
| 5 | 1 条 review thread 未 resolve | whitespace title（代码已修，`NonEmpty()` 已落地，只是没点 resolve） |

### 关键：那个 macOS 红灯是本 PR 自己引入的，不是继承

| run | head | osx-arm64 结果 |
|---|---|---|
| 47933774451 | `4721ba69`（前一提交） | **success** |
| 47961327784 | `f0ad4a15`（当前 head） | **failure** |
| 上游 main 自身 48020983277 | — | **success** |

同一 job 从绿变红，期间唯一变化是 f0ad4a15（4 文件 +53/−9）。所以作者"CI 红是 WSL 测试、与本改动无关"的说法**一半对一半错**：
- 对：那 3 个 WSL 测试在干净 395b0ed9 上确实同样红，属既有环境问题
- 错：macOS runner 历史上该 job 是绿的，不能拿 WSL 结案

（job 日志需 admin 权限，本次 403 拿不到，具体红在哪个测试未证实。线索：f0ad4a15 新增的 `TheSnapshotPickFollowsTheFileTimeNotTheCalendar` 把文件 mtime 钉到 ±1ms，依赖文件系统区分 1ms，换平台易翻。）

### 为什么现在不能 rebase：三重风险

**(a) 依赖缺失 → 编译必失败**（已验证）
- chat-titles 的 `SessionMonitor.cs` 中 `endedAt`/`aiTitle` 共 12 处
- `:648` 签名 `ReadWorkBuddyTranscriptTail(..., out (long At, bool Ok)? ended, out string? aiTitle)`
- `:519` 缓存元组扩为 5 元组 `(stamp, cwd, oversized, ended, aiTitle)`
- `upstream/main` 中 `endedAt` 出现 **0 次**

**(b) 命令里的 `--onto origin/main` 必须改成 `upstream/main`**（见缺陷 1）

**(c) 即使 #1396 已合并，rebase 也会冲突**（本人在隔离 worktree 实测）
```
$ git rebase --onto upstream/main 35d6b777 f0ad4a15
Rebasing (1/7)
Auto-merging agent/PhoneBox.Agent/SessionMonitor.cs
CONFLICT (content): Merge conflict in agent/PhoneBox.Agent/SessionMonitor.cs
error: could not apply 645a23e8...
```
**第 1/7 个提交即冲突。**

### 🚨 单边解冲突会静默毁功能（必须写进 SOP）

评审员双向验证过：用 `--ours` / `--theirs` 单边解题，**两次都编译 0 错误**，但：
- 取 main 侧 → #1397 的 `AiTitle`/`Ended` 整套改动**被静默抹掉**
- 取 PR 侧 → upstream 的 `CodexCompletedAt` **被静默抹掉**，Codex 提示音功能回退

**"编译通过"在此不能当验收标准。** 必须逐 hunk 手工合并 + 跑全量测试 + 人工核对两侧功能都在。

---

## 四、阶段 3：备份清理（已备好，可安全执行）

### 本次已完成的备份动作（纯本地，未改远端）

✅ **7 个保护 tag**（gc 免疫，零体积）
```
rescue/assets-stocks-name-truncation   → 71f97e4d
rescue/backup-pr6-elicitation          → a538fd9a
rescue/backup-pr6-elicitation-prerebase → d0d57595
rescue/backup-tasks-fallback           → 54dbbac3
rescue/backup-tasks-fallback-fixbase   → 19f38986
rescue/workbuddy-pr3-events2           → f3733dcc
rescue/workbuddy-steps                 → 522b0f07
```

✅ **全量 bundle**：`../phonebox-predelete7-20261209-0341.bundle`（54MB）
`git bundle verify` → "The bundle records a complete history." ✅
已解包实测：7 个 tip + 两张 PNG + `639efeaf`（tarball 快照根提交）全部到位。

✅ **异地副本**：`/c/Users/yuanl/OneDrive/phonebox-backups/phonebox-predelete7-20261209-0341.bundle`（54MB，同盘同毁风险已解除）
覆盖校验：7 个尖端在 bundle 中各被 2 个 ref 指向（远端跟踪引用 + rescue 标签）。

✅ **PR #674 截图落盘**：`../pr674-assets/wide-1280x720.png`（304K）、`narrow-480x320.png`（68K）
即使 `pr-assets` 分支删除，图片内容已有本地存档；但**链接仍需转存到 PR 评论才能避免 404**。

### 删除安全检查表

| 分支 | SHA | 对象完整 | 可恢复 | 风险 |
|---|---|---|---|---|
| backup/pr6-elicitation-20261206 | a538fd9a | ✅ 15319/15319 | ✅ | 低 |
| backup/pr6-elicitation-prerebase-20261206 | d0d57595 | ✅ 16610/16610 | ✅ | 低 |
| backup/tasks-fallback-20261206 | 54dbbac3 | ✅ 16294/16294 | ✅ | 低 |
| backup/tasks-fallback-20261206-fixbase | 19f38986 | ✅ 16660/16660 | ✅ | 低 |
| pr-assets/stocks-name-truncation | 71f97e4d | ✅ 8360/8360 | ✅ | **中（仅链接风险）** |
| feat/workbuddy-steps | 522b0f07 | ✅ 14322/14322 | ✅ | 低 |
| feat/workbuddy-pr3-events2 | f3733dcc | ✅ 1508/1508 | ✅ | 低 |

### 独占对象数（删除后实际会丢失多少）

统计方式：排除其它所有 ref 与 rescue 标签后 `git rev-list --objects <branch> --not <其他所有ref>`：

| 分支 | 独占对象数 | 含义 |
|---|---|---|
| **backup/tasks-fallback-20261206-fixbase** | **0** | **完全冗余**，删除后连一个字节都不会失去可达性 |
| pr-assets/stocks-name-truncation | 4 | 1 commit + 1 tree + 2 个 PNG blob |
| backup/tasks-fallback-20261206 | 37 | 旧基线的独立提交链 |
| backup/pr6-elicitation-20261206 | 62 | rebase 前副本 |
| backup/pr6-elicitation-prerebase-20261206 | 62 | rebase 后副本（对称，符合"同一改动的两个形态"） |
| feat/workbuddy-steps | 66 | 7 个 step 提交 + 相关 tree/blob |
| feat/workbuddy-pr3-events2 | 1508 | **几乎全部来自 639efeaf 的 tarball 全量快照** |

`fixbase` 独占对象为 0 有一个额外含义：**它是 512MB 守卫结论的最强佐证**。如果那个守卫真是"上游漏掉的"，fixbase 就该有非零独占对象；它是 0，说明它的 `SessionMonitor.cs` 已被 `feat/workbuddy-tasks-fallback` 的更新版（有意移除守卫的修复版）完全覆盖。

**6 个可安全删除。`pr-assets` 需先转存图片**：该分支根目录的两张图（`stocks-name-fix-wide-1280x720.png`、`stocks-name-fix-narrow-480x320.png`）是 PR #674 正文引用的资源，而 PR #674 已合并，删除会让图链 404。

**处置顺序**：把两张图拖进 PR #674 的一条评论（GitHub 会改托管到 `user-images.githubusercontent.com` 永久 URL）→ 改正文链接 → 确认渲染 → 再删分支。维护者不在就暂缓这一个。

⚠️ **一个重要提醒**：这 7 个 SHA 在 `.git/logs` 里出现 **0 次**，即 **reflog 不是它们的安全网**。在 bundle 和 tag 建立前，它们只靠 `refs/remotes` 维持可达性，一旦 "删远端 + fetch --prune + gc" 三者叠加就会被回收（默认 2 周窗口）。**本次已补上，后续可安全操作。**

---

## 五、阶段 4：独立分支真实状态

| 分支 | ahead | 真实状态 | 处置 |
|---|---|---|---|
| fix/stocks-name-truncation | 1 | **已落地**（PR #674 → 上游 309efae8，squash） | 删除，不要再 rebase |
| land-438-menu-bar | 2 | **已落地**（上游 2f3db228 #438，**整树 diff = 0 行**） | 删除 |
| land-472-phone-mic | 2 | **已落地**（上游 4bd7e389 + e158da19 #472，28 个独有文件 blob 全 SAME） | 删除 |
| **fix/conservative-safe-fixes** | 3 | **已落地**（上游 **e1ae6757 #615**，5 文件中 4 个 blob 逐字节 SAME；`SystemMonitor.cs` 的差异是"分支比上游旧"——该 blob `e275fc7b` 就是 e1ae6757 的版本，后被 `1c6f3b06` #628 改过） | **删除，不要 rebase** |
| claude/loving-wozniak-o3rqdw | 1 | **部分落地**：i18n 那 28 行上游已自行消失；但 `main.js` 的 `COLS`/`ROWS`/`setCfgVersion` 上游仍在且全仓库无 import → 这部分是真死代码 | 仅保留 main.js 部分重做补丁，不整支 rebase |

### ⚠️ 一处重要更正（本次报告自身的错误）

本文档早期版本判定 `fix/conservative-safe-fixes` 是"有独立价值的活分支，可 rebase 提 PR"，**该判定错误**。

错的根因是工具误报：在 Windows Git Bash 下执行
```bash
git cat-file -e upstream/main:.editorconfig    # 报"不存在"
```
反斜杠被 shell 转义成路径 `upstream\main;.editorconfig`，导致误判"上游无 .editorconfig"。改用可靠方法后真相清楚：
```bash
git ls-tree upstream/main -- .editorconfig
# 100644 blob 77fc84c01982c8469d53e03c75655bc1cea73994  .editorconfig
git ls-tree origin/fix/conservative-safe-fixes -- .editorconfig
# 100644 blob 77fc84c01982c8469d53e03c75655bc1cea73994  .editorconfig   ← 同一 blob
```

**教训：核对文件是否存在要用 `git ls-tree`，不要用 `git cat-file -e <ref>:<path>`（Windows 下反斜杠会破坏参数）。**

**阶段 4 的 5 个分支里，4 个是已落地的死分支**（原本以为只有 3 个），任务书让它们全部 rebase 是无效劳动，且 `fix/conservative-safe-fixes` 若强行 rebase 会**回退 60 行上游功能**（`CpuCoreReading`、`Swap()`、`NetworkRateSampler`）。

---

## 六、阶段 5/6：WorkBuddy 系列真实状态

### 已全部落地（无需再提 PR）

上游的落地方式是**开 umbrella PR 把你的提交吸进去，再补 review 修复**，不是直接 merge：

| 分支 | 上游收口提交 |
|---|---|
| feat/workbuddy-observe | `91641690` "WorkBuddy status you can trust (#777)" + `0b690ae8` (#852/#1096) |
| feat/workbuddy-step-list | `4c7b0a2c` "the per-step checklist (#1144)" |
| feat/workbuddy-steps | 同上（7 个真提交中 6 个 patch-id 与 step-list 完全一致） |
| feat/workbuddy-pr4-usage | `fe415844` "(finishes #1219) (#1224)" |
| feat/workbuddy-pr5-always-allow | `beab26c3` "(finishes #1220) (#1226)" |
| **feat/workbuddy-pr2-approvals** | **`5cd8e545` "Approvals: countdown that locks the card... (#771)"** |

`pr2-approvals` 的验证：`git merge-base --is-ancestor 5cd8e545 upstream/main` → **YES**，已落地。

`step-list` 的功能符号核对（避免被"文件 DIFF"误导——上游后续又演进过这些文件）：
```
upstream/main  Config.cs   含 progressDetail : 1 处
分支版本       Config.cs   含 progressDetail : 1 处   ← 功能相同
upstream/main  basic.js    含 sess-steps     : 2 处
分支版本       basic.js    含 sess-steps     : 2 处   ← 功能相同
```

**这解释了为什么 8 个分支不会带来 8 倍推进速度**：维护者的成本单位是"开几次 umbrella"，不是"你提几个 PR"。

> **⚠️ 一个需要分清的区别**：删 `feat/workbuddy-steps` 的安全性有两个不同层次的判断。
> - **按分支对象可达性**：该分支 66 个独占对象，靠 `feat/workbuddy-step-list` 与 `feat/workbuddy-observe` 保活。若这两个也一起删，会有 94 个对象失去引用（实测）。所以"两步必须留一步"。
> - **按功能**：功能已在上游 `4c7b0a2c`（#1144），实测 `progressDetail` 在 `upstream/main` 的 `config.default.json` 中有 2 处、`workbuddy-steps.spec.js` 存在。**功能层面零损失，两条都可以删。**
>
> 结论：如果目标是"不留无谓分支"，`steps` / `step-list` / `observe` 三条都可以删；如果目标是"保留可回溯的历史痕迹"，留 `step-list` 一条即可。**不存在功能风险**，只存在"考古价值"的取舍。

### 被取代（可删）

| 分支 | 原因 |
|---|---|
| feat/workbuddy-pr3-events2 | 含 root commit `639efeaf` "base: upstream main snapshot (tarball import)" 整包快照；功能提交 f3733dcc 与 clean 分支 ba46d6ff 排除 CHANGELOG 后**净补丁 1126 行逐行等价** |
| feat/workbuddy-tasks-fallback | 17 提交，是 #1396+#1397 的**前身**（含 session-monitor 早期版 + chat-titles 初版 2e37c9e3） |

### 需处理

| 分支 | 状态 | 建议 |
|---|---|---|
| feat/stocks-guba-workbuddy | 9 提交（7 真），含多次 rebase 整合，21/23 文件与上游重叠 | 成本最高，拆分或归档 |
| test/workbuddy-integration-0.9.32 | 33 提交，merge 了 pr1-status + UI 测试 + i18n | 不当 PR 提；裁掉噪音作原料，然后删 |

---

## 七、方法论教训（下次运行必须遵守）

### 1. 落地判定不能用 `git cherry` / patch-id
上游"保留提交 + 补 review 修复"的落地方式会让 patch-id **必然不同**，`git cherry` 全部误报为 `+`（未吸收）。

### 2. 落地判定不能用提交标题反查
umbrella 收口会**重写标题**。实测：`feat/workbuddy-step-list` 的 8 个提交标题在 1136 条上游标题中**全部 MISS**。

### 3. 只能用功能符号 / 文件内容级验证
查具体常量名、配置键、测试文件名、函数签名。例：
- `step-list` 已落地 ← 上游 `Config.cs` 含 `progressDetail` + `workbuddy-steps.spec.js` 存在
- `pr2` 部分落地 ← 上游 `ClaudeHook.cs` 含 `IsHighRisk`

**最硬的判据是 blob 哈希对比**：
```bash
git ls-tree upstream/main -- <file>            | awk '{print $3}'
git ls-tree origin/<branch> -- <file>          | awk '{print $3}'
# 两个 blob 哈希相同 = 文件内容逐字节相同 = 该改动已落地
```

### 3.5 ⚠️ 工具陷阱：不要用 `git cat-file -e <ref>:<path>` 判文件存在
在 Windows Git Bash 下 `upstream/main:.editorconfig` 的反斜杠会被转义成 `upstream\main;.editorconfig`，**静默返回"不存在"**（退出码 128）。本次就因此误判 `fix/conservative-safe-fixes` 尚有价值。

正确写法：
```bash
git ls-tree upstream/main -- .editorconfig     # 可靠
git cat-file -e "refs/remotes/upstream/main:.editorconfig"   # 或用完整 ref 名加引号
```

### 4. 判断"上游缺失"前必须用 `git log -S` 追溯增删历史
本次踩过：曾判定 `MaxWorkBuddyTranscriptBytes = 512MB` 是"上游漏掉的守卫"并建议开 issue 补回。**实际相反**——`e3c508fd`（2026-12-06 "do not drop transcripts past a 512 MiB cap"）是**有意删除**它，因为 512MB 总大小闸门会让长会话整条从手机消失，是 bug 而非防护。

**只看最终 diff 会把"更好的版本"误判成"缺失"。**

### 5. 区分"对象可达性"与"功能是否损失"
删分支有两个不同层次的判断，不能混为一谈：
- **对象层**：`fixbase` 独占对象 0、`steps` 66 个（靠 step-list/observe 保活）、`pr3-events2` 1508 个（tarball 快照）。同时删 `steps`+`step-list` 会失 94 个对象引用。
- **功能层**：`steps` 的功能已在上游 #1144，删光也不影响功能。
- **教训**：对象数吓人 ≠ 有价值。`pr3-events2` 的 1508 个对象里 99% 是 0.10.14 全量快照，工程价值为零。

---

## 八、下次运行的推荐动作

阶段 1 仍是总开关。**在 #1396 合并前，阶段 2~6 无法推进**，但以下动作与阶段 1 无关，可以立即做：

**① 立刻可做（不依赖 #1396）**
```bash
# 4 个死分支直接删（功能已在上游）
git push origin --delete fix/stocks-name-truncation      # 已落地 #674
git push origin --delete land-438-menu-bar               # 已落地 #438（整树 diff=0）
git push origin --delete land-472-phone-mic              # 已落地 #472
git push origin --delete fix/conservative-safe-fixes     # 已落地 #615（4/5 文件 blob 相同）
```
> ⚠️ 执行前确认 `rescue/*` tag 与 bundle 仍在（本次已建立）
> ⚠️ `fix/conservative-safe-fixes` **若强行 rebase 会回退 60 行上游功能**，必须删而不是 rebase

**② 顺手可做**
- 给 #1396 加一条披露 comment（见第二节）
- 点 resolve #1397 那条 whitespace thread（代码已修好，只是没点）
- 按仓库模板重写 #1397 正文（修 Description check）
- `claude/loving-wozniak-o3rqdw` 只保留 `main.js` 的死代码清理（`COLS`/`ROWS`/`setCfgVersion` 上游仍在且无任何 import，实测确认），重做一个小补丁；i18n 那部分上游已自行消失，不要带

**③ 等 #1396 合并后再做**
- 阶段 2 rebase，命令必须改为：
  ```bash
  git fetch upstream
  git rebase --onto upstream/main fix/session-monitor-staleness feat/workbuddy-chat-titles
  ```
  且**必须手工解 `SessionMonitor.cs` 冲突，禁止单边解题**，解完跑全量测试

---

## 九、验证方法

用户可自行确认本次报告的事实：

```bash
cd "/d/WorkBuddy Space/2026-12-08-07-44-19/phonebox"

# 1. 确认阶段1未合并
git fetch upstream
git merge-base --is-ancestor origin/fix/session-monitor-staleness upstream/main; echo $?   # 1 = 未合并

# 2. 确认 3 个死分支已落地（功能符号法）
git log --oneline upstream/main | grep -E "309efae8|170d0024|4bd7e389"

# 3. 确认 upstream/main 无 endedAt（#1397 依赖缺失）
git show upstream/main:agent/PhoneBox.Agent/SessionMonitor.cs | grep -c endedAt    # 0

# 4. 确认备份就位
git tag -l 'rescue/*' | wc -l                                                      # 7
ls -lh ../phonebox-predelete7-*.bundle                                             # 54MB

# 5. 确认本次未改远端（远端引用数应为 29）
git branch -r | wc -l
```

---

**本次净结果**：0 处远端变更，7 个保护 tag + 54MB 备份，纠正了任务书 4 处会导致数据损坏的缺陷，发现 1 个待上线的真实缺陷。
