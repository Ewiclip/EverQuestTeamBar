# Team Bar release history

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
