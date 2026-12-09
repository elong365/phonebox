# PR 流水线自动化执行记录

## 2026-12-08 16:00（首次运行）
- 阶段 1（PR #1396 fix/session-monitor-staleness）：未合并到 upstream/main，流水线阻塞
- 阶段 2~6：全部跳过（依赖前序阶段）
- 阶段 4 分支 ahead：fix/conservative-safe-fixes(3)、fix/stocks-name-truncation(1)、land-438-menu-bar(2)、land-472-phone-mic(2)、claude/loving-wozniak-o3rqdw(1)
- fix/stocks-name-truncation 未合并到 upstream/main（PR #674 未生效）
- 5 个备份分支（阶段 3）均仍存在
- 执行操作：仅 fetch --all --prune，无任何变更

## 2026-12-08 17:00（第二次运行）
- 阶段 1（PR #1396 fix/session-monitor-staleness）：仍未合并到 upstream/main，流水线继续阻塞
- upstream/main 有更新：93f0f1f2 → aa972e30（Release 0.10.20）
- 阶段 2~6：全部跳过（依赖前序阶段）
- 阶段 4 分支 ahead 数无变化：fix/conservative-safe-fixes(3)、fix/stocks-name-truncation(1)、land-438-menu-bar(2)、land-472-phone-mic(2)、claude/loving-wozniak-o3rqdw(1)
- 5 个备份分支（阶段 3）均仍存在
- 执行操作：仅 fetch --all --prune，无任何变更

## 2026-12-08 22:20（第三次运行，专家团深度诊断）
- upstream/main 已推进至 395b0ed9（0.10.20 manifests），比上次 aa972e30 更新
- **阶段 1（PR #1396）仍未合并**。但已查明：9/9 CI 全绿、mergeable_state=clean、无人工评审、0 个 APPROVED → 技术上完全就绪，纯等维护者点按钮
- **阶段 2（PR #1397）未合并**，且 mergeable_state=blocked。真实阻塞：① Agent(osx-arm64) CI 红，由 f0ad4a15 自己引入（4721ba69 同 job 绿）② CodeRabbit Description check 失败 ③ 1 条 review thread 未 resolve ④ 硬依赖 #1396
- 阶段 3~6 全部未执行（阶段 1 未完成，按规则跳过）
- 本次未对远端做任何变更，仅 fetch --all --prune。远端引用数保持 29

### 本次确立的重要事实（后续运行必须复用）
**1. 命名陷阱（极易误判）**
- `origin` = elong365 fork，`origin/main` = 87b557a5，**落后 upstream/main 107 个提交、0 独有**
- `upstream` = ersinkoc 真实上游，`upstream/main` = 395b0ed9
- PR 的 base sha 644ba1bf 距 upstream/main 仅 **12 个提交**（不是 100+）
- **结论：任务书里阶段 2/4/5 的 `git rebase origin/main` 全部有缺陷，必须换成 `upstream/main`**，否则基座倒退 107 个提交

**2. `git merge-base --is-ancestor` 在本仓库会误判**
- squash 合并 + umbrella 收口导致所有分支都返回 1（not merged），即使功能早已落地
- 阶段 1/2 的检查方法本身不可靠，必须辅以功能符号验证

**3. 落地判定方法论（关键教训）**
- ❌ 不可用 `git cherry` / patch-id：上游"保留提交 + 补 review 修复"方式落地，patch-id 必然不同
- ❌ 不可用提交标题反查：umbrella 收口会重写标题（实测 step-list 8 个标题全 MISS）
- ✅ 必须用**功能符号 / 文件内容级验证**：查具体常量、配置键、测试文件名

**4. 已落地的分支（上游 umbrella PR 收口，均无需再提 PR）**
- feat/workbuddy-observe → 91641690 (#777) + 0b690ae8 (#852/#1096)
- feat/workbuddy-step-list / feat/workbuddy-steps → 4c7b0a2c (#1144)，progressDetail 键已在
- feat/workbuddy-pr4-usage → fe415844 (#1224)
- feat/workbuddy-pr5-always-allow → beab26c3 (#1226)
- feat/workbuddy-pr2-approvals → 5cd8e545 (#771)，已验 is-ancestor=YES
- fix/stocks-name-truncation → 309efae8 (#674，squash，整树 diff=0)
- land-438-menu-bar → 2f3db228 (#438，整树 diff=0)
- land-472-phone-mic → 4bd7e389 + e158da19 (#472，28 个独有文件 blob 全 SAME)
- **fix/conservative-safe-fixes → e1ae6757 (#615)**，5 文件中 4 个 blob 逐字节相同；SystemMonitor.cs 的"差异"是分支比上游旧（该 blob e275fc7b 就是 e1ae6757 版本，后被 1c6f3b06 #628 改过）。**强行 rebase 会回退 60 行上游功能**
→ 阶段 4 的 5 个分支中 **4 个是死分支**（仅 claude/loving-wozniak 有部分价值）

**5. #1396 存在真实缺陷（本次最有价值发现）**
- SessionMonitor.cs:492 `status = turnEnded ? "completed" : "busy"` — 无失败分支
- provider 报错的轮次（incomplete)被报成 completed → 手机端放成功音 + 显示 finished
- #1397 已修（:553 `turnEnded ? (finish.Ok ? "completed" : "failed") : "busy"`）
- 测试 AnIncompleteAssistantMessageIsAlsoAFinish 断言 Status=completed（亦需改）

**6. rebase 必然冲突（已在隔离 worktree 实测）**
- `git rebase --onto upstream/main 35d6b777 f0ad4a15` → 第 1/7 个提交即 CONFLICT (SessionMonitor.cs)
- 单边解冲突（--ours/--theirs）会编译通过但静默抹掉另一侧功能，禁止以"编译通过"验收
- merge-tree 预测：fix/conservative-safe-fixes 冲突(SystemMonitor.cs)、claude/loving-wozniak 冲突(i18n.js)、step-list 冲突(多文件)

**7. 本次已做的安全动作（纯本地，未改远端）**
- 创建 7 个保护 tag `rescue/*`（gc 免疫）
- 创建全量 bundle：`../phonebox-predelete7-20261209-0341.bundle`（54MB，verify 通过）
- 在隔离 worktree 复现 rebase，已 abort + remove，主工作区未受影响

### 重要修正记录（避免重犯）
- 拉扎初版报告称 fixbase 的 `MaxWorkBuddyTranscriptBytes=512MB` 是"上游漏掉的守卫"，建议开 issue 补回 —— **该结论错误，已由拉扎自行推翻并经我验证**
- 真相：`e3c508fd`（2026-12-06 "do not drop transcripts past a 512 MiB cap"）**有意删除**了该门槛，因为 512MB 总大小闸门会让长会话整条从手机消失，是 bug 而非防护
- 最强佐证（已实测）：**fixbase 独占对象数 = 0**（排除其他所有 ref 后 `git rev-list --objects ... --not`）。若守卫真是"上游漏掉"，它应有非零独占对象。为 0 说明它完全冗余、纯落后版本
- **教训：判断"上游缺失"前必须用 `git log -S <符号>` 追溯增删历史，不能只看最终 diff**

### ⚠️⚠️ 工具陷阱（本次真实踩坑，必记）
**不要用 `git cat-file -e <ref>:<path>` 判断文件是否存在**。Windows Git Bash 下
`git cat-file -e upstream/main:.editorconfig` 的反斜杠会被转义成 `upstream\main;.editorconfig`，
**静默返回"不存在"（退出码 128）**，导致我把 `fix/conservative-safe-fixes` 误判为"仍有价值的活分支"。

正确写法：
```bash
git ls-tree upstream/main -- .editorconfig          # 可靠
git show upstream/main:path 2>/dev/null             # 注意有些写法同样被转义
```
**教训：核对文件存在性统一用 `git ls-tree <ref> -- <path>`；判"已落地"最硬的判据是 `git ls-tree` 取 blob 哈希两两对比，哈希相同=内容逐字节相同。**

### 本次自身操作残留（已清理）
- 做 rebase 试验时用 `git checkout -B test-rebase` 在**主仓库**建了分支，被斯科发现
- 已 `git branch -D test-rebase` 删除（确认 0 个独有提交，是 chat-titles 纯副本）
- **教训：rebase 试验应在 `git worktree add` 的隔离目录里做，不要在主仓库 `checkout -B`**

### 各分支独占对象数（下次删前可直接引用）
fixbase=0、pr-assets=4（1commit+1tree+2PNG）、backup/tasks-fallback=37、pr6-elicitation 两个各 62、workbuddy-steps=66、pr3-events2=1508（几乎全是 639efeaf 的 tarball 快照）

### 附：报告产物
`/d/WorkBuddy Space/2026-12-08-07-44-19/phonebox/.workbuddy/pr-pipeline-status-20261208.md`（408 行，含逐分支决策表、实测命令、验证方法）

### 本次备份产物清单（下轮可直接复用，勿重复创建）
- 7 个 `rescue/*` tag（本地，**未推远端**）
- 本地 bundle：`../phonebox-predelete7-20261209-0341.bundle`（54MB）
- **异地 bundle**：`/c/Users/yuanl/OneDrive/phonebox-backups/`（同盘同毁风险已解除）
- PR #674 截图：`../pr674-assets/{wide-1280x720,narrow-480x320}.png`
- ⚠️ pr-assets 分支删除后 PR #674 的图链仍会 404，需先把图转存到 PR 评论换永久 URL

### 下轮读取要点（省时间）
1. 先跑 `git fetch --all --prune`，看 `upstream/main` 是否已含 35d6b777（=#1396 已合并）
2. 若已合并 → 执行阶段 2，但**必须手工解 SessionMonitor.cs 冲突**（第 1/7 提交就冲突）
3. 若未合并 → 只做与阶段 1 无关的清理：4 个死分支删除 + #1396 披露 comment
4. 判定已落地**不要**用 `git cherry` / 标题反查，用 `git ls-tree` 比 blob 哈希
