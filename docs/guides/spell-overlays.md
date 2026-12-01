# Set up a spell overlay

A spell overlay shows a target’s effects, remaining time, and missing spells for a selected character or persona. These displays use optional game-data reading and require a supported game build.

1. In **Settings → Memory Reading**, select **Enable Spell Bar Data**. This lets Team Bar read target effects and timers for your overlays.
2. Open **Spell Overlays**, add a bar, and choose its character. In **Bar settings**, choose its class visibility and placement. You can leave the name blank.
3. Select **Add spells**, search the installed catalog or the current target, and choose the spells to watch. Order them within the NPC or Player section. Use **Mine**, **Others**, or **All** to choose whose effects count.
4. To make a row clickable, select its **Click Key** and any **Hold Key(s)**. Restore the game windows and show the overlay. The timer updates on its own. A short click sends the configured shortcut once. A long click repeats that shortcut with a fresh random 1–2 second wait each cycle. Click the repeating row again to stop; a watched spell row also stops automatically when its target changes, disappears, or dies.

![A sample spell overlay for the fictional character Alder with action groups docked beside and above its current target](images/overlay-editing.png)

The pencil lets you add shortcuts to the sides of this display. [Edit buttons on a spell overlay](button-groups.md#edit-buttons-on-a-spell-overlay)

For multiple spells from one click, add a saved button beside the overlay and give it a keypress row for each spell. These buttons support pauses, target checks, and configurable **Repeat every** intervals. Short-click a saved button to run all its actions once. Long-click it to run all its actions repeatedly with a fresh random wait between cycles, until you click that button again or its target checks stop it. Any placement of the same saved button can stop the active repeat. [Add pauses and target checks](first-button.md#add-pauses-and-target-checks) · [Repeat a button until you stop it](first-button.md#repeat-a-button-until-you-stop-it)
