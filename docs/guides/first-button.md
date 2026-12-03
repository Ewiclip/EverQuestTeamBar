# Set up your first button

Open EverQuest Live from your usual installation. Team Bar finds its windows as they open and ignores EverQuest Beta. With **Screen Detection** enabled, the roster shows characters once they enter the world. In manual mode, choose **Assign characters** to give each Live window a name and class.

Background hotkeys and spell input use each running Live client's installation folder automatically, including custom folders and clients running from different local installations. No fixed installation path is required.

Start with one action that already works from the keyboard in EverQuest.

1. Restore your game windows. In Team Bar, open **Hot Keys → Assign characters**.
2. Select **Identify windows** to see which row belongs to each window. Choose the character and current class in each row you want to use, confirm your assignments, and select **Use these assignments**. Update a manual assignment after changing characters, switching personas, or replacing a game window.

![Assign game windows showing numbered windows, character and class selectors, and assignment confirmation](images/assign-characters.png)

3. Open **Buttons → + Add button**. In **Send to**, pick a character, persona, or class. Choose the **Click Key** and any **Hold Key(s)**. Add a separate mapping for each recipient that needs a different shortcut.
4. Turn on **Show as a floating button** and select **Connect hot keys**. Hover the button to review its mappings. Click once to send its sequence.

![Hot Keys editor showing a fictional Invisibility button mapped to Alt + 6 and displayed as a floating button](images/team-bar-configuration.png)

The screenshot shows an Invisibility button that sends **Alt + 6** to Rowan. You can use the same saved button in a group, or turn off its floating display to keep only the grouped placement. [Arrange buttons and groups](button-groups.md)

## Add pauses and target checks

Use **+ Add keypress** to add the next action for the same recipient. **Pause after** sets how many seconds to wait after that keypress has finished sending. For example, give Rowan an **Alt + 1** row with a **5** second pause, then an **Alt + 2** row with a **4** second pause, followed by the next keypress. Use **0** for no pause; fractional seconds such as **1.5** are supported, up to 600 seconds per row. Drag a row's grip to reorder it with its pause.

Within a sequence, each recipient runs its keypresses in order and waits independently. One character's action pause does not delay another character's next action. A normal click runs the sequence once; a long click starts repeat. Skipped or cancelled actions are not replayed.

**Cast on** checks each recipient's own current target:

- **Any target** leaves the target unrestricted.
- **Players and player pets** permits players and pets owned by players.
- **NPCs (excluding player pets)** permits NPCs while excluding player pets. This is a target-type check, so it does not distinguish friendly NPCs from hostile NPCs.

For example, an NPC-only DoT button sends nothing to a shaman who has a player or player pet targeted. If a required target cannot be read, that recipient is skipped. Enable **Settings → Memory Reading → Enable Spell Bar Data** to use target filters or **Stop when target changes or dies**.

**Stop when target changes or dies** appears beneath **Cast on** in the same group when you choose players/pets or NPCs. Selecting **Any target** hides this checkbox and its explanation; the saved checkbox preference is retained, so hiding it does not turn off an already enabled stop rule. Choose a filtered target option to change that preference. When enabled, it cancels that recipient's remaining keypresses if its target changes, is lost, or dies, including during a pause. It does not interrupt a spell already casting in EverQuest. A new click is required to start again.

## Repeat a button until you stop it

Every saved button supports a long click to repeat. In its editor, **Repeat every** sets the minimum and maximum interval in seconds. The default **1 to 2** seconds chooses a new random wait within that range each cycle. Intervals must be at least 1 second and at most 600 seconds; fractional seconds are supported. There is no separate repeat checkbox.

Press and hold the button for **0.6 seconds** to start repeating. Its repeat indicator appears while you are still holding; releasing the mouse leaves it running. Team Bar runs **all** its actions in order. Once every remaining recipient has finished its actions and final action pause, Team Bar waits the chosen repeat interval and starts the next cycle. For a **Spam 1 & 2** button, add rows for **1** and **2**, leave their action pauses at **0**, and use **Repeat every 1 to 2 seconds**: both keys run each cycle, followed by the random wait. An ordinary short click still runs both actions only once.

The active button shows that it is repeating. Click that same saved button again to stop, including from another floating, grouped, or spell-overlay placement. You can short-click other buttons while it repeats, including buttons for other characters. Manual actions get priority after the current key tap releases, and each sequence keeps its own pauses and target checks. One button can repeat at a time. With **Stop when target changes or dies** selected, a changed, lost, or dead target stops that recipient's repeat as well, even while another button is running. A target that becomes eligible later does not restart skipped or stopped actions.

Saving an interval, opening Team Bar, or reconnecting characters never starts the button automatically. Each repeat start needs a new long click. Old repeat settings from retired versions remain ignored; an ordinary click still runs those buttons only once.
