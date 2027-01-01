# History storage

Duty history lives in `history.sqlite` in the plugin's config folder. Settings stay
in the JSON config. New installs create SQLite history automatically.

`HistorySession` owns the in-memory records used by the tracker, windows, exports,
and PvP updates. `SqliteHistoryStore` loads and saves them. There is one storage
backend; JSON is used for settings and recovery files.

## Manual backups

Use **Settings → History & exports → Create backup** to save a history backup.
It saves current changes first, then takes a SQLite snapshot on a background task.
The backup includes duty/player records, notes, and the pending duty. Settings and
CSV exports aren't included. **Open backups folder** opens the backup directory.

Manual backups are named `history-manual-*.sqlite` and don't need separate WAL or
SHM files. They aren't removed automatically.

**Restore backup** lists history backups in that folder. Choose one, review the
record count, and confirm that it should replace your history. Restore is available
only while logged in outside a duty, with no pending recording. It checks a temporary
copy first, including upgrading supported older schemas; the selected file stays unchanged.
An unfinished duty in the backup becomes an incomplete record at its saved checkpoint.

Before restoring, current edits are saved and a `history-before-restore-*.sqlite`
safety backup is created. If either step fails, replacement stops. The history rows
are then replaced in one SQLite transaction, keeping duty IDs and player order.
Settings and CSV exports stay unchanged. Restore may take a moment for large histories.
To undo it, restore the safety backup. If history cannot load at all, unload Noumenon
before replacing its database manually.

## Clearing history and keeping copies

**Clear all records** clears saved duties, both completed and incomplete, along with
their player details and notes. It applies to the whole saved history, regardless
of the current filters. It keeps the duty currently being recorded and your
settings. That current duty can still be added to history when it ends.

Clearing history doesn't delete CSV exports, upgrade backups, archived recovery
copies, or abandoned temporary files. These copies can still contain the old
duties, player names, and notes. An export already running also keeps the snapshot
it started with.

| File | When it's kept or removed |
| --- | --- |
| `history.sqlite` | The database stays in place. Clearing records removes saved duties, player snapshots, and player notes, but keeps the current duty. |
| `backups/history-before-v*.sqlite` | Created before supported database upgrades. After a new daily backup passes its integrity check, Noumenon keeps the five newest recognized upgrade copies. |
| `backups/history-manual-*.sqlite` | Created with the backup button. Kept until removed manually, including after clearing records. |
| `backups/history-before-restore-*.sqlite` | Safety copy created before restoring. Kept until removed manually; it can be restored with the same controls. |
| `backups/history-*.sqlite.tmp*` | Unfinished manual or pre-restore backup files. Normally removed if creating the backup fails; a process interruption can leave them behind. |
| `history-recovery-*.json` | Written after a failed or timed-out save. Compatible recovery data is loaded at startup. The current session's copy is removed after a successful save; a successfully handled startup recovery is removed too. |
| `history-recovery-*.json.stale` | An older recovery copy, kept for review rather than restored over newer history. Not deleted by clearing records or on a schedule. |
| `history-recovery-*.json.tmp` | A recovery write that didn't finish. Not loaded as history or removed by clearing records. |
| `*.csv` | Separate exports. Clearing history doesn't change them. |
| `*.csv.*.tmp` | Temporary export output, normally removed when the export finishes or fails. A process interruption can leave one behind; clearing history doesn't remove it. |

Clearing doesn't create a backup. Create one first if you want to restore it later.
Keep recovery files if a save failed or history won't load; they may contain edits that never reached the database.
Unload Noumenon before replacing the history database with a backup.

## Schema

Queue history stores the number of other players at the accepted queue pop and marks
confirmed teammates. A missing count means unknown, including older runs. Zero means
solo. Character IDs used for matching stay in memory.

Queue source, queued job and wait time are optional. A zero roulette ID means
direct registration. Older runs have no queue source, job or wait time.

For duties joined in progress, the original party's start time is optional.
It never replaces the player's own entry time or changes recorded pull timings.

Queue options and loot rule are captured at the accepted pop. A zero options
mask means none of the tracked options were on. A missing mask means unknown.
NPC helper presence is recorded separately from the queue.

New databases create schema 27 directly:

- `duty_runs`: duty records, including the pending duty and its checkpoint.
- `duty_players`: party snapshots in their recorded order.
- `player_notes`: notes saved for a player's name and home world.
- `history_state`: the write revision used to detect another database writer.

New runs store the game ContentFinderCondition ID in `cfc_id` when available.
Older runs keep a null ID and match by name for recovery and timer history.

Record IDs stay stable. Updating a duty keeps its row ID, and deleting a duty removes
its party rows. Timestamps are stored in UTC and loaded as local time for display.
Checkpoints stay in UTC. Durations use .NET ticks, and unknown scoreboard deaths
stay null rather than becoming zero.

PvE death timestamps are stored with each duty in `pve_deaths_json`. Each entry
keeps the player's name/world and elapsed time since entering the duty. The list
is copied into the save snapshot, so the worker never reads the live timeline.
It follows the same observed alive-to-dead transitions as the death count, including
deaths caught during a wipe reset. PvP doesn't create timestamp entries.

`pve_death_timestamps_recorded` is true for new PvE duties. Older records keep their
death totals and start with an empty timeline and a false flag. If an older pending
duty resumes, later observed deaths can be added, but the details still explain
that timestamps weren't recorded from the start. Backups and recovery copies
include both the timeline and its flag.

PvE pulls are stored in `pve_pulls_json`, with their number, duty-relative start/end,
and outcome. A missing start means recording began after combat was already underway
or only the wipe was observed. `pve_pulls_recorded` marks new PvE duties; older
timestamps keep a null pull number and appear as unassigned.

A pull follows observed combat, including dungeon trash. Three seconds of quiet
combat flags closes it at the first quiet observation; a brief flag drop or local
death won't split it. Wipes sample deaths before closing the pull. Death signals
arriving within five seconds of that wipe can stay with it until a new pull starts.
Reset and duty completion also close open pulls. Reloads and disconnects close an
open pull at the last saved checkpoint as interrupted. Combat already underway on
return gets an unknown start rather than an assumed link to the earlier pull.
Pending duties restored from a backup keep their pull history as interrupted too.

`pvp_roster_complete` tracks whether a new PvP scoreboard roster was fully imported.
False imports can resume after reload while automatic lookup is still active. `pvp_combat_stats_complete` records whether
the full source scoreboard also supplied teams, damage, kills, and assists. Previously
imported full rosters can gain those fields on reload. Null keeps older records
unchanged unless they already need missing scoreboard results recovered.

Player snapshots store the team, enemy/teammate relationship to the recording
player, damage dealt, kills, and assists. Missing scores and sides stay null.
Each duty stores its enemy-tracking choice, PvP mode, and the recording team's
placement. Each player also stores their own team's placement, rather than
inheriting the recorder's result. `pvp_results_complete` tracks finished player
results separately from combat scores. Older complete scoreboards get another
lookup for missing results; absent results stay null.

`pvp_lookup_finished` remembers when automatic lookup has finished, including after
the 30-minute retry window. Reloading doesn't restart it. Partial scoreboards keep
the available stats, and missing entries stay unknown. Older records get one last
lookup before they stop.

## Database upgrades

Favorites are stored per duty in `is_favorite`. Existing records start unfavorited.
Favorites are included in backups and recovery copies.

Player notes are kept separately from duty notes. Known name/world links are used
when opening them, and separate notes for linked names are shown together.
Backups and recovery copies include player notes. Clearing all records removes them too.

Each player's roster_ms stores the time observed on the party or alliance roster.
Old records and players seen only on the scoreboard have no value. Roster time
includes members who stay listed while disconnected.

For confirmed NPC runs, is_trust is 1 for Trust, 0 for Duty Support and
NULL when the registration could not be matched.

Schema 27 adds the queue start timestamp. Older records keep it blank.
Schemas 6 through 26 upgrade to schema 27. Before upgrading, the plugin saves a
complete backup under `backups/history-before-v27-*.sqlite`. If the backup fails,
the upgrade stops.

Upgrades keep existing records, IDs, player order, and the write revision. They add
missing PvP fields and remove unused development-era import tables and columns.
The backup keeps the original database. Older schemas and JSON history imports
aren't supported.

Clearing records leaves upgrade backups in place. Starting in Beta.21, the next
new daily backup that passes verification can remove older upgrade copies,
including copies made before Beta.21. Only the five newest recognized upgrade
copies are kept. Copy any older files you need outside the backups folder before
updating. Manual backups and pre-restore copies are exempt.

## Loading and settings

An existing profile requires its history database. If history can't load, the
plugin opens a storage-error screen and pauses recording and PvP updates. History
controls stay hidden until the database can load. Restore a missing database while
the plugin is unloaded, then reload it. Only a new profile can create an empty
database automatically.

Only one loaded Noumenon instance can use a history database at a time. A second
game client shows a message asking you to unload it in the first client and reload
it in the second. The `history.sqlite.lock` file stays on disk, but ownership is
released when the session finishes or its process exits; the file does not need deleting.

Startup saves settings only for a new profile or when duplicate content-type IDs
were removed, and only after history loaded successfully.

Settings saves write only the JSON settings. Duty edits and tracking events save
through the history session.

## Saving and recovery

The session copies duty/player fields into typed rows, then writes them on one
background worker. Rows are compared by value. Full saves follow completed runs,
edits, notes, deletions, and PvP updates. The 15-second save copies only the pending
duty. Queued pending updates are merged into the worker's full recovery snapshot.

Writes use transactions, foreign keys, and `synchronous=FULL`. A revision check
catches writes from another database session. History loads directly during startup.

Shutdown waits up to five seconds for queued saves. If that wait expires, the
session writes a full recovery copy and cancels further database work. An in-flight
transaction finishes or rolls back before the worker records its final revision
in that copy. Writing recovery data also takes disk time.

Failed saves are logged and leave a recovery JSON file. A recovery from the current
database revision is applied at startup and removed after a successful save. Older
copies are kept as `.json.stale` files. Conflicting or unreadable recoveries need
review. A copy without a revision is removed if it matches the database; changed
contents need review until its revision is known.

Frontline runs can store the recording player’s starting X and Z coordinates rounded to whole units. Older runs and unconfirmed starts leave both fields empty.
