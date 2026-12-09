# Those Damn Mods — design notes

*How it works and why. For installing and using it, start at [README.md](README.md); for what to verify in game, [IN-GAME-CHECKS.md](IN-GAME-CHECKS.md).*

A librarian for a Penumbra library that has outgrown Penumbra's own window.

Penumbra manages mods well. What it cannot tell you is which of your eight hundred mods no
collection has enabled, which are re-imports of each other, how long something has sat there
unused, which you could download again if you deleted them, where the disk went, or how to file
the lot by author or type. Nor can Glamourer tell you whether the outfit you just saved will
actually have its mods switched on when you wear it. This does all of that.

**`/tdmods`** opens it. **`/tdmd`** is the short form.

## What works now

- **The whole library in one table.** Name, author, version, type, size on disk, how many
  collections use it, and where it sits in Penumbra's folder tree. Sortable by any column,
  filterable by name, author, folder, type, whether anything uses it, and when it arrived —
  by band ("over two years", with the count), or newest and oldest first in one click. Mods with
  no date sink to the bottom either way rather than being treated as though they arrived in 1970.
- **Types worked out from what a mod actually changes.** Gear down to the body slot, hair, faces,
  tails, skeletons, animations, VFX, housing, UI, shaders and the rest — read from the game paths
  a mod replaces rather than from its name. On the library this was built against it placed 852 of
  854 mods; the two it could not are genuinely empty mods, which it says so about.
- **Unused mods, in two tiers.** Tier one is a fact out of Penumbra: switched off in every
  collection. Tier two is a judgement: switched *on*, but only in a collection nothing is assigned
  to and nothing assigned inherits from, so the game never loads it. Every row carries the sentence
  explaining itself, and the second tier is never selected in bulk — an unassigned collection may
  just be one you are between characters on.
- **How old each mod is.** Import dates come out of Penumbra's own LiteDB file, read from a
  byte-for-byte copy so its live file is never opened by us at all. Banded into this week, this
  month, three months, six, a year, one to two, over two.
- **Which collections anything actually uses.** Penumbra's API says nothing about assignments, so
  this reads `active_collections.json`: the scalar slots, every individual assignment, and
  inheritance followed to any depth. On the library this was built against, **3 of 16 collections
  are assigned to anything** — the other thirteen include one with 490 mods switched on.
- **Folders that are not mods.** A directory with no `meta.json` is invisible to Penumbra while
  still taking up disk. They get listed.
- **Mods that would not read.** Hand-edited or truncated JSON is reported per mod rather than
  taking down the scan, and such a mod is deliberately left out of later duplicate comparisons —
  not knowing its full file set means it cannot honestly be called a copy of anything.
- **Filing the library into folders.** Four schemes — by author, by when it arrived, by what the
  mod changes, by which collection uses it. Penumbra's tree gives each mod exactly one path, so the
  schemes are alternatives rather than layers: picking one replaces the arrangement that was there.
  Which is why nothing happens until you have read the diff.
- **One folder at a time, or all of them.** A scheme can be pointed at a single folder of
  Penumbra's tree and everything below it, so you can sort the two hundred mods in `unsorted` by
  author without touching the six hundred that are already where you want them. The picker only
  offers folders that actually hold something, with the count. Mods outside the scope appear in the
  diff as out of scope rather than silently vanishing from it.
- **Folders another plugin owns are never touched.** `Heliosphere` is protected out of the box, and
  not as a courtesy: that plugin puts its own downloads there and finds them again by where they
  are, so re-filing them by author would be this plugin rearranging another plugin's shelves. Add
  your own in the settings. Matched by whole folder names, so a folder of yours called
  `Heliosphere outfits` is still yours to sort. The clean-up's own `_Unused` folder is protected
  from the sort schemes too, whether or not you list it — otherwise filing by author would quietly
  undo every clean-up you had ever done, since a mod put aside under `_Unused/` still has an author.
  Taking something back *out* is deliberately exempt: a guard that refuses to undo itself is a trap.
- **The diff.** Every mod, what it is now, where it would go, and for the ones not moving, why —
  grouped and counted, because "why didn't it move the mods I'd already filed" should answer itself.
  Untick any row. Filter. Then apply.
- **One click back.** Before anything is sent, where *every* mod sits is written to a snapshot —
  not just the movers, because a plan whose collision handling nudged something it was not asked to
  touch could not otherwise be undone. Ten are kept. Restoring is itself previewed and itself
  snapshotted, and it skips any mod that has been moved since, which is the difference between an
  undo and overwriting whatever happened afterwards.
- **It leaves your own filing alone.** Penumbra records whether a mod has ever been filed or
  renamed by hand. By default the ones you filed yourself are not touched, and a name you changed
  is kept whichever mode you are in. A mod you renamed meant it.
- **Duplicates, three kinds of them.** Byte-identical re-imports; mods with the same name and
  author where one is a newer version; and mods switched off everywhere whose files are already
  covered by something that is switched on. Each group names a keeper, which you can change, and
  says how much deleting the rest would give back.
- **And it finds them without reading your library.** Two mods are only ever opened if they
  already replace exactly the same game paths with files of exactly the same sizes — then a size
  plus 64 KiB from each end of each file, and only then the whole thing. Identity spans every
  option of every group, plus file swaps and metadata edits, because two mods with the same
  textures and different EQDP edits are not the same mod and deleting one breaks the game.
- **Clean-up that is not deletion.** Switch a mod off in every collection it is on in, then file it
  under `_Unused/` in front of whatever folders it was already in — so taking it back out is the
  prefix coming off. Which collections each mod was switched on in is written down before anything
  is sent.
- **Deletion as a separate, deliberate step.** Only for a mod already switched off everywhere *and*
  already filed away, enforced by a ticket read off the scan rather than by the button. Then a
  Ctrl-held button, and above five mods the count typed out.
- **And nothing is deleted that is not already in a backup.** Every mod on the way out is packed
  into its own `.pmp`, all of them into one zip, before Penumbra is asked to remove anything. A
  `.pmp` here is a verbatim zip of the mod's folder — which is exactly what Penumbra's own mod
  backup writes, so taking one out of the zip and importing it reinstalls that mod. Penumbra
  imports one mod per archive, so it is the `.pmp` you hand it, never the zip around it. Nothing is
  re-serialised on the way out: a backup that rewrote a mod's own JSON would be trusting this
  plugin's parser with the only remaining copy.

  Each `.pmp` is then opened again and checked for the `meta.json` Penumbra refuses an archive
  without, the finished zip is reopened and its entries compared against what was written, and a
  mod that fails any of that is **not deleted** — the gateway is handed the set of mods the archive
  actually accounted for, so a backup that quietly skipped one costs that mod nothing. A
  `backup.json` inside records which `.pmp` came from which mod folder, so restoring never depends
  on reading a file name. A dry run packs the mods up too, because the backup is the part of a
  deletion that can actually fail.
- **One ranked list, instead of four tabs of evidence.** Unused, duplicated, re-downloadable and
  large are four signals about the same question, so they are scored into one queue with the
  biggest and most certain at the top. Every row carries each reason with its weight, so a
  confidence of 80 can be read rather than taken on faith. A mod Penumbra has starred, or one
  under a protected folder, never enters it however well it scores.
- **Whether you could get it again.** A mod's `Website` is matched against a table of 24 known
  hosts and reported as managed by another plugin, linked to somewhere that still exists, findable
  by name and author, or gone. That last one is the point: a mod with no author, no website and no
  other copy is the one deletion is irreversible for, and it is pushed *down* the queue rather
  than up it.
- **Penumbra's own markings are honoured.** The star, the note and the local tags are read out of
  its database and shown, and a starred mod is never offered for clean-up. It is the only explicit
  instruction in the whole library; a librarian that ignored it would be no use.
- **Files no mod actually loads.** A sweep of every mod folder for what no option refers to:
  source art (`.psd`, `.blend`, `.zip`), spare textures, preview images, Penumbra's own `.bak`
  files. Classified rather than lumped together, because deleting a `.psd` is not the same
  decision as deleting an unreferenced `.tex`, and backups and previews are excluded from the
  reclaimable figure entirely. On the library this was built against: **1.4 GB of 143.8 GB**,
  which is worth knowing precisely because it is less than it sounds.
- **Putting a mod back.** Any mod inside any backup this plugin wrote can be reinstalled from the
  window: the `.pmp` is extracted to a temp file, handed to Penumbra's own importer, and deleted
  again. The archive is read for what it really contains rather than trusted to match its
  manifest, so a hand-made zip still restores and a manifest that lies does not.
- **What changed since the last scan.** Every scan is recorded, and from the second one onwards
  this reports what arrived, went, was renamed, re-filed, switched on or off, starred or grew —
  against the previous scan or any of the last thirty. A size change is only reported when nothing
  else explains it and the difference is over 64 KiB, so a rename does not read as a resize too.
- **Tags written by a local model, if you want them.** Entirely optional and off by default.
  Points at Ollama or any OpenAI-compatible server you are already running, sends a mod's name,
  author, description and a sample of the game paths it changes, and stores 3–6 lowercase tags
  with the model and prompt version that produced them. Penumbra's API has no call that writes a
  tag, so these live in the plugin's own file and never touch `meta.json`.

  **The endpoint must be a loopback address.** What gets sent describes your private library, so
  anything that is not this machine is refused outright unless you deliberately turn that limit
  off in the settings, and the refusal says why rather than failing quietly.
- **Which of your Glamourer outfits will actually look right.** A design says "wear these twelve
  things"; a collection says "these mods are on"; whether the two agree is buried in several
  hundred mods' worth of game paths, and neither plugin can tell you. This joins them up.

  An item is matched to a mod through its model set, not its name: the game's `Item` sheet gives
  every item a `ModelMain` whose low 16 bits are its set, and a mod that changes that item has
  paths under `chara/equipment/e<set>`, `chara/accessory/a<set>` or `chara/weapon/w<set>`. Which
  collection each design will really be wearing comes from Glamourer's automation set naming a
  character and Penumbra assigning a collection to that same name.

  The finding is comparative, and that is deliberate. "A mod for this exists but is switched off"
  was the obvious reading and it is nearly useless — it fires on 751 of 1,063 pieces across 204
  designs, because a wardrobe of outfit mods replaces the same few model sets over and over. So
  every collection is scored against every design instead, and the right one announces itself:

  | design | will use | best fit |
  |---|---|---|
  | `cyberpunk` | `Demon` 0/5 | **`cyberpunk`** 4/5 |
  | `2026 Crafter` | `Demon` 0/4 | **`Alice 2026`** 3/4 |
  | `maxtac` | `Demon` 0/7 | **`cyberpunk`** 6/7 |

  On the library this was built against, 175 of 204 designs would be better dressed by a
  collection other than the one that will be live — because only 3 of 16 collections are assigned
  to anyone. Each piece is reported as modded here, modded in another collection, owned but
  switched on nowhere, or the game's own; a design naming a mod outright is held to it.
- **Export.** A markdown summary to read and a CSV of every mod to sort elsewhere.
- **`/tdmods probe`.** Reports exactly what Penumbra will and will not tell us, and writes the raw
  findings to a file for pasting into a bug report. It also runs itself, quietly, after the first
  scan of a session — see below.

Nothing is switched off, moved or deleted without a preview you have read and a button you have
pressed, and dry run is on by default.

### The backup records where each mod belonged

A backup that puts the files back and leaves everything switched off is the half of an undo that
looks like all of it: Penumbra shows the mod again, and nothing loads. So the zip carries, per mod,
the collections it was switched on in before it was filed away — by id, which is what a restore
sends, and by name, which is the only part a person recognises and the only part left when a
collection has since been deleted.

The timing is the interesting constraint. A mod is only deletable once it is switched off
everywhere, so at the moment of deletion there is nothing live left to read: the sole account of
where it used to be on is the one the clean-up wrote when it switched it off, in the layout
snapshots — **which keep only the last ten, while a backup zip is kept forever.** Left where it
was, the record would quietly outlive its usefulness: delete a mod today and ten clean-ups later
the zip could still put the files back but no longer knew where they belonged. So it is resolved at
delete time and copied into the manifest.

`PriorUse.Resolve` is pure and tested, because the failure mode is not an error message — it is
switching somebody's mod on in a collection they had deliberately turned it off in. The newest
record wins outright rather than merging: a mod filed away in March, taken back out, and filed
again in June was on in whatever June found, and merging would re-enable it somewhere it had been
turned off in between. An entry that exists and is **empty** is an answer, not a miss — stopping
there is the point, because looking further back would find an older, truer-looking list and act on
it. That case is tested, and confirmed to fail when the distinction is removed.

On restore, **"Switch them back on where they were"** is ticked by default. It runs as a second
pass after every import, not alongside — Penumbra has to have finished reading a mod before it can
be switched on in anything, and doing both in one frame asks about a mod it may not have
registered yet. Each collection is a separate call reported on its own: a collection deleted since
the backup is skipped and named, while the mod's other assignments still go back. A mod back on in
two of its three former collections is reported as restored but incomplete, which is more use than
calling it a failure.

The restore table gained a **"Was switched on in"** column, which distinguishes the three real
states — a list of collections, "not recorded" for a mod filed away by hand or backed up before
this existed, and an empty record meaning it genuinely was on in nothing. Finding that out after
pressing the button would be too late.

Writer and reader have to agree on field names, and nothing else would catch a mismatch: it
produces no error anywhere, every mod just comes back switched off. `BackupRecordTests` writes a
real zip with real files, reads the manifest back, and asserts the reader's own source names the
same fields — confirmed to fail when the writer's field is renamed.

### Getting rid of a mod is two steps, and the UI now says so

The first thing said about this plugin after it loaded was that it was very unclear how to
delete. That was fair, and it was not a missing feature: every piece was on screen already. A
tick column, a button that switched mods off and filed them under `_Unused/`, and further down a
collapsed header holding the real delete. What was missing was any sentence saying those were
stages of one job, or that the second refuses every mod that has not been through the first.
Someone who ticked a mod and went looking for a delete button found one that would not light up
and nothing explaining why.

So the shape of the job is now stated above the controls for it, with live counts, a tick against
each stage the selection has reached, and a last line naming the single next thing to press. The
delete section is headed "Step 2" and starts open rather than collapsed.

The ranked list had the matching problem from the other side: a tab called **Safe to delete** that
could not delete, leaving the reader to go and find the same mods by hand somewhere else. It now
ends in **"Put these N aside"**, which ticks exactly the mods shown — the confidence slider and
the no-source filter included — in the tab that acts, and takes you there. The reading and the
doing are one motion.

### A bug worth a test

An explainer paragraph was added to the small method that counts mods for a tab's *label* rather
than to the tab body beside it. Tab labels are built while the tab bar is being laid out, so ImGui
drew that paragraph wherever the cursor happened to be — and the result was three tabs' worth of
prose stacked on top of itself in a band across the top of the window.

Nothing about it looked wrong in the source: it compiled, every test passed, and the only way to
see it was to load the plugin and look. `LabelTest` now makes the rule mechanical — a method whose
name ends in `Label` or `Count` under `Windows/` may not contain an `ImGui.`, `ImRaii.` or
`UiHelpers.` call. It was confirmed to fail, naming the file and the method, by putting the
original bug back.

(The same screenshot also showed text overlapping for a second, unrelated reason:
`PushTextWrapPos` takes an absolute X in window coordinates, not a width. Passing it the available
width put the wrap point left of the cursor, so each wrapped line drew over the one before it.)

## Finding your way around

Seven tabs, led by one that tells you what to do with the other six.

| | |
|---|---|
| **Start here** | The library in figures, then one card per thing worth doing — what it found, in a sentence, and a button that takes you straight there. Nothing to find out first. |
| **All mods** | The whole table. |
| **Free up space** | Everything about reclaiming disk, as four views of one question: the ranked queue, what nothing uses, what is a copy of what, and files no mod loads. |
| **Sort into folders** | The four filing schemes, the diff, and one click back. |
| **Outfits** | The Glamourer check. |
| **Since last scan** | What moved between two scans. |
| **Problems** | Where each reading came from and whether it worked, then the mods that would not parse. |

That arrangement replaced eight flat tabs each named after the thing it computed — `Unused`,
`Leftovers`, `Changes` — which only reads as a menu if you already know what the plugin does. The
four that were all about reclaiming space are one tab now, because choosing between them is a
second question rather than the first one. Every tab opens with a sentence saying what it is for
and what its buttons will do, and the scan reports itself as "reading mod folders" rather than as
`ReadingDisk`.

## What it costs, on a real library

Measured on the library this was built against — 854 mods, 142.5 GB of files that `meta.json`
actually references, across 39,682 files:

| | |
|---|---|
| Reading every `meta.json` | **540 ms** — 854 mods, 23,577 containers, 116,264 game paths |
| Sizing every referenced file | **4.0 s** — one `FileInfo` each, no file opened |
| Finding duplicate candidates | **30 ms** — leaves 23 groups, **47 mods of 854** that would be opened at all |
| Same name and author, differing version | **1 ms** — 7 families |
| Covered-by-something-else | **35 ms** over all 854 as candidates, through an inverted index rather than pairwise |

So the expensive-sounding part of the feature reaches 5% of the library, and the rest of a rescan
is skipped outright: each mod is stamped with its `meta.json` size and timestamp, its file count,
its total size and its newest file, and a matching stamp means nothing is parsed and nothing is
hashed. The settings window shows how many mods a scan reused.

**Scan is a full rescan**, though — it clears those stamps and reads everything again, because a
button that quietly reused yesterday's answer is a button you cannot trust after changing something
by hand. The header reports how long it took, so a warm two-second rescan is distinguishable from
a button that did nothing.

Two numbers worth knowing for what they say about a real library rather than about this plugin:
**37 files that mods reference are not on disk**, and the mod folders hold more files than
`meta.json` mentions — 46,934 against the 39,682 game paths they serve. The first lands in
Problems. The second is why "size on disk" and "size of what this mod actually changes" are not
the same number: **143.81 GB in the folders against 142.12 GB referenced**.

That gap is smaller than it looks, and worth stating plainly because the opposite was assumed
here first. "46,928 files on disk, 39,682 referenced" invites the conclusion that seven thousand
files are spare; 39,682 is a count of *game paths*, not of files, and one file can serve several.
Measured properly, the sweep finds **1.4 GB** worth reclaiming — not the tens of gigabytes the
first reading suggested. The 5,450 `.bak` files Penumbra writes are correctly excluded from it.

## How it reads your library

Penumbra's API gives the collections, the per-mod settings, the folder tree and the changed items.
It does **not** expose author, version, description, tags, import date, favourites or local tags —
so those come off disk.

Every mod here is `meta.json` FileVersion 4, which inlines both the mod's own file data and its
option groups, so one file read per mod gives the complete picture. 854 mods parse in under half a
second. The older layout, with `default_mod.json` and `group_*.json` beside `meta.json`, is still
supported as a fallback.

Penumbra's config folder is derived as a sibling of this plugin's own, not hardcoded, so a portable
install or XLCore on Wine works too. There is an override in the settings if that ever fails.

### Reading `mod_data.db` without disturbing it

Import dates live in a LiteDB file Penumbra keeps open for writing the whole time the game runs.
Three rules make reading it safe:

- **The copy, never the original.** Penumbra's file is copied through a `FileStream` asking for
  `FileShare.ReadWrite | FileShare.Delete`, and the *copy* is what LiteDB opens — read-only.
  `File.Copy` is no good here: it asks for a stricter share than the handle Penumbra holds, so it
  fails on a running game, which is the only time anybody will use this. Read-only matters too,
  because otherwise LiteDB will happily rebuild a file it thinks needs it.
- **One file knows LiteDB exists.** No LiteDB type appears in a field, a base type, or anything
  reachable from outside `LocalDataSnapshot.cs`. If `LiteDB.dll` ever failed to reach the packaged
  zip, the result is one caught exception and an "import dates unavailable" note — not a plugin
  that refuses to load over a column in a table.
- **Wrong units are caught, not displayed.** Penumbra stores unix milliseconds. Read as seconds,
  every date in the library would land near 1970 and the Added scheme would file eight hundred mods
  in one folder. If the newest date in the library predates 2015, dates are withheld and the
  Problems tab says why.

Penumbra's database remembers every mod it has ever seen, not just the ones you still have: 3,369
records sat behind 854 mods here. The health block says both numbers, because showing only the
first reads as a counting error.

**This plugin never writes inside Penumbra's config folder or its mod directory.** Its own files
live in its own config folder, and every write goes through a temp file and a move, so an
interrupted write leaves the previous file intact.

## One door

Exactly one file — `PenumbraGateway.cs` — may change anything in Penumbra. It is the only file
allowed to hold a mutating IPC subscriber or to name one, and every call through it checks a pure
precondition first, logs what it sent, and returns what Penumbra answered.

A test scans every source file for the calls that can change something and fails if one appears
anywhere else, per file *and* per token: `PenumbraIpc.cs` may subscribe reads, and that is all it
may do. Four self-checks make a vacuously green run impossible — the matcher is proved to still
bite, the scan is proved to have read the sources, the gateway is proved to still exist, and every
exemption is proved to name a file that is really there.

That test was run red four ways before being trusted, and the procedure is written into its own doc
comment so it can be repeated: paste an offending subscriber into a tab file, rename the gateway,
point the root finder at nothing, and typo one banned token. Until all four had been seen to fail,
it was decoration.

Five calls go through that door: setting a mod's folder path, switching it on or off, reloading it,
deleting it, and — since restoring from a backup exists — installing one from an archive.

### And one named exception to never writing in your mod folder

For everything else, **this plugin does not write inside Penumbra's mod directory at all**, and the
same test enforces it by banning `File.Delete`, `Directory.Delete` and `Directory.Move` outside the
files that are allowed them by name.

The spare-file sweep is the single exception, and it is `FileSweeper.cs` alone. It is the only file
in the plugin that may remove anything from a mod folder, and what it is allowed to remove is
narrowed twice: the caller's list is filtered down to source art and unreferenced files whatever it
asked for, every mod is packed into a verified backup first and skipped entirely if the backup
could not account for it, and each path is re-checked at the moment of deletion to be really
underneath the folder it claims to be in.

## Settling the API without being asked

Two things about Penumbra's API cannot be read from its source, and until both are settled the
gateway refuses to send anything. Both used to be a command the user had to know to type, which
made the plugin's own readiness their homework. Both now happen on their own, after the first scan
of a session, and can be turned off in the settings.

**`SetModPath`'s argument order** is checked with a call that cannot change anything: Penumbra is
asked to put a mod exactly where it already is. The interesting part is what counts as a pass. It
answers `Success`, not the `NothingChanged` that was expected, and demanding the latter left the
order permanently unconfirmed on a real install — keeping the whole plugin read-only over a reply
that was never wrong, only differently worded. So the mod's path is read back afterwards and
**that** decides: a wrong argument order cannot both be accepted and leave the mod exactly where
it was. It would have been refused as a missing mod, or filed it somewhere else.

**`TrySetMod`'s flag** has no safe no-op — every call either switches a mod or changes what it
inherits, and which of the two is precisely the unknown. So the plugin picks a collection it can
prove the game never loads: unassigned, inherited by nothing, and with something switched on to
switch off. Given a choice it takes the one with the least in it, which on the library this was
built against means a collection holding one mod rather than one holding 490. It reads the mod's
state, calls the flag false, reads what moved, puts it straight back — and **records nothing
unless putting it back verified**. If no collection qualifies, it says so and stays read-only
rather than reaching for one that is in use.

That choice is the one part of this that could touch something live, so it does not live in the
probe. It is `UsageAnalyser.SafeToExperimentIn`, pure and tested, and the cases it is tested
against are the ways it could go wrong: a collection something is assigned to, one an assigned
collection inherits from, the one Penumbra currently has open, and one with nothing switched on
are each refused by name.

## Two things it would not guess

Two details of Penumbra's API are not in its published documentation, and both are dangerous to get
wrong:

- **What order `SetModPath` takes its arguments in.** Wrong, every call either harmlessly fails to
  find the mod or finds some *other* mod and re-files that one instead.
- **What `TrySetMod`'s flag means** — `enabled`, or `inherit`. They are opposites in effect. Read
  as the wrong one, switching a mod off would instead stop it inheriting and leave it on, across
  eight hundred mods.

Both are now settled, and not by guessing. They were read out of the `Penumbra.Api.dll` actually
installed on this machine — the argument order recovered from the compiled IL of the wrapper
methods, and the flag's meaning from Penumbra's own doc comment on `TrySetMod` ("try to set the
enabled state of a mod in a collection") together with the existence of a separate `TryInheritMod`
for inheritance. Both agreed with what the gateway was already sending.

Because a binary read on one machine is still evidence and not proof, the plugin confirms both at
run time before its first change, by itself, with two checks that cannot alter anything:

- it asks Penumbra to set a mod's path to **the path it already has** — the right order reports
  nothing changed, the wrong order cannot find the mod;
- it asks both `TrySetMod` and `TryInheritMod` about a mod folder that does not exist, which
  answers whether both calls are registered and changes nothing either way.

Those run automatically and are remembered, so it is a once-per-install cost rather than a chore.
If either does not come back clean the gateway refuses to send anything at all, reading carries on
unaffected, and the header says so rather than letting a button fail quietly. `/tdmods probe`
reports the same findings for a bug report, and `/tdmods trysetmod <an unassigned collection>` is
still there as a live round-trip test for anyone who wants the flag proved rather than inferred.

## Scanning while you play

A scan has to ask Penumbra about every mod, and Penumbra's API must be called on the game's own
thread. So that part runs in slices bounded by a couple of milliseconds a frame — invisible against
a 16 ms frame — while the file reading happens on a worker, capped at four readers because
saturating every core costs frames through memory bandwidth and contention with the render thread.

Both are adjustable in the settings. Cancel takes effect immediately — checked once per mod and
once per megabyte inside the hashing loop, so cancelling halfway through a 500 MB texture mod
stops there rather than at the end of it.

Applying is the same shape: a few mods a frame, and before each one its current path is read back
from Penumbra and compared against what the preview was built from. A mod that has moved since is
skipped and reported rather than moved from a place it is no longer in. Three refusals in a row
stop the whole run instead of grinding through eight hundred.

## What has not been checked in the game yet

Everything above builds and the whole pure core is tested — 680 checks, 841 with both smoke
tests pointed at the real library and the real Glamourer folder.

`/tdmods probe` has now been run against the real game, which settled several of these: the API
version answered v5.19 as expected, the changed-items payload reads through a named member and
produced sensible slot icons for 22 of 26 sampled mods, a bad mod name returns `ModMissing` as the
error mapping predicted, and `mod_data.db` gave 3,369 records whose newest import date is a
plausible recent one rather than 1970. The honest list of what is still open:

- **`TrySetMod`'s flag is unsettled until the plugin settles it, and until then nothing is switched
  on or off.** Penumbra does not document whether it means "enabled" or "inherit", and read the
  wrong way round, asking for a mod to be switched off would instead leave it on — potentially
  across hundreds of mods. The gateway refuses rather than guesses. **This now resolves itself**
  after the first scan of a session; see below.
- **Nothing has been applied in the game yet.** Scanning and the tables have been used against the
  real library — that is how the bug where every mod read as unused was found — but no plan has
  been sent to Penumbra, so no mod has been moved, switched off or deleted by this plugin.
- **The previews have not been read on screen.** They are built by the tested planners, but the
  diff widget drawing eight hundred rows is not something a test can confirm.
- **No .pmp this plugin wrote has been imported back into Penumbra.** The suite packs real mods out
  of the real library, reads every file back out of the archive and compares it, and checks for the
  `meta.json` Penumbra insists on — but "Penumbra accepts this file" is a claim only Penumbra can
  settle, and it has not been asked yet. Import one by hand before trusting a deletion.
- **No local model has answered yet.** The tagging path was verified by construction and its reply
  parser is tested directly, but ports 11434, 1234, 8080, 5000 and 8000 had nothing listening on
  this machine, so no tag has come back from a real server.
- **The Glamourer check's item lookup is confirmed; its live reading is not.** The `Item` sheet was
  read offline from the game's own files to confirm the model-set arithmetic, and the matcher is
  tested against fixtures, but the check has not yet been drawn in game against a character
  actually wearing one of the designs.

- **Nothing has been switched back on by a restore.** The record a backup carries is round-tripped
  through a real zip in the suite, and the resolver that builds it is tested against the ways it
  could switch a mod on in the wrong place — but whether Penumbra has *registered* a freshly
  imported mod by the time the next frame asks to switch it on is a timing question only the game
  can answer. The restore already waits for every import to finish before switching anything; if
  it needs to wait longer, the symptom is `ModMissing` in the outcome list.

Preview with dry run on, then one mod with it off, then Restore that one mod — and only then a
scheme across the library. **[IN-GAME-CHECKS.md](IN-GAME-CHECKS.md) walks the whole list in order**,
with the failure signature and the fix next to each step.

## Building

```powershell
dotnet build "ThoseDamnMods.sln" -c Release
```

```powershell
dotnet run --project ThoseDamnMods.Tests
```

The test project links the plugin's pure logic by source rather than referencing the assembly,
which would drag Dalamud in and make the tests unrunnable outside the game. Pass a real mod root to
parse an actual library:

```powershell
dotnet run --project ThoseDamnMods.Tests -- "--library=C:\Users\you\Documents\penumbra_DT"
```

That last one is where the numbers above come from. To package a release — build, stage
`dist\latest.zip`, and regenerate the repository manifest:

```powershell
.\tools\Update-PluginMaster.ps1 -Changelog "What changed."
```

Needs Penumbra. Dalamud API 15.

There are two package references, both pinned to an exact version rather than a range: `LiteDB`
`[5.0.21]`, because a float to 6.x would change what LiteDB expects a database file to look like
and the file in question is Penumbra's, and `System.IO.Hashing` `[9.0.0]` for XxHash128. Both have
to reach the zip or the features that use them fail at run time — confirm it:

```powershell
Add-Type -A System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::OpenRead("dist\latest.zip").Entries | Select-Object Name, Length
```
