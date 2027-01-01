# Noumenon

A duty tracker for FFXIV. Keep your past runs, see who you've played with, and look
through your stats.

Still a beta I'm sharing with friends, so expect bugs. If something looks wrong,
let me know what happened.

## Frontline spawns

Pick **PvP → Duty Analysis → Frontline Spawns** to compare starting sides on each
map. The diagrams face north. Rates count first place among finished matches played from the start with
a known result and spawn. The numbers in parentheses are sample sizes.
Colors compare against a one-in-three win rate and stay neutral below ten matches.
We use the closest starting area within 50 yalms. On Worqor Chirteh only, the
recorded team can fill in a missing position. Your saved coordinates stay intact.

## Personal activity (experimental)

Turn this on in **Settings → Privacy**. Choose **Home → Personal Statistics → Overview**
to see **Lifetime** totals for your character since you enabled tracking. A name change
or home world transfer starts a separate total. Use **Refresh** for the latest
totals or **This Session** for live numbers. A reload starts a new session and
keeps the old ones. Turning off tracking leaves saved stats available for your current character. See **History → Sessions** for dates and playtime.

Noumenon counts you as AFK as soon as the game marks you Away. Otherwise,
AFK time starts after ten minutes without game input or character movement.
Beta.19 used five minutes. Your old totals stay as recorded.
Cutscenes and loading reset the inactivity timer. Loading screens don't count
toward playtime, and timers like crafting and queueing can overlap.
GPose has its own timer starting in Beta.20. It counts toward playtime and
can overlap with AFK time. Older records don’t separate GPose from cutscenes.

**Calendar** shows recorded playtime by local day, including AFK time and
excluding loading screens. Hover over a date for the exact time. The line
below adds up each day and the six days before it, even across months.
Blank days have no recorded time. Click a day with playtime to open **Daily Recap**.
Choose a session from the dropdown or leave it on Full Day. Completed duties
and commendations count toward the day the duty started. Finished PvP matches
count even if you lost. New activity splits at local midnight. For older stays
that crossed midnight, the recap estimates how much activity fell on each day.

**Counters** shows jumps, sprints, teleports, commendations and other actions
for your character. Switch between lifetime totals and the current session.
Total distance adds walking and riding. Mounted distance includes flying.

Open **History** in Personal Statistics for places, worlds, jobs, activity totals and playtime
by local day or hour. Use **Refresh** to include your latest activity. Job
changes in one zone don't split a visit. Pick **Locations** or **Worlds** to
compare your share of playtime, then switch to **Full Table** for visit counts
and longest stays. Click **Other** in the chart or legend to jump to the grouped entries. A world visit lasts until you change worlds or end the
session. Turning on residential wards in
**Settings → Privacy** adds outdoor wards and subdivisions. No plots or room
numbers are recorded. Turning this off hides saved wards and stops recording new ones.

Teleport and Return need a detected cast followed by a zone transition.
Meals count when Well Fed appears or its timer increases. These counters are estimates.
Older sessions may be missing them.

Open **Mounts & Minions** in Personal Statistics to see your most used
companions. Sort by time, summons or last use. Mounts also have distance
and flight time. Hover over a name for all its stats. Uncheck **Include
Previous Sessions** to see just this session.
Summons are estimates. Starting a session with a minion already out adds time
without counting a new summon. Short changes between samples can be missed.
Distance is approximate. Earlier sessions without these counters won't count.

Time blocks also keep the recorded duty ID or the roulette you were waiting
for when available. Waiting time can include queues you canceled.

Your character name, home world, visits, jobs, session times and counters stay
in `activity.sqlite` alongside duty history. No routes or other players' locations
are stored. The tracker saves about once a minute and when you change areas
or jobs. Crashes can lose time since the last successful save.
Personal activity has its own backups in `activity-backups`. The first save each
week creates a copy. The last three weekly copies are kept. Turn off personal
tracking under **Privacy** before making or restoring a manual backup in
**History & Exports**. A restore replaces activity for all your characters
and saves a copy of the current database first. Manual and pre-restore
copies stay until you delete them. These files contain real character names.

To clear personal stats for this character or all characters, leave your duty,
turn off tracking and go to **History & Exports → Personal Activity**.
Noumenon saves a before-clear backup first. That copy stays until you delete it.
Duty records and personal stats can be cleared independently.

To remove the local personal database and all its backups,
turn off tracking, unload Noumenon and delete `activity.sqlite`, any matching `activity.sqlite-wal` and `activity.sqlite-shm` files,
and the `activity-backups` folder from the plugin configuration folder.

## Install

1. Open `/xlsettings` and go to **Experimental**.
2. Add this under **Custom Plugin Repositories**:

   ```text
   https://raw.githubusercontent.com/AdalithCode/Noumenon/main/repo.json
   ```

3. Save, open `/xlplugins`, and search for **Noumenon** to install it.

## Using it

Open with `/noumenon` or `/nom`. Use `/lastduty` to open your latest saved duty.

Recording is on by default. Double-click **Recording on** or **Recording off** in
Records to toggle it for future duties. You can also change it in Settings.
Your choice is saved between reloads and restarts. You can also use `/nom disarm`
and `/nom arm`.

Pick an activity on **Home** or use the menu above the tabs. Pick **All Activities**
to see everything again. Noumenon remembers your last activity and subcategory.
Under **Edit Home**, favorite the ones you use most or hide cards you don't need.
You can still get to hidden activities from the menu.

Home counts all saved runs before filters. If a roulette gives you an Extreme trial,
it shows up under both Roulettes and High-End Content, and counts once in All
Activities. Criterion Savage shows up in both High-End Content and V&C Dungeons.
Older runs with no recorded queue source still show up by duty type.

In **Roulettes → Duty Analysis**, open **Roulette Results** to see what you
got, including unfinished runs. Pick a roulette up top or leave it on All
Roulettes. Choose **Compare times** for two weekday or time windows, or
**Repeats & droughts** to see consecutive repeats and runs since each duty
appeared. Each roulette uses its own sequence within the main filters.
**Now** shows your history for this weekday and four-hour block.
Queue starts use the recorded queue time. Older runs use entry time minus the wait when available.
**Queue Times** shares those time filters. Its total averages the wait plus
time in duty for full clears with a recorded wait.

**Trust & Duty Support** has its own spot on Home. Pick **All NPC Runs** to
include runs where we couldn't tell which menu you used. To see those runs
alongside regular duties, check **Include NPC runs** in Standard PvE.
Under **Duty Analysis → NPC vs. Players**, compare full clears of the same
duty against recorded player queues, including roulettes and premades.

Changing activities affects the five tabs below. Recording, the timer, exports,
and your settings still cover your whole history.

- **Records:** past runs, players, deaths, wipes, notes, and PvE death timestamps
  grouped by pull. Click a duty for details; right-click to favorite, edit, or delete
  it. Starred duties are easy to spot, and **Favorites only** filters to those runs.
- **Statistics:** your recorded encounters grouped by race, gender, job, status,
  home world, and datacenter. **Unique players** gives each person's average
  equal weight. PvE deaths and PvP deaths per minute are separate.
- **Duty Analysis:** run times, wipes, a day/time heatmap, and recent versus overall
  performance. Type a recent-run count, use -/+, or pick 5, 10, 25, or 50.
- **People:** players you've met, how often you've met them, and your shared duty
  history. Double-click a player for their profile, or open their history in a
  separate window. Right-click to add a player note; notes follow known name/world
  links and appear in their details. Choose their most observed or most recently
  seen race in Settings.
- **Overview:** milestones, streaks, and your lifetime PvP totals and personal bests.
  **Today** shows saved runs started today in your local time: duty counts, time,
  your deaths, players met, and PvP results. New players have no earlier encounter
  in your saved history. Choose which rows to show under **Overview → Customize → Milestones → Today**.

While you're recording a duty, **Records** shows an **In progress** strip with
the timer, your job, player count, wipes, and known deaths. Click it to see the
players and details recorded so far. These update during the duty; editing
becomes available after it ends.

Overview, Statistics, and Duty Analysis show one category at a time.
Pick one on the left or use the dropdown at the top in smaller windows.

In **Statistics** or **Duty Analysis**, open **Filters → Count players** to include
everyone, leave yourself out, count each player once, or exclude yourself and
confirmed queue partners. These presets keep your other duty and player searches.
Noumenon remembers the last preset you pick. **Clear all** keeps that preset and clears temporary filters.

Use **Customize** above a table to show or hide columns and drag names to reorder them.
Statistics tables share a layout across activities. If a table isn't visible yet,
use **Overview → Customize → Table Columns**.
Party Overview has its own Customize button in Detailed view.

Open **Filters** next to **Settings**. The number shows how many filter
groups apply to this tab. Close the drawer to keep your selections, click an
active filter to remove it, or use **Clear all** to reset filters across tabs.
Your current activity stays selected.

Use **Saved filters → Save current filters** to name a setup. Pick its name
to bring back the activity and filters, or **Edit** to rename, overwrite or
delete it. Last 7 Days keeps moving. Custom dates stay fixed. Your Count players
preset stays separate. Anonymous mode hides the menu since names and searches
can include player details.

Recent performance compares completed
runs entered from the start, using those same filters. Overall includes the recent
runs too, and unknown death counts are excluded from the death average.

Open **Settings** at the top right. Search for a setting or pick a category. Use the dropdown in smaller windows.
Use **Edit Home** to favorite or hide activity cards. **Integrations** has both plugin links, PlayerTrack imports and the option to record PvP opponents.
**Settings → Duty Recording** turns recording on or off. Recording includes alliance members and all supported duty types, including Trust and Duty Support.
Explorer Mode is skipped. Filters only change what you see. You can still choose
which duties show the timer and Party Overview.

The introduction appears once. Read it again under **Settings → Help**, where
you'll also find the repository, issue-report links and Reset all settings.

## Party Overview

See who's in your duty, their job and world, and how many past duties you've
shared. Click someone to open their history. Party and alliance members have
separate tabs, and you can resize the card.

Under **Settings → Party Overview**, choose a chat message, automatic opening,
both, or neither. Pick which duties show it, whether to include new players, and
whether it opens in Roster or Detailed view. Detailed view has configurable
columns, including optional PvP stats. The chat link toggles the card open or
closed, and the card closes when the duty completes.

## Anonymous mode

Use **Settings → Privacy** to replace character names with Player 1/Player 2 or
job labels such as WHM 1. Labels stay consistent across views, and you can hide
home worlds beside players too. Group statistics still use the original records.

Notes and record editing are hidden while Anonymous mode is on. Your local history
and backups keep the real names. New CSV exports are anonymized automatically in
this mode. **Anonymize CSV exports** under History & Exports also works on its own.
Anonymous exports use game duty names when available and replace unrecognized
labels with **Custom duty** or **Unknown**. Check timestamps and party details
before sharing. Existing files stay unchanged.

## PvP

Install and enable [PvP Tracker](https://github.com/wrath16/PvpStats) for PvP
recording. Without it, PvP recording stays disabled. You don't need to untick
anything, and PvE still works.

Frontline, Crystalline Conflict, and Rival Wings are supported. Player details
show teammates and opponents, scores, and results, including 1st/2nd/3rd in
Frontline. Choose **Customize** above the scoreboard for the PvP stats you want, including damage, kills,
assists, deaths, damage taken, healing, and per-minute values.

Results can take a few minutes to appear. If a record is marked with a red **[!]**,
open its details or right-click it and choose **Fix missing data**. You can correct
the recording character, player list, and missing PvP information. Leave scores
you don't know blank.

## Player name changes

Optional [PlayerTrack](https://github.com/Infiziert90/PlayerTrack) support uses its
name and home world history to connect players to their new names. Enable
PlayerTrack, then use **Import PlayerTrack name changes** under
**Settings → Integrations**. Import again to pick up changes it learns later.
Saved imports keep working if PlayerTrack is disabled.

## Screenshots

### Records and duty details
<img width="1178" height="531" alt="image" src="https://github.com/user-attachments/assets/7aff110a-25bf-4993-a4ed-fc3df44ae073" />

### People and filters
<img width="1170" height="753" alt="image" src="https://github.com/user-attachments/assets/a73c2580-7bb6-4565-8f53-229e392a8593" />

### Statistics
<img width="1176" height="511" alt="image" src="https://github.com/user-attachments/assets/418a15d5-152f-4424-bff0-42b009936e2d" />


### Duty Analysis
<img width="1173" height="770" alt="image" src="https://github.com/user-attachments/assets/f1ed6fe9-ee48-44c8-92cf-9ddf5f7cd3e7" />

## History and updates

Noumenon checks the drive holding your history once a minute while you’re logged in.
You’ll see a warning below 2 GiB free and another below 500 MiB. If space runs out,
free up space before closing the game. If duty history fails to save, Noumenon
tells you whether it saved a recovery copy and retries every 30 seconds.
You can also click **Retry save**. Wait for the saved message before quitting.
If personal tracking stops, reload outside a duty once history is safe.

History is stored locally. Backups, restore, CSV export, and **Clear all records**
are under **Settings → History & Exports**. Clearing records keeps your current
duty, settings, CSV exports, and older backup/recovery copies.

**Backup retention change in Beta.21.** Noumenon keeps seven daily backups.
After a new daily backup passes its integrity check, Noumenon deletes all but
the five newest recognized upgrade backups, including those from earlier versions.
Before updating, copy any older upgrade backups you want to keep outside the
backups folder. This cleanup leaves manual backups, pre-restore copies and
recovery files alone.

<details>
<summary>Going back to Beta.15 after installing Beta.16</summary>

If you updated directly from Beta.15, Noumenon saved a copy of your history
before the update. Save another backup in **Settings → History & Exports**
before switching back so you can keep your newer runs too.

After reinstalling Beta.15, choose Restore on the history error screen and
select the history-before-v25 backup from the day you updated. That copy
only contains runs from before the update. Keep your newer backup for
when you return to Beta.16.

</details>

<details>
<summary>Going back to Beta.14 after installing Beta.15</summary>

Beta.14 can't read the newer history database. Before switching back, make a
backup in **Settings → History & Exports** and keep it somewhere safe.
After installing Beta.14, use the restore option on the history load error
screen and choose the automatic `history-before-v20-*.sqlite` backup.
It only includes runs saved before the update. Keep the newer backup for
when you return to Beta.15.

</details>

Update through `/xlplugins`. If an update gets a file-in-use error, disable
Noumenon, restart the game, update it, then enable it again.

## What did I queue for?

Open a run in **Records** to see which roulette you queued for, your job at
registration and how long you waited. If you joined in progress, you may also
see how long the group was there before you joined. These details depend on
Noumenon seeing the queue pop.

When you register through Trust or Duty Support, the party label shows which
mode you used. If the registration is unclear, you'll see NPC helpers.

Hover over a name in the party list in PvE duty details to see roughly how
long they were on your roster. A disconnected player still counts while
listed. Older runs won't have these numbers.

## Who did I queue with?

Open **Duty Analysis → Queue Groups** to compare solo runs, exact groups,
teammates, or party sizes. Pick a stat and set the minimum number of runs
with that stat recorded. For clear times, try filtering to one duty first.

If you queue with two friends, that counts once for the trio and once for
each friend's teammate stats. It doesn't count as a duo. Missing a teammate?
That run still counts toward party size, but stays out of exact groups.
Older runs with no queue info stay unknown. Trust, Duty Support and custom
matches without a queue pop also show up as unknown, even if you went in alone.

Use **Queue type → Premade** to filter to a group, size, or teammate.
Leave it on **All queues** to keep solo runs in the comparison. Win rate and
completion differences are in percentage points.

Queue Groups includes every confirmed teammate in the matching runs, even
when you exclude frequent players from player statistics.

Table colors compare a value to the filtered average. Hover over it for the numbers.
Change the colors or minimum sample size under **Settings → Appearance**.
The Compare chart uses all-time rates by duty and role. Date and queue filters
change which runs you compare. Teammate and frequent-player exclusions also
apply to the all-time rates.

When a queue pops, Noumenon uses character Content IDs in memory to match
your party to the duty roster. It discards cancelled snapshots. The queue
feature saves the number of people you queued with and a flag on matched
players. It doesn't save those IDs in your history.

## Known issues and limits

- **English only.** Use the English game client. Other languages aren't supported.
- **Home worlds.** Filters and stats use the in-game world list. If unavailable,
  Noumenon uses a built-in list for NA, EU, OCE, and Japan.
- **Death counts can miss things.** Tracking depends on what your client sees.
  Deaths outside object range may be missed; that behavior still needs live testing.
- **PvP scoreboards can be partial.** Available stats are kept, but some players or
  scores may stay unknown after automatic lookups finish.
- **PvP edits can be updated later.** PvP Tracker may update manually edited values
  if more results arrive.

Actual crash/disconnect recovery still needs live testing. The automated recovery
checks passed, but that isn't the same as testing a real game crash or disconnect.

Found something else? [Report it in Issues](https://github.com/AdalithCode/Noumenon/issues)
with what happened and how to reproduce it if you can.
