# WorkBuddy on the phone

PhoneBox can show, for each [WorkBuddy](https://workbuddy.com) chat that the agent sees, how far its task list has
got (`3/7`) and what its last turn changed (`3 files · +127 −40`). The agent reads each chat's own files under
`~/.workbuddy` — task lists, change records and session status — and never asks WorkBuddy for anything, never opens
`models.json`, and never sends anything back. The chat on the computer runs exactly as it does without PhoneBox.

It is off by default. Two switches live under **Settings › General › WorkBuddy**: **Show WorkBuddy sessions**
turns the rows on, and **Show each chat's task progress and what its last turn changed** adds the progress and
change summary. A separate **Show step and file names (they are read from your chat)** switch shares the running
step's subject and the names of the files a turn changed; without it, only the counts go out. The PRIVACY row for
WorkBuddy in [PRIVACY.md](../PRIVACY.md) lists what the agent reads and what it does not.

## What it sends, and when

Three things only: the task counts (`done`, `total`), the running step's subject when the second switch is on, and
the change counts and names for the last finished turn. The description on a step is never read, the diff text and
the tool's own summary sentence are never read, and the recorded file's full path stays on the computer — only its
own name leaves. The status row on the card turns from idle to busy while WorkBuddy is doing something the agent
can see, and back when it stops.

A row that is busy or unknown — for example, a chat whose status file does not say it has finished — does **not**
show a finish or failed toast, and does **not** fire the rule trigger for "chat finished". The toast and the rule
trigger only fire when the WorkBuddy file has an explicit completion state WorkBuddy itself wrote. With WorkBuddy
5.11.3's files that state is not written, so the rows say honestly that they are busy or unknown, and reliable
finish detection has its own line on the [roadmap](ROADMAP.md#reliable-workbuddy-finish-detection). When WorkBuddy
gains such a marker, the toast and the rule trigger can fire from it without a second source of truth.

## What it does not do

The phone never answers a WorkBuddy prompt, never sends it a tool call, never asks it to do or stop anything, and
never writes to any file under `~/.workbuddy`. The chat on the computer is the only place WorkBuddy runs.
