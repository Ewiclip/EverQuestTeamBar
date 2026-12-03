# Team Bar release history

## 0.1.0-beta.29

- Organizes saved spell bars into containers with dedicated character columns inside one frame. Each container shares one settings/pencil/padlock toolbar, placement, scale and outside button groups; inline buttons remain specific to their character column. Existing bars and outside groups migrate automatically.
- Gives each character column a bordered nameplate with a distinct class badge, followed by its target and optional HP bar. The badge shows the class abbreviation and reveals the full class name on hover. Unavailable characters and inactive personas hide their columns, while the remaining columns retain the shared toolbar and outside buttons. Unverified target HP displays as unavailable.
- Pencil mode has one sideways “+ Add Spell Bar” strip at the right edge, with spacing and colors matching the bar. It appends an existing saved bar; temporary insertion guides appear only while dragging to reorder. Editors stay above the strip. Each column has a removal button that preserves its saved configuration; an empty container keeps an add strip and a Done control.
- Character columns have subtle frames, interior padding and small gaps between them. In pencil mode, drag either side border to resize that column independently, with live preview, save on release and Esc to cancel. Moving a container updates all columns together during the drag; container scaling adjusts the whole display together. Columns stay above their shared background during refreshes, resizing and persona changes, with editors above the complete bar.
- Watched spells and inline saved actions support compact layouts with up to three buttons per row or full-width spell-list rows. Compact spell buttons show their icon and status/timer. Spell hover text contains only the name and shortcut, such as “Spell Name  [Alt + 1]”. Watched spells use the same settings from pencil mode and the main editor. Attached action-button editors focus on shortcuts, pauses, repeat timing and target checks; display mode, floating placement and character/persona visibility remain in the main saved-button editor.
- Shared container buttons connect their configured recipients and remember them for automatic reconnection. Disabled containers and unplaced bars do not enroll characters for spell input.
- Button settings group the target filter and stop-on-target-change option together. Selecting Any target hides the checkbox and its explanatory text in both Settings and the overlay editor, retaining its saved preference.
- Corrects the duplicated “API” in the Generic API endpoint label.
- Repeats recover from a confirmed undelivered key without disconnecting the sender or replaying successful recipients. Held-key conflicts wait for release; retries retain target checks, manual-button access, and click-to-stop. Five consecutive delivery failures stop that repeat with a diagnostic instead of disconnecting all controls.
- Restores inventory, inspected-item, recipe, Advanced Loot/NPC-drop, and merchant collection on the current Live client, including installations in custom folders.
- Collection readers now discover supported addresses and field offsets from verified code patterns, like target reading. A new executable fingerprint alone no longer disables them. Unsupported or ambiguous layouts disable only the affected readers, with details on disabled tabs.
- Cross-checks window metadata, record formats, running code and stable reads before accepting collected data. Merchant observations remain local only and include unlimited stock from the open purchase list; limited stock is excluded.
- Recipes read loaded summaries and selected ingredient slots from open containers, including standing tradeskill stations. Loot without a matching corpse retains its local source association without inventing an NPC level or drop zone.

## 0.1.0-beta.28

- Fixed repeats stopping when a background profile operation briefly held the profile migration lock.
- Input uses settings kept in memory, loaded initially and refreshed on saves, deletions, or imports. Repeat checks no longer reopen settings files on every timer tick.
- Brief settings refreshes defer input without disconnecting the sender. Changed or invalid mappings still stop old sequences without automatically restarting them.
- Preserves hold-to-repeat feedback, manual buttons during repeats, custom game folders, and window-layout fixes.

## 0.1.0-beta.27

- Holding a button for 0.6 seconds starts repeat and shows its indicator before mouse release. Releasing leaves the repeat running; a second click stops it.
- Other buttons remain usable during repetition. Manual actions get priority after the current key releases, while each sequence retains its own action pauses and target checks.
- Target-change monitoring continues during other buttons' actions. Stopping a repeat preserves unrelated manual sequences; disconnecting or cancelling clears all pending work.
- Preserves custom game folders, bundled icons, and the existing window-layout fixes.

## 0.1.0-beta.26

- Click a button once to run its actions once, or hold for 0.6 seconds and release to repeat. Click the repeating button again to stop.
- Repeats run every configured action and pause, then wait a fresh random interval before the next cycle. The default interval is 1–2 seconds; custom ranges cannot be faster than one second.
- Running buttons show a repeating indicator across floating buttons and spell bars. Saved buttons retain their target filters and optional target-change cancellation; watched spell rows always stop when their target changes.
- Repetition stops on cancellation, editing, disconnection or unavailable required target data, and never starts automatically on reload or reconnect.
- Includes the pause and player-pet filtering features from beta 25, along with the existing custom-folder and window-layout fixes.

## 0.1.0-beta.25

- Saved buttons can pause between keypresses, with separate timing for each recipient. Configure Pause after in seconds beside each action.
- Added target choices for players and player pets, or NPCs excluding player pets. Each recipient's own target is checked before sending; unavailable or nonmatching targets are skipped.
- Added Stop when target changes or dies to discard remaining actions when that recipient loses or changes its target. This does not interrupt a spell already casting or replay cancelled actions.
- Target checks require Spell Bar Data and use validated readers from the running game's installation. Player-pet ownership is checked independently of NPC faction.
- Preserved the custom-folder sender, bundled icons and release 24 window layout recovery fixes, with new regression checks for sequence timing, cancellation, target guards and saved settings.

## 0.1.0-beta.24

- Fixed layouts ending after EverQuest repeatedly discards a window's caption or edge crop while its position and size are unchanged.
- Each new crop loss gets a bounded repair without resizing the game. Real movement, foreign window shapes, and persistent crop refusal still stop recovery safely.
- Added regression coverage for repeated crop recovery, original frame-policy restoration, and unchanged neighboring windows.

## 0.1.0-beta.23

- Fixed Hide Title Bars rolling back a multi-window layout when EverQuest returns to its native maximized size during caption cropping.
- The maximized game keeps its measured UI size with a title-bar cover, while the other windows still resize to their own slots.
- Added regression coverage for three-window layouts, caption toggles, repeated application, and rejection of unexpected window movement.

## 0.1.0-beta.22

- Fixed target and spell-data readers still requiring the original game folder. Spell bars and their button validation now read the running client's actual Live installation.
- Spell catalogs, target-layout caches, collector capabilities and contribution source files now remain tied to the correct installation when several Live folders are in use.
- Fixed-preview mouse clicks accept validated Live installations in custom folders.
- Release checks now open isolated fixture processes from two custom folders through the app's production readers, preventing the remaining reader restriction from returning.

## 0.1.0-beta.21

- Item and spell icons are included with Team Bar, along with spell-name search. The icon picker works without selecting an EQ folder or keeping EverQuest installed at its original path.
- Game artwork can still be selected as an optional source of newer icons. Missing or unreadable local sheets fall back to the included artwork.
- Installer builds now recheck the packaged app and both native input libraries before compilation, rejecting old custom-folder restrictions and missing bundled icons.

## 0.1.0-beta.20

- Fixed a packaging regression that marked characters in custom Live folders as unavailable for hotkeys. Both the app and input sender now support each running client's installation folder.
- Release checks now exercise custom-folder eligibility in the packaged app and installation validation in both packaged native input libraries.
- Close EverQuest before installing this update so the corrected input bridge can replace the previous version.

## 0.1.0-beta.19

- Untitled buttons with an icon now show just the artwork in the Buttons list.

## 0.1.0-beta.18

- The Buttons window shows each saved icon. Click the icon beside the button name to choose, replace, or clear it using the same gallery as the spell bar.

## 0.1.0-beta.17

- Untitled standalone buttons now have a dotted grip on the left. Drag the grip to save the button’s position, or click its face to use the hotkey.

## 0.1.0-beta.16

- Background hotkeys and spell input now use each running EverQuest Live client's actual local installation folder, including clients running from different folders. The original C:\EverQuest-Live path is no longer required.
- Restart EverQuest after updating if its clients already loaded the previous input bridge.

## 0.1.0-beta.15

- Team Bar uses EverQuest Live for character discovery, Screens, desktop shortcuts, and Data Collection. Opening a Beta client alongside Live no longer adds it to Settings or the collector.
- With only Beta running, the same Live shortcut options are available as when the game is closed.
- Custom Live installations support character discovery and screen layouts. Background hotkeys still require the original `C:\EverQuest-Live` installation path.

## 0.1.0-beta.14

- Team Bar detects EverQuest Live and Beta windows from their local installation folders as clients open and close. Screens can use Live windows from multiple installations.
- With EQ closed, Team Bar can find offline game files through an EverQuest desktop shortcut. Use **Choose EQ shortcut…** in Screens to choose between installations.
- Hot Keys identifies characters from custom Live installations and shows when their folder is unsupported for sending hotkeys.

## 0.1.0-beta.13

- Fixed an “incompatible thumbnail bounds” error that could prevent a Screens layout from applying when Windows included part of a hidden title bar in a game preview.

## 0.1.0-beta.12

- Windows Setup now shows this scrollable release history before installation. You can read it offline when installing Team Bar for the first time or updating from Settings.

## 0.1.0-beta.11

- Drag the Edit shortcuts heading to move the editor. It stays where you put it when the overlay refreshes.
- The editor and the button you clicked glow gold. A gold line connects them while you edit and lets clicks through to the game. If several bars share the same saved button, the pencil marks the copy you clicked.
- Characters now disconnect and reconnect quietly when zoning. You can still check their status in Settings. A controller failure that needs your attention shows one warning.

## 0.1.0-beta.8

- Drag hotkeys within or between overlay groups. A preview follows the pointer, and dotted spaces show where you can drop a button.
- Add a button in any open row or column. Empty spaces above it stay available, and removing the last button in a column collapses it.
- Click a group heading to rename it, or clear the text to hide it. Saved buttons share their name, icon, and recipient shortcuts everywhere you place them.
- Tightened the spacing around hotkeys and aligned the settings, edit, and lock icons. Fixed an error that could prevent adding a button immediately after a drag.

## 0.1.0-beta.7

- This release tested upgrading from beta.6. A skipped update stays available under Settings → General → Updates.

## 0.1.0-beta.6

- Team Bar can check for updates at startup. Choose Download and install to download the installer, verify it, and open Setup.
- Choose Later to dismiss the prompt for the current session, or Skip this version to pause prompts until a newer release. You can still install a skipped version from Settings.

## 0.1.0-beta.5

- Setup asks a running Team Bar to save and exit before replacing its files, including when it is in the system tray. If Team Bar needs your attention, Setup pauses and lets you retry.
