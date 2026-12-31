> **Disclaimer:** this mod was written by AI. All creative, UI and functionality decisions were made by me.

# Inventory Plus

![The Inventory Plus screen: folder list on the left, folders and items as tiles on the right](docs/overview.png)

*The folders and items in this picture are made up.*

**Release candidate, version 1.0.0-rc.2.** This is a test version. Please read [the warning](#please-read-this-first) before you use it.

Inventory Plus is a mod for Resonite that adds a new inventory screen to your dash. You can drag items and folders where you want them, move and rename whole folders, search everything, open two folders side by side and undo a move. It also adds a Sync tab that shows what is being uploaded, and an exit screen that tells you what Resonite is still saving. The old inventory stays where it is, so you can use both. Only you see the new screen. Nobody else in a session needs the mod.

![Two folders side by side: three items are ticked and dragged into the other folder](docs/move-several.gif)

---

## What it looks like

Private folder names and pictures are pixelated. The mod doesn't do that.

**Drag an item onto a folder.** A hint tells you what will happen before you let go.

![An item is dragged onto a folder and moves into it](docs/drag-into-folder.gif)

**Drag whole folders,** with everything in them.

![A folder being dragged into another folder](docs/drag-a-folder.png)

**Put things in your own order.**

![Three ticked items are dragged to a new place in the row](docs/my-order.gif)

**Search everything.** The results say where each item is.

![Typing a word shows matching items from the whole inventory](docs/search.gif)

**Tiles or a list,** in five sizes.

![Switching between tiles and list and changing the size](docs/tiles-and-list.gif)

**Sync tab.** The failed uploads in this picture were made on purpose for a test.

![The Sync tab with storage, uploads, waiting items and history](docs/sync-tab.png)

**Exit screen.** It shows what Resonite is still saving.

![The exit screen listing the item being uploaded and those waiting](docs/exit-screen.png)

---

## New in rc.2

- **"Save avatar" asks a second time.** After the first press the button turns yellow and says "Are you sure?". Press it again within 4 seconds to save. A quick double-click counts as one press.

Nothing else has changed since rc.1. This button has been built and has passed the automatic checks, but has not been tried in the game yet.

---

## Please read this first

This mod moves, renames and deletes real things in your real inventory.

It has been tested thoroughly, including many attempts to break it on purpose (listed below). **Even so, in extreme edge cases an item may be lost, or may end up somewhere no inventory shows it. Please use caution.**

- Keep a second copy of anything you can't replace.
- Try it on a few unimportant things first.
- **Deleting has no undo.** Moving, renaming and sorting do.
- Don't rearrange the same folders from two PCs at the same time.

**If something looks wrong:**

1. Stop moving things.
2. Look at the Sync tab. If something is still waiting or has failed, let it finish or press "Retry failed".
3. Restart Resonite while you are online and open Inventory Plus once. Unfinished changes are completed then.
4. If something is still missing, open an issue (see "Feedback"). Don't delete the folder `rml_config\InventoryPlus`. At every start the mod writes a list there of where all your items and folders are, before anything can be changed. The last 10 lists are kept, along with a log of every change. They help to find out what happened.

---

## Install

You need Resonite with [ResoniteModLoader](https://github.com/resonite-modding-group/ResoniteModLoader) already set up and working, including the Harmony file that belongs to it.

**Windows or Linux?** It was made and tested on Windows. It should work on Linux too, with the same file and the same steps, but nobody has tried it there yet. If you are the first, please start with a few unimportant items in a test folder, and tell us how it went.

1. Download the zip from [Releases](https://github.com/Jaidendude/InventoryPlus/releases) and unzip it. Close Resonite.
2. Open the Resonite folder. In Steam: right-click Resonite > Manage > Browse local files.
3. Put `InventoryPlus.dll` into the `rml_mods` folder.
4. Windows only: if the file was blocked, right-click it > Properties > tick Unblock > OK.
5. Start Resonite and open the dash. There are two new tabs: **Inventory Plus** and **Sync**.

**Already using SyncMonitor or SyncDetails by Josey?** You can keep them. Inventory Plus notices them and leaves the Sync tab or the exit details to them.

**Update:** close Resonite and replace `InventoryPlus.dll`. Your settings and your own order stay.

**Remove:** start Resonite once while online and open Inventory Plus, so that nothing is left unfinished. Then close Resonite and delete `InventoryPlus.dll` from `rml_mods`. Everything you moved stays where you put it, and the dash looks as it did before. You can then also delete `InventoryPlus.json` and the `InventoryPlus` folder in `rml_config`.

---

## Features

### Finding your way around
- A list of all your folders on the left, which you can fold in and out. Group inventories are listed below your own.
- Items as picture tiles or as a list with name, type, size and date.
- Five sizes, remembered separately for tiles and list.
- One folder, or two folders side by side.
- The path at the top can be pressed to go up, and there is a Back button.
- **Recent:** the 100 items saved last. **Favourites:** what you have set as your favourite avatar, home world, camera and so on.
- Buttons to show only Avatars, Worlds, Tools, Media or Other.
- **Search** in this folder or in the whole inventory. Capitals and accents don't matter, every word you type has to be in the name, and the words found are marked. The results say where each item is, and one press takes you to its folder. With two folders side by side, it searches the folder you are looking at.

### Sorting
- Items: my order, oldest first, newest first, name, size or type. When searching, also best match.
- Folders: A to Z, Z to A, newest first, oldest first or my order.
- Linked (shared) folders at the bottom, at the top or mixed in.
- **My order:** drag items, or folders in the list on the left, into any order you like. It can be kept in your account, so that it is the same on every PC.

### Moving things
- Drag items or folders onto a folder, onto the path at the top, or across to the second folder. On desktop, hold the left mouse button. In VR, use the grip.
- Hold something still over a folder for a second and the folder opens.
- Tick several items to move or delete them together, or tick all.
- "Move to…" does the same with a list of folders, without dragging.
- A hint tells you what will happen before you let go.
- Rename items and folders.
- **Move or rename whole folders** with everything in them. You can go on using the inventory meanwhile.
- **Undo** for moves, renames and sorting, as many steps back as you like until you close Resonite.
- It asks first when moving a folder would break links that others have, or a link of your own, or when Resonite saves your photos in it. If it safely can, it changes the photo setting along with it.

### Everything else you can do with an item or folder
- Spawn (or press twice), equip an avatar, open a world.
- Spawn an avatar without wearing it, spawn a world orb, take out a dash facet, set or clear a favourite.
- Save what you hold in your hand, or the avatar you are wearing (it asks a second time before saving the avatar).
- Make a new folder. Share a folder or stop sharing it. Copy a link to an item or folder.
- Delete items, folders and links. It asks a second time, and for a folder it says how many items are in it.

### Keeping your things safe
- Changes show at once and are saved in the background. The line at the bottom tells you how far it is.
- **Unfinished changes survive a crash.** They are written down on your PC first and are completed the next time you start Resonite.
- **No internet, or a bad connection:** the screen says so, your changes wait, and they are saved when the connection is back.
- If the cloud refuses a change, it is put back and you are told why.
- A folder move that gets stuck offers "Carry on" and "Put it back".
- An old folder is only removed once the cloud says it is empty.
- If a folder you put something into was deleted on another PC meanwhile, the folder is made again so that your item is not left without one.
- An item that takes long to save still ends up in the right folder if you move that folder meanwhile.
- If something was deleted somewhere else, it is taken off the page and you are told.
- Nothing can be moved until all your folders have been read and the safety list has been written.

### Closing Resonite
- Resonite waits for your inventory changes as well as its own uploads.
- The exit screen lists what is being uploaded now, how far it is, and what is still waiting.
- **With no connection or a bad one, it warns you** that Resonite will close anyway, that your changes are kept on this PC, and that you need to start Resonite once while online so that they are saved to the cloud.
- Pressing Escape 10 times quits at once.

### Sync tab
- How much of your storage is used.
- What is uploading now, with its progress, and what is waiting.
- The last 60 uploads since Resonite started, with failures at the top and the reason in plain words.
- "Retry failed" for uploads that can be tried again.
- "Scan storage" shows which 40 of your items and worlds would free the most room. It only looks and changes nothing.
- Press an item in a list to go to it in the inventory.
- Resonite's red "Sync Error" goes away once everything that failed has been uploaded after all.

### Settings

Most of these are buttons on the screen or are behind the cogwheel. The rest are in your mod settings screen, if you have one, or in `rml_config\InventoryPlus.json` (edit it only while Resonite is closed).

| Setting | What it does | Default |
|---|---|---|
| ListView | List instead of picture tiles | Off |
| SortBy | Order of the items | Oldest first |
| SearchEverything | Search the whole inventory instead of the open folder | Off |
| TileSize | Size of folders and tiles, 1 to 5 | 3 |
| ListSize | Size of folders and rows in the list, 1 to 5 | 3 |
| FoldersBy | Order of the folders | A to Z |
| SharedFolders | Where linked folders go | At the bottom |
| TwoFolders | Two folders side by side | Off |
| OrderInAccount | Keep your own order in your account too | On |
| HideOldTab | Hide the old inventory tab | Off |
| SyncTab | Show the Sync tab | On |
| ExitDetails | Show what is still uploading on the exit screen | On |
| ExitQueued | How many waiting items the exit screen lists | 6 |
| ExitLog | Also write uploads during closing to the log | On |

---

## What was tested

All of this was done with rc.1, on one Windows PC with one account, in desktop mode, on Resonite build 2026.12.24.1224. Scripts moved the pointer and pressed the buttons. After each test, the page was compared with what the cloud really had.

### Ordinary use
- Moving, sorting, renaming, deleting, sharing, saving and spawning items, alone and several at once.
- Moving, renaming, sharing, deleting and undoing with folders, folders in folders, and links.
- Your own order: saved, restored on a PC that knows nothing, and two PCs saving at the same moment (the second PC was simulated).
- The Sync tab, retrying uploads, the options, hiding tabs, and the exit screen.
- Pointing at about 2,000 places in every view and window, to find buttons that react wrongly.
- Automatic checks of the mod's rules, and that it fits the installed game.

### Trying to break it on purpose
- Moved items and folders back and forth as fast as possible, with undo in between, while items of 20 to 100 MB were uploading.
- Ended Resonite's process in the middle of uploads and moves, and again while it was catching up from the last time.
- Killed only the main program and left the rest running.
- Froze the whole game for 25 seconds in the middle of a move.
- Cut the internet for 12 seconds and for about a minute. Also killed Resonite, and closed it normally, while offline.
- Let the cloud's answers get lost, dropped connections at random, and slowed uploads right down.
- Switched a real VPN on and off during a 100 MB upload with moves going on.
- Moved a folder while a large item was still being saved into it, and while the item was still being packed.
- Deleted items and folders while they were uploading, while offline, and while answers got lost. Killed Resonite in the middle of deleting a folder.
- Moved an item that had been deleted elsewhere, and put things into a folder that had been deleted elsewhere.
- Closed Resonite with moves still waiting, over a bad connection, and with Escape pressed 10 times (simulated).
- Damaged, emptied and locked the mod's own files.
- Used difficult folder names: accents, Japanese, emoji, very long names, names that differ only in capitals.
- Signed out and in again with changes waiting (simulated).
- On paper only, without the game: 4,000 random runs with crashes and a second PC changing things, and folder moves broken off at every possible moment.
- On paper only: two PCs moving the same folders at the same instant, 60,000 runs. No item was deleted, **but in 4 runs something ended up in a place no inventory shows.** That is the main reason for the warning at the top.

These tests found several real faults, which were fixed. The tests in question were then repeated and passed. After the very last fix (an empty ghost folder on the page after "Put it back"), the crash tests, the put-back tests, the item tests, the exit screen and the pointing test were run again. Not every test was repeated after that one.

---

## Not tested, and things to watch out for

**Not tested yet. This is where your help counts most:**
- The new second press on "Save avatar", and saving an avatar with this screen at all.
- Real VR controllers. The laser and the grip were only simulated.
- Two real PCs on the same account.
- Shared group inventories, with several people changing things.
- Really signing out and in again.
- Any PC or account other than the one it was made on.
- Linux. It should work, because nothing in the mod needs Windows, but that comes from reading the code, not from trying it.
- Folders with several hundred items in them, and very long sessions.
- MonkeyLoader instead of ResoniteModLoader.

**Good to know:**
- Each change takes about 1 to 3 seconds to reach the cloud, and a large folder takes longer, because Resonite saves one thing at a time. You don't have to wait for it.
- If you move an item within a second or two of saving it, the move may fail with a message that it was changed on another PC, even if there is no other PC. Wait a moment and move it again.
- For the first seconds after a start it is still reading your folders. Until that is done, nothing can be moved.
- While a folder is being moved, it is locked.
- Closing can take a while when something is still uploading. Without internet it can take about a minute and a half. Resonite does that without the mod too.
- Things inside a linked folder can't be moved, and nothing can be moved between your own inventory and a group's.
- Private items stay private when you move them into a shared folder.
- If you move or rename a shared folder, links that others have to it stop working. The mod asks first.
- The old inventory tab may show a moved item in its old place until you restart Resonite.
- In the storage scan, "frees up to" can be too high, because some files may not count for your storage.
- On Linux, "Copy link" may do nothing. Resonite's clipboard there only works on Wayland, not on GNOME's Wayland, and not on X11 without an extra mod. That is so without Inventory Plus too.
- A Resonite update can break the mod. If that happens, take it out and wait for a new version.

---

## Feedback

Please [open an issue](https://github.com/Jaidendude/InventoryPlus/issues).

**The main question is whether you like the new screen.** Would you rather use it than the old one? What is annoying, confusing or missing? What do you never use?

**If something goes wrong, please say:**
1. What you did, step by step, and what happened instead.
2. The date and time, as exactly as you can.
3. Windows or Linux, desktop or VR, and which headset.
4. Which other mods you use.
5. The log of that session. It is the newest file in the `Logs` folder inside the Resonite folder. Take a copy before you start Resonite again, or note the time so that you can find it later.
6. For missing items, also `changes.log` from `rml_config\InventoryPlus`.

These files contain your user name and the names of your items and folders. Issues are public, so don't attach them there. Say in the issue that you have them.

---

## Ideas for a later version (NOT in this one)

- A delay of a few seconds before a move is really sent, so that Undo in that time means it never happened.
- A recycle bin: deleted items go there first and are only really deleted when Resonite closes.

---

## Building

Needs the .NET 11 SDK and Resonite with ResoniteModLoader installed. If Resonite isn't in Steam's default folder, set a `ResonitePath` environment variable first.

```
dotnet build -c Release src
dotnet build -c Release test
dotnet test/bin/Release/net11.0/InventoryTest.dll src/bin/Release/net11.0/InventoryPlus.dll "<Resonite folder>"
```

The check runs outside the game and contacts nothing. Look for `ALL PASSED` at the end.

---

## Credits

- **Inventory Plus:** Jaidendude
- **Sync tab and exit screen details:** adapted from **SyncMonitor** and **SyncDetails** by **Josey**. All credit for those ideas goes to Josey.

---

## Licence

Released under the [GNU General Public License v3.0](LICENSE), with a [credit rule](NOTICE.md). In short:

- You can use, change and share this mod.
- If you share it or your own version of it, the source code must be available under the same licence. It can't be made closed source.
- You must keep the credit to Jaidendude and Josey, as the credit rule says.

It comes with no warranty. The source is at https://github.com/Jaidendude/InventoryPlus.
