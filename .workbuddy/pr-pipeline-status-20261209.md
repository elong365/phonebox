# PR 流水线状态报告 · 2026-12-09 05:00

> 仓库：`/d/WorkBuddy Space/2026-12-08-07-44-19/phonebox`
> `origin` = elong365 fork ｜ `upstream` = ersinkoc 真实上游
> upstream/main = `f2e8ba24`（2026-12-08 23:38，#1469），本轮运行期间又从 `a63ac826` 推进 1 个提交
> origin/main = `87b557a5`，**落后 upstream/main 115 个提交**
> 本轮未对远端做任何变更，远端引用数保持 26。

---

## 一句话结论

**流水线的前提已经变了：阶段 1 不是"等待合并"，而是维护者提了两条代码级要求等待我方修复。同一时刻，阶段 4/5 的绝大部分分支已被上游吸收，任务书里"逐个 rebase 再提 PR"的指令对它们是净负收益。**

⚠️ **同时要提醒一件事**：本轮做了大量清理判定，但**清理不等于产出**。全仓真正还没落地、且能干净 merge 的只有**一处**——正是阶段 1/2 这条栈：`fix/session-monitor-staleness`（behind 20 / ahead 4）→ `feat/workbuddy-chat-titles`（behind 20 / ahead 11），**冲突均为 0**，且 `staleness` 的 4 个提交被 `chat-titles` 原样包含（SHA 级后缀，非 patch 等价）。关键新增在上游确认缺失（`AWhitespaceAiTitleIsNoTitleAtAll`、`Assert.Equal(_now - 5_000`、`busy row's age is the file's last write` 均 MISSING）。**下一轮的产出应该全部投在这条栈上。**

---

## 状态总表

```
阶段 1 [PR #1396]: ❌ 需我方修复（不是等待中）
阶段 2 [PR #1397]: ❌ 需我方修复（不是等待中）
阶段 3 [备份清理]: ⏳ 备份已就绪，未删除（等待放行）
阶段 4 [独立分支]: ✅ 判定完成（5 个分支全部无需 rebase，3 个可删）
阶段 5 [WorkBuddy 分支]: ✅ 判定完成（step-list 已落地，原"保留"决策被推翻）
阶段 6 [其他分支]: ✅ 判定完成（建议放弃整支，另开小 PR）
```

---

## 阶段 1 / 2：真正的阻塞点

### 关键事实：维护者在 2026-12-08T20:43Z 提了新要求

这个时间**晚于两个 PR 的 tip 提交**。所以"CI 全绿 + CodeRabbit 复核通过 + 0 冲突"这些结论都无法覆盖它。此前任何"纯等维护者点按钮"的判断均已失效。

**PR #1396**（`ersinkoc`，OWNER，20:43:35Z）：

> Two small things before this can merge:
> 1. **Timestamp unit.** `TurnEndedAt` takes `timestamp` as Unix milliseconds ... nothing pins that to a real WorkBuddy record. If WorkBuddy writes seconds there, `at <= written` still passes and the row's `Since` lands in 1970; if it writes an ISO string, `Long()` returns null and the row silently stays busy. Please confirm the unit from a real transcript ... and guard the value: a finish that is not inside the transcript window before `written` falls back to `written`, with a test for a seconds-sized value.
> 2. **`incomplete` reads `failed`.** This PR reports a turn that died on a provider error as `completed`; #1397 fixes that (`TurnOutcome`). Please move that change into this PR ...

**PR #1397**（`ersinkoc`，OWNER，20:43:37Z）：

> One blocker before this can merge: **the chat title has to ride `workBuddy.shareSessionTitles`.** ... Here the title becomes the row's `Name`/`Project` unconditionally, so it reaches `/api/stream` and `/api/work` with the switch off.
> - use the transcript and snapshot titles only when `WorkBuddy.ShareSessionTitles` is on
> - apply it on both readers (the status-file row and the transcript row, including the oversized-tail branch), and anywhere else the row's name is reused, such as the approval card
> - add a test that a titled chat with the switch off is still named by its folder, and update the `PRIVACY.md` paragraph and the setting's description

### 逐条代码核实（均已在我方代码中确认属实）

| 要求 | 代码位置 | 实测 |
|---|---|---|
| 时间戳只有上界，无下界 | `SessionMonitor.cs:490` | `long? ended = endedAt is { } at && at <= written ? at : null;` — 秒级值 `1765000000 << written` 照样通过 |
| `Long()` 对 ISO 字符串返回 null | `SessionMonitor.cs` | `v.ValueKind == JsonValueKind.Number` 才取整数，字符串 → null → 该行永远 busy |
| 测试无秒级用例 | `WorkBuddyTranscriptFallbackTests.cs` | `"timestamp"` 字面值只有 `1`、`5`、`_now - N` 毫秒量级 |
| `incomplete` 读成 completed | `SessionMonitor.cs:492` | `var status = turnEnded ? "completed" : "busy";` — 无 Ok/failed 分支 |
| 标题未受开关门控（status 文件行） | `SessionMonitor.cs:341-342` | `WorkBuddyNames.For(cwd, home) ?? WorkBuddyTranscriptTitle(...) ?? WorkBuddyTitles.For(...)` 无条件 |
| 标题未受开关门控（transcript 行 + oversized） | `SessionMonitor.cs:530-533` | 同上，两个分支都无条件 |
| `TrimTitles` 跳过 workbuddy | `SessionMonitor.cs:89-97` | switch 只列 claude/opencode/antigravity/pi/gentle-shell/vibe，workbuddy 落 `_ => s` |
| 审批卡复用 Name | `WorkBuddyElicitation.cs:75` | `sessions.Snapshot().FirstOrDefault(...)?.Name ?? ""` |

### 不需要改的（排除误判）

- **#1396 的 CodeRabbit minor 已解决** — 该评论自带 `✅ Confirmed as addressed by @elong365`，且 35d6b777 正是在改这一点
- **#1396 的 CI 9/9 全绿**
- **#1397 的 `Agent (osx-arm64)` 失败不是我方引入** — 维护者本人定性 "the known `MqttSubscriptionTests` flake, unrelated"；该文件最后改动是上游 `ed0704aa`，不在我方 diff 的 5 个文件内
  - 处置：**先判性质（代码 / flake / infra）**，flake 走重跑，不计入需修复项。重跑拿到绿后记录"哪个 sha 上绿过"，而不是"现在绿" —— 否则下次看到红会去查一个不存在的 bug。
- **#1397 评审线程 0 条未 resolve** — 11 条行内评论全部已回应，维护者也确认 "the four threads are addressed"
- **两个 PR 与最新 upstream/main 均 0 冲突**（`git merge-tree --write-tree` 实测）

### 栈的处置方式（重要：不要去重合并，也不要误删下层）

`#1396` 的 4 个提交**原样包含在** `#1397` 里（SHA 级后缀，非 patch 等价；`git rev-list --count origin/fix/session-monitor-staleness..origin/feat/workbuddy-chat-titles` = 7）。这看起来像"重复"，但**不要把两个 PR 合并成一个**：

- 维护者原话 "The rebase onto main after #1396 merges, **as you planned**, is still needed" —— 栈的顺序是他批准的
- GitHub 按 base 算 diff：#1396 进 main 后，#1397 自动从 11 个提交缩成 7 个，不会被拒
- 两个 PR 要改的东西不同：#1396 搬 failed 映射，#1397 加标题开关门控

**栈的两条纪律**：①下层先合、上层后 rebase；②下层 freeze —— 收到代码级要求后禁止 force-push 改下层，修复以新提交追加，否则上层 diff 跟着漂、评审行内评论全部失锚。

⚠️ **清理时别误删 `fix/session-monitor-staleness`**。它是"已被上层包含"，**不是"已合并进上游"**（`merge-base --is-ancestor origin/fix/session-monitor-staleness upstream/main` 返回 1）。上面"可删"清单里没有它，正是因为它是这条栈的下层、且是当前待修的主体。

#### freeze 的准确边界（别理解成"禁止一切改动"）

把 failed 映射从 #1397 搬进 #1396，本质是**删旧函数 + 增新函数**（`TurnOutcome` 是新增，#1396 里的 `TurnEndedAt` 被它取代并删除），不是单纯改签名。所以无法纯追加：

- **禁止**：对下层 `rebase` / `amend` / `force-push` 改写已有提交（会让上层 diff 漂、inline 评论失锚）
- **允许且推荐**：整改以**新提交追加**到下层 tip 之上（不改任何已有 sha，上层锚点不动）
- **例外，需报备**：像这次这种必须 amend 的改动，**必须同步 rebase 上层**，并在 PR 里说明

（唯一避开 amend 的办法是在 #1396 里保留 `TurnEndedAt` 再包一层 `TurnOutcome`，那会在同一文件留两个语义重复的解析函数，评审必被挑 —— 所以 amend 是这里唯一可行的路。）

#### 这次整改会"重新切栈"，PR 描述必须讲清

一旦 outcome 映射从 #1397 的 `7ac49695` 搬到 #1396，`7ac49695` 就要缩水成"只含标题"——**两个 PR 的提交边界都动了**。给维护者的说法必须是：

> #1396 gains the outcome mapping; #1397 loses it and keeps only the title work. **Both tips changed.**

不能只说"#1397 只是 rebase 了一下"，那会让他以为评审位置没动。

#### 批量 amend + 一次 rebase + `range-diff` 验证

```
① 下层所有需改签名的整改一次性做完（只 amend 一次）
② 上层冻结 → rebase 到新下层 tip → 验证 → 解冻
③ 解冻后才开始上层的标题门控整改
```

禁止 `amend → rebase → amend → rebase` 迭代：outcome 与标题在 `7ac49695` 里交织在同一函数体甚至同一 hunk，每多迭代一轮就要重解一遍最难的那段。也**不要并行**——`#1396 amend ‖ #1397 rebase ‖ #1397 新编辑` 三方同时动 base，冲突解不干净。

验证用 `range-diff`（比跑测试严格，测试证明不了"同一次改动没被发两遍"）：

```bash
git range-diff <old-下层>..<old-上层> <new-下层>..<new-上层>
```
期望：**只有 `7ac49695` 显示"去掉了 outcome"，其余全部 `=`**。若它显示 `=`，说明 outcome 没删干净，会跟着上层再进一次上游；若其它提交显示 `!`，说明 rebase 改了不该改的。

### 待办清单

**#1396（3 项）**
1. `endedAt` 加下界守卫：不在 transcript 窗口内、或早于 `written` 的 finish 回退成 `written`
2. 补秒级时间戳测试；从真实 transcript 取一条脱敏 `acp-terminal-state` 贴进 PR 描述，钉死单位
3. 把 #1397 的 `TurnOutcome → (long At, bool Ok)?` 与 `status = Ok ? "completed" : "failed"` 搬进 #1396（含 `Assert.Equal("failed", ...)` 用例）

**#1397（5 项，在 #1396 合并并 rebase 后）**
1. 标题只在 `WorkBuddy.ShareSessionTitles == true` 时生效；关闭时回到 main 的"工作区显示名 → 文件夹"
2. 覆盖 status 文件行 + transcript 行 + oversized 分支，外加审批卡
3. 补测试：有标题的 chat 在开关关闭时仍以文件夹命名
4. 更新 `PRIVACY.md` 该段 + `settings.html` 开关文案
5. rebase 到新 main（执行后会瘦身为纯命名提交）

---

## 阶段 3：备份已就绪（未删除）

5 个备份分支仍存在。删除安全证明已完成，**结论：现在删是安全的**。

| 分支 | 远端 tip | 保护 tag | 独占对象 | 结论 |
|---|---|---|---|---|
| backup/pr6-elicitation-20261206 | a538fd9a | ✅ 同步 | 62 | 可删 |
| backup/pr6-elicitation-prerebase-20261206 | d0d57595 | ✅ 同步 | 62 | 可删 |
| backup/tasks-fallback-20261206 | 54dbbac3 | ✅ 同步 | 37 | 可删 |
| backup/tasks-fallback-20261206-fixbase | 19f38986 | ✅ 同步 | **0** | 可删（纯冗余） |
| pr-assets/stocks-name-truncation | 71f97e4d | ✅ 同步 | 4 | **暂缓**（PR 截图证据） |

硬证据：全量 bundle（`../phonebox-predelete7-20261209-0341.bundle`，54MB）已在独立临时目录做**端到端恢复演练**，7 个分支可达对象缺失数合计 = 0，`git fsck` 无损坏。

⚠️ **一个加固建议**：7 个 `rescue/*` tag 目前**只在本地**，远端没有。建议推一份上去（纯增量）：
```bash
git push origin 'refs/tags/rescue/*:refs/tags/rescue/*'   # 风险：无（不删任何东西）
```

---

## 阶段 4：五个分支全部不需要 rebase

任务书要求"对每个分支 `git rebase origin/main && git push --force-with-lease`"。**这条指令对这五个分支整体作废**，原因有两层：`origin/main` 本身落后 115 个提交，且其中三个分支已经落地。

| 分支 | 状态 | 判定依据 | 处置 |
|---|---|---|---|
| land-438-menu-bar | **已落地** | 落点 `170d0024` + `2f3db228` 均为上游祖先，patch 逐字节相同 | 可删 |
| land-472-phone-mic | **已落地** | 落点 `4bd7e389` + `e158da19` 均为祖先，`PhoneMic.Windows.cs` blob 相同 | 可删 |
| fix/stocks-name-truncation | **已落地** | 落点 `309efae8`(#674) 为祖先，43 行新增 43/43 在上游 | 可删 |
| fix/conservative-safe-fixes | **零净增量** | 3 个提交被上游 `e1ae6757`(#615) 一次 squash 收口，**5 个文件 blob 与落点逐个相同** | 可删 |
| claude/loving-wozniak-o3rqdw | **未落地，需重做** | 删的确实是死键（`w.noMedia` 零调用），但基座落后 776 提交，`i18n.js` 从 6,297 行涨到 17,100 行 | 新基座重做 |

> **分类表的脚注（重要）**：若分支 B 包含分支 A 的**全部提交**（A 是 B 的祖先），这不等于"A 冗余"，而可能是"**A 是 B 的拆分载体**"——处置前先判断 B 是否该拆 PR。
> 反面例子正是 `fix/session-monitor-staleness`：按"相对上游的状态"它落不进任何一列（既非已合、也非独立活分支），它的价值是"相对另一个分支的状态"。若按"已被包含 ⇒ 可删"处理，下一轮从 `chat-titles` 提 11 提交大 PR 被要求拆分时，现成的载体分支已经没了。

### 为什么"rebase 后再提 PR"会翻车

三个已落地分支 rebase 后**变成空分支**（0 个提交），提 PR 会显示 "There isn't anything to compare"。
若强行重放，会**回退上游后续修复**。实测 `land-438` 合并预演：`MacMenuBar.cs` 里 `_shouldTerminate` 会从上游的 `AppRestart.Requested ? 0u : 1u` 退回旧逻辑 `hostStopped() && !AppRestart.Requested ? 1u : 0u` —— 而那正是上游 `98f64e56` 修掉的"系统关机时取消用户关机"的 bug。同理 `Tray.cs` 会丢掉 `ShowPortProblem`。

---

## 阶段 5：原"保留 step-list"决策被推翻

任务书决策是"保留 `feat/workbuddy-step-list`，后续 rebase 后提 PR"。**实测该分支 8 个提交已全部被 #1144 吸收**，保留下来的产出只有冲突。

依据：
- 落点 `4c7b0a2c`（#1144）是 upstream/main 的祖先
- 该落点 commit message **逐字保留**了 8 个子提交的标题（umbrella 收口特征）
- 功能符号全部命中：`progressDetail`（12 文件）、`sess-steps-bar`、`sess-steps-list`、`grid-auto-rows: minmax(44px)`
- 落点文件集是本分支的**严格超集**（多 `PRIVACY.md`、`docs/WORKBUDDY.md`、`tools/ui-tests/workbuddy-steps.spec.js`）

⚠️ **注意一个判据陷阱**：`git rev-list --cherry-pick --right-only` 对该分支返回 **8（非 0）**，看起来"未落地"。但那是 umbrella 收口重写 patch-id 造成的假阴性。**判定必须以功能符号为准。**

| 分支 | 状态 | 处置 |
|---|---|---|
| feat/workbuddy-step-list | 已落地（8/8 被 #1144 吸收） | 可删 |
| feat/workbuddy-steps | 工作已落地，分支废弃 | 归档 |
| feat/workbuddy-pr3-events2 | 内容已被 `-clean` 承载，旧基点是 tarball 导入 | 归档 |

---

## 阶段 6

| 分支 | 状态 | 处置 |
|---|---|---|
| feat/stocks-guba-workbuddy | 股票/股吧主体已随 #594 落地；`Stocks.cs` 上游 191 行 > 分支 185 行。真增量仅 2 行 SQLite 打包属性 + ChatDev 集成 | **放弃整支**，另开 2 个小 PR |
| test/workbuddy-integration-0.9.32 | 0.9.32 调试快照，28 个冲突文件。真增量与 `-clean` 一致 | **放弃**，走 `-clean` |

---

## 建议的处理顺序

**P0 · 零风险收尾**
删 5 个已落地分支 + 4 个备份分支（`pr-assets` 暂留）。26 个远端分支降到 17 个。

**P1 · 修 #1396（当前唯一推进流水线的动作）**
3 项待办，见上文。这是解锁 #1397 的前置。

**P2 · 重做 claude 删死代码**
在 `upstream/main` 上重做（约 46 行），不要 rebase 旧提交。注意上游已新增 `el`、`pt` 两份语言包，旧提交会漏删。

**P3 · #1396 合并后处理 #1397**

**P4 · 归档 behind ≥ 178 的一批**
`workbuddy-observe` / `-pr1-status` / `-pr2-approvals` / `-pr3-events` / `-pr5-always-allow` / `-tasks-fallback` / `stocks-guba` / `test/0.9.32`。

---

## 长期规则（防再积压）

上游节奏实测 **35.4 提交/天**。这个数字决定一切：

| 分支年龄 | 预期 behind | 状态 |
|---|---|---|
| 1 天 | ~35 | rebase 秒过 |
| 3 天 | ~105 | 小冲突，可接受 |
| 7 天 | ~250 | 开始出现"回退上游修复" |
| 14 天 | ~500 | **拐点：rebase 成本 > 丢弃重做成本** |
| 22 天 | ~776 | 分支所在的世界已不存在 |

**R1** 存活上限 3 天 / behind 上限 100，超限即丢弃重开
**R2** 每天一次 `git rebase upstream/main`，不等提 PR 前才做
**R3** `origin/main` 只做 fast-forward 镜像（`git push origin upstream/main:main`），永远不做 rebase 基准
**R4** 一个 PR 一个提交（上游 97.6% 是 squash，多提交只增冲突面）
**R5** PR 非测试改动 < 800 行、一件事
**R6** 提 PR 前跑三层判据（`--cherry-pick` 快筛 → 功能符号 `grep` → 落点 blob），见下节
**R7** 不用 `git branch --merged` 判已合并（squash 后永远返回空）
**R10** 提交前问："这个提交能单独 review、单独 revert 吗？"答不出就拆

R10 防的是本轮两次踩到的同一种病 —— **提交边界 ≠ 评审边界**：
- `7ac49695` 一个提交混了 71 行 outcome + 9 行标题，同函数体交织
- `090af981` 标题写"silence CS0649"（1 行），实际 diff 29 行，夹带 `Seq`/`RunId`/`PublishSample` 等无关 WIP

一个提交装了两件需分别评审的事，拆分成本就以 hunk 为单位爆炸（git 只能按 hunk 拆，不能按意图拆）。如果 `7ac49695` 当初是两个提交，今天就不需要 amend #1396，只要 cherry-pick 一个干净提交过去。

### 判据的边界（本轮踩过的坑，务必记住）

三条看似权威的判据**单独用都会错**，实测：

| 判据 | 失效场景 | 实例 |
|---|---|---|
| `git branch --merged` | squash 后祖先关系不存在 → 永远返回空（假阴性） | 所有已落地分支 |
| `git rev-list --cherry-pick --right-only` | squash 成 1 个时 patch-id 与每个原始提交都不等 → 全数报复 | `step-list` 报 8、`conservative` 报 3、`stocks-guba` 报 7 |
| blob 比对上游头 | 落地后上游又演进 → 误判为未落地 | `SystemMonitor.cs` 与落点 `e1ae6757` 相同，但与上游头不同 |

**唯一站得住的判据链**：
1. `git rev-list --cherry-pick --right-only --no-merges upstream/main...<branch>` 为 0 → 确认已落地
2. 非 0 时**不等于未落地** → 逐个 `git grep <新符号> upstream/main`，全命中即已被 umbrella 收口
3. 找到落点提交后，`merge-base --is-ancestor <落点> upstream/main` 确认，再比对**分支 vs 落点**的 blob（不是 vs 上游头）

一句话：**patch-id 负责"确认已落地"，功能符号负责"确认未落地"。**

⚠️ 另外，落地自检只回答"有没有净增量"，**不能替代门禁对 CI 与维护者要求的核查**。本轮两个 PR 都是 behind 20、冲突 0、自检非 0，按纯新鲜度判据会被判"健康"，但维护者 20:43Z 的代码级要求一条都没做。

---

## 验证方法

```bash
cd "/d/WorkBuddy Space/2026-12-08-07-44-19/phonebox"

# 1. 确认两个 PR 仍未合并
git fetch upstream && git merge-base --is-ancestor origin/fix/session-monitor-staleness upstream/main; echo $?  # 1 = 未合并

# 2. 确认阶段4三个分支已落地
for c in 170d0024 4bd7e389 309efae8; do git merge-base --is-ancestor $c upstream/main && echo "$c 已落地"; done

# 3. 确认 conservative 零净增量（5 个 blob 与落点 e1ae6757 相同）
for f in .editorconfig agent/PhoneBox.Agent/SystemMonitor.cs agent/PhoneBox.Agent.Tests/ShortcutCycleTests.cs \
         agent/PhoneBox.Agent.Tests/PlexControlTests.cs agent/PhoneBox.Agent.Tests/OpenCodeSessionsTests.cs; do
  [ "$(git rev-parse e1ae6757:$f)" = "$(git rev-parse origin/fix/conservative-safe-fixes:$f)" ] && echo "SAME $f"
done

# 4. 确认 step-list 已落地（功能符号）
git grep -c 'sess-steps-list' upstream/main

# 5. 确认删除安全（独占对象全为 0）
for b in backup/tasks-fallback-20261206-fixbase pr-assets/stocks-name-truncation; do
  echo "$b: $(git rev-list --objects origin/$b --not $(git for-each-ref --format='%(refname)' | grep -v -F -x refs/remotes/origin/$b | tr '\n' ' ') | wc -l)"
done
```
