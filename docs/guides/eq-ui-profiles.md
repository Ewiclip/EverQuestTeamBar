# Save and preview EQ UI arrangements

Open **Screens → EQ UI layouts** to keep separate saved arrangements for a character and persona.

1. Apply the screen preset, arrange the panels in EQ and let the game save them. Changes held only in game memory will be missing from the preview.
2. Select the running character and its UI file, then choose **Preview current UI**. Check the persona, server, save time and client size. If EQ saves again while you review, refresh the preview before saving.
3. Review the labeled panels. The preview focuses on the player, target, target’s target, group, extended targets, mercenary, EQ menu, combat abilities, effects, songs, auras, five chat containers and eleven hotbars. It omits inventory, bags and other popups. Dashed outlines show uncertain or hidden visibility. Orange highlights clipping, including chat panels that extend below the client edge. Custom skins and recent unsaved edits can differ.
4. Give the layout a name. The suggested name includes the selected preset when available. To keep positions aligned when leaving the preset, turn on **Sync windowed and maximized positions** before saving.
5. Choose **Save in Team Bar and EQ**. Team Bar backs up the full original INI in a separate folder per save under %LOCALAPPDATA%\TeamBar\team-bar\eq-ui-profiles. The named EQ copy includes only the current layout. EQ lists a restored window as **Windowed**, even when it fills the monitor. A maximized window uses the exact game client resolution. Reusing a name adds a version.

If the current layout is missing, let EQ save it and refresh the preview. For an offline import, select the layout you want to export. Previewing the other mode during sync keeps the original source selected for EQ’s list.

**Copy saved layout to EQ** retries an export using the saved source mode. For an older backup without a recorded mode, select the desired layout in the preview first. If the old EQ copy still matches the full backup, this updates that copy in place. Edited files are left alone. Reopen EQ’s Copy Layout window to refresh the list.

## Sync windowed and maximized positions

Use the current window mode and client area as the source. Check the other mode’s client width and height. Team Bar uses the size recorded before the active preset when possible. Otherwise check the suggested size or enter the dimensions yourself. Exclude the title bar and window frame.

Select **Preview synced positions** to inspect the other mode. The copy keeps panel sizes and adjusts gaps relative to the nearest edge or center. Modern group and target panels use saved centers. Sync leaves unrelated INI entries alone. It does not continuously follow later moves. Save again to update the arrangement.

Check **Use on Apply and End layout** to assign the synced copy to the selected preset when saving. You can also assign it later with **Use with**. **End layout** restores the original game windows first, then loads matching synced layouts. A different mode or a size change beyond one pixel prevents the command. Automatic recovery and application shutdown never start a sync.

## Load a saved copy

Select a saved snapshot to preview it again. **Load UI in EQ** prepares a separate file and enters a verified `/copylayout` command into that character's game window. The original active INI is not replaced. Team Bar also preserves a verified copy of the current on-disk UI before loading; this does not preserve unsaved in-memory positions.

Finish any chat entry first and keep the mouse and keyboard idle while loading. Team Bar stops pending button actions and repeats; they do not restart afterward. Loading stops if the character, client size, focus or input changes. If typing is interrupted, a partial command may remain in EQ, unsubmitted. Review or cancel that draft before trying again.

Automatic entry currently requires the validated Live game build and a visible, unobstructed chat input. A parked or covered input may be unavailable. Restore the character's window before trying again. A submitted command is not a guarantee that EQ accepted every saved setting; check the resulting arrangement.

## Use a saved UI with a screen preset

First apply the screen preset without UI assignments. Refresh characters in **EQ UI layouts**, preview the desired snapshot at the detected size, and choose **Use with** that screen preset. Repeat for the other characters. Different personas can have their own assignments.

On the next explicit **Apply layout**, Team Bar prepares the files before moving or resizing windows. Once the final client size settles, it sends the saved UI commands for the matching occupied characters. The final size must match the reviewed size within one pixel. Ordinary roster refreshes and presentation edits do not reload UIs, and offline characters are not queued for later loading.

Use **Detach saved UIs** to remove a preset's assignments without deleting snapshots. Replace or detach an assignment if its source file, skin or installation has changed. Presets do not guess between same-name characters with saved files on different servers; load the chosen profile directly after confirming the server.
