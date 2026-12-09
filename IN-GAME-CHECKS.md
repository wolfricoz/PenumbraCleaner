# What to check in the game, and in what order

Everything in this plugin that can be settled outside the game has been: 680 checks on the pure
core, 841 with the two smoke tests pointed at the real library and the real Glamourer folder, and
`/tdmods probe` run against the running game. What is left are the claims only Penumbra can
settle, and the ones about pixels.

Work down the list. Each step is written so that **you can tell a pass from a failure without
having to remember what the code does** — the failure signature and the fix are next to the step.
Stop at the first real failure: most of these depend on the one above.

Nothing below needs more than one mod you do not care about.

---

## 0. Before anything: let the API settle

Load the plugin and scan once.

**Pass:** chat says `Checked what Penumbra's API does — all settled, changes can be applied.`

**If it says still read-only:** run `/tdmods probe` and read the two lines about `TrySetMod` and
`SetModPath`. The likely cause is no spare collection — the automatic check needs a collection
that nothing is assigned to, that nothing inherits from, and that has at least one mod switched
on. Make one, put a mod in it, scan again. Nothing below works until this passes, because every
switch and every delete goes through the gate it opens.

**Keep dry run ON for steps 1–3.** It is on by default.

---

## 1. Does a .pmp this plugin wrote actually import?

This is the load-bearing one. The backup is only a promise until Penumbra accepts a file from it,
and nothing else on this list matters if it does not.

1. Tick one mod you do not care about in **Not in use**.
2. Put it aside (step 1 of the two-step panel).
3. Turn dry run **off**. Delete it.
4. Open **Put a mod back**, pick the zip, tick the mod, press the button.

**Pass:** Penumbra shows the mod again, with its files, under its original folder name.

**If the import fails:** the zip is still intact and so is the mod — extract the `.pmp` from the
zip by hand and drop it on Penumbra's window. If *that* works, the bug is in how the plugin hands
the path over (`PenumbraGateway.Install`). If it does not, the bug is in what `ModArchiver` writes,
and the `.pmp` layout is the thing to compare against one Penumbra exported itself.

---

## 2. Does it come back switched on where it was? — the new part

The thing I could not test: whether Penumbra has **registered** a freshly imported mod by the time
the next frame asks to switch it on.

Set up so there is something to put back:

1. Pick a mod and switch it on in **two** collections in Penumbra's own window. Note which.
2. Scan, so the plugin sees it on in both.
3. Tick it in **Not in use** and put it aside. This is the moment the record is written — the
   assignments are read here, not at delete time.
4. Delete it (dry run off).
5. In **Put a mod back**, check the **"Was switched on in"** column *before* pressing anything.

**Pass at this point:** the column names both collections. If it says **"not recorded"**, stop —
the record was never written, and re-enabling cannot work. That points at the clean-up's
`SwitchedOff` record, not at the restore.

6. Leave **"Switch them back on where they were"** ticked. Press the button.

**Pass:** chat reports the mods back plus `N collection assignment(s) were put back too`, and
Penumbra's own window shows the mod on in both collections again.

**The failure I am expecting, if any:** the outcome list says `could not be switched back on —
<collection>: ModMissing`. That means Penumbra had not finished reading the mod when the switch was
sent. It is a timing fix, not a logic one: `Restorer.SwitchOneBackOn` already runs as a second pass
after every import, and it needs to wait longer still — a few frames, or a `GetModList` check that
the mod is there before switching. Tell me the message and I will space it out.

**A different failure to tell apart:** `switched back on in 1 of 2` with the other named and
skipped is **correct behaviour** if you deleted or renamed that collection in between. Only an
unexplained skip is a bug.

---

## 3. Is the mod really off, not merely looking off?

The one that would be bad to get wrong, and the reason `TrySetMod` was gated for so long.

After step 1's "put aside", **before** deleting: open Penumbra's own window and look at the mod in
each collection it used to be on in.

**Pass:** off in all of them, and still off after you click away and back.

**If it reads on, or on in some:** stop and tell me. That is the `TrySetMod` flag having been read
the wrong way round despite the probe, and it means the plugin has been switching inheritance
rather than enablement. Nothing is lost — the mod is still there — but do not delete anything
until it is sorted.

---

## 4. The previews, on screen

Not a correctness check, a legibility one. The planners are tested; the widget drawing eight
hundred rows is not something a test can confirm, and the last two UI bugs were both invisible in
the source.

- **Organise** → pick Author → Preview, dry run on. Does the diff read? Are the skip counts and
  reasons sensible for a library where most mods have never been filed?
- The **two-step panel** at the top of Not in use: does it line up, and does the "Next:" line
  change as you tick mods and then put them aside?
- **Start here** cards: do they wrap properly at a narrow window width? (This is where the
  overlapping-text bugs showed up, so drag the window narrow on purpose.)

Screenshot the **whole window**, not a crop — a crop is why I misdiagnosed the first one.

---

## 5. Glamourer, against a character actually wearing something

The item lookup was confirmed offline against the game's own `Item` sheet, and the matcher is
tested against fixtures, but the check has never been drawn while a character wore one of the
designs.

Open **Outfits** with a character loaded and a design applied.

**Pass:** the designs list reads plausibly, and the collection scores are not all identical. All
identical means the comparison collapsed and the feature is telling you nothing.

---

## 6. Only then, something at scale

In this order, and not before everything above passes:

1. A scheme across the whole library with dry run **on**. Read the counts.
2. Dry run off on **one** mod. Confirm the move in Penumbra's tree. **Restore** it. Confirm it came
   back.
3. Only then a full scheme — and confirm Restore brings all of it back.

---

## Still genuinely unverified after all that

- **No local model has answered.** Ports 11434, 1234, 8080, 5000 and 8000 had nothing listening,
  so the tagging path has never had a real reply. Its parser is tested directly.
- **Deletion at scale.** The typed-count gate above five mods has never been used in anger.
- **A backup zip from before v0.3.0.0** carries no record of collection assignments and will show
  "not recorded". That is expected, not a bug.
