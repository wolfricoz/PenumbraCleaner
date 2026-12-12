# Those Damn Mods

**A librarian for a Penumbra library that has outgrown Penumbra's own window.**

> Eight hundred mods. You use forty.

Penumbra is good at loading mods and not built for auditing a thousand of them. It cannot tell you
which mods no collection uses, which are re-imports of each other, which you could download again
if you threw them away, or which of your Glamourer outfits will actually have their mods switched
on. This plugin answers those questions, and then acts on the answers — reversibly, and with the
one irreversible action kept deliberately separate.

Built against a real library of **854 mods, ~143 GB, 344 authors and 16 collections**, which is
where most of its design decisions came from.

---

## Installing

This is a custom plugin repository, so Dalamud needs the URL once.

1. In game, type `/xlsettings`.
2. Go to the **Experimental** tab.
3. Under **Custom Plugin Repositories**, paste this into the empty box and press the **+**:

```
https://raw.githubusercontent.com/wolfricoz/PenumbraCleaner/main/pluginmaster.json
```

4. Press **Save and Close**.
5. Open `/xlplugins` → **All Plugins**, search for **Those Damn Mods**, and install.

Updates arrive the same way Dalamud handles any plugin — nothing further to do.

### Requirements

| | |
|---|---|
| **Penumbra** | Required. Tested against 1.7.2.1, whose API reports v5.19. |
| **Glamourer** | Optional. Only the Outfits tab needs it, and it degrades to a message without it. |
| **Dalamud** | API level 15. |

---

## Start here

Open it with `/tdmods` (or `/tdmd`) and press **Scan the library**.

The first scan reads every mod's `meta.json`, stats its files, and asks Penumbra which collections
use what. On the library above that takes a couple of minutes cold and **seconds afterwards** —
results are cached per mod against a file-stamp, so a rescan only re-reads what actually changed.
The game keeps rendering throughout: the Penumbra calls are spread across frames on a 2 ms budget,
and the file reading happens on worker threads capped at four so it does not fight the renderer.

Then read the **Start here** tab. It names what is worth your attention and takes you to it, so
you do not have to guess which of the other six tabs is the one you want.

---

## What each tab does

| Tab | What it is for |
|---|---|
| **Start here** | What needs attention, as cards that take you to it. Begin here. |
| **All mods** | The whole library, sortable: author, version, type, size, when it arrived, which collections use it. Right-click a row to open it in Penumbra. |
| **Space** | Four lists in one: **Safe to delete** (ranked), **Not in use**, **Copies**, and **Spare files**. |
| **Organise** | File mods into folders by author, import date, type or collection — one scheme at a time, previewed as a diff, and undoable. |
| **Outfits** | Which Glamourer designs will actually work, and which collection each was built for. |
| **Changes** | What is different since the last scan: added, removed, renamed, switched on or off. |
| **Problems** | Anything unreadable, plus a health block for Penumbra's files and the API checks. |

---

## Getting rid of a mod is two steps

This is the part worth reading before you use it, because the second step refuses every mod that
has not been through the first.

**Step 1 — put it aside.** Switches the mod off in every collection and files it under `_Unused/`.
It stays on your disk. One button puts it back, and the plugin writes down which collections it
was switched on in before touching anything.

**Step 2 — delete it for good.** Only offered for mods already put aside. There is no undo, and
nothing pretends otherwise.

The **Not in use** tab states both steps with live counts, ticks off the one your selection has
reached, and names the single next thing to press. The ranked **Safe to delete** list ends in
**"Put these N aside"**, which ticks exactly the mods it is showing in the tab that acts on them.

### What happens when you delete

Before a single mod is removed:

1. Every mod is packed into a `.pmp` — the same format Penumbra exports — and all of them into
   **one zip** per run, named `deleted-20261209-143055.zip`.
2. Each `.pmp` is **opened again from inside the finished zip** to prove it is really there and
   really readable.
3. A mod the backup could not account for is **not deleted**, and is reported.
4. The zip also records **which collections each mod was switched on in**, so putting it back can
   switch it back on where it was.

**It runs in the background.** Packing a backup compresses every byte of every mod, which on this
library measures about 90 MB/s — so deleting a large selection is **minutes, not seconds**. Both
phases get their own progress bar and a Stop button, and the game keeps running throughout; you can
close the window and carry on. Stopping during the packing leaves everything untouched, and
stopping during the deleting leaves the rest of the mods alone, because the backup is already
written and verified by then.

The zip's path, mod count and size are printed in chat, not just the log. **"Put a mod back"**
lists your backups, takes the `.pmp` out for you, hands it to Penumbra, and — if you leave the box
ticked — switches it back on in the collections it came from.

Backup zips are **never cleaned up by this plugin**. They hold the only copy of what you deleted,
so managing that folder is yours.

### The gates on it

Deletion is behind all of these at once, and they are enforced in code rather than by the UI:

- the mod must already be switched off everywhere **and** already filed under `_Unused/`
- a verified backup must exist for that specific mod
- the button must be pressed with **Ctrl held**
- above five mods, the count must be **typed out**

---

## Safety, concretely

These are design guarantees, not intentions:

- **The plugin never writes inside Penumbra's config folder.** It reads Penumbra's own files and
  leaves them alone.
- **One door for every change.** Every call that alters anything goes through a single file, which
  checks preconditions first. An architecture test scans the source and fails the build if any
  other file so much as names a mutating call.
- **`mod_data.db` is snapshot-copied and the copy opened read-only.** Penumbra's live file is never
  touched, even to read.
- **The only thing ever removed from a mod folder** is a spare file you picked yourself, after the
  mod has been backed up — and that happens in exactly one named, allow-listed file.
- **Dry run is on by default.** Every change is logged instead of sent until you turn it off.
- **Nothing is sent until Penumbra's API is understood.** Two of its behaviours are undocumented
  and reading one the wrong way round would switch mods *on* instead of off. The plugin settles
  both against the running game after the first scan and refuses to send anything until it has.

---

## Commands

| Command | Does |
|---|---|
| `/tdmods` | Opens the window. `/tdmd` is the same. |
| `/tdmods scan` | Scans. `cancel` stops one. |
| `/tdmods space` | Straight to the clear-out lists. |
| `/tdmods outfits` | The Glamourer check. `designs` and `glamourer` also work. |
| `/tdmods dupes` | Duplicates. |
| `/tdmods organise` | The folder schemes. |
| `/tdmods report` | Writes markdown and CSV of the whole picture. |
| `/tdmods probe` | Reports exactly what Penumbra will and will not tell us, and writes it to a file worth pasting into a bug report. |
| `/tdmods config` | Settings. |

---

## Optional: tags from a local model

If you already run a local LLM, it can suggest tags for your mods. This is **off by default** and
the endpoint must be a **loopback address** unless you explicitly allow otherwise — tagging sends
mod names, authors, descriptions and game paths, which together describe your private library, and
that should not leave your machine by accident.

---

## If something looks wrong

- **"Read-only for now"** — the API checks have not run. Scan once; they settle themselves. If it
  persists, `/tdmods probe` says which half refused and why.
- **Every mod reads as unused** — your collections are probably not being read. Check the Problems
  tab's health block for Penumbra's config folder.
- **Dates show as `—`** — `mod_data.db` could not be read. The Problems tab says which of the five
  reasons it was, and the "Added" sort scheme disables itself rather than filing everything under
  `Unknown`.
- **Anything else** — `/tdmods probe` writes a file designed for exactly this.

---

## For the curious, and for me later

- **[DESIGN.md](DESIGN.md)** — why it is built the way it is: the threading model, the four-tier
  duplicate detector, the two unused tiers, what Penumbra's API does and does not say, the bugs
  that shaped it, and an honest list of what has never been verified in game.
- **[IN-GAME-CHECKS.md](IN-GAME-CHECKS.md)** — what to check in the game and in what order, with
  the failure signature and the fix next to each step.

## Building

```powershell
dotnet build "ThoseDamnMods.sln" -c Release
```

```powershell
dotnet run --project "ThoseDamnMods.Tests"
```

683 checks, and the test exe returns non-zero on any failure. Pointing the two smoke tests at a
real library and a real Glamourer folder takes it to 841.
