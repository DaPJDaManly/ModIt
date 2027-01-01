# ModIt user guide (alpha)

ModIt installs mods without changing your games for good. It keeps every mod in its own library and puts the files
into the game folder when you **deploy**. It backs up any game file it has to replace, and **Restore game folder**
puts everything back exactly as it was.

> This is an alpha. It works fully offline and needs no account. Back up anything you can't afford to lose (saves,
> hand-made configs) before you start; that's good practice with any mod manager.

## Installing ModIt

Download **ModIt-Setup.exe** from the newest release on ModIt's GitHub page and run it. It downloads ModIt, checks the
download against the release's checksum, installs it for your Windows account (no administrator rights needed), adds
Start menu and desktop shortcuts, and starts it. Windows may first say "Windows protected your PC" because ModIt isn't
signed yet: choose **More info**, then **Run anyway**.

- **Updating:** when a newer ModIt is out, ModIt asks when it starts: **Update now** closes it, ModIt Setup downloads
  and checks the new version, and ModIt opens again with **What's New**. **Skip this version** stops asking about that
  one. **Settings → About** has **Check for updates** and turns the check at start off. Running ModIt Setup again
  (or Settings, Apps, Installed apps, ModIt, Modify) updates too. A portable copy (from the zip) can't update itself:
  ModIt offers the download page instead.
- **Skins:** **Settings → Appearance → Skin** changes how all of ModIt looks: ModIt (the standard look), Frutiger Aero,
  Synthwave, Cyberhacker, Very Dark, Light and Kawaii. Each tile is a small preview drawn in that skin; click one and
  it applies at once, everywhere, and stays chosen the next time ModIt opens. A skin never moves or resizes anything.
  **Theme** (Dark, Light, System) is for the ModIt skin; the others bring their own light or dark look. Frutiger Aero draws
  its own Windows XP-style frame: drag its blue title bar to move the window, double-click it to maximize, and use its
  Minimize, Maximize and Close buttons as usual.
- **Startup:** ModIt opens with its identity, timed to the startup sound: the icon powers on and the name assembles,
  in the colours of your skin, then ModIt appears (about 4 seconds; if ModIt needs longer to load, the finished
  identity waits with it, for at most 10 seconds). Click or press
  a key to skip it. With Windows' **Animation effects** off (Settings, Accessibility, Visual effects), a calm version
  without movement plays instead.
- **Sounds:** ModIt plays a short synth chime when it opens, and quiet cues of the same family when you switch pages
  in the sidebar, open a game or modlist, or click or choose anything (buttons, tabs, lists, menus), when a mod you
  chose finishes downloading, when a whole modlist finishes importing (once, not for
  each mod in it), when you share or update a modlist, and when What's New opens. **Settings → Appearance**:
  **Sound effects** turns them all off; **Startup sound** (with **Play**) and **Interface sounds** turn each kind off.
- **Removing:** Settings, Apps, Installed apps, ModIt, Uninstall. Your modlists, library and settings stay in
  `%LOCALAPPDATA%\ModIt`; delete that folder too to remove everything. Use **Restore game folder** first if you want
  deployed mods taken out of your games.

## 1. Add a game

Open **My Games → Add a game**. The **Supported Games** page shows a tile for each game ModIt can manage: hover one
to see **Add game**, and click it. Games you've already added are greyed out (**Already Added**). To get back, click
**My Games** in the sidebar or **← My Games** at the top. A custom folder (any folder, files copied as they are) isn't
listed there.

On **My Games**, right-click a game for **Browse local files** (opens its folder) and **Remove game…**. For Minecraft,
removing the game removes all its instances; you choose whether their folders are deleted too.

| Game | How ModIt finds it | Notes |
|---|---|---|
| R.E.P.O. | Steam (detected automatically) | Mods from Thunderstore; BepInEx is installed like any other mod |
| Skyrim Special Edition / Anniversary Edition | Steam (detected automatically) | The plugin load order and `Plugins.txt` are generated at deploy |
| Chernobylite | Steam (detected automatically) | Mods from Nexus Mods; `.pak` files go into the game's `Paks` folder, ReShade files next to its program. Cheat Engine tables aren't mods, so ModIt doesn't install them |
| Morrowind | Steam (detected automatically) | Played through OpenMW, which ModIt downloads on the **Tools** page; the load order is written into OpenMW's `openmw.cfg` at deploy |
| Minecraft: Java Edition | **Add game** adds it straight away, like the others. Then, on its page: **New modlist** (ModIt sets up an instance), **Get modpacks**, or **Import…** (a modlist, a modpack, or an existing instance folder) | You pick the mod loader (Fabric, Quilt, NeoForge, Forge) and Minecraft version. Shown on the modlist's **Settings** tab, where you can also change the mod loader version |

### Minecraft instances ModIt creates

Like the CurseForge app, ModIt keeps a **Minecraft** folder in its data folder (Settings → Storage):

- `Minecraft\Install`: the official Minecraft launcher (`minecraft.exe`), Java (`java\`), and the launcher's own `assets`, `libraries` and `versions`. It's shared by all your instances.
- `Minecraft\Instances\<name>`: one folder per instance, with its own mods, configs, resource packs, shader packs and worlds.

**New modlist** (on the Minecraft page) asks for the loader, the Minecraft version and a name. ModIt then downloads, from the official sites only:
- the Minecraft launcher, checked by Mojang's signature;
- the Java version Minecraft needs, every file checked against Mojang's checksums;
- the game itself (its libraries, sounds and textures), 8 files at a time and each checked against Mojang's checksums. The official launcher would fetch them one by one, which can take minutes or stall; it now finds them in place;
- the mod loader. Fabric and Quilt are small version files. NeoForge and Forge use their official installer, checked against their checksum and run with that Java.

**Import a modpack** (`.mrpack` or a CurseForge export `.zip`) does the same with the pack's loader and version, then installs its mods and deploys them.

**Get modpacks** (on the Minecraft page) browses Modrinth's modpacks. Search, filter by mod loader and Minecraft
version, and sort the way Modrinth does (relevance, downloads, follows, date published, date updated). Click tags
(Adventure, Magic, Quests…) to see only the packs that have **all** the tags you clicked; **Clear tags** removes them.
Click a pack's icon or **pictures** button to see its screenshots. Each pack has a **version list** with every build
on Modrinth and the Minecraft version and loader it's made for; **Newest release** (the default) takes the newest
release that suits your filters. **Install** installs the version chosen. Before anything is created, ModIt:

- downloads the `.mrpack` and checks it against the SHA-512 Modrinth publishes;
- checks it can set up the pack's Minecraft version, mod loader and loader build. If it can't, it says why and creates
  nothing. If the exact loader build isn't available, it says which one it will use instead;
- shows how many mods the pack has and which can't be downloaded, and asks before creating the instance.

The new instance gets the pack's exact loader build and each mod at the exact version the pack names. The usual
compatibility checks then run on the instance's mods. The pack's own files (its `overrides`) are added too:

- config files (`config`, `defaultconfigs`, `kubejs`, `options.txt`, `servers.dat`) are written into the instance;
- extra mods, resource packs and shader packs are installed as mods, so ModIt deploys them and can remove them;
- anything else is left out.

**Play** opens the official launcher with your instance selected. The first time, the launcher asks you to sign in with your Microsoft account and downloads the game; ModIt never sees your account. Your normal `.minecraft` folder isn't touched.

While the launcher or the game is running, **Play** shows **Running…** and is greyed out. The launcher sometimes keeps running in the background after you close its window; when it has had no window and sat idle for about 20 seconds, ModIt ends it so you can press Play again. It leaves programs alone while they're busy, such as a game that's still loading.

**Settings.** When you make a modlist, one form asks for everything at once: the mod loader, the Minecraft version, the **mod loader version** and the memory. The mod loader version list shows that loader's builds for the chosen Minecraft version (stable builds first, newest first, then test builds marked "(beta)") and updates when you change the loader or version; the first is the newest stable one. The loader and Minecraft version can only be chosen then. Afterwards the modlist's **Settings** tab shows all its settings: those two are shown but locked, and the rest can be changed together and saved with **Save settings**.

**Changing the mod loader version.** Pick another build on the **Settings** tab and click **Save settings**. Before anything changes, ModIt checks the profile's mods against that version and lists any that won't work with it (for example "Sodium needs Fabric Loader 0.16.0 or newer"); **Change anyway** goes ahead, **Cancel** keeps the current one. ModIt then installs that build. A mod needing a different loader version also shows as a problem on the Overview, with a **Change loader version** button. Modlists made before ModIt recorded the loader version show it once the game has been started (ModIt reads it from the game's log).

**Servers and game options.** The **Settings** tab also has two cards you can open, and where the modlist is installed (**Open folder**):
- **Servers** is Minecraft's Multiplayer list: each server's name and address. **Add** a server, change or remove one, then **Save changes**. Addresses are saved without stray spaces (a space at the end makes Minecraft report "Unknown host"); a saved server with such a space shows as a problem. Servers keep their icons.
- **Game options (options.txt)** is Minecraft's own settings file (graphics, sound, controls, language…), with a Find box. Change values, add or remove options, then **Save changes**. The game creates this file the first time it starts.

Save only while Minecraft is closed: the game rewrites these files when it closes, which would undo the change. ModIt refuses to save while it's running.

**Get mods** marks mods **Installed** when they're in this modlist; a mod you removed from the modlist can be installed again (from ModIt's library, without downloading it again).

**Memory (RAM)** is a list of amounts in GB, only up to what your PC has (minus some for Windows); the tab says how much your PC has. It's 4 GB unless you change it. Most mod packs want 6 to 8 GB. A change is used the next time you press Play, with no new setup. Instances made before this setting existed need **Repair** once.

**Versions.** Every mod on **Get mods** has a **Versions** button: pick which version to install from the site's versions, newest first. Only versions made for this modlist's loader and Minecraft version are listed, so a version you pick won't be the wrong loader or game version. On the **Mods** tab, mods show the same way as on Get mods (icon, name, author, description, pictures), and mods from a mod site have a **Version…** button to switch to another version the same way; the version you have is marked and preselected.

**Showing details.** Mods, resource packs and shader packs in a modlist show just their icon and name. Click the arrow on its left to see its description, version and buttons, and click it again to hide them. Everything is collapsed again when you leave the tab or page, switch modlists or check for updates. An available update always shows. Results on **Get mods**, **Get resource packs**, **Get shader packs** and **Get modpacks** work the same way: name and **Install** (or **View page**) until you click one's arrow for its description, pictures, versions and other buttons. A new search or **Refresh** collapses them.

**The Plugins tab (Skyrim and Morrowind).** It lists every plugin file in the order the game loads them, with its place,
its kind (such as **Master** or **Light**) and any problem, such as a master that's missing or turned off. Click a row's arrow to
see which mod it's from, what it needs and what each problem means. The switch turns off one plugin in that modlist
without turning off its mod; **Deploy** to use the change. The search box and the list next to it show only what you're looking for,
such as disabled plugins or ones **With problems**. Copies of the modlist, and modlists you share, keep your choices.

To change the order, drag a plugin to its new place, or point at it and use the arrows on its right (**Alt+Up** and
**Alt+Down** on the keyboard). Hold **Ctrl** and click to pick several, or **Shift** and click for all of them up to
there; they move together. **Deploy** to use the order. Masters still load first, and a plugin always loads after the ones
it needs, so ModIt puts it back there if you move it too far. New plugins go last. **Use automatic order** forgets your
order. If you sort with LOOT afterwards, its order is used until you move something here again.

**Sorting the Mods tab.** **Sort by** shows the mods in load order (the default: lower in the list wins when two mods replace the same file), by name A–Z or Z–A, turned-on or turned-off first, or mods from a mod site or added from a file first. The up and down buttons only show in load order.

**Categories.** The **View** button in the **Mods** tab switches between **Sort by** and **Category**. In the category
view, **Add category** makes one; drag mods onto it, or right-click a mod and pick **Move to category…**. Hold **Ctrl** or
**Shift** and click to pick several mods first. Click a category's name to hide or show its mods; its **⋯** button renames,
moves or deletes it (its mods stay in the modlist). Categories only change how the list looks: the number on each mod is
still its place in the load order. Each modlist has its own, copies of it keep them, and they aren't part of a shared modlist.

**Setting a mod's place by number.** Right-click a mod in either view, pick **Change load order…** and enter the number you
want. The other mods move over to make room.

**Dismissing an update.** When an update doesn't suit your game version or another mod, press the **×** next to it (or
right-click the mod and pick **Dismiss update…**). You can skip only that version, so ModIt tells you about the next one, or
every update of that mod. It's no longer offered in that modlist; **Settings** → **Dismissals** brings it back.

**Turning mods off.** Turning off a mod that other mods need also turns those off (and anything that needs them), and ModIt tells you which. It knows what needs what from the mods' own files (Minecraft) and from what the mod site said when the mod was installed. Turning a mod back on doesn't turn the others back on.

To **delete** a modlist, right-click its tile and choose **Delete…**, or use **⋯ → Delete this modlist…** on its page. You can delete its folder too (worlds and configs included, which can't be undone), or remove it from ModIt and keep the folder, with ModIt's files taken out. Its entry in the launcher is removed as well.

If something fails part-way (for example the internet drops), the instance is still listed: open it and choose **Set up now** (or **⋯ → Repair**). Files that were already downloaded and verified aren't downloaded again. Changing the loader or version under **Game settings** offers to set the instance up again.
| Custom folder | Any folder | Archive contents are copied as they are. Don't point it at a real game unless you know the layout |

### Skyrim: importing from Mod Organizer 2 or Vortex

On Skyrim's page, click **Import… → Mods from Mod Organizer 2 or Vortex** and choose:

- a **Mod Organizer 2 instance folder** (the one with `ModOrganizer.ini`). If it has several profiles, pick one; each
  becomes its own modlist. Mods keep their order (lower wins) and whether they were enabled. Separators, DLC entries
  and Mod Organizer's own `meta.ini` files are left out. Files in its **overwrite** folder (made by tools such as
  Nemesis or BodySlide) become a last mod called "Overwrite (Mod Organizer)";
- or **Vortex's Mod Staging Folder**. Vortex keeps which mods are enabled, and their order, in its own database, so
  every mod is imported enabled; disable the ones you didn't use.

**Play** starts Skyrim through SKSE (`skse64_loader.exe`) whenever SKSE is in the game folder, so SKSE plugins load;
without it, Play starts the game through Steam.

A mod's **Root** folder (Root Builder's convention, used e.g. for SKSE's loader or an ENB) holds files for the game
folder itself: ModIt deploys them next to `SkyrimSE.exe`, and takes them out again when you undo a deploy, so nothing
has to be copied there by hand. Any Skyrim mod with a top-level `Root` folder is handled this way, imported or not.

Nothing in the other manager's folder is changed: each mod's files are copied into ModIt's library. ModIt works out the
plugin load order itself (masters first). After importing it checks the new modlist without deploying it: missing
masters, too many plugins, and files two mods both replace (see the **Overview** and **Conflicts** tabs).

### Skyrim: tools

**Tools** (on Skyrim's page, and at the top of each Skyrim modlist) lists programs people use with the game. A tool runs
with one modlist: the one you opened Tools from, or the one chosen under **Run with modlist**. Tools read the game
folder, so if that modlist isn't the one deployed (or has changes not deployed yet), ModIt asks, deploys it, then starts
the tool: the tool sees exactly that modlist's mods and no other modlist's.

- **LOOT, SSEEdit (xEdit), Pandora and Synthesis** come from their projects' public GitHub releases. **Download** gets
  the newest release (checked against GitHub's SHA-256) into ModIt's `tools` folder; **Update to …** appears when
  there's a newer one. **Run** starts it for your game; the first time, ModIt asks, because a tool runs as a normal
  program on your PC, outside ModIt's plugin sandbox. Files a tool writes into the game folder (e.g. generated
  animations or LOD) aren't managed by ModIt, so they stay when you undo a deploy.
- **Nemesis and BodySlide** are published on Nexus Mods and work as mods: **Download** adds one to the modlist chosen
  under **Run with modlist** (or offers its page, if your Nexus account can't download in ModIt). Pandora, Nemesis or
  BodySlide added on **Get mods** shows here too, and **Run** starts it from the modlist's own game folder.
- **Tools can change their own files:** the behaviour engines' folders, scripts and behaviour files are the modlist's own
  copies, and before each run ModIt frees files an earlier run left read-only. If Nemesis or Pandora is started but
  makes no files (it failed, or was closed too early), the **Overview** says so until a run works.
- **Tools that save their own mod** (such as NPC Studio): let them save into the modlist's **mods** folder
  (**⋯ → Open mods folder**), in a new folder there. The **Overview** then offers **Add to modlist**, and
  **Update them** after you save again. Your own mod folders put there are offered the same way. If a tool saved inside
  a mod's folder, updating that mod keeps those files, and removing it moves them to the modlist's **overwrite** folder.
- **Edit INI file**, beside the list on the **Mods** tab, has the INI files of every mod in the modlist. Search by file or
  mod name, then **Edit** opens one in a popup: **Save** (or Ctrl+S, which keeps it open), then **Deploy**. To put a mod
  you removed back in the modlist, use **⋯ → Add an installed mod…**.
- **Editing a mod's INI or config file yourself:** edit it in the mod's folder in the modlist's **mods** folder. **Deploy** puts
  your version in the game, and **Play** offers to deploy first when it's not there yet. Settings changed in the game stay
  until you edit that file again; ModIt then moves the game's version to **overwrite**. Updating or removing the mod
  moves your edited file there too, and the new version starts with its own.
- **DynDOLOD/TexGen:** **Page** opens its page to get it yourself.
- **When to run them again:** the **Overview** recommends LOOT when mods with plugins were added, and Pandora or Nemesis
  when animation mods that need one were added, changed or removed. Running the tool from ModIt
  clears it until the next change; **Dismiss** stops the reminders in that modlist.
- **Add tool from file…** uses a program you already have. Pick its .exe, or a .zip, .7z or .rar and then the program in
  it, and say which tool it is (or **Another tool**, and name it). The row shows the exact file **Run** starts. ModIt
  doesn't update tools added this way, and an .exe you picked stays where it is, also after **Remove**.
- **Remove** deletes ModIt's copy of a tool, and takes it out of the chosen modlist if it's there as a mod.
- **LOOT's order is kept:** after you apply an order in LOOT, ModIt deploys that order, with newer plugins after it.
  Each modlist keeps its own.

### Skyrim: crash logs and DLLs that don't load

- **Before you play:** the **Overview** names SKSE plugins whose files say they're for another version of Skyrim.

- **Crash logs:** with a crash logger mod in the modlist, the **Overview** has a **Crash logs** card. It opens the latest
  logs, says which mod each crash seems to come from, and copies the text. It's a clue, not proof: the mod named isn't
  always the cause.
- **"A DLL plugin has failed to load correctly":** after the game has been started once with SKSE, ModIt reads SKSE's
  log. The **Overview** names each DLL that didn't load and its mod, says why (made for another game version, missing
  Address Library, a missing file and so on), and offers what fits: another version, the missing mod, or the mod's page.

### Morrowind: played through OpenMW

ModIt manages Morrowind for **OpenMW**, the open-source engine that runs Morrowind's own data files with
modern performance and newer kinds of mods (Lua scripts, shaders). Your copy of Morrowind stays as it is; OpenMW only
replaces the program that runs it.

1. On Morrowind's page, open **Tools** and click **Download** next to OpenMW. ModIt asks first: OpenMW comes as a setup
   program, which ModIt downloads from the project's official GitHub releases, checks, and runs to install OpenMW into
   ModIt's `tools` folder. Windows may ask you to allow it.
2. Click **Run** once. OpenMW's launcher opens and its first-run setup finds Morrowind and imports its settings into
   OpenMW's `openmw.cfg` (in `Documents\My Games\OpenMW`). You can close it after that.
3. Add mods to a modlist and **Deploy**. Mods go into `Data Files`; ModIt works out the plugin load order (the game's
   masters first, then masters before the plugins that need them) and writes it, with any mod archives (`.bsa`), into
   `openmw.cfg`. Everything else in `openmw.cfg` stays as you had it, plugins you had turned off stay off, and undoing
   the deploy puts your original `openmw.cfg` back. Change mods in ModIt rather than in OpenMW's launcher: the next
   deploy writes the load order again.
4. **Play** starts the game through OpenMW.

Mods packed with numbered option folders (`00 Core`, `01 Optional …`) install their core folder; ModIt names the
optional ones it left out. A mod with several folders and no clear core one isn't guessed at: unpack it and add the
folder you want as its own mod.

## 2. Get mods

- **Browse** (R.E.P.O. through Thunderstore, Minecraft through Modrinth). Minecraft modlists also have **Get resource packs** and **Get shader packs** tabs:
  - **Search:** results match your game. For Minecraft, that means your instance's loader and version.
  - **Install:** **Install** brings in every required dependency.
  - **Pictures:** results show the project's icon, and **N pictures** opens its screenshots full size (← → to flip, Esc to close). Pictures come only from the source's own sites and are checked to be real images before they're shown.
  - **Downloads:** files come from the site itself and are checked against the size and hash it publishes.
- **Nexus Mods (Skyrim, Morrowind and Chernobylite):** **Get mods** lists Nexus Mods' mods for the game, with their picture,
  author, endorsements, downloads and last update.
  - **Sort by** works like the site's own (most endorsed, most downloaded, recently updated, newest, name and more).
    Nexus sends up to 80 mods at a time, so search or filter to narrow a big list.
  - **Filters** has tick boxes for categories and languages, tags to include (click once) or leave out (click twice),
    words in the description, author, uploader, and smallest and largest file size, downloads and endorsements.
  - **Required mods:** **Install** also gets the mods the page lists as required (not the optional ones). Any that can't
    be downloaded in ModIt are listed with **Open page**, and stay on the **Overview** until the modlist has them.
    Downloads from other sites (such as Visual C++) aren't mentioned; the mod's page lists them.
  - **Skyrim versions:** when a mod has files for several versions of Skyrim, **Install** takes the one its page says is
    for yours, and **Version…** marks which are for your version. If the page doesn't say, it takes the main file.
  - **View page** opens the mod on nexusmods.com.
  - **Files** lists every file on the mod's Files tab: main, update, optional, miscellaneous and old versions (not
    archived ones), with size, date and description. Pick one kind at the top right to narrow the list. It works without
    an API key; **View on site** opens a file's download page. It's also on installed Nexus mods in the **Mods** tab.
    With a key saved, **Install** adds a file to the modlist: update, optional and miscellaneous files are added as mods
    of their own next to the main file, and a second main file asks whether to keep both or replace the first. ModIt
    doesn't flag updates for these extra files; open **Files** to see newer ones.
  - **Installing (testers only):** on the **Plugins** page, open **Nexus Mods** and save your **Personal API key**
    (nexusmods.com → Site preferences → API Access). **Install** then takes the mod's main file, and **Files**
    installs any other. **Version…** on an installed mod switches between its main files and old versions.
    The key is kept in Windows Credential Manager, only sent to Nexus Mods' API, and never given to the plugin. Nexus
    allows personal keys only while an app is being tested, so this is for testers until ModIt is registered with Nexus
    Mods and you can sign in instead. Never share your key.
  - **Premium and free accounts:** Nexus only lets Premium members download straight from an app. With a free account
    (or any account), use the site's own button instead: on the **Plugins** page, under **Nexus Mods → Download links**,
    choose **Open with ModIt** for `nxm://` links (this takes over from Vortex or Mod Organizer 2 if one of them opened
    them; **Stop opening with ModIt** removes ModIt's registration, and that program takes the links back the next time
    you set it up to). Then click **Mod Manager Download** on a mod's **Files** tab:
    ModIt comes to the front, shows the mod and file, and asks which modlist to add it to. Nothing is downloaded until
    you choose. If ModIt isn't running, the link starts it.
  - **Limits:** Nexus allows 2,500 requests a day per account, then 100 an hour. Browsing doesn't count; installing a
    mod uses two (three from a Mod Manager Download button). If you reach a limit, ModIt says which one and when it resets.
  - **Adult mods** are hidden until you turn on **Show adult mods** in **Settings → Content**.
- **Install from file…:** any `.zip`, `.7z` or `.rar`, or a `.jar` for Minecraft. ModIt decides where the files go, and tells you about anything unusual:
  - Mods with a FOMOD installer (Skyrim, Morrowind) open a wizard to choose their options; only the chosen files are installed. The choices are saved, and a modlist you share carries them, so importing it installs the same files without asking again. Installers written as C# scripts aren't run. Minecraft data packs aren't supported yet: ModIt says so instead of guessing.
  - A Minecraft mod made for a different loader gets a warning.
  - **A zip of several mods** (Minecraft `.jar`s and pack zips, or R.E.P.O. package zips) installs **each mod separately**, so you can turn them on and off one by one. A zip that also has config files stays one mod, because those files belong together.
- **Imports:**
  - r2modman / Thunderstore Mod Manager profiles (`mods.yml`, `.r2z`) for R.E.P.O.
  - Modrinth modpacks (`.mrpack`) for Minecraft, with their config overrides. Files hosted outside Modrinth and server-only files aren't imported; ModIt lists them.
  - CurseForge modpack exports (the `.zip` from the CurseForge app's **Export profile**) for Minecraft. ModIt doesn't download from CurseForge, so it finds the same mods on Modrinth and installs their newest builds for the pack's loader and Minecraft version (which may not be the exact versions the pack used). After reading the pack, ModIt shows a **list of the mods it can't download**, each with the reason and an **Open page** button for its CurseForge page. The list stays after the import, and the import results include them too. Its config overrides are imported too.

## 3. Modlists and deploying

Every game works the same way: clicking it in **My Games** opens its page of **modlists**, and each modlist opens on
its own. There's no separate profile picker.
- **Minecraft:** each modlist is its own instance (its own folder, loader and version), made with **Create new modlist**.
- **Games with one folder** (Skyrim, R.E.P.O., custom folders): each modlist is a different set of mods for the same
  game folder. **Create new modlist** starts an empty one, **Import a …** makes one from another mod manager's profile,
  and only the one you **Deploy** is in the game folder, so you can switch between them. **Delete this modlist…** (in a
  modlist's **⋯** menu, or right-click its tile) keeps its mods installed for your other modlists; if it was deployed,
  the game folder is put back first. **Remove game…** on the game's page removes the game and all its modlists.
- **Skyrim and Morrowind: each modlist has its own game folder.** The first time you deploy a modlist, ModIt makes a copy of the
  game folder just for it, and that modlist's mods go there: Data mods and also the files that go next to the game's
  program (SKSE, ENB, DLLs). Steam's game folder stays exactly as Steam installed it. **Play**, SKSE and the tools
  (LOOT, xEdit and so on) all use the deployed modlist's folder. The large archives (`.bsa`) and videos are shared
  with Steam's copies on the same drive, so a copy takes little space; the program, the master files and the rest
  are real copies, so a tool that edits them in a modlist's folder never changes Steam's. That copy is the modlist's
  `root` folder (see **Games folder** below). Deleting a modlist deletes its folder. **Open root directory** (in the game
  page's **⋯** menu) opens the selected modlist's game copy, and **Open mods folder** its `mods` folder. The game's **Settings** shows where the selected modlist plays from (with
  **Open folder**) and has the switch to turn this off, which puts modlists back into the game folder at their next
  deploy. Mods you had already deployed into Steam's folder move out at the next deploy. Steam needs to be running
  when you play, as usual.
  For Morrowind, OpenMW is pointed at the deployed modlist's copy: ModIt rewrites the `data=` line for Morrowind's
  `Data Files` in `openmw.cfg` (your other lines stay as they were), and **Restore game folder** puts your
  `openmw.cfg` back exactly.

A modlist is a set of mods in priority order: when two mods contain the same file, the one lower in the list wins.
Turning a mod off keeps it in the modlist without deploying it. (Elsewhere in ModIt, a modlist's list of mods is
sometimes called its profile.)

**Deploy** makes the game folder match the modlist:
- Files are hard-linked when possible (instant, no extra disk space), otherwise copied.
- Before deploying, the **Overview** shows what will change and any problems the game's plugin found. For Skyrim, that includes missing masters, too many plugins, and SKSE notes.

**Dismiss** on a problem or warning, or **Don't notify me again** on an update question, hides it in that modlist for
good. **Skip this version** on an update question hides only that version. The modlist's **Settings** tab lists them under **Dismissals**; **Show again** brings one back.

If ModIt or your PC stops mid-operation, ModIt finds the interrupted operation at the next start and offers to undo
it or finish it. Nothing is left half-done.

**Restore game folder** removes everything ModIt deployed and restores the originals it backed up.
**Verify** checks that deployed files still match; **Verify and repair** fixes them.

**Check dependencies** (on the Mods tab of games with a mod site) asks the site what each mod in the profile requires, at the version you have. For Minecraft it also reads each mod's own description inside its .jar, which is what the game itself checks when it starts, including mods bundled inside other mods (for example the Veil library inside Sable) with their own versions. When the problem is with a bundled mod, the fixes act on the mod that includes it. It lists:
- required mods the profile lacks or has turned off, and which mods need them (including requirements written only in the jar, not on the site);
- mods that can't run together, and mods that need a different version of another mod;
- mods made for another Minecraft version or mod loader, mods installed twice, and files that aren't valid mods.

**Add them** turns on missing mods that are off and downloads the rest from the mod site, along with anything they need in turn. **Copy the list** puts the whole report on the clipboard.

The same problems show on the **Overview** before you deploy. Each says what's wrong in one short sentence (for example "Sodium doesn't work with Veil older than 4.3.3, and Sable includes Veil 4.3.2."); **Details** opens the longer explanation with the file names, exact versions and the mod author's own words. The **×** dismisses a problem for good; it comes back only if it changes (for example other versions are involved). Each also has buttons for the fixes ModIt can do; the highlighted one is the suggested fix:
- **Download …** finds a missing mod on the mod site and adds it, with anything it needs.
- **Change … version** shows the versions the mod site has for this instance (newest first, with what's needed) and switches to the one you pick. When ModIt can confirm from a version's own file (read from the mod site a few kilobytes at a time, compared with the game loader's own rules) that it meets what the other mod needs, that version is marked "meets what's needed" and preselected. It never marks a version by guessing from its name. Only for mods that came from a mod site.
- **Get a version for 1.21.1** / **Get the NeoForge version** does the same for a mod made for another Minecraft version or loader.
- **Keep …** keeps one copy of a mod that's in the profile twice (the newest is suggested) and takes the others out.
- **Remove …** takes a mod out of the profile. It stays in your library, so you can add it back from the Mods tab.

**When Minecraft crashed:** the Overview also reads the instance's newest crash report (in its `crash-reports` folder) and, when the report shows which mod caused the crash, puts that first: *Minecraft crashed on 30 Nov at 03:17 because of Upcycle 2.0.0*, with the error and the **Change … version** and **Remove …** fixes. It goes away by itself once that mod is removed or changed to another version, once you start the game again, or after a week. Some crashes don't point at one mod (for example running out of memory); those aren't shown. Nothing is sent anywhere.

After a fix, the Overview checks again. Deploy (or press Play) to apply the changes to the game folder. Mods added from a file can't be checked with the site, but their jars are still read. With hundreds of mods it takes a minute or two, because Modrinth limits how fast it can be asked.

If files ModIt deployed have been removed from the game folder since (by hand or by another program), **Play** says so and offers to put them back from the library before starting. Otherwise mods would be missing the libraries they need.

**Mods that need SKSE:** if a mod in a Skyrim modlist needs SKSE and the modlist doesn't have it, the Overview says which
mods, and **Play** asks before starting. When SKSE is in your library, **Add SKSE** puts it in the modlist. ModIt knows from
a mod's files (SKSE plugins, SkyUI and mods built on it) or from the requirements on its Nexus page. It can't tell for a mod
added from a file that isn't linked to Nexus and only uses SKSE inside its scripts.

### Games folder

Everything ModIt makes for your games is in one place: `Games` inside the data folder. It's empty until you add a game;
each game gets its own folder (`Games\Skyrim Special Edition`), and each modlist you create or import gets its own
folder inside it with only that modlist's files, laid out for that game:

- **Skyrim and Morrowind:** `root` (the modlist's copy of the game), `mods` (one folder per mod in the modlist),
  `profiles` (its load order: `plugins.txt`, or `openmw.cfg` for Morrowind) and `overwrite` (files tools made).
- **Minecraft:** the modlist is the instance itself: `mods`, `config`, `resourcepacks`, `shaderpacks` and what the game
  adds. The files all instances share (versions, libraries) are in `runtimes\Minecraft`.
- **R.E.P.O.:** `root`, `mods` and `overwrite`. **Other games:** `mods` and `overwrite`.

Mod files are hard links to ModIt's stored copy (no extra space, and read-only so the stored copy can't be changed by
accident); settings files (`.ini`, `.json`, plugin files and the like) are each modlist's own copy. On another drive,
where links can't reach, they're copies. In a modlist's **⋯** menu, **Open modlist folder**, **Rename this modlist…**
and **Duplicate this modlist…** keep these folders in step, and adding or removing a mod updates `mods` at once.
Removing a game deletes its folder in `Games`, never the game itself. Look, don't change: manage mods in ModIt.

Updating from an earlier ModIt moves your existing folders here once, at startup (the logo stays while it does).
Nothing is deleted that isn't moved first; if something can't move yet (a file in use), ModIt says so and finishes the
next time.

## 4. Sharing setups (modlists)

Everything about sharing a modlist is on the game's own page (click the game in **My Games**). Its buttons are
**New modlist**, **Import…**, **Community Modlists** and **Share Modlist**.

**Share Modlist** highlights itself; then point at a modlist and click its **Share Modlist** button (or click the
modlist). A form asks:
- which of your **repositories** to put it in (added on the **Repositories** page, with a token), its name, a version
  and optional notes;
- the **recommended memory (RAM)**: set automatically for whoever imports it (lowered if their PC has less);
- which **files** to include, for games that have some worth sharing. For Minecraft: game options (`options.txt`), the
  server list, mod configs (`config`, `defaultconfigs`) and KubeJS scripts. Only small files go (up to 4 MB each, 24 MB
  in all); their sizes are shown.

ModIt uploads the list of mods, exact versions, file hashes and where each mod came from (never the mod files), plus
the loader, its version and the game version. Before uploading it checks that friends can download every mod; mods
added from files on your PC are listed (**Copy list**) and nothing is shared until you upload them on **Upload Files**
or remove them. A modlist you shared before shows **Update Modlist**: updating replaces the shared version in the same
repository, after a warning that this can't be undone and that what you upload is final for that version.

**Versions.** Shared modlists have versions like mods, so everyone can be on the same one. The first is 1.0.0, and each
update suggests the next (a modlist that had a date for its version goes on with dates). Updates must have a higher
version and keep the name, or friends wouldn't be asked to update. The version shows on the modlist's page and tile, with
**changed** when its mods, their versions, order or on/off switches aren't the shared version's any more. If a friend
shared a newer version than yours, ModIt warns you before you replace it. A modlist you imported can be shared as its next
version too (with a token for that repository), or as a new modlist.

**Community Modlists** lists what was shared for this game in your repositories; **Import** gets one. **Import…** asks
what you're importing: a modlist file (`.mwlist`) someone sent you, another manager's pack (a CurseForge modpack for
Minecraft, an r2modman profile for R.E.P.O.), or for Minecraft an instance folder you already have.

**Updates.** A modlist imported from Community Modlists keeps following the shared one. When it's shared again with a
newer version, ModIt asks whether to update your copy (also if you shared it first and a friend updated it): when ModIt starts, every 30 minutes while it's open, and when
you open the game's page. **Update now** installs, updates or takes out mods to match, in its order; deploy afterwards.
After **Not now**, the modlist's page keeps an **Update to …** button.
When you open a modlist and newer versions of its mods are out (including updates friends uploaded), ModIt asks too:
**Update all** installs them in place. Each new version is asked about once per session; **Check for updates** on the
Mods page asks the sites again and shows the question whenever there's something to update.

Importing a modlist you already have (the same shared one, or one with its name) asks first. **Replace** makes yours the
same as the imported one: its mods are installed, updated or taken out to match, and its folder and saves stay. **Make a
copy** adds it next to yours. If some mods can't be installed, yours isn't replaced, and cancelling puts it back as it was.

Importing starts at once: the new modlist appears as a tile with a progress bar. Point at it and click **Cancel import**
to stop; everything it made is removed, including the files it downloaded (files you already had stay). For Minecraft
it gets the loader, loader version, Minecraft version and recommended memory the list was made with (ModIt asks only
for what the list doesn't say), then it's set up and deployed with the shared files in place. Mods already in your
library are reused; the rest are downloaded and checked against the list's hashes. When a mod's listed version is made
for another loader or Minecraft version and its site has one made for this modlist, ModIt installs that one instead
without asking; only mods with no fitting version are left for you to decide on the Overview.

## 5. Plugins

Plugins teach ModIt about games and mod sites. Every plugin runs in a Windows sandbox with **no access to your files
or the network**: ModIt does everything on its behalf, and only what you allow on the **Plugins** page. There you
can also see what each plugin did recently.

**Install from file…** on the Plugins page installs a third-party `.mitplugin`:
- **Before installing:** ModIt shows who signed it and what it asks for.
- **Unsigned packages:** clearly flagged. Install those only if you trust where you got them.
- **After installing:** new plugins are turned off until you turn them on.
- **Tampering:** a plugin whose files changed after installation is stopped.

### Sharing your own files (Upload Files)

Your own mods, resource packs and other files can live in GitHub repositories that your group uses as a mod shelf. You
add repositories and your token on the **Repositories** page and upload on **Upload Files** (both in the sidebar). It's free. The repositories are public, so follow GitHub's rules: upload only your
own work, or mods you have permission to share.

**First time (once):**
1. **Create the repository.** On github.com, create a public repository (e.g. `our-mods`) and tick **Add a README file**.
2. **Add it in ModIt.** On the **Repositories** page, paste its link or `owner/name` and click **Add**.
   - **Share it with friends:** click **Share code** next to the repository and send them what it copies. They copy it,
     open **Repositories** in ModIt and click **Paste code**, check the name it shows, and click **Add**. Nobody types a
     name, and friends who only download don't need a GitHub account.
   - The code only says which repository to add: it isn't a password and doesn't let anyone upload. ModIt reads the
     clipboard only when **Paste code** is clicked, and ignores anything on it that isn't a repository code.
   - Only add codes from people you trust: their mods are programs that run on your PC.
3. **Save a token.** On the **Repositories** page click **Create a token…**:
   - Choose **Only select repositories**, pick your repositories, and set **Contents: Read and write**.
   - Paste the token into **Token** on the **Repositories** page and click **Save**. ModIt keeps it in Windows Credential Manager and never shows it again.
   - Repositories owned by someone else (a friend who gave you access) can have their own token, under **Separate token…**.

**Each upload:** on **Upload Files → Upload a file**:
1. Pick the repository and the **Game** (one entry per game, e.g. Minecraft: Java Edition), then the **Modlist** to add it to. **Also add it to "…"** (on by default) installs it in that modlist after uploading, from your repository, the way friends get it.
2. Pick the **File type**. The list depends on the game: for Minecraft it's Mods, Resource packs, Shader packs, Config files, or Several (a zip with mods/, config/… folders inside); Skyrim has Mods and Game folder files (ENB, script extender); R.E.P.O. has Mods and Config files. Friends' ModIt puts the file in that place when they install it, even when it couldn't tell from the file itself, and resource and shader packs show on their own **Get** tabs.
3. **Choose file…**. ModIt fills in the name and version from the mod itself when it can, and shows what friends will also get (e.g. BepInEx or REPOLib from Thunderstore).
4. Add notes if you like, and click **Upload**. To update a mod, upload it again with a higher version. When something with the same name was uploaded for that game before, by you or a friend, ModIt shows its last version next to **Version** and fills in the next one (1.3.4 after 1.3.3). A version you typed, or that the file states, stays; if it isn't higher than the last one, ModIt says so and offers the next one. **Remove earlier versions** (on by default) deletes the lower versions of that file from the chosen repository once the new one is up, whoever uploaded them. This can't be undone. Friends who installed one keep it, but it can no longer be picked under **Version…**, and a shared modlist that lists it installs the newest one instead. Untick it to keep them.

**Friends install** from the game's **Get mods** tab by picking **Group mods (GitHub)** in the source list. Requirements come along automatically.

## 6. When something goes wrong

- **Crashes:** crash reports are saved on your PC (in `logs` inside the data folder). Nothing is sent anywhere.
- **Bug reports:** **Settings → Create diagnostics bundle…** writes one zip with versions, your games and profiles (not your mods), recent operations, plugin states and crash reports. Your user folder, account name, e-mail addresses and keys are removed. Attach it to a bug report if you choose.
- **Command line:** `modit status` lists interrupted operations; `modit recover` undoes them (`--resume` finishes them instead).

## 7. Where things are

- **Data folder:** `%LOCALAPPDATA%\ModIt` holds the library, mod store, backups, operation journal and plugins, and `Games` (each game's and modlist's folders). Start ModIt with `--home <folder>` to use another location. Don't put it in a cloud-synced folder.
- **Your game folders:** they only contain what you deployed, and **Restore game folder** removes it.

## 8. Not there yet

- **Skyrim:** installing from Nexus Mods without a personal API key (signing in comes once Nexus registers ModIt), manual load-order editing.
- **Morrowind:** installing from Nexus Mods without a personal API key, other mod sites, mlox load-order rules, the original engine (Morrowind.exe with MGE XE / MWSE).
- **Minecraft:** CurseForge; installing mod loaders and launching. For now, create an installation in the official launcher and set its game directory to your instance folder.
- **Releases:** signed releases and automatic updates.
- **Sharing:** links (`modit://`) and online sharing.
