# Set up your first button

Open EverQuest Live from your usual installation. Team Bar finds its windows as they open and ignores EverQuest Beta. With **Screen Detection** enabled, the roster shows characters once they enter the world. In manual mode, choose **Assign characters** to give each Live window a name and class.

Background hotkeys and spell input use each running Live client's installation folder automatically, including custom folders and clients running from different local installations. No fixed installation path is required.

Start with one action that already works from the keyboard in EverQuest.

1. Restore your game windows. In Team Bar, open **Action Buttons → Assign characters**.
2. Select **Identify windows** to see which row belongs to each window. Choose the character and current class in each row you want to use, confirm your assignments, and select **Use these assignments**. Update a manual assignment after changing characters, switching personas, or replacing a game window.

![Assign game windows showing numbered windows, character and class selectors, and assignment confirmation](images/assign-characters.png)

3. Open **Buttons → + Add button → Custom button**. In **Send to**, check **All characters** for a shared sequence, **Any class** for a character default, or expand the character and check a persona. Click **+ → Record key** on that row, then press the key combination to send. You can check multiple rows before recording. A checked row without keys leaves the existing mappings unchanged. Click the recording prompt again to cancel. Click a saved key and choose **Record again** to change it. Uncheck a persona to use the character default again.
4. Turn on **Show as a floating button** to connect selected characters after the button saves. Team Bar restores floating buttons and nonempty groups on your next launch. With Screen Detection enabled, you can open EQ afterward. Hover the button to review its mappings. Click once to send its sequence.

For a key your keyboard does not have, expand **Choose a key** beneath Record, select the key and modifiers, then click **Use**. This also works when editing a saved step and for Follow/Assist manual overrides. Team Bar's own trigger shortcuts still use recording.

![Action Buttons editor showing the Assist target button with E as the character default and Shift + F for Shaman](images/team-bar-configuration.png)

In the example, **Assist target** sends **Shift + F** when Fellwort is a Shaman and **E** on other personas. You can use the same saved button in a group, or turn off its floating display to keep only the grouped placement. [Arrange buttons and groups](button-groups.md)

## Keyboard control

In **Action Buttons**, select a custom button and record **Activate shortcut** to run it once or **Toggle repeat shortcut** to start and stop repeating it. The button keeps its recipients, pauses, target checks and repeat interval. It can stay in the library with floating display off. Pause saved-button shortcuts to stop a keyboard repeat.

In **Settings → Keyboard Shortcuts**, record a **Switch to character** key for each name. For example, use **Shift+Alt+1** and **Shift+Alt+2**. Switching follows a verified character through persona changes. Use a connected EQ window or Team Bar to trigger shortcuts.

Open **Pass-throughs → Keys** next to **Action Docks**. Turn on **Enable key pass-through** to share key presses and releases from the active EQ window with other included characters. Hold a movement key and tap a second key, then release each independently. Record an optional toggle shortcut here and choose which keys to share.

The **Mouse Sharing** subtab has its own toggle shortcut. **Link Keys and Mouse Sharing** keeps their enabled switches together, including when you use either shortcut. Assigning the same shortcut automatically links them and runs one toggle. Change or clear one shortcut before unlinking. If their states differ when linked, both turn off; you can then enable both with either switch. Character selections and key filters remain separate.

- **All** shares every supported key and its Shift, Ctrl and Alt combinations.
- **White List Only** shares the keys you record with **+ Add key**. Existing settings use this mode. New lists start with the number row.
- **All Except Blacklist** shares every supported combination except those you record with **+ Block key**. Blocking **F** still allows **Shift+F**.

Each client processes input at its own frame rate, so a very short tap can span two game reads. Holding a key keeps it down without generating repeated taps. Modifiers apply to selected combinations. Changing focus, disabling sharing or disconnecting releases shared keys. A stalled receiver drops stale input without replaying it or ending the other connections.

Click a listed combination to remove it. Each list is saved separately when you switch modes. During gameplay, assigned shortcuts take priority over shared keys. The optional overall indicator reads **Key pass-through: enabled** while sharing is on.

The same key filter applies whether chat is open or closed on each character. Keys such as **/**, **R** and **Enter** can open or close chat on the other characters too. **Typing can trigger game actions on characters whose chat is closed.** Turn pass-through off before entering private text or whenever you want to type on just one character.

**Allow toggle even when chat is active** is shared by both toggle shortcuts and lets you turn pass-through on or off while typing. EQ still receives the shortcut, so choose a combination you’re unlikely to type in a message. Other Team Bar shortcuts stay paused in chat. For example, if **Shift+F** is assigned to Follow, typing it in chat shares a capital F when your filter allows it, without triggering Follow.

Select **Show a keyboard icon on each EQ window** to see and edit participation. Click the keyboard to exclude a character from both sending and receiving. Click again to include them. This updates the character checkboxes and leaves the global switch alone. The overall indicator has its own setting.

- Teal means included. A gold up arrow flashes when sending and a blue down arrow flashes when receiving.
- A gray keyboard with an × means excluded. A pause symbol means included while sharing is paused or unavailable.
- Hold for **0.6 seconds** to unlock the icon, then drag it within that character’s visible EQ window or preview. It locks after three idle seconds. Team Bar remembers each character’s position per monitor.
- Icons follow their characters when you swap or resize windows. If another character covers the saved spot, the icon moves out of the way or hides until there’s room. It returns to the saved spot when clear.

The focused game receives the original key normally. While you type in EQ chat, **Shift+F** types a capital F even if it is assigned to Follow. Team Bar checks which control has focus without reading your message. Shortcuts from EQ require **Screen Detection** and a supported Live build. If Team Bar cannot verify text focus, it skips that shortcut.

Once you leave chat, press the shortcut again and release the modifiers to send mapped keys. Holding a key does not start a repeat.

## Assist or follow the active character

1. Connect your characters in **Action Buttons** and enable **Spell Bar Data**. They need to be in the same group and zone on a supported Live build.
2. On each receiving character, put `/assist` or `/follow` on its own line in an EQ social. Assign the hotbutton a unique key and keep its page active. Use the standard F2–F6 group keys. A single-command social takes priority. EQ runs every line of a multi-line social.
3. Open **Settings → Keyboard Shortcuts** and review **All assist sender** or **All follow sender**. Record a trigger if you want keyboard control. Check the detected name, location and key for each character. Use **Refresh** after saving changes in EQ. If needed, expand **Manual overrides** and record a key for **Any class** or an individual persona. Each command has its own overrides.
4. For a clickable command, choose **Follow me** or **Assist me** from **Buttons → + Add button** or from a spell bar’s pencil picker. You can change its name, icon and placement. These buttons use the same settings even without a keyboard trigger. Holding one never starts a repeat.
5. With the sender’s EQ window active, click the button or press and release the trigger. Keep that EQ window active while the command runs. Each recipient targets the sender by its own group order unless already targeting that character. Team Bar verifies the selected player before pressing the recipient’s hotbutton. If no usable key is found, that character keeps its current target.

For **All follow sender**, **Return to previous target after Follow** is off by default. To use it, bind **Toggle Last Two Targets** in EQ for each recipient, save the EQ settings and refresh the Follow panel. Team Bar checks the persona’s primary and alternate bindings and skips ambiguous or unsupported keys. It tries to restore a prior living target only after changing targets for Follow, while the sender remains selected. A missing key leaves Follow available. Check the command status for an unconfirmed return. Use a plain follow social to avoid extra target changes.

## Target a group member by name

In a custom button, use **+ → Target group member** on a character or persona row. Select or type the other player’s name, then choose **Done**. For example, add **Target Oak**, then **Record key → Alt + 1**. The recipient uses its own current F2–F6 order and confirms Oak before the pause or next key. The group member must be present in the same zone. If the target cannot be verified, that recipient stops. To edit the name, click the step and choose **Change target**.

## Add pauses and target checks

Click **+ → Record key** on the recipient’s row and press the next key combination. Click a key to set **Pause after** in seconds, change the key, move it to another recipient or remove it. For example, record **Alt + 1**, set its pause to **5**, then record **Alt + 2** and set its pause to **4**. You can enter fractional seconds such as **1.5** or use **0** for no pause. The maximum is 600 seconds per key. Drag keys within a row or use the arrow controls to move each key with its pause.

**Uses default** shows the character’s **Any class** keys and pauses in muted text. Edit them on the **Any class** row. To give a persona its own sequence, check the persona and click **+ → Record key** to record the first key. That sequence replaces the entire default for that persona. The header counts overrides, and unchecking a persona restores the current default.

Both Action Buttons and the dock pencil support **All characters**. For example, record **End** once to descend on every connected character, including characters connected later. Check **Skip the active EQ window** after recording to send only to the other characters. This skips the active character even if they have their own keys. Start the button with a connected EQ window in front. Repeats keep their starting recipients.

Each character runs one sequence. A persona takes priority over **Any class**, followed by a matching **Legacy** class sequence, then **All characters**. Muted steps show inherited keys. Click a legacy key to move it to another recipient or remove it. **Off** means no keys will be sent. Each recorded key or named targeting step counts toward the 24-action limit per button.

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

The active button shows that it is repeating. Click that same saved button again to stop, including from another floating, grouped, or spell-overlay placement. You can short-click other buttons while it repeats, including buttons for other characters. Manual actions get priority after the current key tap releases, and each sequence keeps its own pauses and target checks. One button can repeat at a time. With **Stop when target changes or dies** selected, a changed, lost, or dead target stops that recipient's repeat as well, even while another button is running. A stopped recipient needs a new repeat to start again.

With that checkbox off, a repeating sequence whose target does not match **Cast on** waits without sending keys to that recipient. Other recipients continue. When a matching target returns, the waiting recipient restarts its sequence on its next repeat cycle. Brief reading failures are tolerated, but persistent failures or a changed character, process, build, or reading permission stop that recipient. A due **Target group member** step can select a new target; later targeting steps are skipped with the rest of an unmatched cycle. Single clicks do not wait, and repeating dock spells retain their target-change stop behavior.

Saving an interval, opening Team Bar, or reconnecting characters never starts the button automatically. Each repeat start needs a new long click. Old repeat settings from retired versions remain ignored; an ordinary click still runs those buttons only once.
