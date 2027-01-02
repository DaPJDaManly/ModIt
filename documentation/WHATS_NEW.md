<!--
  Release notes, shown once in ModIt's What's New window after an update. Newest first.
  Format and writing rules: documentation/RELEASE_NOTES.md. Never edit a "## " heading after it's pushed.
-->

## 2027-01-02 · Deploy count fix
Version: 0.8.0-alpha
Summary: A modlist no longer says it has a change to deploy when everything is already in the game folder.

### Fixes
- Stuck Change Count: A folder kept because a removed mod left its own settings there no longer counts as a change to deploy.
- Play After Deploying: Deploy, then play starts the game whenever the deploy worked, even if ModIt still counts a change.

### Improvements
- Changes Are Named: The modlist's page says which files or folders are still to be deployed, not only how many.

## 2026-12-31 · Modlist versions
Version: 0.8.0-alpha
Summary: Shared modlists now have versions like mods do, so you and your friends can stay on the same one.

### New Features
- Modlist Versions: A shared modlist's page and tile show its version, and say when your copy was changed since.
- Update Button: When a newer version is out, update from the modlist's page at any time, even after choosing Not now.
- Share A Friend's Modlist: Changed a modlist you imported? Share it as the next version for everyone who has it.
- Replace Or Copy: Importing a modlist you already have asks whether to replace it, make a copy, or cancel.

### Improvements
- Next Version Suggested: Sharing starts at 1.0.0 and then suggests the next version, which must be higher than the last.
- Everyone Is Asked: Whoever shared a modlist first is now also asked to update when a friend shares a newer version.

## 2026-12-31 · Deploy progress
Version: 0.8.0-alpha
Summary: Deploying a modlist now shows a progress bar on its page, so you can see how far it is.

### Improvements
- Deploy Progress Bar: See what a deploy is doing and how many files are left, on every tab and on the Tools page.

## 2026-12-30 · Damaged mods named
Version: 0.8.0-alpha
Summary: A modlist still opens when a mod's files were removed outside ModIt, for example by an antivirus.

### Fixes
- Modlist Not Loading: The page now opens, names the mod with missing files, and offers to remove it from the modlist.
- Clearer Deploy Message: A deploy now says which mod has missing files, and changes nothing.

## 2026-12-30 · Minecraft starts again
Version: 0.8.0-alpha
Summary: Minecraft modlists made before the folder change start again, with their worlds and settings.

### Fixes
- Unable To Create Directory [Minecraft]: Play now points the Minecraft launcher at each modlist's current folder.

## 2026-12-30 · Tidier repositories
Version: 0.8.0-alpha
Summary: Uploading a new version of a mod now removes its earlier versions, so your repository stays easy to browse.

### Improvements
- Earlier Versions Removed: They go once the new version is up. Untick the option on Upload Files to keep them.

## 2026-12-30 · Edit INI files
Version: 0.8.0-alpha
Summary: Change your mods' settings without leaving ModIt: the Mods tab now lists every INI file in the modlist.

### New Features
- Edit INI File: Find a mod's INI file beside your mods list, edit it in a popup and save. Deploy puts it in the game.

### Improvements
- Add Installed Mods: To put a mod you removed back in a modlist, open the ⋯ menu and choose Add an installed mod.

## 2026-12-30 · Your INI edits apply
Version: 0.8.0-alpha
Summary: INI and config files you edit in a modlist's mods folder now reach the game when you deploy or play.

### Fixes
- Edited INI Files: Deploy now puts your edited version in the game, and Play offers to deploy it first.

## 2026-12-29 · Next version for uploads
Version: 0.8.0-alpha
Summary: Upload Files now recommends a version, based on the last one uploaded with the same name.

### Improvements
- Recommended Versions: See the last uploaded version of a mod, with the next one filled in for you.

## 2026-12-29 · Arrows open details
Version: 0.8.0-alpha
Summary: Rows in your lists now open only from their arrow, so clicking or dragging one never opens it by accident.

### Improvements
- Open With Arrows: Click the arrow on a mod, plugin, pack or search result to show its details. Clicking elsewhere doesn't.

## 2026-12-29 · Categories for your mods
Version: 0.8.0-alpha
Summary: Group mods into your own categories, type a mod's place in the load order, and dismiss updates you don't want.

### New Features
- Mod Categories: Press View in the Mods tab to group mods your own way. It never changes the load order.
- Change Load Order: Right-click a mod and enter its place in the load order. It works in both views of the Mods tab.
- Dismiss Updates: Skip a version that doesn't suit your game or other mods, or every update of that mod.

### Improvements
- Picking Several Mods: Hold Ctrl or Shift and click to pick mods, then move them to a category together.

## 2026-12-29 · Your own plugin order
Version: 0.8.0-alpha
Summary: Move plugins in the Plugins tab by dragging them or with arrows, one at a time or several together.

### New Features
- Move Plugins [Skyrim, Morrowind]: Drag a plugin to its new place, or point at it and use its arrows. Deploy to use it.
- Move Several Plugins [Skyrim, Morrowind]: Hold Ctrl or Shift and click to pick plugins, then move them all at once.
- Automatic Order [Skyrim, Morrowind]: Go back to the order ModIt works out with one button in the Plugins tab.

## 2026-12-29 · Nemesis finishes its work
Version: 0.8.0-alpha
Summary: Nemesis can replace skeleton files too, and pressing Play no longer undoes the animation files it made.

### Fixes
- Nemesis And Skeletons [Skyrim]: Nemesis no longer stops at skeleton.hkx. Deploy, then run it again.
- Missing Files Check: Putting missing files back before you play keeps the files that your tools have changed.

## 2026-12-29 · Mods that work in the game
Version: 0.8.0-alpha
Summary: Nemesis can finish its work again, and files that tools save in the mods folder can be added to the modlist.

### New Features
- Files In Mods Folder: The Overview offers to add files that you or a tool put in a modlist's mods folder.

### Improvements
- Mods Without Plugins [Skyrim, Morrowind]: The Plugins tab says how many mods have no plugin file, and which ones.
- Failed Tool Runs [Skyrim]: The Overview tells you when Nemesis or Pandora was started but made no animation files.

### Fixes
- Nemesis Behaviors [Skyrim]: Nemesis no longer fails on read-only files. Deploy, then run it again for your animation mods.
- Saved Tool Files: Updating or removing a mod no longer deletes files that a tool saved in the mod's folder.

## 2026-12-29 · A proper plugin list
Version: 0.8.0-alpha
Summary: See every plugin in load order, what's wrong with it, and turn single plugins off without removing their mod.

### New Features
- Plugin List [Skyrim, Morrowind]: The Plugins tab shows each plugin's place, state, mod, masters, errors and warnings.
- Plugin Switches [Skyrim, Morrowind]: Turn a single plugin on or off in a modlist. Copies and shared modlists keep your choices.

## 2026-12-29 · Mod pages and your own tools
Version: 0.8.0-alpha
Summary: Open the page of anything you're about to download, and choose the exact program a tool starts.

### New Features
- Add Tool From File: On the Tools page, pick a tool's .exe, or an archive and the right program in it. Run starts that file.

### Improvements
- View Page: Click a result on any Get page, then View page, to open it on its site. Modpacks have the button too.

### Fixes
- Steam Error [Chernobylite]: Play no longer stops with "Steam has not launched properly". Keep Steam running while you play.

## 2026-12-29 · Dismissals and the right Skyrim files
Version: 0.8.0-alpha
Summary: Dismiss any notice for good and bring it back in Settings, and get Nexus files made for your Skyrim version.

### New Features
- Dismissals: Dismiss a problem, warning or update notice in a modlist for good. The modlist's Settings can show it again.
- Version Check [Skyrim]: The Overview names SKSE plugins made for another Skyrim version before you start the game.

### Improvements
- Fewer Notices: ModIt no longer warns about required downloads from other sites, such as Visual C++.
- Matching Files [Skyrim]: Install picks the Nexus file made for your Skyrim version when the page says which one that is.

### Fixes
- Behavior Data Injector [Skyrim]: Installing it also gets Universal Support, the build for Skyrim 1.6 and later.
- Removing Tools: Remove on the Tools page also takes the tool's mod out of the modlist.
- Required Mod Order: Required mods are now placed below the mod that needs them, so its files win.

## 2026-12-29 · Chernobylite and smarter modlists
Version: 0.8.0-alpha
Summary: ModIt now supports Chernobylite, gets the mods a mod needs, filters Nexus Mods and explains crashes and broken DLLs.

### New Features
- Chernobylite [Chernobylite]: Add it from Steam, get mods from Nexus Mods, and play each modlist from its own game copy.
- Nexus Filters: Filter by categories, tags to include or leave out, language, size, downloads, endorsements and more.
- Required Mods: Installing a mod also gets the mods its page requires, or lists each one with a link to its page.
- Tool Reminders [Skyrim]: The Overview says when to run LOOT, Pandora or Nemesis again after your mods change.
- Crash Logs [Skyrim]: With a crash logger installed, read its logs on the Overview, with the mod each crash points to.
- DLL Fixes [Skyrim]: After SKSE can't load a DLL, the Overview names its mod, says why and offers a fix.
- Adult Mods: Turn on adult mods in Settings under Content. They stay hidden until you do.

### Fixes
- Nemesis And BodySlide [Skyrim]: Tools can now download them, and finds and runs copies added on Get mods.
- Pandora Folder [Skyrim]: Pandora now works in the modlist's own game folder instead of the Steam one.
- LOOT Order [Skyrim]: The order LOOT saves is kept when you deploy or switch modlists.

## 2026-12-25 · Tidier Get pages
Version: 0.8.0-alpha
Summary: Search results on Get mods and the other Get pages now show just the name and Install until you click one.

### Improvements
- Collapsed Results: Click a result to show its description, pictures, versions and other buttons, and again to hide them.

## 2026-12-25 · Tidier modlists
Version: 0.8.0-alpha
Summary: Everything in a modlist now shows just its name until you click it, so long lists are easier to look through.

### Improvements
- Collapsed Lists: Click a mod, resource pack or shader pack to show its description and buttons, and again to hide them.

## 2026-12-25 · All files of a Nexus mod
Version: 0.8.0-alpha
Summary: See every main, optional, miscellaneous and old file of a Nexus mod in ModIt, and install the ones you want.

### New Features
- Files [Skyrim, Morrowind]: Files on a Nexus mod lists everything on its Files tab, with sizes, dates and descriptions.
- Extra Files: Optional, update and miscellaneous files are added next to the mod's main file instead of replacing it.

### Improvements
- Version Names: Choosing a version shows the file's name and kind where the mod site gives them.

## 2026-12-25 · Missing SKSE warning
Version: 0.8.0-alpha
Summary: ModIt now warns when mods in a Skyrim modlist need SKSE and it isn't there, and can add it before you play.

### New Features
- SKSE Check [Skyrim]: The Overview and Play name the mods that need SKSE, from their files and their Nexus pages.
- One-Click Fix: If SKSE is already in your library, ModIt can add it to the modlist, deploy and start the game.

## 2026-12-25 · Solid Synthwave panels
Version: 0.8.0-alpha
Summary: The Synthwave skin's panels are now practically solid and its sunset is dimmer, so text is easier to read.

### Improvements
- Synthwave Skin: Panels no longer let the sun through, and page text sits on a darker background.

## 2026-12-25 · Large mod archives
Version: 0.8.0-alpha
Summary: Large mods packed with a big dictionary, such as USSEP for Skyrim, now install instead of being called damaged.

### Fixes
- Large 7z Mods: Archives that need more than 64 MB of memory to unpack now install; the limit is 1.5 GB.

## 2026-12-24 · Games folder
Version: 0.8.0-alpha
Summary: Each game and modlist now has its own folder in ModIt's Games folder, holding only that modlist's files.

### New Features
- Games Folder: Adding a game makes its folder; each modlist gets one inside with the folders that game needs.
- Modlist Folders: Skyrim and Morrowind modlists hold root, mods, profiles and overwrite; Minecraft keeps its instance.
- Rename And Duplicate: A modlist's ⋯ menu can rename or duplicate it, and its folder follows.

### Improvements
- Open Mods Folder: Now opens the selected modlist's mods, one folder each, and only the mods in it.
- Safer Stored Mods: Linked mod files are read-only, so a game or tool can't change ModIt's stored copy.
- One-Time Move: Your existing folders move into Games at startup; nothing is deleted before it's moved.

## 2026-12-24 · Open mods folder
Version: 0.8.0-alpha
Summary: The game page's menu can now open a folder with every installed mod, one folder each, to look through their files.

### Improvements
- Open Mods Folder: Under Open root directory in the ⋯ menu, shows every mod installed for the game, each under its own name.

## 2026-12-24 · Open root directory
Version: 0.8.0-alpha
Summary: The game page's menu can now open a modlist's own game folder, where everything ModIt adds for it lives.

### Improvements
- Open Root Directory: Under Open game folder in the ⋯ menu, opens the selected modlist's own folder with its SKSE, ENB and mods.

## 2026-12-24 · Morrowind modlist folders
Version: 0.8.0-alpha
Summary: Morrowind modlists now each play from their own copy of the game folder too, with OpenMW pointed at it.

### New Features
- Modlist Folders [Morrowind]: Each modlist's Data Files mods go into its own copy of the game folder, not Steam's.
- OpenMW Follows [Morrowind]: openmw.cfg's Data Files line points at the deployed modlist's copy; Restore puts your file back.

## 2026-12-24 · Modlist game folders
Version: 0.8.0-alpha
Summary: Each Skyrim modlist now plays from its own copy of the game folder, so Steam's game folder stays unmodded.

### New Features
- Modlist Folders [Skyrim]: Each modlist gets its own game folder for its mods, SKSE, ENB and DLLs, made the first time it's deployed.
- Little Extra Space [Skyrim]: Large archives are shared with Steam's copies on the same drive, so each folder takes little space.
- Folder Switch [Skyrim]: The game's Settings show where a modlist plays from, with a switch to deploy into the game folder instead.

## 2026-12-24 · One click per tab
Version: 0.8.0-alpha
Summary: Clicking a sidebar tab plays its click sound once again, however long you hold the mouse button.

### Fixes
- Sidebar Click: A sidebar tab no longer clicks twice, once on pressing and again on letting go of the mouse button.

## 2026-12-24 · Startup animation
Version: 0.8.0-alpha
Summary: ModIt now opens with its own animation: the icon powers on and the name assembles in time with the startup sound.

### New Features
- Startup Animation: The icon grows on each rising note, settles on the bell, and the ModIt name assembles beneath it.
- Skin Lighting: The animation takes each skin's colours, from Aero's soft blue to Synthwave's neon and Kawaii's sparkles.
- Skip Or Calm: Click or press any key to skip it; with Windows' animation effects off, a calm version plays instead.

## 2026-12-24 · Skins, second look
Version: 0.8.0-alpha
Summary: Four skins redrawn: an XP window frame, frosted neon glass, a hacker workstation and a world of kawaii doodles.

### Improvements
- XP Window Frame: Frutiger Aero draws a blue XP title bar and silver frame, with working Minimize, Maximize and Close buttons.
- Frutiger Aero Art: New sunlit hills, cumulus clouds, glass bubbles and tropical fish swimming through the sky and water orbs.
- Frosted Synthwave: Synthwave's panels are more solid glass over a blurred neon sunset, so text stands out clearly.
- Hacker Workstation: Cyberhacker adds circuit traces, console text, hex dumps, a readout panel and a network map.
- Kawaii Doodles: Kawaii becomes a stationery world of little chibi girls, kittens, shiba, bunnies and cute doodles.
- Skin Accents: Switches, checkboxes and sliders take each skin's accent colour too.

## 2026-12-24 · Skins
Version: 0.8.0-alpha
Summary: Seven complete looks for ModIt, from glossy Aero glass to neon Synthwave, picked in Settings and applied at once.

### New Features
- Skins: Choose ModIt, Frutiger Aero, Synthwave, Cyberhacker, Very Dark, Light or Kawaii in Settings, Appearance, Skin.
- Skin Previews: Each skin's tile is a small preview drawn in that skin; your choice applies everywhere and is remembered.

## 2026-12-24 · Thunderstore updates and clicks
Version: 0.8.0-alpha
Summary: Thunderstore mods can be updated and switched between versions again, and every choice you make clicks softly.

### Improvements
- Click Sound: Plays the soft tab click when you click or choose anything, such as tabs, buttons, lists and menus.

### Fixes
- Thunderstore Updates [R.E.P.O.]: Lists every version of a Thunderstore mod, so Update and Version… work instead of finding none.
- Thunderstore Refresh [R.E.P.O.]: Reads Thunderstore again on Refresh and Check for updates, so new uploads show at once.

## 2026-12-21 · Opening sounds
Version: 0.8.0-alpha
Summary: Opening a game or a modlist now has the same soft click as the sidebar tabs.

### Improvements
- Opening Sounds: Plays the sidebar's tab click when you open a game from My Games or Home, or a modlist from a game's page.

## 2026-12-21 · Interface sounds
Version: 0.8.0-alpha
Summary: Quiet synth cues in the same style as the startup sound, with a switch to turn every sound off.

### New Features
- Interface Sounds: Plays short cues for sidebar tabs, finished downloads and imports, sharing a modlist, and What's New.
- Sound Effects Switch: Turns every sound off at once in Settings, Appearance; the startup and interface sounds have their own switches.

## 2026-12-21 · Startup sound
Version: 0.8.0-alpha
Summary: ModIt greets you with a short synth chime when it opens.

### New Features
- Startup Sound: Plays "Neon Awakening", an original synth chime, when ModIt opens; turn it off in Settings, Appearance.

## 2026-12-21 · ModIt updates
Version: 0.8.0-alpha
Summary: ModIt asks when a newer version of itself is out, then updates and reopens with what's new.

### New Features
- ModIt Updates: Asks at start when a newer ModIt is out; Update now installs it with ModIt Setup and reopens ModIt.
- Update Settings: Adds Check for updates to Settings, About, with a switch for the check at start.

## 2026-12-21 · Update prompts
Version: 0.8.0-alpha
Summary: ModIt asks whether to update when a followed modlist or a mod in your modlist has a newer version.

### New Features
- Modlist Updates: Asks to update a modlist imported from Community Modlists when it's shared again, then updates your copy in place.
- Mod Update Prompt: Asks to update a modlist's mods when newer versions are out as you open it, with Update all.

### Improvements
- Adding Minecraft [Minecraft]: Adds the game straight away like the others; create or import modlists on its page.
- Existing Instances [Minecraft]: Imports an instance folder you already have from Import… on the game's page.

## 2026-12-12 · Mod updates
Version: 0.8.0-alpha
Summary: ModIt shows when a newer version of an installed mod is out, including updates friends upload, and installs it in one click.

### New Features
- Mod Updates: Shows "Update to …" on mods in a modlist and on Get Mods when the mod's site has a newer version, and installs it in place.
- Check for Updates: Asks each mod's site again for its newest version, from the Mods page.

### Fixes
- Group Mods: Shows the details and versions of mods from your group's repositories, so Version… lists them and their updates appear.

## 2026-12-06 · ModIt Setup
Version: 0.8.0-alpha
Summary: ModIt can be installed and updated with a small setup program that downloads the newest release.

### New Features
- ModIt Setup: Downloads the newest release, checks it, installs it for your account with shortcuts, and updates it when run again.
- Uninstall: Removes ModIt from Settings, Apps, keeping your modlists, library and settings.

## 2026-12-05 · Refresh buttons
Version: 0.8.0-alpha
Summary: Lists from mod sites and repositories can be refreshed to show what was uploaded or updated while ModIt was open.

### New Features
- Refresh: Gets the latest from the site on Get Mods (and its resource pack and shader tabs), Get modpacks and Community Modlists.

### Improvements
- Community Modlists: Shows a modlist just shared right away, without waiting for the list to expire.

## 2026-12-05 · Saved FOMOD choices
Version: 0.8.0-alpha
Summary: Choices made in a FOMOD installer are saved and shared in modlists, so imports install the same files without asking.

### Improvements
- Saved FOMOD Choices [Skyrim, Morrowind]: Saves each mod's installer choices and includes them in exported modlists.
- Modlist Imports [Skyrim, Morrowind]: Replays the saved choices without asking; the wizard opens only if the installer has changed since.

## 2026-12-05 · FOMOD installers
Version: 0.8.0-alpha
Summary: Mods with a FOMOD installer can be installed, choosing their options in a step-by-step wizard.

### New Features
- FOMOD Installers [Skyrim, Morrowind]: Opens a wizard with the installer's steps, options, pictures and descriptions, then installs only the files chosen.

### Improvements
- Recommended Options [Skyrim, Morrowind]: Preselects the options an installer recommends, including patches for mods already in the game.

## 2026-12-05 · More Nexus Mods pictures
Version: 0.8.0-alpha
Summary: Nexus Mods mods show the pictures in their descriptions, not only their main picture.

### Improvements
- Mod Pictures [Skyrim, Morrowind]: Shows the main picture and those in a mod's description hosted on Nexus Mods, fetched when the pictures are opened.

## 2026-12-05 · Link Imports and dependencies
Version: 0.8.0-alpha
Summary: Imported mods can be linked to their mod site pages, and every mod can show what it needs.

### New Features
- Link Imports: Links mods added from a file or another mod manager to their mod site page by name, with its pictures, versions and details.
- Dependencies: Lists what a mod needs on Get Mods and in modlists, marks what the modlist has, and installs missing mods ModIt can download.

### Improvements
- Nexus Mods Categories [Skyrim, Morrowind]: Lists categories on Get Mods in alphabetical order.
- Nexus Mods Details [Skyrim, Morrowind]: Shows the name, pictures and version from Nexus Mods for mods installed from there.

## 2026-12-05 · Starter modlists
Version: 0.8.0-alpha
Summary: A modlist can name mods by their source alone, installing each mod's newest file, before exact files are known.

### New Features
- Starter Modlists: Imports lists that name mods by source without checksums, installing each newest main file. Export afterwards for the exact list.

## 2026-12-03 · Mod Manager Download links
Version: 0.8.0-alpha
Summary: Nexus Mods' Mod Manager Download button can install into ModIt, so free accounts can install from Nexus Mods too.

### New Features
- Mod Manager Download [Skyrim, Morrowind]: Opens nxm:// links from Nexus Mods in ModIt and installs the file into the modlist chosen.
- Download Links: Makes ModIt open a mod site's download links, when turned on from the site's plugin on the Plugins page.

### Improvements
- Readable Mod Names [Skyrim, Morrowind]: Names mods installed from Nexus Mods after the mod rather than its number.

## 2026-12-03 · Nexus Mods installs for testers
Version: 0.8.0-alpha
Summary: Testers can install Nexus Mods files with their own personal API key while ModIt awaits registration with Nexus Mods.

### New Features
- Nexus Mods Installs [Skyrim, Morrowind]: Installs a mod's main file or any listed file using a personal API key saved on the Plugins page.

### Improvements
- Request Limits [Skyrim, Morrowind]: Names the Nexus Mods request limit reached and when it resets.

## 2026-12-01 · Nexus Mods browsing
Version: 0.8.0-alpha
Summary: Get mods lists Nexus Mods' Skyrim and Morrowind mods, with categories, sort orders and links to each mod's page.

### New Features
- Nexus Mods Browsing [Skyrim, Morrowind]: Lists mods with their picture, author, endorsements and downloads; View page opens the mod on Nexus Mods.
- Categories and Sorting [Skyrim, Morrowind]: Narrows the list by Nexus Mods category and sorts it by endorsements, downloads, update date, name and more.

## 2026-12-01 · App icon and plugin folder safety
Version: 0.8.0-alpha
Summary: ModIt has its own icon, and plugins can no longer deploy outside the folders they declare.

### Improvements
- App Icon: Shows the ModIt mark on ModIt.exe, the title bar and the taskbar.
- Plugin Folder Checks: Refuses game plugins whose deploy folders point outside the game or a named Documents or AppData folder.

## 2026-12-01 · Morrowind through OpenMW
Version: 0.8.0-alpha
Summary: Morrowind joins the supported games, played through the OpenMW engine.

### Game Integrations
- Morrowind Support [Morrowind]: Installs mods into Data Files and writes the plugin load order into OpenMW's configuration.
- Load Order Checks [Morrowind]: Orders plugins by their masters and detects missing masters before deploying.
- OpenMW Setup [Morrowind]: Downloads and installs OpenMW from its official releases; Play starts the game through it.

### Improvements
- Option Folders [Morrowind]: Installs the core folder of mods packed with numbered option folders.

## 2026-12-01 · Script extender launch
Version: 0.8.0-alpha
Summary: Play now starts Skyrim through SKSE whenever SKSE is installed.

### Game Integrations
- SKSE Launch [Skyrim]: Starts the game through skse64_loader.exe when present, so SKSE plugins load.

## 2026-12-01 · Game folder files and deletion progress
Version: 0.8.0-alpha
Summary: Mods can now place files in the game folder, and modlist deletion shows its progress.

### Game Integrations
- Game Folder Files [Skyrim]: Deploys a mod's Root folder next to SkyrimSE.exe, including SKSE imported from Mod Organizer 2.

### Improvements
- Deletion Progress: Shows progress on a modlist's tile while it is being deleted.

## 2026-12-01 · Modlist tools and release notes
Version: 0.8.0-alpha
Summary: Tools now run against a single modlist, and update notes are presented in a redesigned window.

### Improvements
- Modlist Tools [Skyrim]: Opens Tools from any modlist; a tool sees only that modlist's mods, deploying it first when needed.
- What's New: Presents update notes by category, with the installed version and release date.

## 2026-12-01 · Skyrim integration
Version: 0.8.0-alpha
Summary: Skyrim gains modlist import from other mod managers and a Tools page for common modding utilities.

### New Features
- Modlist Import [Skyrim]: Creates a modlist from a Mod Organizer 2 instance or Vortex staging folder, keeping mod order and enabled state.
- Import Validation [Skyrim]: Detects missing masters, plugin limit violations and file conflicts after an import.
- Tools [Skyrim]: Downloads, updates and runs LOOT, SSEEdit, Pandora and Synthesis.

### Improvements
- Tool Pages [Skyrim]: Links Nemesis, BodySlide and DynDOLOD to their download pages.

## 2026-12-01 · Modpack browsing
Version: 0.8.0-alpha
Summary: Modpack browsing gains sorting, tag filters, galleries and version selection.

### New Features
- What's New: Lists the changes in each update once, the first time ModIt starts after it.
- Modpack Filters [Minecraft]: Sorts modpacks as Modrinth does and filters by tags, requiring every selected tag.
- Modpack Details [Minecraft]: Shows each modpack's gallery and lists every available version.

### Improvements
- Supported Games: Lists games only; the custom folder option no longer appears as a tile.

### Fixes
- Library Tiles [R.E.P.O., Skyrim]: Game titles no longer appear twice on tiles that use store artwork.

## 2026-11-30 · Modpack installation
Version: 0.8.0-alpha
Summary: Minecraft modpacks can be browsed on Modrinth and installed as new instances.

### New Features
- Get Modpacks [Minecraft]: Browses Modrinth modpacks and installs one as a new instance.
- Compatibility Check [Minecraft]: Confirms a pack's Minecraft version, mod loader and loader build can be set up before installing.

### Improvements
- Pack Contents [Minecraft]: Installs a pack's configuration files and bundled mods, using its exact loader build.

## 2026-11-30 · Game library and repository sharing
Version: 0.8.0-alpha
Summary: Adding games moves to a dedicated page, and repositories can be shared with a code.

### New Features
- Supported Games: Adds games from a dedicated page; games already added are marked.
- Repository Codes: Shares a repository with a code that friends add with Paste code.

### Improvements
- Game Shortcuts: Right-clicking a game in My Games opens its files or removes it.
