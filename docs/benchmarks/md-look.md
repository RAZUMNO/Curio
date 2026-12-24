# MD-a: the new look, measurements

## The sidebar's numbers and covers (ts-8lt.7)

`LibraryCountsBenchmark` (Data, `Category=Performance`), on the folder benchmarks' library: 500,000 files (5% in the
Trash), 2,000 folders, 600,000 memberships, which is twice the folders and a fifth more memberships than the budget names.
Release build, Linux cloud container, 4 cores, database pages warm, median (worst) of 9, at commit b5b4146 plus this change.

| Reading | Median | Worst | Budget |
|---|---|---|---|
| The four places | 19 ms | 20 ms | 50 ms |
| All folders, with subfolders | 116 ms | 137 ms | 200 ms |
| All folders, without | 58 ms | 67 ms | 200 ms |
| 30 covers, with subfolders (the largest folders) | 37 ms | 44 ms | none |
| 30 covers, without | 26 ms | 28 ms | none |

Another run gave 93 ms for all folders with subfolders. A Debug build gave 196 ms: the budget is meant for Release.
No index was needed, so there is no `0008_counts.sql`.

- The memberships are stepped with the SQLite API directly. Through `SqliteDataReader` the same reading took 180 to
  220 ms, of which about 160 ms were the rows and about 10 ms the sets.
- A cover is read from the folder's rows up to 5,000 of them, and above that by walking the files newest first until one
  is in the folder. Reading the rows alone took 300 ms for the 30 covers. The walk is slow only for a large folder whose
  files are all old, where it passes every newer file.
- Smart folders are not in the table: each costs what reading its whole search result costs.

## The writer's update hook on a large write (ts-8lt.7)

`WriteHookBenchmark`: one statement updates 100,000 tags, which the hook does not count. Release build, same container,
median of 9. "Allocated" is on the writer's thread during the statement. Two runs each.

| `OnRow` | Median | Allocated |
|---|---|---|
| Reads the table's name as a string (before) | 23 and 25 ms | 3,200,240 bytes |
| Compares the name's bytes (now) | 21 and 21 ms | 240 bytes |

