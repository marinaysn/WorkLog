# WorkLog

Personal work queue + time log. WPF desktop app, data in SQL Server.

## How it works

- **Queue tab** - open tasks grouped Now / Next / Waiting. Only tasks in **Now** can be timed: press ▶ on the task (or Start in its panel). One timer at a time; every Start/Stop is saved as a session on that task. Changing a task out of Now stops its timer.
- Click a task to see everything: details, all time sessions (editable), notes. Notes live on the task only.
- **Next step** (task panel): shows under the task in the queue; Waiting tasks also show the days waiting.
- **Note type** (Investigation / Customer reply / RD / KB): coloured tag; on a new empty note it fills in a ready layout.
- **Screenshots**: Win+Shift+S, then **Paste screenshot** (or Ctrl+V in the note box), then Add note. Saved as files in `app\Screenshots` (the database keeps only the file names), so they are **not** in the emailed backup. Each backup copies new ones to `app\Backups\Screenshots`. Moving to another PC: copy the `Screenshots` folder too.
- **✓ Done** moves the task to the **Time log** tab. **↺ Reopen** moves it back to the queue.
- **⧉ Duplicate** (recurring tasks) makes a copy in **Waiting** with the same title, WO, customer, category and details; sessions and notes are not copied.
- **Day bar** in the black header: today (or the day picked on the Time log tab) with a coloured block per session, a colour per task. Hover = task and times; click = open the task.
- **Click a gap in the day bar** to log time there. **+ New task** makes a task and its session together. Or choose from the list: open tasks, that day's tasks, then finished ones, newest first; type a title, WO or customer to narrow it. A repeated task (stand-up) is added as a separate copy for that day. Settings > **Log time list**: how old finished (6 months) and recurring (2 weeks) tasks may be to show in this list; nothing is deleted. A gap of 2 hours or less is offered whole, a longer one as 1 hour from where you click; for today it stops at now.
- **Missing time reminder** (Settings, on at 16:30): once each weekday, if under 8h, a tray message with what is missing and the gaps. Click it to open WorkLog.
- **Day strip** under Day / Start / End: the day in 15-minute slots. Grey = taken by a session (any task), can't be picked; click or drag over white slots to set Start / End. A typed time that overlaps a taken one is refused. Not checked: the timer and recurring tasks.
- Times go by 15 minutes: typed times round to the nearest quarter, and a stopped timer is saved rounded (start and end, at least 15 minutes).
- **Time log tab** - finished tasks only. Pick a day in the calendar (bold blue = days with finished work). A task shows on every day it had time: that day's hours, total hours, days worked.
- Time log **Period** dropdown (under the calendar): Today, Work week, This week, Last week, Last 2 weeks, This month, Last month (or drag over days in the calendar). One row per task per day, with a Date column. "◀ Calendar" folds the calendar away. **Copy period** copies the period as timesheet text.
- Period / week totals count all time, open tasks included.
- **Reports tab** - where the time went in a period, grouped by customer / category / WO / task / day (hours, %, bar). Click a row for its tasks, double-click a task for a read-only window with its details, all times and all notes in full (**Open in Queue to edit** opens it for changes). "◀ Period" folds the left side away. **Copy** as text, **Export to Excel** = CSV with one line per task per day.
- **Recurring tasks** (Settings) - stand-ups and repeating meetings: each chosen weekday WorkLog makes a separate task in **Waiting** with that day's session (counts toward 8h). Mark it Done after, or delete it if it didn't happen (it won't come back). Days missed while closed are made when WorkLog opens (up to 14 days back, never future days). **Paused** = no tasks while on vacation.
- **Show open tasks too** (under Period): the list also shows Now / Next / Waiting tasks that have a session in the period (future days too), with a Status column. Remembered.
- Inbox notes with a WO# attach to that task; others wait in the yellow "Unassigned notes" box on the Queue tab.

## Folders

| Path | What |
|---|---|
| `app\WorkLog.exe` | The app (single exe, no .NET install needed) |
| `app\WorkLog.config.json` | Which SQL Server to use. Default `"."` = this PC's default instance |
| `app\Backups\` | Daily backup zips (last 3 days kept; older ones are in your Gmail) |
| `app\Inbox\` | Drop note files here; they are imported automatically |
| `src\` | Source code (Visual Studio / `dotnet build`) |

## Database

- Server: `.` (this PC's default instance), Windows Authentication. Database: **WorkLog**.
- Created automatically the first time WorkLog.exe starts. Shows in SSMS with your other databases.
- Tables: `TimeEntry`, `QueueItem`, `Note`, `Category`, `Setting`.
- `TimeEntry` = time sessions, linked to the task by `QueueItemId`. `EndTime IS NULL` = the timer running now. `Minutes` is computed.
- `Note.QueueItemId` links a note to its task (NULL = unassigned).
- Times are local time.

Useful queries:

```sql
USE WorkLog;

-- this week by WO
SELECT WO, SUM(Minutes) / 60.0 AS Hours
FROM dbo.TimeEntry
WHERE StartTime >= DATEADD(DAY, 1 - DATEPART(WEEKDAY, CAST(GETDATE() AS date)), CAST(GETDATE() AS date))
GROUP BY WO ORDER BY Hours DESC;

-- what did I do yesterday
SELECT StartTime, EndTime, Minutes, WO, Customer, Category, Task, Note
FROM dbo.TimeEntry
WHERE CAST(StartTime AS date) = CAST(DATEADD(DAY, -1, GETDATE()) AS date)
ORDER BY StartTime;

-- current queue
SELECT Status, Title, WO, Customer FROM dbo.QueueItem WHERE Status <> 'Done' ORDER BY Status, SortOrder;
```

## Daily backup

- At 18:00 (Settings tab) WorkLog runs `BACKUP DATABASE`, zips the .bak into `app\Backups` and emails it to your Gmail.
- If the app was not running at 18:00, it does it the next time it starts.
- Gmail needs an **app password**: Google account > Security > 2-Step Verification > App passwords.
  Enter it in Settings. It is stored encrypted for your Windows user on this PC only, so on another PC you type it once more.
- The app must be running at 6 PM (tray icon by the clock while it runs). The X button hides WorkLog to the hidden icons (^): click the icon to open it, right-click → Exit to close it. If it is closed at 6 PM, the backup runs the next time it opens.

## Restore on any computer

1. Copy the `app` folder (or just WorkLog.exe) to the other PC and start it. It creates an empty WorkLog database.
   If that PC's SQL Server is not the default instance, edit `WorkLog.config.json`, e.g. `{ "Server": ".\\SQLEXPRESS" }`.
2. Settings > **Restore from backup** > pick the .zip from the email (or a .bak).

Or in SSMS: unzip, then Databases > Restore Database > Device > the .bak, database name `WorkLog`.

The other SQL Server must be the **same version or newer** than the one that made the backup (this PC: SQL Server 2022).
A restore always saves your current data first (`..._before-restore.zip`).

## Notes from Claude chats (Inbox)

Any `.md` or `.txt` file dropped in `app\Inbox` is imported within seconds, then moved to `Inbox\Imported`
(or `Inbox\Failed` if it could not be read). Header lines are optional:

```
Type: note
WO: 12345        (attaches to the task with this WO#)
Customer: Acme
Title: Why the report total was wrong
---
Free text...
```

`Type: queue` (with optional `Status: Now|Next|Waiting` and `Category:`) adds a queue item instead of a note.
A file with no header block becomes a note as-is.

## Build from source

```powershell
cd src\WorkLog
dotnet publish -c Release -o ..\..\app
```

Exit WorkLog (tray icon → Exit) before publishing, or the exe is locked. Starting a different WorkLog.exe (e.g. from Visual Studio) closes the hidden copy and takes over.
